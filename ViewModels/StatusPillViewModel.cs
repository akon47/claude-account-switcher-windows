using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows.Threading;
using ClaudeAccountSwitcher.Localization;
using ClaudeAccountSwitcher.Services;
using ClaudeAccountSwitcher.Services.Terminal;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ClaudeAccountSwitcher.ViewModels;

/// <summary>탭 하나(또는 전체)의 상태. 뒤에 있을수록 먼저 알려야 한다 — 전체의 상태는 탭들 가운데 가장 큰 값이다.</summary>
public enum PillState
{
    /// <summary>프로그램이 끝난 탭(화면만 남아 있다).</summary>
    Ended,

    /// <summary>쉬는 중.</summary>
    Idle,

    /// <summary>
    /// 그 계정의 한도를 다 써서 멈춰 있다. 한도가 풀릴 때까지 몇 시간이고 이어지는 상태라 일하는 중·끝남보다 뒤에 둔다 —
    /// 다른 탭의 소식을 가리지 않고, 달리 알릴 것이 없을 때 "쉬는 중" 대신 이것을 말한다.
    /// </summary>
    Limited,

    /// <summary>일하는 중.</summary>
    Working,

    /// <summary>안 보는 사이에 일을 마쳤다.</summary>
    Done,

    /// <summary>사용자의 답(권한 확인·질문)을 기다린다.</summary>
    Waiting,
}

/// <summary>작은 창의 한 줄(탭 하나).</summary>
public sealed partial class StatusPillRow(TerminalSession session) : ObservableObject
{
    public TerminalSession Session { get; } = session;

    [ObservableProperty]
    private PillState _state;

    /// <summary>오른쪽에 붙는 짧은 말: "권한 확인" · "끝났어요" · "3분" · "쉬는 중".</summary>
    [ObservableProperty]
    private string _stateText = "";

    /// <summary>그 계정의 한도가 얼마 남지 않았을 때만: "한도 8% 남음". 넉넉하면 null.</summary>
    [ObservableProperty]
    private string? _limitNote;
}

/// <summary>
/// 대화 창을 닫아 둔 동안 화면에 떠 있는 작은 창(<c>Views/StatusPillWindow</c>)의 내용: 탭마다 점 하나 + 지금 가장 알아야 할 한 줄.
/// 마우스를 올리면 탭 목록이 펼쳐지고, 누르면 대화 창(답을 기다리거나 방금 끝난 탭이 있으면 그 탭)이 열린다.
/// 언제 보이고 숨는지는 App 이 정한다 — 여기는 무엇을 보일지만 안다.
/// </summary>
public sealed partial class StatusPillViewModel : ObservableObject
{
    private const int MaxDots = 5;
    private static readonly TimeSpan ExpandDelay = TimeSpan.FromMilliseconds(320);
    private static readonly TimeSpan CollapseDelay = TimeSpan.FromMilliseconds(420);

    private static LocalizationManager L => LocalizationManager.Instance;

    private readonly TerminalService _terminals;
    private readonly DispatcherTimer _hoverTimer;

