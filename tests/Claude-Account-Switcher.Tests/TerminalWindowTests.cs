using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using ClaudeAccountSwitcher.Controls;
using ClaudeAccountSwitcher.Localization;
using ClaudeAccountSwitcher.Models;
using ClaudeAccountSwitcher.Services;
using ClaudeAccountSwitcher.Services.Terminal;
using ClaudeAccountSwitcher.ViewModels;
using Xunit;

namespace ClaudeAccountSwitcher.Tests;

/// <summary>대화 창: 탭을 여닫는 사이에 다른 일이 끼어들 때, 계정이 바뀔 때, 명령 실행, 한도·확인 필요 알림.</summary>
[Collection("AppPaths")]
public class TerminalWindowTests
{
    private static LocalizationManager L => LocalizationManager.Instance;

    private static ClosedTab Closed(TabRig rig, string dir, Profile? p = null) => new(p ?? rig.P, rig.Dir(dir), Guid.NewGuid().ToString(), dir);

    private static void Transcript(TabRig rig, TerminalSession s, string command)
    {
        string path = Path.Combine(rig.Home.Root, Guid.NewGuid().ToString("N") + ".jsonl");
        File.WriteAllText(path, JsonSerializer.Serialize(new { type = "assistant", message = new { content = new[] { new { type = "text", text = $"```powershell\n{command}\n```" } } } }) + "\n");
        s.Status = new TerminalStatus(null, null, null, null, null, Guid.NewGuid().ToString(), path);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task A_reopened_tab_is_placed_even_when_its_pane_closed_meanwhile(bool paneCloses) => UiThread.Run(async () =>
    {
        using TabRig rig = new();
        var a = rig.Chat("a");
        var b = rig.Chat("b");
        Assert.True(rig.Workspace.Split(b, rig.Workspace.Find(a)!, SplitSide.Right));
        rig.Workspace.ReturnClosed(Closed(rig, "c"));
        bool? placed = null;
        rig.Terminals.Opened += s => { TabRig.NoStart(s); placed = rig.Workspace.Find(s) is not null; };
        var running = rig.Main.ReopenClosedCommand.ExecuteAsync(null);
        Assert.False(running.IsCompleted);
        if (paneCloses) rig.Terminals.Close(b);
        await running;
        Assert.True(placed);
    });

    [Fact]
    public Task A_tab_reopened_from_a_closed_window_goes_to_a_living_one() => UiThread.Run(async () =>
    {
        using TabRig rig = new();
        rig.Chat("a");
        var window = rig.Workspace.Detach(rig.Chat("b"))!;
        rig.Workspace.ReturnClosed(Closed(rig, "c"));
        TerminalWindowViewModel? shown = null;
        rig.Terminals.Opened += TabRig.NoStart;
        var running = window.ReopenClosedCommand.ExecuteAsync(null);
        rig.Workspace.ShowRequested += w => shown = w;
        rig.Workspace.CloseWindow(window);
        await running;
        Assert.Same(rig.Main, shown);
    });

    // 두 탭을 거의 동시에 연다: 준비가 먼저 끝난 쪽이 다른 쪽의 자리를 가져가거나 지우지 않는다.
    [Fact]
    public Task Two_tabs_opening_at_once_each_go_to_their_own_pane() => UiThread.Run(async () =>
    {
        using TabRig rig = new();
        var a = rig.Chat("a");
        var b = rig.Chat("b");
        Assert.True(rig.Workspace.Split(b, rig.Workspace.Find(a)!, SplitSide.Right));
        async Task<TerminalSession> OpenBeside(TerminalSession where, int ms)
        {
            var group = rig.Workspace.Find(where)!;
            rig.Workspace.PlaceNextIn(() => group);
            try { await Task.Delay(ms); return rig.Chat("new" + ms); }
            finally { rig.Workspace.ClearNextPlacement(); }
        }
        var slow = OpenBeside(a, 300);
        var fast = OpenBeside(b, 50);
        Assert.Same(rig.Workspace.Find(b), rig.Workspace.Find(await fast));
        Assert.Same(rig.Workspace.Find(a), rig.Workspace.Find(await slow));
    });

    [Fact]
    public void A_closed_tab_of_a_deleted_account_does_not_block_the_others()
    {
        using TabRig rig = new();
        var gone = rig.Account("B");
        rig.Workspace.ReturnClosed(Closed(rig, "mine"));
        rig.Workspace.ReturnClosed(Closed(rig, "theirs", gone));
        rig.Store.Data.Profiles.Remove(gone);
        Assert.Equal(rig.Dir("mine"), rig.Workspace.LastClosed?.WorkingDirectory);
        Assert.Same(rig.P, rig.Workspace.TakeClosed()?.Profile);
        Assert.Null(rig.Workspace.TakeClosed());
        rig.Store.Data.Profiles.Add(gone); // 계정 지우기를 되돌렸다
        Assert.Same(gone, rig.Workspace.TakeClosed()?.Profile);
    }

    [Theory]
    [InlineData(-1200, -100)] // 끝까지 간 경계를 더 끈다
    [InlineData(-300, 200)]
    public Task The_divider_is_drawn_where_the_layout_says(double first, double second) => UiThread.Run(() =>
    {
        using TabRig rig = new();
        PaneSplit split = new(Orientation.Horizontal, new PaneGroup(rig.Main), new PaneGroup(rig.Main));
        PaneSplitView view = new() { DataContext = split };
        void Layout() { view.InvalidateMeasure(); view.Measure(new Size(1600, 400)); view.Arrange(new Rect(0, 0, 1600, 400)); view.UpdateLayout(); }
        Layout();
        var splitter = view.Children.OfType<GridSplitter>().Single();
        foreach (double dx in new[] { first, second })
        {
            splitter.RaiseEvent(new DragStartedEventArgs(0, 0) { RoutedEvent = Thumb.DragStartedEvent });
            splitter.RaiseEvent(new DragDeltaEventArgs(dx, 0) { RoutedEvent = Thumb.DragDeltaEvent });
            Layout();
            splitter.RaiseEvent(new DragCompletedEventArgs(dx, 0, false) { RoutedEvent = Thumb.DragCompletedEvent });
            Layout();
            double shown = view.ColumnDefinitions[0].ActualWidth / (view.ColumnDefinitions[0].ActualWidth + view.ColumnDefinitions[2].ActualWidth);
            Assert.Equal(split.Ratio, shown, 2);
        }
        return Task.CompletedTask;
    });

    // A B C D 에서 B 를 C 뒤(다른 탭들 A C D 의 2 앞)에 놓는다. 끄는 사이 다른 탭이 닫혀도 같은 이웃 옆에 놓인다.
    [Theory]
    [InlineData("", "ACBD")]
    [InlineData("A", "CBD")]
    [InlineData("D", "ACB")]
    [InlineData("AD", "CB")]
    public void A_dragged_tab_lands_next_to_the_neighbour_it_was_dropped_at(string closed, string expected)
    {
        using TabRig rig = new();
        var tabs = "ABCD".ToDictionary(c => c, c => rig.Chat(c.ToString()));
        var group = rig.Workspace.Find(tabs['A'])!;
        List<TerminalSession> others = [tabs['A'], tabs['C'], tabs['D']];
        foreach (char c in closed) rig.Terminals.Close(tabs[c]);
        rig.Workspace.Move(tabs['B'], group, TabDrag.InsertAt(group.Tabs, others, 2));
        Assert.Equal(expected, string.Concat(group.Tabs.Select(s => Path.GetFileName(s.WorkingDirectory))));
    }

    // ---------------------------------------------------------------- 명령 실행

    private static async Task<TerminalSession> OfferCommand(TabRig rig, TerminalSession chat, string command)
    {
        rig.Main.SelectCommand.Execute(chat);
        Transcript(rig, chat, command);
        await UiThread.Until(() => rig.Main.CommandMenu.Any(m => m.Header.Contains(command)));
        return chat;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Running_a_command_says_where_it_runs_and_shows_that_tab(bool shellIsOpen) => UiThread.Run(async () =>
    {
        using TabRig rig = new();
        var chat = rig.Chat();
        TerminalSession? shell = null;
        if (shellIsOpen)
        {
            shell = rig.Open(TerminalKind.Shell);
            shell.ProgramTitle = Launcher.PromptTitle + "1";
            rig.Workspace.Detach(shell);
        }
        await OfferCommand(rig, chat, "Write-Output hi");
        List<TerminalWindowViewModel> shown = [];
        rig.Workspace.ShowRequested += shown.Add;
        rig.Terminals.Opened += TabRig.NoStart;
        rig.Main.CommandMenu[0].Command!.Execute(null);
        string asked = Assert.Single(rig.Script.Asked);
        var ran = Assert.Single(rig.Terminals.Sessions, s => s.Kind == TerminalKind.Shell);
        Assert.Equal(shell is null ? L.Tr("TermRunAsk", "Write-Output hi", chat.WorkingDirectory) : L.Tr("TermRunAskReuse", L.Tr("TermRunAdminNote", chat.WorkingDirectory) + "\n\nWrite-Output hi", shell.TabDetail), asked);
        Assert.Equal(L["TermRunAdmin"], rig.Script.OtherText);
        Assert.Contains(rig.Workspace.Find(ran)!.Window, shown);
    });

    [Fact]
    public Task The_command_button_never_shows_another_tabs_commands() => UiThread.Run(async () =>
    {
        using TabRig rig = new();
        var a = await OfferCommand(rig, rig.Chat("a"), "Write-Output FROM-A");
        var b = rig.Chat("b");
        Transcript(rig, b, "Write-Output FROM-B");
        rig.Main.SelectCommand.Execute(a);
        await UiThread.Until(() => rig.Main.CommandMenu.Any(m => m.Header.Contains("FROM-A")));
        rig.Main.SelectCommand.Execute(b);
        Assert.DoesNotContain(rig.Main.CommandMenu, m => m.Header.Contains("FROM-A"));
        await UiThread.Until(() => rig.Main.CommandMenu.Any(m => m.Header.Contains("FROM-B")));
    });

    // ---------------------------------------------------------------- 다시 시작

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Restarting_asks_when_claude_started_working_while_preparing(bool startsWorking) => UiThread.Run(async () =>
    {
        using TabRig rig = new();
        var s = rig.Chat();
        rig.Script.Answer = _ => false; // [계속 두기]
        s.Status = new TerminalStatus(null, null, null, null, null, Guid.NewGuid().ToString());
        rig.Terminals.Opened += TabRig.NoStart;
        var running = rig.Main.RestartCommand.ExecuteAsync(s);
        if (startsWorking) s.IsBusy = true;
        await running;
        Assert.Equal(startsWorking ? [L["TermRestartBusy"]] : [], rig.Script.Asked);
        Assert.Equal(startsWorking, rig.Terminals.Sessions.Contains(s));
    });

    [Fact]
    public Task A_name_typed_while_the_tab_restarts_is_kept() => UiThread.Run(async () =>
    {
        using TabRig rig = new();
        var s = rig.Chat();
        rig.Script.Input = () =>
        {
            rig.Workspace.Replace(s, s.Command, new RememberedTab { ProfileId = rig.P.Id, WorkingDirectory = s.WorkingDirectory });
            return "내 이름";
        };
        rig.Main.RenameCommand.Execute(s);
        Assert.Equal("내 이름", Assert.Single(rig.Terminals.Sessions).CustomName);

        // 준비하는 사이에 바꾼 이름도 이어받는다
        var named = rig.Terminals.Sessions[0];
        named.CustomName = "둘째 이름";
        Assert.Equal("둘째 이름", rig.Workspace.Replace(named, named.Command, new RememberedTab { ProfileId = rig.P.Id, WorkingDirectory = named.WorkingDirectory, Name = "내 이름" }).CustomName);
        await UiThread.Settle();
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Loading_new_servers_says_nothing_when_the_tab_is_closed_meanwhile(bool closes) => UiThread.Run(async () =>
    {
        using TabRig rig = new();
        var s = rig.Chat();
        rig.Main.SelectCommand.Execute(s);
        var running = (Task)typeof(TerminalWindowViewModel).GetMethods(BindingFlags.Instance | BindingFlags.NonPublic)
            .Single(m => m.Name == "ReloadMcp").Invoke(rig.Main, null)!;
        Assert.False(running.IsCompleted);
        if (closes) rig.Terminals.Close(s);
        rig.Script.Answer = _ => false;
        await running;
        await UiThread.Settle();
        Assert.Equal(closes, rig.Script.Asked.Count == 0);
    });

    // ---------------------------------------------------------------- 계정이 바뀔 때

    [Fact]
    public Task Renaming_an_account_reaches_its_tabs_and_the_small_window() => UiThread.Run(() =>
    {
        using TabRig rig = new();
        var s = rig.Chat();
        StatusPillViewModel pill = new(rig.Terminals);
        Assert.StartsWith("A", pill.Detail);
        List<string?> changed = [];
        s.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        rig.P.Name = "새 이름";
        rig.Workspace.RefreshAccounts();
        Assert.Equal("새 이름", s.AccountName);
        Assert.Contains(nameof(TerminalSession.AccountName), changed);
        Assert.StartsWith("새 이름", pill.Detail);
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task An_expired_login_is_shown_instead_of_the_old_limit(bool expired) => UiThread.Run(() =>
    {
        using TabRig rig = new();
        rig.Main.SelectCommand.Execute(rig.Chat());
        rig.P.LastUsage = new SessionUsage(new UsageWindow(40, DateTimeOffset.Now.AddHours(2)), new UsageWindow(60, DateTimeOffset.Now.AddDays(2)), []);
        rig.P.NeedsRelogin = expired;
        rig.Workspace.RefreshAccounts();
        Assert.Equal(expired ? L["StatusExpired"] : null, rig.Main.UsageNote);
        Assert.Equal(expired, rig.Main.PrimaryUsage is null);
        return Task.CompletedTask;
    });

    // 폴더에 정해 둔 계정으로 열기로 했으면 그 계정으로 열리고, 물음은 한 번만 나온다.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task Opening_a_folder_of_another_account_asks_once(bool useBound) => UiThread.Run(async () =>
    {
        using TabRig rig = new();
        var bound = rig.Account("B");
        FolderAccounts.Set(rig.Store.Data, rig.Dir("shop"), bound.Id);
        rig.Script.Answer = _ => useBound;
        rig.Terminals.Opened += TabRig.NoStart;
        ClaudeCliService cli = new(rig.Dialogs, rig.Store);
        MainViewModel main = new(rig.Store, rig.Dialogs, rig.Usage, new SessionStore(), rig.Launch, cli, new UpdateCoordinator(rig.Store, rig.Dialogs, rig.Terminals), rig.Terminals);
        await main.LaunchInFolderAsync(rig.P, rig.Dir("shop"));
        Assert.Equal([L.Tr("FolderAccountAsk", "B", rig.Dir("shop"))], rig.Script.Asked);
        Assert.Same(useBound ? bound : rig.P, Assert.Single(rig.Terminals.Sessions).Profile);
    });

    // 탭으로 열기를 꺼도 열려 있는 탭에는 탭 설정이 듣는다 — 그 스위치들을 끌 수 있어야 한다.
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, true)]
    public Task Tab_settings_can_be_changed_while_a_tab_is_open(bool opensInApp, bool tabIsOpen, bool expected) => UiThread.Run(() =>
    {
        using TabRig rig = new();
        if (tabIsOpen) rig.Chat();
        rig.Store.Data.OpenInApp = opensInApp;
        SettingsViewModel settings = new(rig.Store, new UpdateCoordinator(rig.Store, rig.Dialogs, rig.Terminals), rig.Dialogs, new ClaudeCliService(rig.Dialogs, rig.Store),
            rig.Launch, rig.Terminals, new ApprovalService(rig.Terminals));
        Assert.Equal(expected, settings.CanSetTabs);
        return Task.CompletedTask;
    });

    // ---------------------------------------------------------------- 알림

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task A_finished_mark_stays_until_the_tab_is_really_seen(bool watching) => UiThread.Run(() =>
    {
        using TabRig rig = new();
        rig.Terminals.Watching = s => watching && s.IsActive;
        var chat = rig.Chat();
        var login = rig.Open(TerminalKind.Login);
        chat.HasUnread = true;
        rig.Terminals.Close(login); // 로그인이 끝나 스스로 닫혔다 — 옆 탭이 앞에 온다
        Assert.True(chat.IsActive);
        Assert.Equal(!watching, chat.HasUnread);
        return Task.CompletedTask;
    });

    private static void Hook(TerminalSession s)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(s.StatusFile)!);
        File.AppendAllText(AttentionHooks.EventsFile(s.StatusFile), "PermissionRequest\tBash\t\n");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_question_answered_before_the_app_read_it_is_not_waiting(bool answered)
    {
        using TabRig rig = new();
        var tab = rig.Open(TerminalKind.Chat, hooks: true);
        if (!answered) tab.NoteUserAction(); // 물음이 뜨기 전에 친 Enter
        Thread.Sleep(60);
        Hook(tab);
        Thread.Sleep(60);
        if (answered) tab.NoteUserAction();
        rig.Terminals.ReadNow();
        Assert.Equal(!answered, tab.NeedsAttention);
    }

    private int _stamp;

    // used 가 null 이면 그 한도를 뺀 상태(풀린 뒤의 claude 가 그렇게 알린다)
    private void Limits(TabRig rig, string file, int? session, DateTimeOffset sessionReset, int weekly = 40, DateTimeOffset? weeklyReset = null)
    {
        static string Window(int used, DateTimeOffset at) => $"{{\"used_percentage\":{used},\"resets_at\":{at.ToUnixTimeSeconds()}}}";
        string five = session is { } used ? $"\"five_hour\":{Window(used, sessionReset)}," : "";
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, $"{{\"rate_limits\":{{{five}\"seven_day\":{Window(weekly, weeklyReset ?? DateTimeOffset.Now.AddDays(3))}}}}}");
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddSeconds(++_stamp));
        rig.Terminals.ReadNow();
    }

