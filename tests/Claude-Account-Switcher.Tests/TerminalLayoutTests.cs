using System.IO;
using System.Windows.Controls;
using ClaudeAccountSwitcher.Models;
using ClaudeAccountSwitcher.Services;
using ClaudeAccountSwitcher.Services.Terminal;
using ClaudeAccountSwitcher.ViewModels;
using Xunit;

namespace ClaudeAccountSwitcher.Tests;

/// <summary>
/// 대화 창의 배치(칸 나누기 · 탭 옮기기 · 떼어 내기 · 빈 칸 접기). 화면 없이 모델만 본다 — 탭은 만들기만 하고 프로그램은 띄우지 않는다
/// (메시지 루프가 없어 가상 콘솔을 띄우는 타이머가 돌지 않는다).
/// </summary>
[Collection("AppPaths")]
public class TerminalLayoutTests : IDisposable
{
    private readonly FakeHome _home = new();
    private readonly TerminalService _terminals = new();
    private readonly TerminalWorkspace _workspace;

    public TerminalLayoutTests()
    {
        // 배치는 탭 서비스만 쓴다. 나머지(실행·대화 상자·사용량)는 창의 명령이 쓰는 것이라 여기서는 필요 없다.
        _workspace = new TerminalWorkspace(_terminals, null!, null!, null!, null!, null!);
    }

    public void Dispose()
    {
        _terminals.Dispose();
        _home.Dispose();
    }

    private TerminalSession Open(string name = "계정") =>
        _terminals.Open(new Profile { Name = name }, new ShellCommand("cmd.exe", "/D /C exit", Path.GetTempPath(), null), TerminalKind.Chat);

    private TerminalWindowViewModel Main => _workspace.Main;

    [Fact]
    public void New_tabs_open_in_the_active_pane_and_the_newest_is_shown()
    {
        var a = Open();
        var b = Open();

        var group = Assert.IsType<PaneGroup>(Main.Root);
        Assert.Equal([a, b], group.Tabs);
        Assert.Same(b, group.Selected);
        Assert.True(b.IsSelected && b.IsActive);
        Assert.False(a.IsSelected || a.IsActive);
        Assert.Same(b, Main.Selected);
    }

    [Fact]
    public void Closed_tabs_with_a_chat_are_remembered_newest_first_so_they_can_be_reopened()
    {
        var a = Open("A");
        var b = Open("B");
        var untouched = Open("C"); // claude 가 대화 ID 를 알려 주기 전에 닫힌 탭 — 되살릴 것이 없다
        a.Status = new TerminalStatus(null, null, null, null, null, "session-a");
        b.Status = new TerminalStatus(null, null, null, null, null, "session-b");
        string folder = a.WorkingDirectory;

        _terminals.Close(untouched);
        Assert.Null(_workspace.LastClosed);

        _terminals.Close(a);
        _terminals.Close(b);
        Assert.Equal("session-b", _workspace.LastClosed!.SessionId);

        var first = _workspace.TakeClosed()!;
        Assert.Equal(("B", "session-b"), (first.Profile.Name, first.SessionId));
        var second = _workspace.TakeClosed()!;
        Assert.Equal(("A", "session-a", folder), (second.Profile.Name, second.SessionId, second.WorkingDirectory));
        Assert.Null(_workspace.TakeClosed());

        _workspace.ReturnClosed(second); // 다시 여는 도중에 그만두면 되돌려 놓는다
        Assert.Same(second, _workspace.LastClosed);
    }

    [Fact]
    public void Zooming_shows_one_pane_without_changing_the_layout_and_ends_when_another_pane_is_used()
    {
        var a = Open();
        var b = Open();
        var c = Open();
        _workspace.Split(b, _workspace.Find(a)!, SplitSide.Right);
        _workspace.Split(c, _workspace.Find(b)!, SplitSide.Bottom);
        var root = Main.Root;
        var right = _workspace.Find(b)!;

        Main.ToggleZoomCommand.Execute(b);
        Assert.Same(right, Main.View);          // 창에는 그 칸만
        Assert.True(right.IsZoomed);
        Assert.Same(root, Main.Root);           // 배치는 그대로
        Assert.Same(right, Main.ActiveGroup);

        Main.ToggleZoomCommand.Execute(null);   // 다시 누르면 돌아온다
        Assert.Same(root, Main.View);
        Assert.False(right.IsZoomed);

        // 다른 칸을 쓰게 되면(새 탭이 다른 칸에 열림 등) 그 칸이 보여야 하므로 풀린다.
        Main.ToggleZoomCommand.Execute(b);
        _workspace.Activate(_workspace.Find(a)!);
        Assert.Same(root, Main.View);

        // 칸이 하나만 남으면 크게 볼 것이 없다.
        Main.ToggleZoomCommand.Execute(a);
        _terminals.Close(b);
        _terminals.Close(c);
        Assert.Null(Main.Zoomed);
        Assert.IsType<PaneGroup>(Main.View);
        Main.ToggleZoomCommand.Execute(a);
        Assert.Null(Main.Zoomed);
    }

