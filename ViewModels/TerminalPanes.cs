using System.Collections.ObjectModel;
using System.Windows.Controls;
using ClaudeAccountSwitcher.Services.Terminal;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ClaudeAccountSwitcher.ViewModels;

/// <summary>칸을 나눌 때 새 칸이 놓이는 쪽.</summary>
public enum SplitSide { Left, Right, Top, Bottom }

/// <summary>
/// 대화 창의 배치는 나무다: 잎은 탭 묶음(<see cref="PaneGroup"/> — 탭 줄 하나와 그 탭들의 터미널), 가지는 두 갈래로 나눈 칸
/// (<see cref="PaneSplit"/> — 좌우 또는 상하). 칸을 나눌 때마다 잎 하나가 가지로 바뀌고, 칸이 비면 가지가 남은 쪽으로 접힌다.
/// </summary>
public abstract partial class PaneNode : ObservableObject
{
    /// <summary>이 칸을 품은 가지. 창의 뿌리면 null.</summary>
    public PaneSplit? Parent { get; internal set; }

    /// <summary>이 칸 아래의 모든 탭 묶음(왼쪽·위부터).</summary>
    public abstract IEnumerable<PaneGroup> Groups { get; }
}

/// <summary>탭 묶음: 탭 줄 하나와, 그 가운데 보이는 탭 하나.</summary>
public sealed partial class PaneGroup(TerminalWindowViewModel window) : PaneNode
{
    /// <summary>이 칸이 놓인 창(칸은 창을 옮겨 다니지 않는다 — 옮겨 다니는 것은 탭이다).</summary>
    public TerminalWindowViewModel Window { get; } = window;

    public ObservableCollection<TerminalSession> Tabs { get; } = [];

    /// <summary>이 칸의 [+] 메뉴(계정 ▸ 최근 폴더). 열릴 때 창이 채운다.</summary>
    public ObservableCollection<TerminalMenuEntry> NewTabMenu { get; } = [];

    /// <summary>[+] 를 눌렀다: 이 칸을 쓰는 칸으로 삼고 메뉴를 채운다(새 탭은 이 칸에 열린다).</summary>
    [RelayCommand]
    private void LoadNewTabMenu() => Window.FillNewTabMenu(this);

    /// <summary>이 칸의 탭 목록 메뉴(탭이 많아 탭 줄에 다 안 보일 때 고르는 곳). 열릴 때 채운다.</summary>
    public ObservableCollection<TerminalMenuEntry> TabListMenu { get; } = [];

    [RelayCommand]
    private void LoadTabListMenu()
    {
        TabListMenu.Clear();
        foreach (var tab in Tabs)
        {
            TabListMenu.Add(new TerminalMenuEntry
            {
                Header = $"{tab.Profile.Name} · {tab.TabDetail}",
                Tip = tab.TabTip,
                IsAccent = ReferenceEquals(tab, Selected),
                Command = new RelayCommand(() => Window.SelectCommand.Execute(tab)),
            });
        }
    }

    /// <summary>창에 이 칸만 크게 보이는 중인지(<see cref="TerminalWindowViewModel.Zoomed"/>). 탭 줄에 [원래대로]가 보인다.</summary>
    [ObservableProperty]
    private bool _isZoomed;

    /// <summary>이 칸에서 보이는 탭.</summary>
    [ObservableProperty]
    private TerminalSession? _selected;

    /// <summary>창에서 지금 쓰고 있는 칸인지(탭 줄을 또렷하게 그리고, 창이 앞으로 올 때 이 칸의 터미널이 포커스를 받는다).</summary>
    [ObservableProperty]
    private bool _isActive;

    public override IEnumerable<PaneGroup> Groups => [this];

    partial void OnSelectedChanged(TerminalSession? value)
    {
        SyncFlags();
        Window.Workspace.NotifyLayoutChanged();
    }

    partial void OnIsActiveChanged(bool value) => SyncFlags();

    /// <summary>탭을 넣고 보이게 한다. <paramref name="index"/> 가 없으면 맨 뒤에.</summary>
    public void Add(TerminalSession session, int? index = null)
    {
        int at = Math.Clamp(index ?? Tabs.Count, 0, Tabs.Count);
        Tabs.Insert(at, session);
        Selected = session;
        SyncFlags();
    }

    /// <summary>탭을 뺀다. 보이던 탭이었으면 그 자리에 온 탭(없으면 마지막 탭)을 보인다.</summary>
    public void Remove(TerminalSession session)
    {
        int at = Tabs.IndexOf(session);
        if (at < 0) return;
        Tabs.RemoveAt(at);
        session.IsSelected = false;
        session.IsActive = false;
        if (ReferenceEquals(Selected, session)) Selected = Tabs.Count > 0 ? Tabs[Math.Min(at, Tabs.Count - 1)] : null;
    }

    /// <summary>같은 줄 안에서 탭의 자리를 옮긴다.</summary>
    public void Move(TerminalSession session, int index)
    {
        int from = Tabs.IndexOf(session);
        if (from < 0) return;
        int to = Math.Clamp(index > from ? index - 1 : index, 0, Tabs.Count - 1);
        if (to != from) Tabs.Move(from, to);
    }

    // 탭마다 "이 칸에서 보이는 탭인지"와 "창에서 지금 쓰는 탭인지"를 적어 둔다 — 화면(보이기·포커스)과 탭 줄(강조)이 그 값을 본다.
    private void SyncFlags()
    {
        foreach (var tab in Tabs)
        {
            bool selected = ReferenceEquals(tab, Selected);
            tab.IsSelected = selected;
            tab.IsActive = selected && IsActive;
        }
    }
}

/// <summary>둘로 나눈 칸. <see cref="Orientation.Horizontal"/> 이면 좌우(첫째가 왼쪽), 아니면 상하(첫째가 위).</summary>
public sealed partial class PaneSplit : PaneNode
{
    public PaneSplit(Orientation orientation, PaneNode first, PaneNode second)
    {
        Orientation = orientation;
        _first = first;
        _second = second;
        first.Parent = this;
        second.Parent = this;
    }

    public Orientation Orientation { get; }

    [ObservableProperty]
    private PaneNode _first;

    [ObservableProperty]
    private PaneNode _second;

    /// <summary>첫째 칸이 차지하는 비율(0~1). 경계를 끌면 바뀐다.</summary>
    [ObservableProperty]
    private double _ratio = 0.5;

    public override IEnumerable<PaneGroup> Groups => First.Groups.Concat(Second.Groups);

    // 경계를 끌어 비율이 바뀌면 적어 두게 알린다(칸은 창을 모르므로 아래의 아무 탭 묶음을 거쳐 알린다).
    partial void OnRatioChanged(double value) => Groups.FirstOrDefault()?.Window.Workspace.NotifyLayoutChanged();

    partial void OnFirstChanged(PaneNode value) => value.Parent = this;

    partial void OnSecondChanged(PaneNode value) => value.Parent = this;

    /// <summary>자식 하나를 다른 칸으로 바꾼다(칸을 나누거나 접을 때).</summary>
    public void Replace(PaneNode child, PaneNode with)
    {
        if (ReferenceEquals(First, child)) First = with;
        else if (ReferenceEquals(Second, child)) Second = with;
    }

    /// <summary>이 자식의 짝(반대쪽 칸).</summary>
    public PaneNode Sibling(PaneNode child) => ReferenceEquals(First, child) ? Second : First;
}
