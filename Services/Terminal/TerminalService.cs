using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Threading;
using ClaudeAccountSwitcher.Localization;
using ClaudeAccountSwitcher.Models;

namespace ClaudeAccountSwitcher.Services.Terminal;

/// <summary>
/// 앱 안 탭(계정별 claude 터미널)을 가진다. 탭을 열고 닫고, 1초마다 "일하는 중" 표시와 claude 가 적어 준 상태 파일을 살핀다.
/// 대화 창(<c>Views/TerminalWindow</c>)·트레이 메뉴·종료 확인이 같은 인스턴스를 본다. UI 스레드에서만 다룬다.
/// </summary>
public sealed class TerminalService : IDisposable
{
    private static LocalizationManager L => LocalizationManager.Instance;

    private readonly Dictionary<string, DateTime> _statusStamps = [];
    private readonly Dictionary<string, long> _eventOffsets = [];
    private DispatcherTimer? _timer;

    private static readonly TimeSpan HostGrace = TimeSpan.FromMilliseconds(500);

    /// <summary>열려 있는 탭(끝난 탭 포함 — 화면을 읽을 수 있게 남겨 둔 것).</summary>
    public ObservableCollection<TerminalSession> Sessions { get; } = [];

    /// <summary>탭이 새로 열렸다 → 대화 창을 보이고 그 탭을 고른다.</summary>
    public event Action<TerminalSession>? Opened;

    /// <summary>앱을 다시 켜고, 호스트가 쥐고 있던 탭에 다시 붙었다 → 창을 앞으로 가져오지 않고 조용히 제자리에 놓는다.</summary>
    public event Action<TerminalSession>? Restored;

    /// <summary>탭 수나 살아 있는 탭 수가 바뀌었다(트레이 메뉴·창 제목 갱신).</summary>
    public event Action? Changed;

    /// <summary>새로 연 탭의 프로그램을 띄우지 못했다(탭은 아직 목록에 있다 — 듣는 쪽이 닫는다).</summary>
    public event Action<TerminalSession, Exception>? StartFailed;

    /// <summary>
    /// 탭에서 사용자가 알아야 할 일이 생겼다(일이 끝남·확인 필요·오류). 둘째 인자는 claude 가 알려 준 상태(창 제목으로 읽었으면 null).
    /// </summary>
    public event Action<TerminalSession, ProgramStatus?>? AttentionRequested;

    /// <summary>아직 돌고 있는 탭 수.</summary>
    public int LiveCount => Sessions.Count(s => !s.IsExited);

    /// <summary>
    /// 앱이 꺼지면 함께 끝나는 탭 수(앱이 가상 콘솔을 직접 쥔 탭). 호스트가 쥔 탭은 앱이 꺼져도 살아 있어 여기 들지 않는다.
    /// 앱을 끝내거나 업데이트하기 전에 이 수만큼의 대화가 닫힌다고 묻는다.
    /// </summary>
    public int LiveLocalCount => Sessions.Count(s => !s.IsExited && !s.SurvivesApp);

    /// <summary>앱이 꺼져도 계속 도는 탭 수.</summary>
    public int SurvivingCount => Sessions.Count(s => s.SurvivesApp);

    /// <summary>이 계정의 대화가 도는 탭이 있는지.</summary>
    public bool HasLiveChat(Profile p) => Sessions.Any(s => s is { Kind: TerminalKind.Chat, IsExited: false } && s.Profile.Id == p.Id);

    /// <summary>이 계정으로 탭을 열고 프로그램을 띄운다.</summary>
    /// <param name="attentionHooks">이 계정 폴더에 "답을 기다린다"를 알려 주는 훅이 걸려 있는지(<see cref="AttentionHooks"/>).</param>
    public TerminalSession Open(Profile profile, ShellCommand command, TerminalKind kind, bool attentionHooks = false)
    {
        TerminalSession session = new(profile, command, kind) { HasAttentionHooks = attentionHooks };
        Track(session);
        Opened?.Invoke(session); // 창이 먼저 보여야 컨트롤이 크기를 알려 온다
        session.Start();
        Changed?.Invoke();
        return session;
    }