    private static List<string> Listen(TabRig rig)
    {
        List<string> heard = [];
        rig.Terminals.LimitReached += _ => heard.Add("reached");
        rig.Terminals.LimitReset += _ => heard.Add("reset");
        return heard;
    }

    [Theory]
    [InlineData("tick first")]
    [InlineData("claude first")]     // claude 가 그 한도를 뺀 상태를 먼저 알린다
    [InlineData("old limit again")]  // 풀린 뒤에도 쉬던 claude 가 예전 한도를 다시 알린다
    [InlineData("weekly runs out")]  // 5시간은 풀려도 주간을 다 썼다
    public void The_end_of_a_limit_is_announced_once_and_only_when_it_is_over(string how)
    {
        using TabRig rig = new();
        var heard = Listen(rig);
        var tab = rig.Open(TerminalKind.Chat);
        var soon = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.Now.ToUnixTimeSeconds() + 2);
        Limits(rig, tab.StatusFile, 100, soon);
        if (how == "weekly runs out") Limits(rig, tab.StatusFile, 100, soon, 100);
        Assert.Equal(["reached"], heard);
        Thread.Sleep(2300);
        if (how == "claude first") Limits(rig, tab.StatusFile, null, soon);
        rig.Terminals.ReadNow();
        if (how == "old limit again") for (int i = 0; i < 3; i++) Limits(rig, tab.StatusFile, 100, soon);
        Assert.Equal(how == "weekly runs out" ? ["reached"] : ["reached", "reset"], heard);
    }

    [Fact]
    public void A_limit_that_ended_long_ago_is_not_announced()
    {
        using TabRig rig = new();
        var heard = Listen(rig);
        var tab = rig.Open(TerminalKind.Chat);
        Limits(rig, tab.StatusFile, 100, DateTimeOffset.Now.AddHours(-20));
        rig.Terminals.ReadNow();
        Assert.Empty(heard);
    }
}