    [Fact]
    public void Equalizing_gives_panes_split_the_same_way_the_same_share()
    {
        var a = Open();
        var b = Open();
        var c = Open();
        var d = Open();
        // 왼쪽 | 가운데 | 오른쪽(위·아래)
        _workspace.Split(b, _workspace.Find(a)!, SplitSide.Right);
        _workspace.Split(c, _workspace.Find(b)!, SplitSide.Right);
        _workspace.Split(d, _workspace.Find(c)!, SplitSide.Bottom);
        var outer = Assert.IsType<PaneSplit>(Main.Root);
        var inner = Assert.IsType<PaneSplit>(outer.Second);
        var stacked = Assert.IsType<PaneSplit>(inner.Second);
        (outer.Ratio, inner.Ratio, stacked.Ratio) = (0.8, 0.2, 0.7);

        Main.EqualizePanesCommand.Execute(null);

        Assert.Equal(1.0 / 3, outer.Ratio, 3);  // 세로로 나눈 세 칸이 1/3 씩
        Assert.Equal(0.5, inner.Ratio, 3);
        Assert.Equal(0.5, stacked.Ratio, 3);    // 위·아래는 반반
    }

    [Fact]
    public void Splitting_moves_a_tab_into_a_new_pane_on_the_chosen_side()
    {
        var a = Open();
        var b = Open();
        var left = _workspace.Find(a)!;

        Assert.True(_workspace.Split(b, left, SplitSide.Right));

        var split = Assert.IsType<PaneSplit>(Main.Root);
        Assert.Equal(Orientation.Horizontal, split.Orientation);
        Assert.Same(left, split.First);
        var right = Assert.IsType<PaneGroup>(split.Second);
        Assert.Equal([b], right.Tabs);
        Assert.Equal([a], left.Tabs);
        Assert.Same(right, Main.ActiveGroup);
        // 칸마다 보이는 탭이 하나씩 있고, 창에서 쓰는 탭은 하나뿐이다
        Assert.True(a.IsSelected && !a.IsActive);
        Assert.True(b.IsSelected && b.IsActive);

        // 위·왼쪽으로 나누면 새 칸이 앞에 온다
        var c = Open();
        Assert.True(_workspace.Split(c, left, SplitSide.Top));
        var inner = Assert.IsType<PaneSplit>(Assert.IsType<PaneSplit>(Main.Root).First);
        Assert.Equal(Orientation.Vertical, inner.Orientation);
        Assert.Equal([c], Assert.IsType<PaneGroup>(inner.First).Tabs);
        Assert.Same(left, inner.Second);
        Assert.Equal(3, Main.Root.Groups.Count());
    }

    [Fact]
    public void Splitting_a_panes_only_tab_beside_itself_does_nothing()
    {
        var a = Open();
        var group = _workspace.Find(a)!;

        Assert.False(_workspace.Split(a, group, SplitSide.Right));
        Assert.Same(group, Main.Root);
    }

    [Fact]
    public void An_emptied_pane_disappears_and_its_neighbour_takes_the_space()
    {
        var a = Open();
        var b = Open();
        var left = _workspace.Find(a)!;
        _workspace.Split(b, left, SplitSide.Right);
        var right = _workspace.Find(b)!;

        // 오른쪽 칸의 하나뿐인 탭을 왼쪽 칸으로 옮기면 오른쪽 칸이 접힌다
        _workspace.Move(b, left, 0);

        Assert.Same(left, Main.Root);
        Assert.Null(left.Parent);
        Assert.Equal([b, a], left.Tabs);
        Assert.Same(left, Main.ActiveGroup);
        Assert.Empty(right.Tabs);
    }

    [Fact]
    public void Closing_the_last_tab_of_a_pane_collapses_it_and_moves_on_to_the_neighbour()
    {
        var a = Open();
        var b = Open();
        var c = Open();
        var first = _workspace.Find(a)!;
        _workspace.Split(b, first, SplitSide.Right);
        _workspace.Split(c, _workspace.Find(b)!, SplitSide.Bottom);
        Assert.Equal(3, Main.Root.Groups.Count());

        _terminals.Close(c); // 쓰던 칸(오른쪽 아래)이 닫힌다

        var split = Assert.IsType<PaneSplit>(Main.Root);
        Assert.Equal(2, split.Groups.Count());
        Assert.Same(_workspace.Find(b), Main.ActiveGroup);
        Assert.True(b.IsActive);

        _terminals.Close(b);
        _terminals.Close(a);

        // 대화 창은 비어도 남는다(숨길지는 창이 정한다)
        var root = Assert.IsType<PaneGroup>(Main.Root);
        Assert.Empty(root.Tabs);
        Assert.False(Main.HasSessions);
        Assert.Single(_workspace.Windows);
    }