    /// <summary>
    /// 탭을 만들어 자리에 놓기만 하고 아직 띄우지 않는다(다시 시작: 옛 탭의 프로그램이 끝난 뒤에 부른 쪽이 <c>Start</c> 한다).
    /// 그사이 앱이 꺼져도 다음에 이 대화로 다시 열리게 <paramref name="tab"/> 을 이 탭의 기억으로 적어 둔다.
    /// </summary>
    public TerminalSession OpenPending(Profile profile, ShellCommand command, RememberedTab tab)
    {
        TerminalSession session = new(profile, command, TerminalKind.Chat) { HasAttentionHooks = AttentionHooks.IsInstalled(profile), CustomName = tab.Name };
        Track(session);
        _remembered[session.Id] = tab with { Id = session.Id };
        _remembered[session.Id].Save();
        Opened?.Invoke(session);
        return session;
    }

    /// <summary>이 탭의 지금 모습(계정 · 폴더 · 대화 · 이름 · 실행 방식).</summary>
    public RememberedTab Describe(TerminalSession session) => RememberedTab.From(session, _remembered.GetValueOrDefault(session.Id));

    /// <summary>탭을 닫는다(돌고 있으면 프로그램도 끝낸다).</summary>
    public void Close(TerminalSession session)
    {
        if (!Sessions.Remove(session)) return;
        Forget(session);
        session.PropertyChanged -= OnSessionPropertyChanged;
        _limitNotified.Remove(session.Id);
        session.Exited -= OnExited;
        session.AttentionRequested -= OnAttention;
        session.StartFailed -= OnStartFailed;
        session.Dispose();
        _statusStamps.Remove(session.Id);
        _eventOffsets.Remove(session.Id);
        if (Sessions.Count == 0) _timer?.Stop();
        UpdateKeepAwake(); // 일하던 탭을 닫았으면(마지막 탭이면 틱도 멈춘다) 여기서 푼다
        Changed?.Invoke();
    }

