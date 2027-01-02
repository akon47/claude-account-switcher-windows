using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using ClaudeAccountSwitcher.Models;
using ClaudeAccountSwitcher.Services;
using ClaudeAccountSwitcher.Services.Terminal;

namespace ClaudeAccountSwitcher.ViewModels;

/// <summary>닫은 탭: 같은 계정·같은 폴더에서 그 대화를 다시 열 수 있게 기억해 둔 것.</summary>
public sealed record ClosedTab(Profile Profile, string WorkingDirectory, string SessionId, string Label);

/// <summary>
/// 열려 있는 탭들이 어느 창의 어느 칸에 놓여 있는지를 가진다. 탭(가상 콘솔과 화면 내용)은 <see cref="TerminalService"/> 의 것이고,
/// 여기는 배치만 다룬다: 대화 창 하나(<see cref="Main"/>)와 떼어 낸 창들, 창마다 칸의 나무(<see cref="PaneNode"/>).
/// <para>
/// 규칙: 새 탭은 마지막으로 쓴 창의 쓰는 칸에 열린다 · 칸이 비면 그 칸은 사라지고 짝이 자리를 차지한다 · 떼어 낸 창이 비면 닫힌다 ·
/// 대화 창은 비어도 남는다(숨길지는 창이 정한다) · 떼어 낸 창을 닫으면 그 탭들은 대화 창으로 돌아간다(대화를 끝내지 않는다).
/// </para>
/// </summary>
public sealed class TerminalWorkspace
{
    /// <summary>기억해 두는 닫은 탭의 수.</summary>
    private const int MaxClosed = 10;

    private readonly List<ClosedTab> _closed = [];

    /// <summary>가장 최근에 닫은 탭(다시 열 수 있는 것). 없으면 null.</summary>
    public ClosedTab? LastClosed => LastReopenable is var at and >= 0 ? _closed[at] : null;

    // 목록에 없는 계정의 탭은 다시 열 수 없으니 건너뛴다. 버리지는 않는다 — 계정 지우기를 되돌리면 다시 열 수 있다.
    private int LastReopenable => _closed.FindLastIndex(c => Store is null || Listed(c) is not null);

    private Profile? Listed(ClosedTab closed) => Store.Data.Profiles.FirstOrDefault(p => p.Id == closed.Profile.Id);

    /// <summary>가장 최근에 닫은 탭을 꺼낸다(다시 열려고).</summary>
    public ClosedTab? TakeClosed()
    {
        int at = LastReopenable;
        if (at < 0) return null;
        var closed = _closed[at];
        _closed.RemoveAt(at);
        return Store is null ? closed : closed with { Profile = Listed(closed)! };
    }

    /// <summary>꺼냈던 것을 되돌려 놓는다(다시 여는 도중에 그만뒀을 때).</summary>
    public void ReturnClosed(ClosedTab closed) => _closed.Add(closed);

    /// <summary>이 대화를 "닫은 탭"에서 뺀다(다시 시작하며 닫은 것이라 이미 새 탭에서 이어지고 있다).</summary>
    public void ForgetClosed(string? sessionId) => _closed.RemoveAll(c => c.SessionId == sessionId);

    // 대화가 있던 탭만 기억한다: claude 가 대화 ID 를 알려 주기 전에 닫힌 탭(막 열었거나 열지 못한 탭)은 되살릴 것이 없다.
    private void RememberClosed(TerminalSession session)
    {
        if (session.Kind != TerminalKind.Chat || session.Status?.SessionId is not { Length: > 0 } id) return;
        _closed.RemoveAll(c => c.SessionId == id);
        _closed.Add(new ClosedTab(session.Profile, session.WorkingDirectory, id, session.TabDetail));
        if (_closed.Count > MaxClosed) _closed.RemoveAt(0);
    }

    /// <summary>칸을 나눌 때 한쪽이 차지할 수 있는 가장 작은·큰 비율.</summary>
    public const double MinRatio = 0.15;
    public const double MaxRatio = 0.85;

