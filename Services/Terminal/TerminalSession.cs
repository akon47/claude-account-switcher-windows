using System.IO;
using System.Text;
using System.Windows.Threading;
using ClaudeAccountSwitcher.Localization;
using ClaudeAccountSwitcher.Models;
using CommunityToolkit.Mvvm.ComponentModel;

namespace ClaudeAccountSwitcher.Services.Terminal;

/// <summary>앱 안 탭 하나가 무엇을 하는 탭인지.</summary>
public enum TerminalKind
{
    /// <summary>claude 대화.</summary>
    Chat,

    /// <summary>계정 로그인(<c>claude auth login</c>).</summary>
    Login,

    /// <summary>Claude 가 적어 준 명령을 돌리는 평범한 셸.</summary>
    Shell,
}

/// <summary>
/// 앱 안 탭 하나: 한 계정으로 띄운 셸(→ claude)과 그 화면. 탭 줄·터미널 컨트롤·아래 상태 막대가 이 객체에 묶인다.
/// UI 스레드에서 만들고 다룬다(출력만 읽기 스레드에서 와서 UI 스레드로 모아 넘긴다).
/// </summary>
public sealed partial class TerminalSession : ObservableObject, IDisposable
{
    /// <summary>컨트롤이 크기를 알려 오기를 기다리는 시간. 그 안에 안 오면(창이 숨어 있는 등) 기본 크기로 띄운다.</summary>
    private static readonly TimeSpan SizeWait = TimeSpan.FromMilliseconds(700);

    /// <summary>다시 붙은 직후 이만큼은 터미널이 보내는 입력(되살린 출력 속 물음에 대한 답)을 버린다.</summary>
    private static readonly TimeSpan ReattachMute = TimeSpan.FromSeconds(1.5);

    /// <summary>다시 붙은 뒤 화면을 새로 그리게 하려고 크기를 줄였다 되돌리는 사이의 틈.</summary>
    private static readonly TimeSpan RepaintDelay = TimeSpan.FromMilliseconds(250);

    /// <summary>"화면 다시 그리기" 키(Ctrl+L).</summary>
    private static readonly byte[] RedrawKey = [0x0C];

    /// <summary>크기 바꿈이 이만큼 멈춘 뒤에 가상 콘솔에 알린다.</summary>
    private static readonly TimeSpan ResizeSettle = TimeSpan.FromMilliseconds(80);

    /// <summary>이 시간 안에 출력이 있었으면 "일하는 중"으로 본다(claude 는 일하는 동안 진행 표시를 계속 다시 그린다).</summary>
    private static readonly TimeSpan BusyWindow = TimeSpan.FromSeconds(1.5);

    /// <summary>이만큼 이어서 일한 뒤 멈췄을 때만 "끝났어요" 표시를 한다(글자를 치는 동안의 짧은 출력은 세지 않는다).</summary>
    private static readonly TimeSpan MinWorkToNotify = TimeSpan.FromSeconds(4);

    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private readonly ShellCommand _command;
    private readonly Decoder _decoder = new UTF8Encoding(false).GetDecoder();
    private readonly TerminalOutputScanner _scanner = new();
    private readonly StringBuilder _pending = new();
    private readonly Lock _pendingLock = new();

    /// <summary>일하다 멈춘 뒤 이만큼 기다렸다 알린다(훅의 "기다린다" 소식이 올 틈).</summary>
    private static readonly TimeSpan IdleNotifyDelay = TimeSpan.FromSeconds(1.5);

    /// <summary>claude 가 무엇을 묻고 있다는데 훅의 소식이 아직이면 이만큼 더 기다린다(바쁜 PC 에서는 훅을 돌릴 PowerShell 이 켜지는 데만 몇 초가 걸린다).</summary>
    private static readonly TimeSpan HookPatience = TimeSpan.FromSeconds(15);

    private DateTime? _idleNotifyAt;
    private ProgramStatus? _reported;
    private bool _waiting;
    private DateTime _lastUserAction;
    private bool _flushQueued;
    private ITerminalProcess? _pty;
    private bool _repaintAfterAttach;
    private DispatcherTimer? _startTimer;
    private DispatcherTimer? _resizeTimer;
    private DateTime _lastOutput;
    private DateTime? _busySince;
    private bool _titleDriven;
    private string? _titleAtEnter;
    private bool _titleIsOld;
    private TypedMeanwhile? _typed;
    private bool _disposed;

    /// <param name="id">다시 붙는 탭이면 그 탭의 Id(호스트의 통로 이름과 상태 파일이 Id 로 정해진다). 새 탭이면 null.</param>
    public TerminalSession(Profile profile, ShellCommand command, TerminalKind kind, string? id = null)
    {
        Profile = profile;
        _command = command;
        Kind = kind;
        Id = id ?? Guid.NewGuid().ToString("N")[..12];
        StatusFile = Path.Combine(AppPaths.TerminalStatusDir, Id + ".json");
        Connection.InputReceived += OnInput;
        Connection.Resized += OnResized;
    }

    public string Id { get; }

    /// <summary>앱이 꺼져도 프로그램이 살아 있는 탭인지(호스트가 쥐고 있다).</summary>
    public bool SurvivesApp => _pty is { SurvivesApp: true } && !IsExited;

    public Profile Profile { get; }

    /// <summary>탭에 보이는 계정 이름. 계정 이름을 바꾸면 <see cref="NotifyAccountChanged"/> 로 다시 그린다.</summary>
    public string AccountName => Profile.Name;

    /// <summary>계정의 이름이나 이메일이 바뀌었을 수 있다.</summary>
    public void NotifyAccountChanged()
    {
        OnPropertyChanged(nameof(AccountName));
        OnPropertyChanged(nameof(TabTip));
    }

    /// <summary>다시 시작해서 이 탭의 자리를 이어받은 탭.</summary>
    public TerminalSession? Successor { get; set; }