    /// <summary>
    /// 앱을 켤 때 한 번: 지난 실행에서 호스트에 맡겨 둔 탭들에 다시 붙는다(계정이 지워졌거나 호스트가 이미 끝난 탭은 기록만 치운다).
    /// 그런 다음 PC 가 꺼지면서 사라진 대화 탭을 다시 열고(<paramref name="reopen"/>), 주인 없는 상태 파일을 비운다.
    /// 돌아온 탭 수(다시 붙은 것 + 다시 연 것)를 돌려준다.
    /// </summary>
    /// <param name="reopen">
    /// 사라진 탭을 다시 열 명령을 만들어 준다(그 계정·폴더에서 하던 대화를 잇는 claude). 열 수 없으면 null 을 돌려준다.
    /// 이 인자를 주지 않으면(설정을 껐다) 사라진 탭은 잊는다.
    /// </param>
    public int RestoreSessions(IReadOnlyList<Profile> profiles, Func<Profile, RememberedTab, ShellCommand?>? reopen = null)
    {
        // 적어 둔 탭을 먼저 읽어 둔다: 아래에서 탭이 목록에 들어올 때 다시 적는데, 그때 대화 ID 를 잃지 않게.
        var remembered = RememberedTab.LoadAll();
        foreach (var tab in remembered) _remembered[tab.Id] = tab;

        // 떠난 앱이 통로를 놓은 직후에는 호스트가 통로를 다시 만드는 틈(0.2초쯤)이 있다 — 모든 탭이 나눠 쓰는 짧은 유예를 둔다.
        var grace = DateTime.UtcNow + HostGrace;
        HashSet<string> unreachable = [];
        bool IsHosted(string id)
        {
            while (!HostedTerminal.IsListening(HostProtocol.PipeName(id)))
            {
                if (DateTime.UtcNow >= grace) return false;
                Thread.Sleep(20);
            }
            return true;
        }

        int restored = 0;
        foreach (var record in TerminalRecord.LoadAll())
        {
            if (Sessions.Any(s => s.Id == record.Id)) continue;
            bool hosted = IsHosted(record.Id);
            if (profiles.FirstOrDefault(p => p.Id == record.ProfileId) is not { } profile)
            {
                // 계정이 없어졌다 — 그 계정으로 돌던 프로그램을 끝낸다.
                if (hosted) HostedTerminal.Attach(HostProtocol.PipeName(record.Id), _ => { }, _ => { })?.Close();
                TerminalRecord.Delete(record.Id);
                _remembered.Remove(record.Id);
                RememberedTab.Forget(record.Id);
                continue;
            }

            if (!hosted)
            {
                TerminalRecord.Delete(record.Id);
                continue;
            }

            TerminalSession session = new(profile, record.ToCommand(), record.Kind, record.Id) { HasAttentionHooks = AttentionHooks.IsInstalled(profile), CustomName = record.Name };
            SkipPastEvents(session);
            if (!session.Reattach())
            {
                unreachable.Add(record.Id); // 호스트는 돌고 있는데 붙지 못했다(다른 권한으로 켜졌다 등) — 기록을 남겨 두고 다음에 다시 붙는다
                continue;
            }

            Track(session);
            Restored?.Invoke(session);
            restored++;
        }

        // 호스트가 없어진 탭 = PC 가 꺼졌거나(전원이 나갔거나) 앱이 꺼진 사이에 끝난 탭. 사용자가 닫은 탭은 닫을 때 기록을 지웠으므로
        // 여기 남아 있지 않다. 같은 Id 로 다시 열어 배치(어느 칸의 몇째 탭)가 그대로 맞게 한다.
        foreach (var tab in remembered)
        {
            if (unreachable.Contains(tab.Id) || Sessions.Any(s => s.Id == tab.Id)) continue;
            var owner = profiles.FirstOrDefault(p => p.Id == tab.ProfileId);
            // 호스트의 기록만 잃은 탭: 프로그램은 돌고 있다. 새로 띄우면 같은 대화가 둘이 되고 하나는 보이지 않게 계속 돈다.
            if (owner is not null && IsHosted(tab.Id))
            {
                TerminalSession lost = new(owner, tab.ToCommand(), TerminalKind.Chat, tab.Id) { HasAttentionHooks = AttentionHooks.IsInstalled(owner), CustomName = tab.Name };
                SkipPastEvents(lost);
                if (!lost.Reattach()) continue;
                try { if (!File.Exists(TerminalRecord.PathOf(lost.Id))) TerminalRecord.Save(lost, lost.Command); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* 다음에도 기억된 탭으로 다시 붙는다 */ }
                Track(lost);
                Restored?.Invoke(lost);
                restored++;
                continue;
            }

            if (reopen is null || owner is not { } profile || reopen(profile, tab) is not { } command)
            {
                if (owner is null && IsHosted(tab.Id)) HostedTerminal.Attach(HostProtocol.PipeName(tab.Id), _ => { }, _ => { })?.Close(); // 계정이 없어졌다
                _remembered.Remove(tab.Id);
                RememberedTab.Forget(tab.Id);
                continue;
            }

            TerminalSession session = new(profile, command, TerminalKind.Chat, tab.Id) { HasAttentionHooks = AttentionHooks.IsInstalled(profile), CustomName = tab.Name };
            SkipPastEvents(session);
            Track(session);
            Restored?.Invoke(session); // 창을 앞으로 가져오지 않고 조용히 제자리에 놓는다
            session.Start();
            restored++;
            ReopenedCount++;
        }

        PurgeStatusFiles();
        if (restored > 0) Changed?.Invoke();
        return restored;
    }

    /// <summary>이번에 켜지면서 다시 연 탭 수(PC 가 꺼져 사라졌던 것).</summary>
    public int ReopenedCount { get; private set; }

    // 앱이 꺼져 있던 사이의 사건(권한 확인·질문)은 이미 지난 일이다 — 지금부터 적히는 것만 본다.
    private void SkipPastEvents(TerminalSession session)
    {
        try { _eventOffsets[session.Id] = new FileInfo(AttentionHooks.EventsFile(session.StatusFile)) is { Exists: true } events ? events.Length : 0; }
        catch (IOException) { /* 처음부터 읽는다 */ }
    }

    // ---------------------------------------------------------------- 열어 둔 탭 기억하기(PC 를 껐다 켜도 다시 열리게)