    private readonly TerminalService _terminals;
    private readonly AsyncLocal<Placement?> _nextPlacement = new();
    private bool _restoring;

    /// <summary>다음 탭이 놓일 자리의 예약. 한 번만 쓴다.</summary>
    private sealed class Placement(Func<PaneGroup?> choose)
    {
        public Func<PaneGroup?>? Choose { get; set; } = choose;
    }

    public TerminalWorkspace(TerminalService terminals, ProfileStore store, LaunchService launch, UsageService usage, IDialogService dialogs, SessionStore sessions)
    {
        _terminals = terminals;
        Store = store;
        Launch = launch;
        Usage = usage;
        Dialogs = dialogs;
        Sessions = sessions;

        Main = new TerminalWindowViewModel(this, isMain: true);
        Windows.Add(Main);
        LastActive = Main;

        foreach (var session in terminals.Sessions) Place(session, show: false);
        terminals.Opened += session => Place(session, show: true);
        terminals.Restored += session => Place(session, show: false);
        terminals.Sessions.CollectionChanged += OnSessionsChanged;
        terminals.StatusReported += OnStatusReported;
    }

    /// <summary>이 계정의 남은 한도가 바뀌었다(어느 탭에서든 claude 가 새 값을 알려 왔다).</summary>
    public event Action<Profile>? UsageReported;

    // 한도는 탭이 아니라 계정의 것이다: 한 탭이 들은 값을 계정에 두어 같은 계정의 다른 탭 · 창도 같은 값을 보인다.
    // (예전에는 탭마다 자기가 마지막으로 들은 값을 보여서, 같은 계정의 탭 셋이 서로 다른 숫자를 보였다.)
    private void OnStatusReported(TerminalSession session, TerminalStatus status)
    {
        var p = session.Profile;
        if (p.IsApiKey || (status.Session is null && status.Weekly is null)) return;
        var merged = Usage?.Report(p.Id, p.LastUsage, status.Session, status.Weekly)
                     ?? SessionUsage.Merge(p.LastUsage, status.Session, status.Weekly, DateTimeOffset.Now);
        if (ReferenceEquals(merged, p.LastUsage)) return;
        p.LastUsage = merged;
        ShareUsage(p);
    }

    /// <summary>이 계정이 새로 안 한도·로그인 상태를 같은 계정을 보는 모든 곳에 알린다.</summary>
    internal void ShareUsage(Profile p)
    {
        // 탭이 든 계정 객체가 목록의 것과 다를 수 있다(다시 붙은 탭) — 같은 계정이면 함께 맞춘다.
        var others = _terminals.Sessions.Select(s => s.Profile).Concat(Store?.Data.Profiles ?? []).Where(o => o.Id == p.Id && !ReferenceEquals(o, p));
        foreach (var other in others) (other.LastUsage, other.NeedsRelogin) = (p.LastUsage, p.NeedsRelogin);
        UsageReported?.Invoke(p);
    }

    internal TerminalService Terminals => _terminals;
    internal ProfileStore Store { get; }
    internal LaunchService Launch { get; }
    internal UsageService Usage { get; }
    internal IDialogService Dialogs { get; }
    internal SessionStore Sessions { get; }

    /// <summary>대화 창(늘 있다. X 로 닫으면 숨기만 한다).</summary>
    public TerminalWindowViewModel Main { get; }

    /// <summary>대화 창과 떼어 낸 창들.</summary>
    public ObservableCollection<TerminalWindowViewModel> Windows { get; } = [];

    /// <summary>마지막으로 쓴 창. 새 탭이 여기에 열린다.</summary>
    public TerminalWindowViewModel LastActive { get; private set; }

    /// <summary>떼어 낸 창이 생겼다. 둘째 인자는 창을 놓을 화면 좌표(픽셀, 제목 표시줄이 올 자리) — 없으면 알아서.</summary>
    public event Action<TerminalWindowViewModel, Point?>? WindowAdded;