    public TerminalKind Kind { get; }

    /// <summary>터미널 컨트롤에 붙일 연결.</summary>
    public TerminalConnection Connection { get; } = new();

    public string WorkingDirectory => _command.WorkingDirectory;

    /// <summary>작업 폴더의 이름(탭에 보이는 짧은 이름). 드라이브 루트면 경로 그대로.</summary>
    public string FolderName => Path.GetFileName(WorkingDirectory.TrimEnd('\\', '/')) is { Length: > 0 } name ? name : WorkingDirectory;

    /// <summary>
    /// 탭에서 계정 이름 옆에 보이는 글: 작업 폴더 이름, 그리고 claude 가 대화 주제를 정했으면 그 주제까지
    /// (같은 폴더로 연 탭 여럿을 구분한다). 로그인 탭은 "로그인".
    /// </summary>
    public string TabDetail => Kind == TerminalKind.Login ? LocalizationManager.Instance["TermLoginTab"]
        : CustomName ?? (Kind == TerminalKind.Shell ? $"{LocalizationManager.Instance["TermShellTab"]} · {FolderName}" : AutoDetail);

    /// <summary>이름을 붙이지 않았을 때 보이는 글(폴더 · 주제).</summary>
    public string AutoDetail => Topic is { } topic ? $"{FolderName} · {topic}" : FolderName;

    /// <summary>
    /// 사용자가 붙인 탭 이름("이름 바꾸기"). 있으면 폴더·주제 대신 이 이름이 보인다(주제는 툴팁에 남는다). 호스트가 쥔 탭이면
    /// 기록에 함께 적어 앱을 다시 켜도 남는다.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TabDetail))]
    private string? _customName;

    partial void OnCustomNameChanged(string? value) => TerminalRecord.Rename(Id, value);

    /// <summary>탭 툴팁: 대화 주제 · 계정 · 작업 폴더.</summary>
    public string TabTip => string.Join('\n', new[] { Topic, Profile.Identity, Kind == TerminalKind.Login ? null : WorkingDirectory }
        .Where(line => !string.IsNullOrWhiteSpace(line)));

    /// <summary>
    /// claude 가 창 제목으로 둔 대화 주제. 제목 앞의 상태 글리프(✳ 등)는 떼고, 주제가 아닌 제목 — claude 의 기본 제목,
    /// 앱이 셸에 붙인 "Claude: 계정", 셸이 붙이는 실행 파일 경로 — 은 주제로 치지 않는다.
    /// </summary>
    public string? Topic
    {
        get
        {
            if (ProgramTitle is not { } title) return null;
            int start = 0;
            while (start < title.Length && !char.IsLetterOrDigit(title[start])) start++;
            title = title[start..].Trim();
            bool isTopic = title.Length > 0 && title != "Claude Code" && !title.StartsWith("Claude:", StringComparison.Ordinal)
                           && !title.StartsWith("Claude login:", StringComparison.Ordinal) && !title.Contains('\\') && !title.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
            return isTopic ? title : null;
        }
    }

    /// <summary>claude 가 상태(모델·한도)를 적어 주는 파일. 상태줄 스크립트가 이 탭의 셸에 걸린 환경 변수를 보고 쓴다.</summary>
    public string StatusFile { get; }

    /// <summary>자기 칸에서 보이는 탭인지(칸마다 하나).</summary>
    [ObservableProperty]
    private bool _isSelected;

    /// <summary>창에서 지금 쓰고 있는 탭인지(쓰는 칸의 보이는 탭 — 창마다 하나). 창이 앞으로 오면 이 탭의 터미널이 포커스를 받는다.</summary>
    [ObservableProperty]
    private bool _isActive;

    /// <summary>셸이 끝났는지(탭은 남아 있고 화면은 읽을 수 있다).</summary>
    [ObservableProperty]
    private bool _isExited;

    /// <summary>프로그램이 정한 창 제목 — claude 는 대화 주제를 둔다. 아직 없으면 null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Topic), nameof(TabDetail), nameof(TabTip))]
    private string? _programTitle;

    /// <summary>일하는 중인지. 프로그램이 상태를 알려 주면 그 값을, 아니면 출력이 이어지고 있는지를 본다.</summary>
    [ObservableProperty]
    private bool _isBusy;

    /// <summary>일하기 시작한 때(쉬고 있으면 null) — "몇 분째 일하는 중"을 보일 때 쓴다.</summary>
    public DateTime? WorkingSince { get; set; }

    partial void OnIsBusyChanged(bool value) => WorkingSince = value ? DateTime.Now : null;

    /// <summary>프로그램(claude)이 알려 준 상태. 알려 온 적이 없으면 null(그때는 출력 유무로 어림한다).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NeedsAttention))]
    private ProgramStatus? _program;

    /// <summary>사용자가 답해야 나아가는 상태인지(권한 확인·질문·로그인). 탭에 주황 점으로 알린다.</summary>
    public bool NeedsAttention => Program is { State: ProgramState.Blocked } && !IsExited;

    /// <summary>
    /// 프로그램의 상태가 바뀌어 사용자가 알아야 할 일이 생겼다(끝남·확인 필요·오류). 보고 있는 탭인지는 듣는 쪽이 따진다.
    /// 둘째 인자는 프로그램이 알려 준 상태 — 창 제목으로 읽었으면 null("끝났거나 확인이 필요하다"까지만 안다).
    /// </summary>
    public event Action<TerminalSession, ProgramStatus?>? AttentionRequested;

    /// <summary>
    /// 이 탭의 claude 에 "답을 기다린다"를 알려 주는 훅이 걸려 있는지(<see cref="AttentionHooks"/>). 걸려 있으면 일하다 멈췄는데 기다린다는
    /// 소식이 없을 때 "끝났다"고 말할 수 있다 — 없으면 끝났는지 확인이 필요한지 모른다.
    /// </summary>
    public bool HasAttentionHooks { get; init; }