    [Fact]
    public void Reordering_within_a_strip_puts_the_tab_at_the_drop_position()
    {
        var a = Open();
        var b = Open();
        var c = Open();
        var group = _workspace.Find(a)!;

        _workspace.Move(a, group, 3); // 맨 뒤로
        Assert.Equal([b, c, a], group.Tabs);

        _workspace.Move(a, group, 0); // 맨 앞으로
        Assert.Equal([a, b, c], group.Tabs);

        _workspace.Move(b, group, 1); // 제자리
        Assert.Equal([a, b, c], group.Tabs);
    }

    [Fact]
    public void Detaching_makes_a_window_and_closing_it_returns_the_tabs()
    {
        var a = Open();
        var b = Open();
        List<TerminalWindowViewModel> added = [], removed = [];
        _workspace.WindowAdded += (window, _) => added.Add(window);
        _workspace.WindowRemoved += removed.Add;

        var detached = _workspace.Detach(b)!;

        Assert.False(detached.IsMain);
        Assert.Equal([detached], added);
        Assert.Equal(2, _workspace.Windows.Count);
        Assert.Equal([b], detached.ActiveGroup.Tabs);
        Assert.Equal([a], Main.ActiveGroup.Tabs);
        Assert.True(a.IsActive && b.IsActive); // 창마다 쓰는 탭이 하나씩

        // 이미 그 탭 하나뿐인 떼어 낸 창이면 새로 만들지 않는다
        Assert.Same(detached, _workspace.Detach(b));
        Assert.Single(added);

        // 새 탭은 마지막으로 쓴 창(떼어 낸 창)에 열린다
        var c = Open();
        Assert.Equal([b, c], detached.ActiveGroup.Tabs);

        _workspace.CloseWindow(detached);

        Assert.Equal([detached], removed);
        Assert.Single(_workspace.Windows);
        Assert.Equal([a, b, c], Main.ActiveGroup.Tabs);
        Assert.Equal(3, _terminals.Sessions.Count); // 대화는 끝나지 않았다
    }

    [Fact]
    public void A_detached_window_closes_itself_when_its_last_tab_leaves()
    {
        var a = Open();
        var b = Open();
        var detached = _workspace.Detach(b)!;
        List<TerminalWindowViewModel> removed = [];
        _workspace.WindowRemoved += removed.Add;

        _workspace.Move(b, Main.ActiveGroup); // 대화 창의 칸으로 끌어다 놓기

        Assert.Equal([detached], removed);
        Assert.Single(_workspace.Windows);
        Assert.Equal([a, b], Main.ActiveGroup.Tabs);
    }

    [Fact]
    public void A_saved_layout_puts_tabs_back_into_their_panes_and_windows()
    {
        var a = Open();
        var b = Open();
        var c = Open();
        var d = Open();
        // 대화 창: [a] | ([b] 위, [c] 아래),  떼어 낸 창: [d]
        _workspace.Split(b, _workspace.Find(a)!, SplitSide.Right);
        _workspace.Split(c, _workspace.Find(b)!, SplitSide.Bottom);
        ((PaneSplit)Main.Root).Ratio = 0.3;
        _workspace.Detach(d);
        var saved = _workspace.CaptureLayout();
        string before = System.Text.Json.JsonSerializer.Serialize(saved);

        // 앱을 다시 켰다: 탭들은 그대로 돌고 있고(같은 탭 서비스), 배치는 처음부터 다시 만들어진다.
        TerminalWorkspace restarted = new(_terminals, null!, null!, null!, null!, null!);
        Assert.Equal(4, Assert.IsType<PaneGroup>(restarted.Main.Root).Tabs.Count);
        List<TerminalWindowViewModel> shown = [];
        restarted.WindowAdded += (window, _) => shown.Add(window);

        restarted.ApplyLayout(saved);

        Assert.Equal(before, System.Text.Json.JsonSerializer.Serialize(restarted.CaptureLayout()));
        var root = Assert.IsType<PaneSplit>(restarted.Main.Root);
        Assert.Equal(0.3, root.Ratio);
        Assert.Equal([a], Assert.IsType<PaneGroup>(root.First).Tabs);
        Assert.Equal(2, restarted.Windows.Count);
        Assert.Empty(shown); // 되돌려 놓는 동안에는 창을 띄우지 않는다
    }