    /// <summary>떼어 낸 창이 없어졌다.</summary>
    public event Action<TerminalWindowViewModel>? WindowRemoved;

    /// <summary>이 창을 보이고 앞으로 가져와 달라.</summary>
    public event Action<TerminalWindowViewModel>? ShowRequested;

    /// <summary>배치가 바뀌었다(탭이 옮겨짐·칸이 나뉘거나 접힘·경계가 움직임·보이는 탭이 바뀜) → 듣는 쪽이 적어 둔다.</summary>
    public event Action? LayoutChanged;

    internal void NotifyLayoutChanged()
    {
        if (!_restoring) LayoutChanged?.Invoke();
    }

    /// <summary>탭이 놓인 칸. 어디에도 없으면 null.</summary>
    public PaneGroup? Find(TerminalSession session) =>
        Windows.SelectMany(w => w.Root.Groups).FirstOrDefault(g => g.Tabs.Contains(session));

    /// <summary>
    /// 다음에 열리는 탭 하나를 놓을 칸을 정해 둔다(칸을 나누면서 새 탭을 열 때). 탭이 열리지 않고 끝나면(취소)
    /// <see cref="ClearNextPlacement"/> 로 지운다.
    /// 예약은 그것을 건 흐름(비동기 호출의 줄기)의 것이다 — 준비가 오래 걸리는 사이 다른 길로 열린 탭이 가져가거나, 먼저 끝난 다른 흐름이 지우지 않는다.
    /// </summary>
    public void PlaceNextIn(Func<PaneGroup?> placement) => _nextPlacement.Value = new Placement(placement);

    public void ClearNextPlacement() => _nextPlacement.Value = null;

    /// <summary>이 칸이 아직 창에 있는지. 탭을 여는 사이에 칸이 접히거나 창이 닫혔을 수 있다.</summary>
    public bool IsPlaced(PaneGroup group) => Windows.Any(w => w.Root.Groups.Contains(group));

    /// <summary>
    /// <paramref name="current"/> 다음으로 봐야 할 탭: 답을 기다리는 탭, 없으면 안 보는 사이 끝난 탭. 보이는 차례(창 → 칸 → 탭)로 돌고 끝에서 처음으로
    /// 이어진다. 없으면 null.
    /// </summary>
    public TerminalSession? NextWaiting(TerminalSession? current)
    {
        var tabs = Windows.SelectMany(w => w.Root.Groups).SelectMany(g => g.Tabs).ToList();
        int at = current is null ? -1 : tabs.IndexOf(current);
        var others = tabs.Skip(at + 1).Concat(tabs.Take(Math.Max(at, 0))).ToList();
        return others.FirstOrDefault(t => t.NeedsAttention) ?? others.FirstOrDefault(t => t.HasUnread);
    }

    /// <summary>이 탭이 있는 창을 보이고 앞으로 가져온다.</summary>
    public void Show(TerminalSession session)
    {
        if (Find(session) is { } group) ShowRequested?.Invoke(group.Window);
    }

    /// <summary>계정의 이름·이메일·로그인이 바뀌었다 — 탭들과 창의 상태 막대가 새 값을 보이게 한다.</summary>
    public void RefreshAccounts()
    {
        foreach (var session in _terminals.Sessions) session.NotifyAccountChanged();
        foreach (var window in Windows) window.RefreshFooter();
    }

    /// <param name="show">새로 연 탭이면 그 창을 앞으로 가져온다. 다시 붙은 탭은 조용히 놓기만 한다.</param>
    private void Place(TerminalSession session, bool show)
    {
        Func<PaneGroup?>? choose = null;
        if (_nextPlacement.Value is { } reserved) (choose, reserved.Choose) = (reserved.Choose, null);
        // 고른 칸이 그사이 사라졌으면 쓰던 창에 연다 — 없는 칸에 넣으면 탭이 어느 창에도 보이지 않는다.
        var group = choose?.Invoke() is { } chosen && IsPlaced(chosen) ? chosen : LastActive.ActiveGroup;

        session.Touched += OnTouched;
        group.Add(session);
        Activate(group);
        NotifyLayoutChanged();
        if (show) ShowRequested?.Invoke(group.Window);
    }