    /// <summary>
    /// 훅이 알려 왔다: claude 가 권한 확인이나 질문의 답을 기다린다. 사용자가 이 탭에서 무엇이든 하면(키·클릭·붙여넣기 —
    /// <see cref="NoteUserAction"/>) 답한 것으로 보고 푼다. 그 뒤는 다시 창 제목으로 읽는다.
    /// </summary>
    /// <param name="at">기다리기 시작한 때(UTC). 그 뒤에 사용자가 이 탭에서 무엇을 했으면 이미 답한 물음이다.</param>
    public void ReportWaiting(ProgramStatus status, DateTime? at = null)
    {
        if (IsExited || _disposed || at < _lastUserAction) return;
        _idleNotifyAt = null; // "멈췄어요"보다 이쪽이 정확하다
        _waiting = true;
        Program = status;
    }

    /// <summary>사용자가 이 탭에 무엇을 했다(키를 눌렀다 · 눌렀다 · 붙여넣었다).</summary>
    public void NoteUserAction()
    {
        _lastUserAction = DateTime.UtcNow;
        ClearWaiting();
    }

    /// <summary>이 탭의 키·클릭이 아닌 길로 물음에 답했다(구석의 확인 창 · 다시 일하기 시작했다).</summary>
    public void ClearWaiting()
    {
        if (!_waiting) return;
        _waiting = false;
        Program = null;
    }

    // 창 제목의 글리프로 읽은 상태. 일하다 쉬게 되면 "끝났거나 확인이 필요하다"는 뜻이다 — 제목만으로는 둘을 가를 수 없어
    // 알림은 "Claude 가 기다리고 있어요"로 뭉뚱그린다. 프로그램이 상태를 직접 알려 주면(Program) 그쪽을 따른다.
    private void OnTitleState(bool? working)
    {
        // 상태 글리프가 있던 제목이 없는 제목으로 바뀌었다: claude 가 끝났고(비정상으로라도) 셸이 제목을 되돌렸다 — 멈춘 것으로 본다.
        // 안 그러면 탭이 계속 "일하는 중"이고 절전 막기도 풀리지 않는다.
        if (working is null && !_titleDriven) return;
        bool busy = working ?? false;
        // 물음이 떠 있는 동안 claude 의 제목은 "쉬는 중"이다(2.1.355 에서 확인) — 다시 일하기 시작했으면 답한 것이다
        // (이 탭의 키·클릭이 아닌 길로 답했을 때를 위한 것).
        if (_waiting && working != false) ClearWaiting();
        _titleDriven = working is not null;
        if (Program is not null) return;
        if (busy)
        {
            _busySince ??= DateTime.Now;
        }
        else if (IsBusy && _busySince is { } since)
        {
            _busySince = null;
            // 바로 알리지 않는다: 권한을 물으며 멈춘 것이라면 훅의 소식(ReportWaiting)이 곧 온다 — 그쪽이 더 정확한 알림이다.
            if (DateTime.Now - since >= MinWorkToNotify) _idleNotifyAt = DateTime.Now + IdleNotifyDelay;
        }
        if (busy) _idleNotifyAt = null;
        IsBusy = busy;
    }

    partial void OnProgramChanged(ProgramStatus? oldValue, ProgramStatus? newValue)
    {
        if (newValue is null) return;
        IsBusy = newValue.State == ProgramState.Working;
        bool finished = newValue.State is ProgramState.Done or ProgramState.Error && oldValue is { State: ProgramState.Working or ProgramState.Blocked };
        bool blocked = newValue.State == ProgramState.Blocked && oldValue?.State != ProgramState.Blocked;
        if (!finished && !blocked) return;

        if (finished && !IsWatched) HasUnread = true;
        AttentionRequested?.Invoke(this, newValue);
    }

    /// <summary>
    /// 사용자가 지금 이 탭을 보고 있는지. 창이 앞에 있는지는 창을 가진 쪽(App)이 알려 준다 — 창에서 고른 탭이라는 것만으로는 모자란다:
    /// 대화 창을 닫아 두면 고른 탭도 보고 있지 않다(그때 끝난 일이 작은 창에 "쉬는 중"으로만 보였다).
    /// </summary>
    public Func<TerminalSession, bool>? Watching { get; set; }

    private bool IsWatched => Watching?.Invoke(this) ?? IsActive;

    /// <summary>사용자가 이 탭을 봤다(그 창이 앞으로 왔다 · 창에서 이 탭을 골랐다) — "안 보는 사이 끝남"을 끈다.</summary>
    public void MarkSeen() => HasUnread = false;

    /// <summary>작업 패널에서 이 탭에 글을 넣었다 — 바로 이어 칠 수 있게 화면이 포커스를 받아야 한다.</summary>
    public event Action? FocusRequested;

    public void RequestFocus() => FocusRequested?.Invoke();

    /// <summary>보고 있지 않은 사이에 일이 끝났다(탭에 점으로 알린다). 탭을 보면 꺼진다.</summary>
    [ObservableProperty]
    private bool _hasUnread;

    /// <summary>이 탭의 claude 가 읽은 뒤로 MCP 서버 설정이 바뀌었다 — 불러와야 새 서버를 쓴다(<see cref="McpWatchService"/>).</summary>
    [ObservableProperty]
    private bool _mcpChanged;

    /// <summary>그 변화를 쓰려면 다시 시작해야 하는지. 아니면 켜 둔 채 불러올 수 있다(<see cref="McpServers.OnlyAdded"/>).</summary>
    [ObservableProperty]
    private bool _mcpNeedsRestart;

    private string? _mcpLoaded, _mcpNow;