    [Fact]
    public void A_detached_window_comes_back_where_it_was()
    {
        Open();
        var b = Open();
        var detached = _workspace.Detach(b)!;
        Assert.Null(_workspace.CaptureLayout()[1].Window); // 아직 화면에 놓인 적이 없다
        (detached.WindowPlacement.Left, detached.WindowPlacement.Top, detached.WindowPlacement.Width, detached.WindowPlacement.Height) = (2100, 80, 800, 500);
        string saved = System.Text.Json.JsonSerializer.Serialize(_workspace.CaptureLayout()); // 파일을 거친 것과 같게

        TerminalWorkspace restarted = new(_terminals, null!, null!, null!, null!, null!);
        restarted.ApplyLayout(System.Text.Json.JsonSerializer.Deserialize<List<PaneLayout>>(saved)!);

        var window = Assert.Single(restarted.Windows, w => !w.IsMain);
        Assert.Equal((2100d, 80d, 800d, 500d), (window.WindowPlacement.Left, window.WindowPlacement.Top, window.WindowPlacement.Width, window.WindowPlacement.Height));
        Assert.Equal(saved, System.Text.Json.JsonSerializer.Serialize(restarted.CaptureLayout())); // 창을 열지 않아도 잊지 않는다
    }

    [Fact]
    public void Number_keys_go_to_that_tab_and_nine_to_the_last()
    {
        var a = Open();
        var b = Open();
        var c = Open();

        Main.GoToTabCommand.Execute("1");
        Assert.Same(a, Main.Selected);
        Main.GoToTabCommand.Execute("2");
        Assert.Same(b, Main.Selected);
        Main.GoToTabCommand.Execute("7"); // 그런 탭은 없다
        Assert.Same(b, Main.Selected);
        Main.GoToTabCommand.Execute("9");
        Assert.Same(c, Main.Selected);
    }

    [Fact]
    public void Work_that_ends_while_the_window_is_hidden_is_marked_even_on_the_selected_tab()
    {
        bool windowInFront = false;
        _terminals.Watching = s => s.IsActive && windowInFront;
        var tab = Open();
        Assert.True(tab.IsActive);

        tab.Program = new ProgramStatus(ProgramState.Working, null, null);
        tab.Program = new ProgramStatus(ProgramState.Done, null, null);
        Assert.True(tab.HasUnread); // 대화 창을 닫아 둔 사이에 끝났다 — 작은 창이 "끝났어요"라고 해야 한다

        tab.MarkSeen();
        windowInFront = true;
        tab.Program = new ProgramStatus(ProgramState.Working, null, null);
        tab.Program = new ProgramStatus(ProgramState.Done, null, null);
        Assert.False(tab.HasUnread); // 보고 있었다
    }

    [Fact]
    public void Restoring_a_layout_skips_tabs_that_ended_meanwhile()
    {
        var a = Open();
        var b = Open();
        var c = Open();
        _workspace.Split(b, _workspace.Find(a)!, SplitSide.Right);
        _workspace.Split(c, _workspace.Find(b)!, SplitSide.Bottom);
        var saved = _workspace.CaptureLayout();

        _terminals.Close(b); // 앱이 꺼져 있는 사이 끝난 탭
        TerminalWorkspace restarted = new(_terminals, null!, null!, null!, null!, null!);
        restarted.ApplyLayout(saved);

        // b 의 칸은 접히고 a | c 만 남는다
        var root = Assert.IsType<PaneSplit>(restarted.Main.Root);
        Assert.Equal([a], Assert.IsType<PaneGroup>(root.First).Tabs);
        Assert.Equal([c], Assert.IsType<PaneGroup>(root.Second).Tabs);

        // 적어 둔 것이 없어도(처음 쓰는 경우) 탭은 대화 창에 그대로 있다
        TerminalWorkspace fresh = new(_terminals, null!, null!, null!, null!, null!);
        fresh.ApplyLayout([]);
        Assert.Equal([a, c], Assert.IsType<PaneGroup>(fresh.Main.Root).Tabs);
    }

    [Fact]
    public void The_next_tab_can_be_directed_into_a_new_pane()
    {
        var a = Open();
        var group = _workspace.Find(a)!;

        // "오른쪽에 새 탭": 칸은 탭이 실제로 열리는 순간에 만든다
        _workspace.PlaceNextIn(() => _workspace.AddGroupBeside(group, SplitSide.Right));
        Assert.IsType<PaneGroup>(Main.Root); // 아직 나뉘지 않았다
        var b = Open();

        var split = Assert.IsType<PaneSplit>(Main.Root);
        Assert.Equal([b], Assert.IsType<PaneGroup>(split.Second).Tabs);

        // 한 번만 적용된다
        var c = Open();
        Assert.Same(_workspace.Find(b), _workspace.Find(c));
    }
}
