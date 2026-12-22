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
    private DispatcherTimer? _timer;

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

    /// <summary>이 계정으로 탭을 열고 프로그램을 띄운다.</summary>
    public TerminalSession Open(Profile profile, ShellCommand command, TerminalKind kind)
    {
        TerminalSession session = new(profile, command, kind);
        Track(session);
        Opened?.Invoke(session); // 창이 먼저 보여야 컨트롤이 크기를 알려 온다
        session.Start();
        Changed?.Invoke();
        return session;
    }

    /// <summary>탭을 닫는다(돌고 있으면 프로그램도 끝낸다).</summary>
    public void Close(TerminalSession session)
    {
        if (!Sessions.Remove(session)) return;
        session.Exited -= OnExited;
        session.AttentionRequested -= OnAttention;
        session.StartFailed -= OnStartFailed;
        session.Dispose();
        _statusStamps.Remove(session.Id);
        if (Sessions.Count == 0) _timer?.Stop();
        Changed?.Invoke();
    }

    /// <summary>
    /// 앱을 켤 때 한 번: 지난 실행에서 호스트에 맡겨 둔 탭들에 다시 붙는다(계정이 지워졌거나 호스트가 이미 끝난 탭은 기록만 치운다).
    /// 그런 다음 주인 없는 상태 파일을 비운다. 다시 붙은 탭 수를 돌려준다.
    /// </summary>
    public int RestoreSessions(IReadOnlyList<Profile> profiles)
    {
        int restored = 0;
        foreach (var record in TerminalRecord.LoadAll())
        {
            if (Sessions.Any(s => s.Id == record.Id)) continue;
            if (profiles.FirstOrDefault(p => p.Id == record.ProfileId) is not { } profile)
            {
                // 계정이 없어졌다 — 그 계정으로 돌던 프로그램을 끝낸다.
                HostedTerminal.Attach(HostProtocol.PipeName(record.Id), _ => { }, _ => { })?.Close();
                TerminalRecord.Delete(record.Id);
                continue;
            }

            TerminalSession session = new(profile, record.ToCommand(), record.Kind, record.Id);
            if (!session.Reattach())
            {
                TerminalRecord.Delete(record.Id);
                continue;
            }

            Track(session);
            Restored?.Invoke(session);
            restored++;
        }

        PurgeStatusFiles();
        if (restored > 0) Changed?.Invoke();
        return restored;
    }

    /// <summary>열려 있는 탭의 것이 아닌 상태 파일을 지운다(앱이 비정상 종료했을 때 남는다).</summary>
    private void PurgeStatusFiles()
    {
        try
        {
            if (!Directory.Exists(AppPaths.TerminalStatusDir)) return;
            foreach (string file in Directory.EnumerateFiles(AppPaths.TerminalStatusDir))
            {
                string id = Path.GetFileNameWithoutExtension(file);
                if (!Sessions.Any(s => s.Id == id)) File.Delete(file);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* 남아도 무해 */ }
    }

    private void Track(TerminalSession session)
    {
        session.Exited += OnExited;
        session.AttentionRequested += OnAttention;
        session.StartFailed += OnStartFailed;
        Sessions.Add(session);
        EnsureTimer();
    }

    // 사용자가 셸에서 exit 로 나갔으면(종료 코드 0) 탭도 닫는다. 그 밖의 종료는 무슨 일이 있었는지 읽을 수 있게 탭을 남긴다.
    private void OnExited(TerminalSession session, int exitCode)
    {
        if (exitCode == 0) { Close(session); return; }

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

    private void Tick()
    {
        var now = DateTime.Now;
        foreach (var session in Sessions)
        {
            session.Tick(now);
            if (!session.IsExited) ReadStatus(session);
        }
    }

    /// <summary>상태 파일이 새로 쓰였으면 읽어 탭에 둔다. 스크립트가 임시 파일로 쓴 뒤 바꿔치기하므로 반쯤 쓰인 내용은 오지 않는다.</summary>
    private void ReadStatus(TerminalSession session)
    {
        try
        {
            FileInfo file = new(session.StatusFile);
            if (!file.Exists || (_statusStamps.TryGetValue(session.Id, out var seen) && seen == file.LastWriteTimeUtc)) return;
            _statusStamps[session.Id] = file.LastWriteTimeUtc;
            if (TerminalStatus.Parse(File.ReadAllBytes(file.FullName)) is { } status) session.Status = status;
        }
        catch (IOException) { /* 바꿔치기하는 순간 — 다음 틱에 다시 */ }
        catch (UnauthorizedAccessException) { /* 위와 같음 */ }
    }

    /// <summary>앱이 끝난다: 호스트가 쥔 탭은 계속 돌게 두고(다음에 켜질 때 다시 붙는다), 앱이 직접 쥔 탭은 함께 끝낸다.</summary>
    public void Dispose()
    {
        _timer?.Stop();
        foreach (var session in Sessions) session.Detach();
        Sessions.Clear();
    }
}