    /// <summary>지금의 서버 설정(<see cref="McpServers.Fingerprint"/>). 처음 알려 준 것이 이 탭의 claude 가 읽은 설정이다.</summary>
    public void ReportMcp(string servers)
    {
        _mcpNow = servers;
        _mcpLoaded ??= servers;
        McpNeedsRestart = !McpServers.OnlyAdded(_mcpLoaded, _mcpNow);
        McpChanged = _mcpNow != _mcpLoaded;
    }

    /// <summary>claude 가 지금 설정을 불러왔다.</summary>
    public void MarkMcpLoaded()
    {
        _mcpLoaded = _mcpNow;
        McpChanged = false;
    }

    /// <summary>이 탭에서 도는 claude 보다 새 버전이 설치돼 있다 — 다시 시작하면 그 버전으로 바뀐다(<see cref="ClaudeUpdateWatchService"/>). 없으면 null.</summary>
    [ObservableProperty]
    private ClaudeUpdate? _update;

    /// <summary>이 탭의 화면(터미널 창). 화면이 아직 없으면 0.</summary>
    public nint ScreenWindow { get; set; }

    /// <summary>
    /// claude 의 입력칸에 명령(<c>/…</c>)을 쳐서 실행한다. 입력칸에 사용자가 쓰던 글이 있으면 그 뒤에 붙어 엉뚱한 말이 보내지므로,
    /// 친 다음 화면을 읽어 입력칸에 이 명령만 있을 때에만 Enter 를 보낸다. 아니면 친 만큼 지우고 false(쓰던 글은 그대로다).
    /// </summary>
    public async Task<bool> RunClaudeCommandAsync(string command)
    {
        if (!await PromptShowsAsync("")) return false; // 입력칸이 안 보인다(메뉴 · 물음이 떠 있다)
        TypedMeanwhile typed = new(command.Length);
        Connection.SendInput(command);
        _typed = typed;
        try
        {
            for (int i = 0; i < 10; i++)
            {
                await Task.Delay(100);
                if (!await PromptShowsAsync(command)) continue;
                _typed = null;
                Connection.SendInput("\r");
                return true;
            }
        }
        finally { _typed = null; }
        Connection.SendInput(typed.Undo());
        return false;
    }

    /// <summary>
    /// 명령을 쳐 넣고 화면을 살피는 사이에 사용자가 이어서 친 글. 물러날 때 끝에서부터 우리가 친 만큼만 지우면 사용자의 글이 지워지므로,
    /// 그 글까지 지운 뒤 다시 쳐 준다.
    /// </summary>
    private sealed partial class TypedMeanwhile(int commandLength)
    {
        private readonly StringBuilder _text = new();
        private int _command = commandLength;
        private bool _lost;

        // win32 방식의 키: CSI 가상 키 ; 스캔 ; 글자 ; 누름 ; 조합키 ; 되풀이 _
        [System.Text.RegularExpressions.GeneratedRegex(@"\G\x1b\[(\d*);?(\d*);?(\d*);?(\d*);?(\d*);?(\d*)_")]
        private static partial System.Text.RegularExpressions.Regex KeyRegex();

        // 마우스 · 포커스 소식은 글을 바꾸지 않는다.
        [System.Text.RegularExpressions.GeneratedRegex(@"\G\x1b\[(?:<[\d;]*[Mm]|[IO])")]
        private static partial System.Text.RegularExpressions.Regex NoticeRegex();

        public void Add(string data)
        {
            for (int at = 0; at < data.Length;)
            {
                if (data[at] != '\u001b') Key(data[at++]);
                else if (KeyRegex().Match(data, at) is { Success: true } key)
                {
                    at += key.Length;
                    if (key.Groups[4].Value != "1") continue; // 뗐다
                    int character = int.TryParse(key.Groups[3].Value, out int code) ? code : 0;
                    if (character != 0)
                    {
                        for (int i = int.TryParse(key.Groups[6].Value, out int repeat) ? repeat : 1; i > 0; i--) Key((char)character);
                    }
                    else if (key.Groups[1].Value is not ("16" or "17" or "18" or "20" or "21" or "25" or "91" or "92" or "144")) _lost = true; // 조합키 · 한/영이 아니다(방향키 등)
                }
                else if (NoticeRegex().Match(data, at) is { Success: true } notice) at += notice.Length;
                else
                {
                    _lost = true;
                    return;
                }
            }
        }

        private void Key(char c)
        {
            if (c is '\x7f' or '\b')
            {
                if (_text.Length > 0) _text.Length -= char.IsLowSurrogate(_text[^1]) && _text.Length > 1 ? 2 : 1;
                else if (_command > 0) _command--;
            }
            else if (char.IsControl(c)) _lost = true;
            else _text.Append(c);
        }

        /// <summary>우리가 친 명령만 걷어 내는 입력. 커서가 어디 있는지 모르게 됐으면(방향키 · Enter · 붙여넣기) 아무것도 지우지 않는다.</summary>
        public string Undo()
        {
            if (_lost) return "";
            string text = _text.ToString();
            return new string('\x7f', new System.Globalization.StringInfo(text).LengthInTextElements + _command) + text;
        }
    }

    private async Task<bool> PromptShowsAsync(string command)
    {
        if (IsExited || _disposed || ScreenWindow is not (not 0 and var window)) return false;
        return await Task.Run(() => TerminalScreenReader.VisibleText(window)) is { } screen && PromptShows(screen, command);
    }

    /// <summary>
    /// 화면의 입력칸에 <paramref name="command"/> 만 있는지. 빈 글이면 입력칸이 보이는지만 본다(흐린 추천 글과 쓴 글은 가를 수 없다).
    /// 입력칸은 가로줄 바로 다음의 "❯" 다 — 지난 대화의 "❯ …" 와는 앞의 가로줄로 가린다(2.1.358 화면으로 확인).
    /// </summary>
    public static bool PromptShows(string screen, string command) =>
        System.Text.RegularExpressions.Regex.IsMatch(screen, "─\\s*❯" + (command.Length == 0 ? "" : "\\s*" + System.Text.RegularExpressions.Regex.Escape(command) + "[ \u00a0]*(\r|\n|─|$)"));