    private readonly Dictionary<string, RememberedTab> _remembered = [];

    /// <summary>
    /// Windows 가 끝나는 중인지(로그오프·종료·다시 시작). 이때 끝나는 탭은 사용자가 닫은 것이 아니므로 기억에서 지우지 않는다 —
    /// 다음에 켜질 때 다시 연다.
    /// </summary>
    public bool SystemShuttingDown { get; set; }

    // 대화 탭만 적는다(로그인·명령 탭은 다시 열 까닭이 없다). 달라진 것이 없으면 다시 적지 않는다 — claude 는 상태를 몇 초마다 알려 온다.
    private void Remember(TerminalSession session)
    {
        if (session.Kind != TerminalKind.Chat || session.IsExited) return;
        var tab = RememberedTab.From(session, _remembered.GetValueOrDefault(session.Id));
        if (_remembered.TryGetValue(session.Id, out var known) && known == tab) return;
        _remembered[session.Id] = tab;
        tab.Save();
    }

    private void Forget(TerminalSession session)
    {
        if (SystemShuttingDown || !_remembered.Remove(session.Id)) return;
        RememberedTab.Forget(session.Id);
    }

    /// <summary>열려 있는 탭의 것이 아닌 상태 파일을 지운다(앱이 비정상 종료했을 때 남는다).</summary>
    private void PurgeStatusFiles()
    {
        try
        {
            if (!Directory.Exists(AppPaths.TerminalStatusDir)) return;
            foreach (string file in Directory.EnumerateFiles(AppPaths.TerminalStatusDir))
            {
                string name = Path.GetFileName(file);
                string id = name.IndexOf('.') is > 0 and var dot ? name[..dot] : name; // <id>.json · <id>.json.events
                if (!Sessions.Any(s => s.Id == id)) File.Delete(file);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* 남아도 무해 */ }
    }

    // 답을 기다리는 탭이 생기거나 없어지면 듣는 쪽(트레이 메뉴·툴팁)이 다시 그리게 한다.
    private void OnSessionPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TerminalSession.NeedsAttention)) Changed?.Invoke();
        else if (e.PropertyName == nameof(TerminalSession.CustomName) && sender is TerminalSession renamed && Sessions.Contains(renamed)) Remember(renamed);
    }

    /// <summary>권한 확인을 앱이 대신 답할 수 있게 훅이 기다리고 있다(요청 번호). <see cref="AttentionRequested"/> 다음에 온다.</summary>
    public event Action<TerminalSession, string>? PermissionRequested;

    /// <summary>탭의 claude 가 새 상태를 알려 왔다(모델·한도).</summary>
    public event Action<TerminalSession, TerminalStatus>? StatusReported;

    /// <summary>탭이 목록에 들어왔다(새로 열림 · 다시 붙음).</summary>
    public event Action<TerminalSession>? Tracked;

    /// <summary>이 탭의 계정이 한도를 다 썼다(claude 가 알려 준 값으로 안다). 한도가 풀릴 때까지 탭마다 한 번만 알린다.</summary>
    public event Action<TerminalSession>? LimitReached;

    /// <summary>다 썼던 한도가 풀렸다(초기화 시각이 지났다) — 멈춰 있던 일을 이어서 할 수 있다.</summary>
    public event Action<TerminalSession>? LimitReset;

    // 한도를 다 쓴 탭 → 그 한도가 풀리는 시각(모르면 null). claude 는 일이 있을 때만 상태를 알려 주므로, 풀리는 때는 시각으로 안다.
    private readonly Dictionary<string, DateTimeOffset?> _limitNotified = [];

    private void CheckLimit(TerminalSession session, TerminalStatus status)
    {
        // 초기화 시각이 지난 값은 이미 풀린 한도다(claude 는 답이 오지 않아도 예전 값을 다시 알려 준다).
        var now = DateTimeOffset.Now;
        var spent = new[] { status.Session, status.Weekly }.OfType<UsageWindow>().Where(w => w.RemainingPercent <= 0 && !(w.ResetsAt <= now)).ToList();
        if (spent.Count == 0) { _limitNotified.Remove(session.Id); return; }
        if (session.Kind != TerminalKind.Chat) return;

        // 둘 다 썼으면 더 늦게 풀리는 쪽까지 쓸 수 없다. 5시간 한도로 알린 뒤 주간까지 다 썼으면 기다릴 때도 늦춘다(다시 알리지는 않는다).
        DateTimeOffset? until = spent.Any(w => w.ResetsAt is null) ? null : spent.Max(w => w.ResetsAt);
        if (_limitNotified.TryAdd(session.Id, until)) LimitReached?.Invoke(session);
        else if (until is not null) _limitNotified[session.Id] = until;
    }

    private void CheckLimitReset(TerminalSession session, DateTimeOffset now)
    {
        if (!_limitNotified.TryGetValue(session.Id, out var resetsAt) || resetsAt is not { } at || now < at) return;
        _limitNotified.Remove(session.Id);
        LimitReset?.Invoke(session);
    }

    /// <summary>사용자가 지금 그 탭을 보고 있는지(창을 가진 App 이 넣어 준다). 없으면 창에서 고른 탭을 보고 있는 것으로 친다.</summary>
    public Func<TerminalSession, bool>? Watching { get; set; }

    private void Track(TerminalSession session)
    {
        session.Watching = s => Watching?.Invoke(s) ?? s.IsActive;
        session.PropertyChanged += OnSessionPropertyChanged;
        session.Exited += OnExited;
        session.AttentionRequested += OnAttention;
        session.StartFailed += OnStartFailed;
        Sessions.Add(session);
        Remember(session);
        Tracked?.Invoke(session);
        EnsureTimer();
    }

    // 사용자가 셸에서 exit 로 나갔으면(종료 코드 0) 탭도 닫는다. 그 밖의 종료는 무슨 일이 있었는지 읽을 수 있게 탭을 남긴다.
    private void OnExited(TerminalSession session, int exitCode)
    {
        if (exitCode == 0) { Close(session); return; }

        Forget(session); // 스스로 끝난 탭은 다시 열지 않는다

        session.Connection.Write($"\r\n\u001b[90m{L.Tr("TermExited", exitCode)}\u001b[0m\r\n");
        Changed?.Invoke();
    }

    private void OnAttention(TerminalSession session, ProgramStatus? status) => AttentionRequested?.Invoke(session, status);

    // 탭을 여는 도중(Open 안)에 실패할 수 있다 — 여는 일이 끝난 뒤에 알린다(듣는 쪽이 그 탭을 닫는다).
    private void OnStartFailed(TerminalSession session, Exception error) =>
        Dispatcher.CurrentDispatcher.BeginInvoke(() =>
        {
            if (!Sessions.Contains(session)) return;
            if (StartFailed is { } failed) failed(session, error);
            else session.Connection.Write($"\u001b[91m{error.Message}\u001b[0m\r\n");
        });

    private void EnsureTimer()
    {
        _timer ??= new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => Tick(), Dispatcher.CurrentDispatcher);
        _timer.Start();
    }

    /// <summary>
    /// 탭에서 Claude 가 일하는 동안 PC 가 절전으로 들어가지 않게 할지(설정). 긴 작업을 맡겨 두고 자리를 비웠을 때 PC 가 잠들어
    /// 일이 멈추는 것을 막는다. 화면이 꺼지는 것은 막지 않고, 일하는 탭이 없으면 곧바로 평소대로 돌아간다.
    /// </summary>
    public bool KeepAwakeWhileWorking { get; set; }

    /// <summary>지금 절전을 막고 있는지.</summary>
    public bool IsKeepingAwake { get; private set; }

    private void UpdateKeepAwake()
    {
        bool want = KeepAwakeWhileWorking && Sessions.Any(s => s is { Kind: TerminalKind.Chat, IsBusy: true, IsExited: false });
        if (want == IsKeepingAwake) return;
        IsKeepingAwake = want;
        Controls.NativeMethods.SetThreadExecutionState(want
            ? Controls.NativeMethods.EsContinuous | Controls.NativeMethods.EsSystemRequired
            : Controls.NativeMethods.EsContinuous);
    }

    /// <summary>탭들의 상태 파일을 지금 읽는다(평소에는 1초마다 스스로 읽는다).</summary>
    public void ReadNow() => Tick();

    private void Tick()
    {
        var now = DateTime.Now;
        foreach (var session in Sessions)
        {
            if (!session.IsExited)
            {
                CheckLimitReset(session, now); // 새 상태를 읽기 전에: "이제 남아 있다"는 상태가 먼저 오면 풀렸다고 알릴 일이 지워진다
                ReadStatus(session);
                ReadEvents(session);
            }
            session.Tick(now);
        }
        UpdateKeepAwake();
    }

    // 훅이 적어 둔 사건(권한 확인·질문을 기다린다)을 읽는다. 읽은 데까지를 기억했다 그 뒤만 본다.
    private void ReadEvents(TerminalSession session)
    {
        if (!session.HasAttentionHooks) return;
        try
        {
            FileInfo file = new(AttentionHooks.EventsFile(session.StatusFile));
            long seen = _eventOffsets.GetValueOrDefault(session.Id);
            if (!file.Exists || file.Length <= seen) return;

            using FileStream stream = new(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            stream.Position = seen;
            using StreamReader reader = new(stream);
            string added = reader.ReadToEnd();
            int end = added.LastIndexOf('\n');
            if (end < 0) return; // 줄이 아직 다 적히지 않았다
            _eventOffsets[session.Id] = seen + System.Text.Encoding.UTF8.GetByteCount(added[..(end + 1)]);

            // 가장 최근 것만 뜻이 있다(지나간 물음은 이미 답했다).
            string[] lines = added[..end].Split('\n');
            if (lines.Select(AttentionHooks.Parse).LastOrDefault(status => status is not null) is { } waiting)
                session.ReportWaiting(waiting, file.LastWriteTimeUtc);
            foreach (string id in lines.Select(AttentionHooks.ParseRequestId).OfType<string>()) PermissionRequested?.Invoke(session, id);
        }
        catch (IOException) { /* 적는 중 — 다음 틱에 다시 */ }
        catch (UnauthorizedAccessException) { /* 위와 같음 */ }
    }

    /// <summary>상태 파일이 새로 쓰였으면 읽어 탭에 둔다. 스크립트가 임시 파일로 쓴 뒤 바꿔치기하므로 반쯤 쓰인 내용은 오지 않는다.</summary>
    private void ReadStatus(TerminalSession session)
    {
        try
        {
            FileInfo file = new(session.StatusFile);
            if (!file.Exists || (_statusStamps.TryGetValue(session.Id, out var seen) && seen == file.LastWriteTimeUtc)) return;
            byte[] content = File.ReadAllBytes(file.FullName);
            _statusStamps[session.Id] = file.LastWriteTimeUtc; // 읽은 뒤에 적는다 — 못 읽었으면 다음 틱에 다시 본다
            if (TerminalStatus.Parse(content) is not { } status) return;
            session.Status = status;
            Remember(session); // 대화가 바뀌었으면(새 대화 · /clear · /resume) 고쳐 적는다
            CheckLimit(session, status);
            StatusReported?.Invoke(session, status);
        }
        catch (IOException) { /* 바꿔치기하는 순간 — 다음 틱에 다시 */ }
        catch (UnauthorizedAccessException) { /* 위와 같음 */ }
    }

    /// <summary>앱이 끝난다: 호스트가 쥔 탭은 계속 돌게 두고(다음에 켜질 때 다시 붙는다), 앱이 직접 쥔 탭은 함께 끝낸다.</summary>
    public void Dispose()
    {
        _timer?.Stop();
        // 앱이 직접 쥔 탭은 앱과 함께 끝난다 — 사용자가 앱을 끝내며 그렇게 하기로 한 것이므로 다음에 다시 열지 않는다.
        // (호스트가 쥔 탭은 계속 돌고, Windows 가 끝나는 중이면 어느 쪽도 지우지 않는다.)
        foreach (var session in Sessions.Where(s => !s.SurvivesApp)) Forget(session);
        foreach (var session in Sessions) session.Detach();
        Sessions.Clear();
        UpdateKeepAwake();
    }
}