    public StatusPillViewModel(TerminalService terminals)
    {
        _terminals = terminals;
        _hoverTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = ExpandDelay };
        _hoverTimer.Tick += (_, _) =>
        {
            _hoverTimer.Stop();
            IsExpanded = IsHovered && !IsDragging && !KeepCollapsed && Rows.Count > 1;
        };
        terminals.Sessions.CollectionChanged += OnSessionsChanged;
        foreach (var session in terminals.Sessions) session.PropertyChanged += OnSessionChanged;
        L.LanguageChanged += Refresh;
        Refresh();
    }

    /// <summary>탭마다 한 줄(탭이 열린 순서).</summary>
    public ObservableCollection<StatusPillRow> Rows { get; } = [];

    /// <summary>접힌 창에 보이는 점들(앞의 몇 개). 나머지는 <see cref="Overflow"/> 로 센다.</summary>
    [ObservableProperty]
    private IReadOnlyList<StatusPillRow> _dots = [];

    /// <summary>점으로 다 보이지 못한 탭 수("+3"). 다 보였으면 null.</summary>
    [ObservableProperty]
    private string? _overflow;

    /// <summary>전체의 상태(가장 먼저 알려야 할 탭의 상태) — 창을 두른 선의 색이 따라간다.</summary>
    [ObservableProperty]
    private PillState _state = PillState.Idle;

    /// <summary>굵게 보이는 한마디: "일하는 중" · "권한 확인을 기다려요".</summary>
    [ObservableProperty]
    private string _headline = "";

    /// <summary>그 옆의 흐린 글: 어느 계정의 어느 탭인지. 없으면 null.</summary>
    [ObservableProperty]
    private string? _detail;

    /// <summary>일하는 탭이 하나일 때 얼마나 됐는지("3분"). 없으면 null.</summary>
    [ObservableProperty]
    private string? _elapsed;

    /// <summary>일하는 탭의 계정이 한도를 거의 다 썼을 때만: "한도 8% 남음"(자리를 비운 사이 멈출 수 있다). 아니면 null.</summary>
    [ObservableProperty]
    private string? _limitNote;

    /// <summary>마우스가 창 위에 있는지(화면이 알려 준다). 잠깐 머물면 탭 목록을 펼치고, 떠나면 잠깐 뒤 접는다.</summary>
    [ObservableProperty]
    private bool _isHovered;

    /// <summary>창을 끌고 있는지(화면이 알려 준다). 끄는 동안은 목록을 접어 둔다.</summary>
    [ObservableProperty]
    private bool _isDragging;

    /// <summary>탭 목록이 펼쳐져 있는지.</summary>
    [ObservableProperty]
    private bool _isExpanded;

    /// <summary>목록을 펼치지 않을지 — 바로 위에 다른 창(권한 확인)이 떠 있어 펼치면 그 창을 가린다.</summary>
    [ObservableProperty]
    private bool _keepCollapsed;

    partial void OnKeepCollapsedChanged(bool value)
    {
        if (value) IsExpanded = false;
    }

    /// <summary>대화 창을 열어 달라(창은 App 이 가진다).</summary>
    public event Action? OpenRequested;

    /// <summary>그 탭을 열어 달라.</summary>
    public event Action<TerminalSession>? OpenTabRequested;

    /// <summary>이 작은 창을 지금은 숨겨 달라(대화 창을 다시 닫으면 또 나타난다).</summary>
    public event Action? DismissRequested;

    /// <summary>
    /// 창을 눌렀다: 답을 기다리는 탭이 있으면 그 탭을, 없고 방금 끝난 탭이 있으면 그 탭을 연다 — 지금 볼 일이 있는 곳으로 바로 간다.
    /// 그런 탭이 없으면 대화 창을 그대로 연다.
    /// </summary>
    [RelayCommand]
    private void Open()
    {
        IsExpanded = false;
        if (Target is { } session) OpenTabRequested?.Invoke(session);
        else OpenRequested?.Invoke();
    }

    [RelayCommand]
    private void OpenTab(StatusPillRow row)
    {
        IsExpanded = false;
        OpenTabRequested?.Invoke(row.Session);
    }

    [RelayCommand]
    private void OpenAll()
    {
        IsExpanded = false;
        OpenRequested?.Invoke();
    }

    [RelayCommand]
    private void Dismiss() => DismissRequested?.Invoke();

    /// <summary>
    /// 창을 누르면 열릴 탭(답을 기다리는 탭 → 방금 끝난 탭 → 달리 알릴 것이 없으면 한도를 다 쓴 탭: 거기서 다른 계정으로 이어할 수 있다). 없으면 null.
    /// </summary>
    public TerminalSession? Target =>
        (Rows.FirstOrDefault(r => r.State == PillState.Waiting) ?? Rows.FirstOrDefault(r => r.State == PillState.Done)
            ?? (State == PillState.Limited ? Rows.FirstOrDefault(r => r.State == PillState.Limited) : null))?.Session;

    partial void OnIsHoveredChanged(bool value)
    {
        _hoverTimer.Stop();
        if (value == IsExpanded) return;
        _hoverTimer.Interval = value ? ExpandDelay : CollapseDelay;
        _hoverTimer.Start();
    }

    partial void OnIsDraggingChanged(bool value)
    {
        if (!value) return;
        _hoverTimer.Stop();
        IsExpanded = false;
    }

    private void OnSessionsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        foreach (TerminalSession session in e.OldItems ?? Array.Empty<TerminalSession>()) session.PropertyChanged -= OnSessionChanged;
        foreach (TerminalSession session in e.NewItems ?? Array.Empty<TerminalSession>()) session.PropertyChanged += OnSessionChanged;
        if (e.Action == NotifyCollectionChangedAction.Reset) Rows.Clear(); // 앱이 끝날 때
        Refresh();
    }

    private void OnSessionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(TerminalSession.IsBusy) or nameof(TerminalSession.NeedsAttention) or nameof(TerminalSession.HasUnread)
            or nameof(TerminalSession.IsExited) or nameof(TerminalSession.Program) or nameof(TerminalSession.TabDetail)
            or nameof(TerminalSession.AccountName)) Refresh();
    }

    /// <summary>탭들의 지금 상태로 내용을 다시 맞춘다(탭의 상태가 바뀔 때 스스로 부르고, 흐른 시간을 고치려고 App 이 주기적으로도 부른다).</summary>
    public void Refresh()
    {
        var now = DateTimeOffset.Now;
        var sessions = _terminals.Sessions;
        for (int i = Rows.Count - 1; i >= 0; i--)
        {
            if (!sessions.Contains(Rows[i].Session)) Rows.RemoveAt(i);
        }
        for (int i = 0; i < sessions.Count; i++)
        {
            if (i < Rows.Count && Rows[i].Session == sessions[i]) continue;
            if (Rows.FirstOrDefault(r => r.Session == sessions[i]) is { } existing) Rows.Move(Rows.IndexOf(existing), i);
            else Rows.Insert(i, new StatusPillRow(sessions[i]));
        }
        foreach (var row in Rows)
        {
            row.State = StateOf(row.Session, now);
            row.StateText = TextOf(row.Session, row.State, now);
            row.LimitNote = LowLimitText(row, now);
        }

        if (Dots.Count != Math.Min(Rows.Count, MaxDots) || !Dots.SequenceEqual(Rows.Take(MaxDots))) Dots = [.. Rows.Take(MaxDots)];
        Overflow = Rows.Count > MaxDots ? $"+{Rows.Count - MaxDots}" : null;
        if (Rows.Count < 2) IsExpanded = false;
        Summarize(now);
        OnPropertyChanged(nameof(Target));
    }

    /// <summary>
    /// 탭의 상태. 답을 기다리는 것이 끝난 것보다, 끝난 것이 일하는 것보다 먼저다. 일하지 않는 탭의 계정이 한도를 다 썼으면 "끝났어요"·"쉬는 중"이
    /// 아니라 한도 때문에 멈춘 것이다 — 한도를 다 써서 멈춘 일은 claude 에게는 그냥 끝난 일이라, 가리지 않으면 "작업이 끝났어요"로 보인다.
    /// </summary>
    public static PillState StateOf(TerminalSession session, DateTimeOffset now) => session switch
    {
        { IsExited: true } => PillState.Ended,
        { NeedsAttention: true } => PillState.Waiting,
        { IsBusy: false } when Headroom(session, now) <= 0 => PillState.Limited,
        { HasUnread: true } => PillState.Done,
        { IsBusy: true } => PillState.Working,
        _ => PillState.Idle,
    };

    /// <summary>그 탭의 계정에 남은 한도(%). 구독 계정의 대화 탭이고 남은 양을 알 때만.</summary>
    private static double? Headroom(TerminalSession session, DateTimeOffset now) =>
        session is { Kind: TerminalKind.Chat, Profile: { IsApiKey: false, LastUsage: { } usage } } ? AccountAdvisor.Headroom(usage, now) : null;

    /// <summary>다 쓴 한도가 풀리는 때(5시간·주간을 둘 다 썼으면 더 늦은 쪽 — 그때까지 쓸 수 없다). 모르면 null.</summary>
    private static DateTimeOffset? LimitResetsAt(TerminalSession session, DateTimeOffset now) =>
        session.Profile.LastUsage is { } usage
            ? new[] { usage.Session, usage.Weekly }.Where(w => w is { RemainingPercent: <= 0, ResetsAt: { } at } && at > now).Max(w => w!.ResetsAt)
            : null;

    private static string? LowLimitText(StatusPillRow row, DateTimeOffset now) =>
        row.State is not (PillState.Ended or PillState.Limited) && Headroom(row.Session, now) is > 0 and <= UsageMonitor.LowPercent and var left
            ? L.Tr("PillLowLimit", left.ToString("0"))
            : null;

    private static string? ResetText(DateTimeOffset? at, DateTimeOffset now) =>
        at is { } reset && reset > now ? L.Tr("PillLimitIn", UsageFormatter.Remaining(reset - now)) : null;

    private void Summarize(DateTimeOffset now)
    {
        State = Rows.Count == 0 ? PillState.Idle : Rows.Max(r => r.State);
        var top = Rows.Where(r => r.State == State).ToList();
        var first = top.FirstOrDefault();
        string? where = top.Count == 1 ? Where(first!.Session) : null;

        (Headline, Detail, Elapsed) = State switch
        {
            PillState.Waiting when top.Count > 1 => (L.Tr("TrayWaitingCount", top.Count), null, null),
            PillState.Waiting => (first!.Session.Program switch
            {
                { Kind: ProgramStatus.Permission } => L["PillPermission"],
                { Kind: ProgramStatus.Question } => L["PillQuestion"],
                _ => L["PillBlocked"],
            }, where, null),
            PillState.Done when top.Count > 1 => (L.Tr("PillDoneCount", top.Count), null, null),
            PillState.Done => (L["PillDone"], where, null),
            PillState.Working when top.Count > 1 => (L.Tr("PillWorkingCount", top.Count), null, null),
            PillState.Working => (L["PillWorking"], where, ElapsedText(first!.Session, now)),
            PillState.Limited when top.Count > 1 => (L.Tr("PillLimitCount", top.Count), null, ResetText(top.Min(r => LimitResetsAt(r.Session, now)), now)),
            PillState.Limited => (L["PillLimit"], where, ResetText(LimitResetsAt(first!.Session, now), now)),
            PillState.Idle => (L["PillIdle"], Rows.Count > 1 ? L.Tr("PillTabs", Rows.Count) : where, null),
            _ => (L["PillEnded"], Rows.Count > 1 ? L.Tr("PillTabs", Rows.Count) : where, (string?)null),
        };
        // 일하는 탭의 계정이 한도를 거의 다 썼으면 그것도 말한다(여럿이면 가장 적게 남은 것).
        LimitNote = State == PillState.Working
            ? top.Where(r => r.LimitNote is not null).MinBy(r => Headroom(r.Session, now))?.LimitNote
            : null;
    }

    /// <summary>탭 하나의 상태를 짧게: "권한 확인" · "끝났어요" · "3분" · "쉬는 중".</summary>
    public static string TextOf(TerminalSession session, PillState state, DateTimeOffset now) => state switch
    {
        PillState.Limited => LimitResetsAt(session, now) is { } reset
            ? L.Tr("PillRowLimitReset", UsageFormatter.Remaining(reset - now))
            : L["PillLimit"],
        PillState.Waiting => session.Program switch
        {
            { Kind: ProgramStatus.Permission } => L["PillRowPermission"],
            { Kind: ProgramStatus.Question } => L["PillRowQuestion"],
            _ => L["PillRowBlocked"],
        },
        PillState.Done => L["PillRowDone"],
        PillState.Working => ElapsedText(session, now) ?? L["PillWorking"],
        PillState.Idle => L["PillIdle"],
        _ => L["PillRowEnded"],
    };

    // 접힌 창은 좁다: 계정 · 폴더까지만(대화 주제는 펼친 목록에 보인다). 이름을 붙인 탭·로그인·명령 탭은 그 이름으로.
    private static string Where(TerminalSession session) =>
        $"{session.Profile.Name} · {(session is { Kind: TerminalKind.Chat, CustomName: null } ? session.FolderName : session.TabDetail)}";

    // 1분이 안 됐으면 말하지 않는다(짧은 일마다 숫자가 깜빡이지 않게).
    private static string? ElapsedText(TerminalSession session, DateTimeOffset now) =>
        session.WorkingSince is { } since && now.LocalDateTime - since >= TimeSpan.FromMinutes(1) ? UsageFormatter.Remaining(now.LocalDateTime - since) : null;
}