    /// <summary>claude 가 마지막으로 알려 준 상태(모델·컨텍스트·한도). 아직 없으면 null.</summary>
    [ObservableProperty]
    private TerminalStatus? _status;

    /// <summary>셸이 끝났다. 인자는 종료 코드.</summary>
    public event Action<TerminalSession, int>? Exited;

    /// <summary>사용자가 이 탭의 터미널을 눌렀다(그 칸을 "쓰는 칸"으로 삼는다).</summary>
    public event Action<TerminalSession>? Touched;

    /// <summary>프로그램을 띄우지 못했다. 듣는 쪽이 있으면 그쪽이 맡는다(탭을 닫고 새 창으로 연다) — 없으면 탭에 까닭을 적는다.</summary>
    public event Action<TerminalSession, Exception>? StartFailed;

    /// <summary>이 탭이 띄우는 명령(탭으로 열지 못했을 때 새 창으로 다시 여는 데 쓴다).</summary>
    public ShellCommand Command => _command;

    /// <summary>탭이 닫혔다(화면 쪽이 터미널 컨트롤을 놓는다).</summary>
    public event Action<TerminalSession>? Disposed;

    /// <summary>화면에서 부른다: 사용자가 이 터미널을 눌렀다.</summary>
    public void Touch() => Touched?.Invoke(this);

    /// <summary>
    /// 프로그램을 띄운다. 터미널 컨트롤이 붙어 크기를 알려 오면 그 크기로 띄우고, 한동안 안 오면 기본 크기로 띄운다
    /// (기본 크기로 먼저 그렸다가 곧바로 다시 그리는 깜빡임을 피한다).
    /// </summary>
    public void Start()
    {
        if (_pty is not null || _disposed) return;
        if (Connection.HasSize) { Spawn(); return; }

        _startTimer = new DispatcherTimer(SizeWait, DispatcherPriority.Normal, (_, _) => Spawn(), _dispatcher);
        _startTimer.Start();
    }

    private void Spawn()
    {
        _startTimer?.Stop();
        _startTimer = null;
        if (_pty is not null || _disposed) return;

        Dictionary<string, string?> environment = new()
        {
            [StatusLineProvisioner.StatusFileVariable] = StatusFile,
            // 이 터미널은 하이퍼링크(OSC 8)를 그리고, 클릭하면 앱이 연다. claude 는 모르는 터미널에는 링크를 걸지 않으므로 알려 준다.
            ["FORCE_HYPERLINK"] = "1",
            // 이 터미널은 Windows Terminal 과 같은 엔진이다 — 그렇다고 알려 준다. claude 는 이 값으로 터미널을 알아보고, 화면 한 장을
            // 다 그린 뒤 한 번에 보여 주는 방식(동기화 출력)을 쓴다(출력을 재서 확인: 이 값이 있을 때만 쓴다).
            ["WT_SESSION"] = Guid.NewGuid().ToString(),
            // CLAUDE_CODE_ALT_SCREEN_FULL_REPAINT 는 걸지 않는다. 다시 붙었을 때 화면을 되살리려고 걸었었는데(0.18.0~0.18.1), 그 값이 있으면
            // claude 가 화면 갱신을 스스로 줄인다 — "일하는 중"의 움직임이 초당 2.4번으로, Windows Terminal(5~6번)의 절반도 안 됐다
            // (사용자 지적, 화면을 재서 확인). 다시 붙었을 때는 "화면 다시 그리기" 키를 보낸다(RepaintAsync).
        };
        if (_command.PathWithBin is { } path) environment["PATH"] = path;

        try
        {
            Directory.CreateDirectory(AppPaths.TerminalStatusDir);
            _pty = StartProcess(environment);
        }
        catch (Exception ex)
        {
            Fail(ex);
        }
    }

    /// <summary>
    /// 탭을 쓸 수 없게 됐다: 프로그램을 띄우지 못했거나, 화면(터미널 컨트롤)을 만들지 못했다. 프로그램이 아직 뜨기 전이면
    /// <see cref="StartFailed"/> 로 알려 다른 길(새 창)로 열 수 있게 하고, 이미 돌고 있으면 탭에 까닭만 적는다.
    /// </summary>
    public void Fail(Exception error)
    {
        if (_disposed || IsExited) return;
        _startTimer?.Stop();
        _startTimer = null;
        if (_pty is null && StartFailed is { } failed)
        {
            failed(this, error);
            return;
        }

        Connection.Write($"\u001b[91m{error.Message}\u001b[0m\r\n");
        if (_pty is not null) return;
        IsExited = true;
        Exited?.Invoke(this, -1);
    }

    /// <summary>
    /// 프로그램을 띄운다. 호스트 실행 파일이 있으면 호스트에 맡겨 앱이 꺼져도 살아 있게 하고(그 탭을 적어 둔다 — 다음에 켜질 때
    /// 다시 붙는다), 없거나 호스트를 띄우지 못하면 앱이 직접 쥔다.
    /// </summary>
    private ITerminalProcess StartProcess(Dictionary<string, string?> environment)
    {
        if (TerminalHostLocator.Resolve() is { } host)
        {
            try
            {
                TerminalRecord.Save(this, _command);
                HostSpec spec = new()
                {
                    PipeName = HostProtocol.PipeName(Id),
                    CommandLine = _command.CommandLine,
                    WorkingDirectory = WorkingDirectory,
                    Environment = environment,
                    Columns = Connection.Columns,
                    Rows = Connection.Rows,
                    RecordFile = TerminalRecord.PathOf(Id),
                };
                return HostedTerminal.Start(host, spec, OnOutput, OnExited);
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                TerminalRecord.Delete(Id); // 호스트 없이 간다 — 앱이 직접 쥔다
            }
        }
        return new LocalTerminal(PseudoConsole.Start(_command.CommandLine, WorkingDirectory, environment, Connection.Columns, Connection.Rows, OnOutput, OnExited));
    }