    private void OnSessionsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.OldItems is null) return;
        foreach (TerminalSession session in e.OldItems)
        {
            session.Touched -= OnTouched;
            RememberClosed(session);
            if (Find(session) is not { } group) continue;
            group.Remove(session);
            CollapseIfEmpty(group);
        }
        NotifyLayoutChanged();
    }

    private void OnTouched(TerminalSession session)
    {
        if (Find(session) is { } group) Activate(group);
    }

    /// <summary>이 칸을 그 창의 쓰는 칸으로 삼는다.</summary>
    public void Activate(PaneGroup group)
    {
        group.Window.ActiveGroup = group;
        LastActive = group.Window;
    }

    /// <summary>탭을 다른 칸(또는 같은 칸의 다른 자리)으로 옮긴다.</summary>
    public void Move(TerminalSession session, PaneGroup target, int? index = null)
    {
        if (Find(session) is not { } source) return;
        if (ReferenceEquals(source, target))
        {
            if (index is { } at) target.Move(session, at);
            target.Selected = session;
            Activate(target);
            NotifyLayoutChanged();
            return;
        }

        source.Remove(session);
        target.Add(session, index);
        Activate(target);
        CollapseIfEmpty(source);
        NotifyLayoutChanged();
    }

    /// <summary>
    /// 탭을 <paramref name="target"/> 칸의 <paramref name="side"/> 쪽에 새 칸을 만들어 옮긴다. 그 칸의 하나뿐인 탭을 자기 칸 옆으로
    /// 나누는 것은 아무 일도 아니므로 하지 않는다. 한 일이 있으면 true.
    /// </summary>
    public bool Split(TerminalSession session, PaneGroup target, SplitSide side)
    {
        if (Find(session) is not { } source) return false;
        if (ReferenceEquals(source, target) && target.Tabs.Count == 1) return false;

        source.Remove(session);
        var created = AddGroupBeside(target, side);
        created.Add(session);
        Activate(created);
        if (!ReferenceEquals(source, target)) CollapseIfEmpty(source);
        CollapseIfEmpty(target); // 빈 대화 창의 가장자리에 놓았다 — 나눌 것이 없으므로 그 창을 다 쓴다
        NotifyLayoutChanged();
        return true;
    }

    /// <summary>
    /// 칸들의 크기를 같게 맞춘다: 같은 방향으로 이어 나눈 칸들은 서로 같은 크기가 되고(셋이면 1/3 씩), 방향이 다른 칸은 한 덩어리로 친다.
    /// </summary>
    public void Equalize(PaneNode node)
    {
        if (node is not PaneSplit split) return;
        int first = Span(split.First, split.Orientation), second = Span(split.Second, split.Orientation);
        split.Ratio = Math.Clamp((double)first / (first + second), MinRatio, MaxRatio);
        Equalize(split.First);
        Equalize(split.Second);

        static int Span(PaneNode n, Orientation orientation) =>
            n is PaneSplit s && s.Orientation == orientation ? Span(s.First, orientation) + Span(s.Second, orientation) : 1;
    }

    /// <summary><paramref name="target"/> 칸의 한쪽에 빈 칸을 만든다(곧 탭이 들어온다). 빈 채로 남으면 <see cref="CollapseIfEmpty"/> 로 접는다.</summary>
    public PaneGroup AddGroupBeside(PaneGroup target, SplitSide side)
    {
        var window = target.Window;
        PaneGroup created = new(window);
        var parent = target.Parent;
        bool before = side is SplitSide.Left or SplitSide.Top;
        var orientation = side is SplitSide.Left or SplitSide.Right ? Orientation.Horizontal : Orientation.Vertical;

        PaneSplit split = new(orientation, before ? created : target, before ? target : created);
        if (parent is null) window.SetRoot(split);
        else parent.Replace(target, split);
        return created;
    }

    /// <summary>
    /// 옛 탭의 자리에 새 탭을 놓고 옛 탭을 닫는다(다시 시작). 새 탭을 먼저 놓으므로 탭 하나뿐인 칸이나 떼어 낸 창도 접히지 않는다.
    /// 돌려준 탭은 아직 띄우지 않았다.
    /// </summary>
    public TerminalSession Replace(TerminalSession old, ShellCommand command, RememberedTab tab)
    {
        var group = Find(old);
        int at = group?.Tabs.IndexOf(old) ?? 0;
        PlaceNextIn(() => group);
        var fresh = _terminals.OpenPending(old.Profile, command, tab with { Name = old.CustomName }); // 준비하는 사이에 이름을 바꿨을 수 있다
        old.Successor = fresh;
        if (group is not null) Move(fresh, group, at);
        _terminals.Close(old);
        ForgetClosed(tab.SessionId);
        return fresh;
    }

    /// <summary>칸이 비었으면 없앤다: 짝이 그 자리를 차지하고, 떼어 낸 창의 마지막 칸이면 창을 닫는다. 대화 창의 마지막 칸은 남긴다.</summary>
    public void CollapseIfEmpty(PaneGroup group)
    {
        if (group.Tabs.Count > 0) return;
        var window = group.Window;

        if (group.Parent is not { } parent)
        {
            if (!window.IsMain) RemoveWindow(window);
            else window.NotifyEmptied();
            return;
        }

        var sibling = parent.Sibling(group);
        if (parent.Parent is { } grand) grand.Replace(parent, sibling);
        else window.SetRoot(sibling);

        if (ReferenceEquals(window.ActiveGroup, group))
        {
            // 닫힌 칸과 맞닿아 있던 쪽의 칸으로 간다(첫째가 닫혔으면 짝의 첫 칸, 둘째가 닫혔으면 짝의 끝 칸).
            bool closedFirst = ReferenceEquals(parent.First, group);
            window.ActiveGroup = closedFirst ? sibling.Groups.First() : sibling.Groups.Last();
        }
    }

    /// <summary>
    /// 탭을 새 창으로 떼어 낸다. 이미 그 탭 하나뿐인 떼어 낸 창이면 그 창을 그대로 쓴다(새로 만들 것이 없다).
    /// </summary>
    /// <param name="screenPosition">새 창의 제목 표시줄이 올 화면 좌표(픽셀). 끌어다 놓은 자리.</param>
    public TerminalWindowViewModel? Detach(TerminalSession session, Point? screenPosition = null)
    {
        if (Find(session) is not { } source) return null;
        var from = source.Window;
        if (!from.IsMain && from.Root.Groups.Sum(g => g.Tabs.Count) == 1) return from;

        TerminalWindowViewModel window = new(this, isMain: false);
        source.Remove(session);
        window.ActiveGroup.Add(session);
        Windows.Add(window);
        Activate(window.ActiveGroup);
        CollapseIfEmpty(source);
        NotifyLayoutChanged();
        // 배치를 되돌려 놓는 중에는 창을 띄우지 않는다 — 창은 사용자가 대화 창을 열 때 함께 보인다.
        if (!_restoring) WindowAdded?.Invoke(window, screenPosition);
        return window;
    }

    /// <summary>떼어 낸 창을 닫는다: 그 탭들은 대화 창의 쓰는 칸으로 돌아간다(대화는 계속된다).</summary>
    public void CloseWindow(TerminalWindowViewModel window)
    {
        if (window.IsMain || !Windows.Contains(window)) return;
        foreach (var group in window.Root.Groups.ToList())
        {
            foreach (var session in group.Tabs.ToList())
            {
                group.Remove(session);
                Main.ActiveGroup.Add(session);
            }
        }
        RemoveWindow(window);
        NotifyLayoutChanged();
    }

    private void RemoveWindow(TerminalWindowViewModel window)
    {
        if (!Windows.Remove(window)) return;
        if (ReferenceEquals(LastActive, window)) LastActive = Main;
        window.Dispose();
        WindowRemoved?.Invoke(window);
    }

    // ---------------------------------------------------------------- 배치 적어 두기 · 되돌려 놓기

    /// <summary>지금 배치를 적는다: 첫째가 대화 창, 나머지가 떼어 낸 창들.</summary>
    public List<PaneLayout> CaptureLayout() =>
        [Capture(Main.Root), .. Windows.Where(w => !w.IsMain).Select(CaptureWindow)];

    // 아직 띄우지 않은 창(되살려만 둔 창)도 적혀 있던 자리를 그대로 다시 적는다.
    private static PaneLayout CaptureWindow(TerminalWindowViewModel window)
    {
        var layout = Capture(window.Root);
        if (window.WindowPlacement is { Width: > 0 } placement) layout.Window = placement;
        return layout;
    }

    private static PaneLayout Capture(PaneNode node) => node switch
    {
        PaneSplit split => new PaneLayout
        {
            SideBySide = split.Orientation == Orientation.Horizontal,
            Ratio = split.Ratio,
            First = Capture(split.First),
            Second = Capture(split.Second),
        },
        PaneGroup group => new PaneLayout { Tabs = group.Tabs.Select(t => t.Id).ToList(), Selected = group.Selected?.Id },
        _ => new PaneLayout(),
    };

    /// <summary>
    /// 앱을 다시 켜고 탭에 다시 붙은 뒤: 적어 둔 배치대로 탭을 칸에 되돌려 놓는다. 그사이 끝난 탭은 건너뛰고(그 칸은 접힌다),
    /// 적혀 있지 않은 탭은 대화 창의 첫 칸에 남는다. 떼어 낸 창은 만들어만 두고 띄우지 않는다.
    /// </summary>
    public void ApplyLayout(IReadOnlyList<PaneLayout> layouts)
    {
        var byId = _terminals.Sessions.ToDictionary(s => s.Id);
        _restoring = true;
        try
        {
            for (int i = 0; i < layouts.Count; i++)
            {
                if (Ids(layouts[i]).FirstOrDefault(byId.ContainsKey) is not { } firstId) continue;
                var window = i == 0 ? Main : Detach(byId[firstId]);
                if (i > 0 && layouts[i].Window is { } placement) window?.RestorePlacement(placement);
                if (window is not null) Build(layouts[i], window.Root.Groups.First(), byId);
            }
            foreach (var group in Windows.SelectMany(w => w.Root.Groups).ToList()) CollapseIfEmpty(group);
            Activate(Main.Root.Groups.First());
        }
        finally { _restoring = false; }
    }

    private static IEnumerable<string> Ids(PaneLayout node) =>
        node.SideBySide is null ? node.Tabs ?? [] : [.. Ids(node.First ?? new()), .. Ids(node.Second ?? new())];

    private void Build(PaneLayout node, PaneGroup target, Dictionary<string, TerminalSession> byId)
    {
        if (node.SideBySide is not { } sideBySide || node.First is null || node.Second is null)
        {
            foreach (string id in node.Tabs ?? [])
            {
                if (byId.TryGetValue(id, out var session)) Move(session, target, target.Tabs.Count);
            }
            if (node.Selected is { } selectedId && byId.TryGetValue(selectedId, out var selected) && target.Tabs.Contains(selected)) target.Selected = selected;
            return;
        }

        var second = AddGroupBeside(target, sideBySide ? SplitSide.Right : SplitSide.Bottom);
        if (target.Parent is { } split) split.Ratio = Math.Clamp(node.Ratio, MinRatio, MaxRatio);
        Build(node.First, target, byId);
        Build(node.Second, second, byId);
    }
}