    /// <summary>
    /// 앱을 다시 켰다: 호스트가 쥐고 있는 프로그램에 다시 붙는다. 호스트가 이미 끝났으면 false.
    /// 붙으면 호스트가 화면을 되살릴 출력을 보내 주고, 화면이 놓여 크기를 알려 오면 프로그램이 화면을 새로 그리게 크기를 살짝 흔든다.
    /// </summary>
    public bool Reattach()
    {
        if (_pty is not null || _disposed) return false;
        // 되살리는 출력에는 예전에 프로그램이 터미널에 던진 물음도 들어 있다. 터미널이 거기에 또 답하면 그 답이 엉뚱한 입력으로
        // 프로그램에 들어가므로, 되살리는 동안은 터미널의 입력을 받지 않는다.
        Connection.MuteInput(ReattachMute);
        // 가상 콘솔은 시작할 때 터미널에 "키를 win32 방식으로 보내라"(?9001h)고 한다. 다시 붙은 새 터미널은 그 말을 듣지 못했으므로
        // 여기서 켜 준다 — 안 그러면 Esc 가 날것(1바이트)으로 나가고, 그렇게 받을 줄 모르는 가상 콘솔이 뒤따르는 키와 묶어 버려서
        // claude 에서 Esc 로 멈출 수 없고 백스페이스가 엉뚱하게 먹는다(0.18.0 에서 실제로 그랬다). 새 호스트는 이 모드를 되살려 주지만
        // (OutputHistory), 예전 호스트가 쥔 탭은 앱이 켜 줘야 한다. Windows 11 의 가상 콘솔은 늘 이 방식을 요청한다.
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) Connection.Write("\u001b[?9001h");
        _pty = HostedTerminal.Attach(HostProtocol.PipeName(Id), OnOutput, OnExited);
        _repaintAfterAttach = _titleIsOld = _pty is not null;
        return _pty is not null;
    }

    // claude 가 스스로 적어 두는 상태(sessions\<pid>.json)로 본다. 읽지 못하면 묻고 있지 않은 것으로 친다.
    private bool AsksUser()
    {
        try { return ClaudeSessions.Find(ClaudeSessions.LiveSessions(Profile.ConfigDir), Status?.SessionId, WorkingDirectory) is { AsksUser: true }; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>한 번씩 불러 "일하는 중"·"끝났어요" 표시를 맞춘다(탭 서비스의 타이머).</summary>
    public void Tick(DateTime now)
    {
        if (_idleNotifyAt is { } due && now >= due)
        {
            bool stopped = Program is null && !IsBusy && !IsExited;
            // 물으며 멈춘 것을 "끝났어요"라고 하지 않는다 — 훅이 늦으면 그 알림에 이어 권한 확인 창이 또 떴다.
            bool asks = stopped && HasAttentionHooks && AsksUser();
            if (asks && now - due < HookPatience) return;
            _idleNotifyAt = null;
            if (stopped)
            {
                if (!IsWatched) HasUnread = true;
                // 훅이 걸려 있는데 "기다린다"는 소식이 없었다 = 일을 마쳤다. 훅이 없으면 끝났는지 확인이 필요한지 모른다.
                AttentionRequested?.Invoke(this, HasAttentionHooks ? new ProgramStatus(asks ? ProgramState.Blocked : ProgramState.Done, null, null) : null);
            }
        }
        if (Program is not null || _titleDriven || _idleNotifyAt is not null) return; // 프로그램이 상태를 알려 준다(직접 또는 창 제목으로) — 어림할 필요가 없다
        bool busy = !IsExited && now - _lastOutput < BusyWindow;
        if (busy)
        {
            _busySince ??= _lastOutput;
        }
        else
        {
            if (IsBusy && !IsWatched && _busySince is { } since && _lastOutput - since >= MinWorkToNotify) HasUnread = true;
            _busySince = null;
        }
        IsBusy = busy;
    }

    // 창에서 쓰는 탭이 되면 "안 보는 사이 끝남" 표시를 지운다(다른 칸에 보이기만 하는 탭은 아직 본 것이 아니다).
    // 닫혀 있거나 뒤에 있는 창에서 쓰는 탭이 된 것(옆 탭이 저절로 닫혔다)은 본 것이 아니다 — 그 창이 앞으로 올 때 지운다.
    partial void OnIsActiveChanged(bool value)
    {
        if (value && IsWatched) MarkSeen();
    }

    // 읽기 스레드: 바이트를 글자로 바꿔(조각 경계에 걸린 글자는 디코더가 이어 준다) 모아 두고, UI 스레드에 한 번만 예약한다.
    // 출력이 쏟아질 때 조각마다 UI 로 넘기면 입력이 밀린다 — 입력보다 낮은 우선순위로 모아서 그린다.
    private void OnOutput(ReadOnlyMemory<byte> data)
    {
        var span = data.Span;
        char[] chars = new char[_decoder.GetCharCount(span, flush: false)];
        int count = _decoder.GetChars(span, chars, flush: false);
        if (count == 0) return;

        // 화면에는 곧바로 보낸다(이 스레드에서). 제목·상태를 읽는 일만 UI 스레드로 넘긴다 — 그쪽은 조금 늦어도 된다.
        Connection.Write(new string(chars, 0, count));
        lock (_pendingLock)
        {
            _pending.Append(chars, 0, count);
            if (_flushQueued) return;
            _flushQueued = true;
        }
        _dispatcher.BeginInvoke(DispatcherPriority.Background, Flush);
    }

    private void Flush()
    {
        string text;
        lock (_pendingLock)
        {
            text = _pending.ToString();
            _pending.Clear();
            _flushQueued = false;
        }
        if (text.Length == 0) return;

        _lastOutput = DateTime.Now;
        if (_scanner.Scan(text))
        {
            ProgramTitle = _scanner.Title is { Length: > 0 } title ? title : null;
            if (_titleIsOld) _titleAtEnter = ProgramTitle;
            _titleIsOld = false;
            OnTitleState(_scanner.TitleShowsWorking);
        }
        // claude 가 "상태를 알려 줄까?" 하고 물으면 그렇다고 답한다 — 그 뒤로 일하는 중·확인 필요·끝남을 알려 온다.
        if (_scanner.TakeStatusQuery()) _pty?.Write(Encoding.UTF8.GetBytes(TerminalOutputScanner.StatusQueryReply));
        // 프로그램이 스스로 알려 온 상태(OSC 7501)가 바뀌었을 때만 따른다 — 훅이 알려 온 "기다림"을 여기서 덮지 않는다.
        if (!Equals(_scanner.Status, _reported))
        {
            _reported = _scanner.Status;
            _waiting = false;
            Program = _reported;
        }
    }

    private void OnExited(int exitCode) => _dispatcher.BeginInvoke(() =>
    {
        Flush();
        if (IsExited || _disposed) return;
        TerminalRecord.Delete(Id);
        IsExited = true;
        IsBusy = false;
        OnPropertyChanged(nameof(NeedsAttention));
        Exited?.Invoke(this, exitCode);
    });

    /// <summary>
    /// 명령 탭의 셸이 프롬프트를 내고 쉬는 중인지 — 여기에 다음 명령을 쳐 넣어도 된다. 셸은 프롬프트마다 다른 제목을 단다
    /// (<see cref="Launcher.PromptTitle"/>). 그 뒤로 Enter 를 눌렀으면 새 프롬프트가 올 때까지는 무언가 돌고 있다: 제목만 보면 사용자가 띄운
    /// 프로그램(제목을 바꾸지 않는다)에 명령을 쳐 넣게 된다. 다시 붙은 탭은 그동안의 일을 모르므로 새 프롬프트를 볼 때까지 아니라고 한다.
    /// </summary>
    public bool IsAtPrompt => ProgramTitle is { } title && title.StartsWith(Launcher.PromptTitle, StringComparison.Ordinal) && title != _titleAtEnter;

    [System.Text.RegularExpressions.GeneratedRegex(@"\r|\x1b\[13;\d*;\d*;1;")]
    private static partial System.Text.RegularExpressions.Regex EnterRegex();

    private void OnInput(string data)
    {
        _typed?.Add(data);
        if (Kind == TerminalKind.Shell && EnterRegex().IsMatch(data)) _titleAtEnter = ProgramTitle;
        if (!IsExited) _pty?.Write(Encoding.UTF8.GetBytes(data));
    }

    // 창이나 칸의 경계를 끄는 동안 크기가 수십 번 바뀐다. 그때마다 가상 콘솔에 알리면 프로그램이 화면을 통째로 다시 그리기를
    // 그만큼 반복한다(깜빡임·출력 폭주) → 잠깐 멈춘 뒤의 마지막 크기만 알린다.

    private void OnResized(int columns, int rows)
    {
        if (_pty is null)
        {
            if (_startTimer is not null) Spawn(); // 크기를 기다리던 중이면 이 크기로 바로 띄운다
            return;
        }

        _resizeTimer ??= new DispatcherTimer(ResizeSettle, DispatcherPriority.Background, (_, _) =>
        {
            _resizeTimer!.Stop();
            if (_repaintAfterAttach) _ = RepaintAsync();
            else _pty?.Resize(Connection.Columns, Connection.Rows);
        }, _dispatcher);
        _resizeTimer.Stop();
        _resizeTimer.Start();
    }

    /// <summary>프로그램이 마우스 입력을 직접 받고 있는지 — 그동안 클릭은 프로그램의 것이라 앱이 가로채지 않는다.</summary>
    public bool MouseTracking => _scanner.MouseTracking;

    /// <summary>
    /// 화면의 한 줄에서 그 자리에 있는 웹 주소. 프로그램이 건 하이퍼링크(보이는 글자와 주소가 다를 수 있다)를 먼저 보고,
    /// 없으면 글자 그대로의 웹 주소를 찾는다. 앱이 열지 않는 종류의 링크는 없는 것으로 친다. 없으면 null.
    /// </summary>
    public string? LinkAt(string line, int index) =>
        HyperlinkAt(line, index) is { } uri && TerminalLinks.IsWeb(uri) ? uri : TerminalLinks.UrlAt(line, index);

    /// <summary>그 자리의 하이퍼링크가 가리키는 이 PC 의 파일(<c>file://…</c>). 아니면 null.</summary>
    public string? FileLinkAt(string line, int index) => HyperlinkAt(line, index) is { } uri ? TerminalLinks.FilePath(uri) : null;

    private string? HyperlinkAt(string line, int index) => _scanner.HyperlinkAt(line, index, Connection.Columns);

    // 다시 붙은 뒤 한 번: 같은 크기를 다시 알려서는 프로그램이 화면을 새로 그리지 않는다 → 한 줄 줄였다가 되돌린다.
    private async Task RepaintAsync()
    {
        _repaintAfterAttach = false;
        _pty?.Resize(Connection.Columns, Connection.Rows);
        // 호스트의 첫 출력(지난 화면)을 읽어야 전체 화면인지 안다 — 바쁜 PC 에서는 크기를 알린 뒤에 오기도 한다.
        for (int i = 0; i < 60 && _lastOutput == default && !_disposed && !IsExited; i++) await Task.Delay(50);
        if (!_scanner.AlternateScreen) return; // 평소 화면은 호스트가 지난 출력을 다시 흘려 주었다

        // 전체 화면 프로그램(claude)은 바뀐 칸만 그리므로, 다시 붙은 빈 터미널에는 조각만 보인다. "화면 다시 그리기"(Ctrl+L)를 보내
        // 전체를 새로 그리게 한다 — 전체 화면 프로그램들의 오랜 약속이고, claude 는 입력하던 글을 그대로 둔 채 화면만 다시 그린다
        // (출력을 재서 확인: 쉬는 중·일하는 중 모두 화면 전체가 다시 온다). 크기를 먼저 맞추고 그 처리가 끝난 뒤에 보낸다.
        await Task.Delay(RepaintDelay);
        if (!_disposed && !IsExited) _pty?.Write(RedrawKey);
    }

    /// <summary>
    /// 끌어다 놓은 파일·폴더의 경로를 입력 자리에 넣는다(터미널에 파일을 놓았을 때처럼). claude 는 그림 파일의 경로가 붙여넣어지면
    /// 그 그림을 첨부로 읽는다.
    /// </summary>
    public void PasteFiles(IEnumerable<string> paths)
    {
        string text = Kind == TerminalKind.Shell ? ShellPaths(paths, SystemTools.IsPowerShell(_command.FileName)) : FormatPaths(paths);
        if (text.Length > 0) Paste(text);
    }

    /// <summary>경로들을 한 줄로: 빈칸이 든 경로는 따옴표로 감싸고, 사이와 끝에 빈칸을 둔다(이어서 글을 칠 수 있게).</summary>
    public static string FormatPaths(IEnumerable<string> paths) =>
        string.Concat(paths.Where(p => p.Length > 0 && !p.Contains('"') && !p.Any(char.IsControl))
            .Select(p => (p.Contains(' ') ? $"\"{p}\"" : p) + " "));

    /// <summary>
    /// 셸의 입력 자리에 넣을 경로들. 파일 이름에 든 <c>&amp; ( ) ; $( )</c> 는 셸에게 명령이라, 글자 그대로 읽히게 감싼다
    /// (PowerShell 은 큰따옴표 안에서도 <c>$( )</c> 를 실행하므로 작은따옴표로).
    /// </summary>
    public static string ShellPaths(IEnumerable<string> paths, bool powerShell) =>
        string.Concat(paths.Where(p => p.Length > 0 && !p.Contains('"') && !p.Any(char.IsControl))
            .Select(p => (p.All(c => char.IsLetterOrDigit(c) || c is '\\' or '/' or ':' or '.' or '-' or '_') ? p
                : powerShell ? $"'{Launcher.PsQuote(p)}'" : $"\"{p}\"") + " "));

    /// <summary>
    /// 지금 이 탭에서 claude 가 입력을 받고 있는지. claude 가 오류로 끝난 탭에는 셸이 남는데, 거기에 여러 줄을 붙이면 줄마다 명령으로 실행된다.
    /// 물음이 떠 있을 때도 아니다(붙인 글이 그 답이 된다). 폴더나 대화 ID 로 찾지 않고 이 탭의 셸이 띄운 claude 인지를 본다 —
    /// 같은 폴더의 다른 탭에서 도는 claude 를 이 탭의 것으로 알면 셸에 붙이게 된다.
    /// </summary>
    public async Task<bool> ClaudeTakesTextAsync()
    {
        if (Kind != TerminalKind.Chat || IsExited || NeedsAttention || !_scanner.BracketedPaste || _pty is not { ProcessId: > 0 and var shell }) return false;
        string dir = Profile.ConfigDir;
        bool ready = await Task.Run(() =>
        {
            try
            {
                var own = ClaudeSessions.LiveSessions(dir).Where(s => ProcessTree.IsWithin(s.Pid, shell)).ToList();
                return own.Count > 0 && !own.Any(s => s.AsksUser);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        });
        return ready && !IsExited && !NeedsAttention && _scanner.BracketedPaste;
    }

    /// <summary>클립보드 글을 붙여넣는다. 프로그램이 묶음 붙여넣기를 켜 두었으면 표식으로 감싼다(여러 줄이 한 번에 실행되지 않게).</summary>
    public void Paste(string text)
    {
        if (text.Length == 0 || IsExited) return;
        text = text.Replace("\r\n", "\r").Replace('\n', '\r');
        Connection.SendInput(_scanner.BracketedPaste ? $"\u001b[200~{text.Replace("\u001b", "")}\u001b[201~" : text);
    }

    /// <summary>
    /// 앱이 떠난다(종료·업데이트). 호스트가 쥔 프로그램은 계속 돌게 두고 통로만 닫는다 — 다음에 켜질 때 다시 붙는다.
    /// 앱이 직접 쥔 프로그램은 함께 끝난다.
    /// </summary>
    public void Detach()
    {
        if (_disposed) return;
        bool survives = SurvivesApp;
        _disposed = true;
        StopTimers();
        _pty?.Detach();
        if (!survives) DeleteFiles();
    }

    /// <summary>탭을 닫는다: 프로그램을 끝내고 남긴 파일을 지운다.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopTimers();
        _pty?.Close();
        DeleteFiles();
        Disposed?.Invoke(this);
    }

    private void StopTimers()
    {
        _startTimer?.Stop();
        _resizeTimer?.Stop();
        Connection.InputReceived -= OnInput;
        Connection.Resized -= OnResized;
    }

    private void DeleteFiles()
    {
        try
        {
            File.Delete(StatusFile);
            foreach (string file in Directory.EnumerateFiles(AppPaths.TerminalStatusDir, Id + ".json.*")) File.Delete(file); // 사건 · 권한 요청과 답
        }
        catch { /* 남아도 다음 시작 때 정리된다 */ }
        TerminalRecord.Delete(Id);
    }
}
