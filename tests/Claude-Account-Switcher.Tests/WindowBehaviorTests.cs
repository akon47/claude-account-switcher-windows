using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using ClaudeAccountSwitcher.Behaviors;
using ClaudeAccountSwitcher.Controls;
using ClaudeAccountSwitcher.Localization;
using ClaudeAccountSwitcher.Models;
using ClaudeAccountSwitcher.Services;
using ClaudeAccountSwitcher.Services.Terminal;
using ClaudeAccountSwitcher.ViewModels;
using ClaudeAccountSwitcher.Views;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ClaudeAccountSwitcher.Tests;

/// <summary>진짜 창을 (보이지 않는 데스크톱에) 띄워 보는 시험: 화면보다 큰 내용, 자리 기억, 다이얼로그의 주인, 끝낼 때.</summary>
[Collection("AppPaths")]
public class WindowBehaviorTests
{
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

    private static Rect Work => SystemParameters.WorkArea;

    private static Rect Bounds(Window w) => new(w.Left, w.Top, w.ActualWidth, w.ActualHeight);

    // ---------------------------------------------------------------- 권한 확인 창

    private static (ApprovalWindow Window, ApprovalService Service) ShowApprovals(TabRig rig, params string[] commands)
    {
        ApprovalService service = new(rig.Terminals) { Enabled = true, ShouldShow = _ => true };
        foreach (string command in commands) Ask(rig, command);
        ApprovalWindow window = new() { DataContext = new ApprovalViewModel(service) };
        window.Show();
        return (window, service);
    }

    private static void Ask(TabRig rig, string command)
    {
        var s = rig.Open(TerminalKind.Chat, hooks: true);
        string id = Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(Path.GetDirectoryName(s.StatusFile)!);
        File.WriteAllText(AttentionHooks.AskFile(s.StatusFile, id), JsonSerializer.Serialize(new { tool_name = "Bash", tool_input = new { command } }));
        File.AppendAllText(AttentionHooks.EventsFile(s.StatusFile), $"PermissionRequest\tBash\t{id}\n");
        rig.Terminals.ReadNow();
    }

    private static Button Allow(ApprovalWindow w, ApprovalRequest r) => UiThread.All<Button>(w).Single(b =>
        ReferenceEquals(b.CommandParameter, r) && ReferenceEquals(b.Command, ((ApprovalViewModel)w.DataContext).AllowCommand));

    // 카드가 늘거나 줄면 버튼들의 자리가 밀린다 — 같은 자리를 이어 눌러 다른 요청을 허용하지 않게 남은 것도 잠깐 잠긴다.
    [Fact]
    public Task Cards_that_moved_cannot_be_pressed_right_away() => UiThread.Run(async () =>
    {
        using TabRig rig = new();
        var (window, service) = ShowApprovals(rig, "git status", "npm test");
        try
        {
            await UiThread.Settle();
            var (first, second) = (service.Requests[0], service.Requests[1]);
            await UiThread.Until(() => Allow(window, first).IsEnabled && Allow(window, second).IsEnabled);
            Allow(window, second).Command.Execute(second); // 잠긴 때를 놓치지 않게 버튼의 명령을 곧바로 부른다
            Assert.Equal([first], service.Requests);
            Assert.False(first.CanAnswer);
            Assert.False(Allow(window, first).IsEnabled);
            await UiThread.Until(() => Allow(window, first).IsEnabled);
            Ask(rig, "dotnet test");
            Assert.False(first.CanAnswer);
            await UiThread.Until(() => first.CanAnswer);
        }
        finally { window.Close(); }
    });

    // claude 가 같은 물음에 훅을 두 번 부를 때가 있다 — 똑같은 카드가 둘 떴다. 카드는 하나고 답은 두 훅 모두에 간다.
    [Theory]
    [InlineData(true, "allow")]
    [InlineData(false, "deny")]
    [InlineData(null, "pass")]
    public Task The_same_question_asked_twice_is_one_card(bool? allow, string expected) => UiThread.Run(async () =>
    {
        using TabRig rig = new();
        ApprovalService service = new(rig.Terminals) { Enabled = true, ShouldShow = _ => true };
        var s = rig.Open(TerminalKind.Chat, hooks: true);
        Directory.CreateDirectory(Path.GetDirectoryName(s.StatusFile)!);
        string Request(string agent, string command)
        {
            string id = Guid.NewGuid().ToString("N");
            File.WriteAllText(AttentionHooks.AskFile(s.StatusFile, id), JsonSerializer.Serialize(new { agent_id = agent, tool_name = "Bash", tool_input = new { command } }));
            File.AppendAllText(AttentionHooks.EventsFile(s.StatusFile), $"PermissionRequest\tBash\t{id}\n");
            rig.Terminals.ReadNow();
            return id;
        }
        string Answer(string id) => File.ReadAllText(AttentionHooks.AnswerFile(s.StatusFile, id));

        string first = Request("a", "rm -rf x"), again = Request("a", "rm -rf x");
        var card = Assert.Single(service.Requests);
        string otherAgent = Request("b", "rm -rf x"), otherCommand = Request("a", "rm -rf y"); // 다른 물음은 따로 묻는다
        Assert.Equal(3, service.Requests.Count);

        await UiThread.Until(() => card.CanAnswer);
        if (allow is { } answer) service.Answer(card, answer);
        else service.Dismiss(card);
        Assert.Equal([expected, expected], [Answer(first), Answer(again)]);
        Assert.Equal(2, service.Requests.Count);
        Assert.False(File.Exists(AttentionHooks.AnswerFile(s.StatusFile, otherAgent)) || File.Exists(AttentionHooks.AnswerFile(s.StatusFile, otherCommand)));
    });

    [Theory]
    [InlineData(1, false)]
    [InlineData(8, false)]
    [InlineData(8, true)] // 같은 구석에 작은 창이 떠 있다
    public Task Every_request_can_be_reached_however_many_there_are(int count, bool pill) => UiThread.Run(async () =>
    {
        using TabRig rig = new();
        Rect small = new(Work.Right - 300, Work.Bottom - 60, 280, 44);
        CornerPopupBehavior.Occupied = pill ? () => small : null;
        string text = "git commit -m \"" + string.Join("\n", Enumerable.Range(1, 14).Select(i => $"line {i}")) + "\"";
        var (window, service) = ShowApprovals(rig, [.. Enumerable.Repeat(text, count)]);
        try
        {
            await UiThread.Settle();
            await UiThread.Settle();
            Assert.True(window.Top >= Work.Top && window.Top + window.ActualHeight <= Work.Bottom, $"{Bounds(window)} / {Work}");
            if (pill) Assert.False(Bounds(window).IntersectsWith(small));
            foreach (var request in service.Requests)
            {
                var button = Allow(window, request);
                button.BringIntoView();
                await UiThread.Settle();
                double y = button.TranslatePoint(new Point(0, button.ActualHeight / 2), window).Y;
                Assert.InRange(y, 0, window.ActualHeight);
            }
        }
        finally { window.Close(); CornerPopupBehavior.Occupied = null; }
    });

    // ---------------------------------------------------------------- 다이얼로그

    /// <summary>모달 다이얼로그가 떠 있는 동안 할 일. 끝나면 반드시 닫는다. 돌려준 Task 를 기다려야 그 안의 실패가 시험에 온다.</summary>
    private static Task During<T>(Func<T, Task> act) where T : Window
    {
        TaskCompletionSource done = new();
        DispatcherTimer t = new() { Interval = TimeSpan.FromMilliseconds(50) };
        t.Tick += async (_, _) =>
        {
            if (Application.Current.Windows.OfType<T>().FirstOrDefault(w => w.IsVisible) is not { } w) return;
            t.Stop();
            try { await act(w); done.SetResult(); }
            catch (Exception ex) { done.SetException(ex); }
            finally { if (w.IsVisible) w.Close(); }
        };
        t.Start();
        return done.Task;
    }

    [Theory]
    [InlineData(3)]
    [InlineData(300)]
    public Task The_buttons_of_a_long_question_stay_on_the_screen(int lines) => UiThread.Run(async () =>
    {
        double height = 0, bottom = 0, scrolled = -1;
        var looked = During<MessageDialog>(async w =>
        {
            await UiThread.Settle();
            var ok = UiThread.All<Button>(w).Single(b => Equals(b.Content, "실행"));
            height = w.ActualHeight;
            bottom = ok.TransformToAncestor(w).Transform(new Point(0, ok.ActualHeight)).Y;
            var area = UiThread.All<ScrollViewer>(w).First(s => s.Content is Grid);
            // 글 위에서 휠을 굴려도 글이 굴러간다(글 칸이 휠을 먹지 않는다)
            var text = UiThread.All<TextBoxBase>(w).FirstOrDefault() as UIElement ?? area;
            text.RaiseEvent(new System.Windows.Input.MouseWheelEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0, -120) { RoutedEvent = UIElement.MouseWheelEvent });
            await UiThread.Settle();
            scrolled = area.VerticalOffset;
        });
        string command = string.Join('\n', Enumerable.Range(1, lines).Select(i => $"Write-Output {i}"));
        new DialogService(new ServiceCollection().BuildServiceProvider()).Confirm("?", "이 명령을 실행할까요?\n\n" + command, "실행");
        await looked;
        Assert.InRange(height, 100, Work.Height);
        Assert.InRange(bottom, 50, height);
        Assert.Equal(lines > 100, scrolled > 0);
    });

    // 떼어 낸 창 위에 물음이 떠 있는데 그 창의 마지막 탭이 끝난다: 창은 숨고, 물음은 남아 있다가 답한 뒤에 창이 닫힌다.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task A_question_outlives_the_window_below_it(bool windowEnds) => UiThread.Run(async () =>
    {
        Window owner = new() { Width = 400, Height = 300 };
        ThemedWindow dialog = new() { Width = 200, Height = 100 };
        bool closed = false, survived = false;
        owner.Closed += (_, _) => closed = true;
        owner.Show();
        dialog.Owner = owner;
        var looked = During<ThemedWindow>(async _ =>
        {
            if (windowEnds) DialogService.CloseWhenFree(owner);
            await Task.Delay(200);
            survived = dialog.IsVisible && !closed;
            Assert.Equal(!windowEnds, owner.IsVisible);
            dialog.Close();
        });
        dialog.ShowDialog();
        await looked;
        await UiThread.Settle();
        Assert.True(survived);
        Assert.Equal(windowEnds, closed);
        if (!closed) DialogService.CloseWhenFree(owner);
        Assert.True(closed);
    });

    [Fact]
    public Task Windows_that_close_by_themselves_do_not_own_a_question() => UiThread.Run(async () =>
    {
        Window main = new() { Width = 400, Height = 300 };
        main.Show();
        ProgressDialog progress = new() { Owner = main };
        progress.Show();
        progress.Activate();
        Application.Current.MainWindow = progress;
        Window? chosen = null;
        var looked = During<MessageDialog>(w => { chosen = w.Owner; return Task.CompletedTask; });
        try
        {
            new DialogService(new ServiceCollection().BuildServiceProvider()).Confirm("?", "?", "ok");
            await looked;
            Assert.True(chosen is null || chosen == main, chosen?.GetType().Name);
            if (progress.IsActive) Assert.Same(main, chosen);
        }
        finally { progress.Close(); main.Close(); Application.Current.MainWindow = null; }
    });

    // ---------------------------------------------------------------- 자리

    [Theory]
    [InlineData(false, 0.5)]
    [InlineData(false, 1.3)]
    [InlineData(true, 1.3)]
    public Task A_new_window_fits_the_screen(bool manual, double size) => UiThread.Run(async () =>
    {
        ThemedWindow w = new()
        {
            Width = Work.Width * size, Height = Work.Height * size, ShowActivated = false,
            WindowStartupLocation = manual ? WindowStartupLocation.Manual : WindowStartupLocation.CenterScreen,
        };
        if (manual) (w.Left, w.Top) = (Work.Left + 80, Work.Top + 60);
        WindowPlacementBehavior.SetPlacement(w, new WindowPlacement());
        w.Show();
        await UiThread.Settle();
        try
        {
            Rect inside = Rect.Inflate(Work, 1, 1);
            Assert.True(inside.Contains(Bounds(w)), $"{Bounds(w)} / {Work}");
            if (size < 1) Assert.Equal(Work.Width * size, w.ActualWidth, 0);
        }
        finally { w.Close(); }
    });

    [Fact]
    public Task Minimizing_does_not_change_the_remembered_place() => UiThread.Run(async () =>
    {
        WindowPlacement place = new() { Left = 140, Top = 90, Width = 500, Height = 400 };
        ThemedWindow w = new() { MinWidth = 100, MinHeight = 100 };
        WindowPlacementBehavior.SetPlacement(w, place);
        // 최소화되는 도중의 소식마다 적는다(App.RememberPlacement 와 같다)
        w.LocationChanged += (_, _) => { if (w.IsLoaded) WindowPlacementBehavior.Remember(w); };
        w.SizeChanged += (_, _) => { if (w.IsLoaded) WindowPlacementBehavior.Remember(w); };
        w.Show();
        w.Left = 150; // 대조: 옮기면 적힌다
        await UiThread.Settle();
        Assert.Equal((150, 90, 500, 400), (place.Left, place.Top, place.Width, place.Height));
        SystemCommands.MinimizeWindow(w);
        await Task.Delay(300);
        Assert.Equal((150, 90, 500, 400), (place.Left, place.Top, place.Width, place.Height));
        w.Close();
    });

    [Theory]
    [InlineData(16)]
    [InlineData(5000)] // 큰 화면에서 기억한 거리
    public Task The_small_window_stays_on_a_smaller_screen(double offset) => UiThread.Run(async () =>
    {
        FloatingWindow w = new() { Width = 260, Height = 44, Placement = new FloatingPlacement { OffsetX = offset, OffsetY = offset } };
        w.Show();
        w.Reanchor();
        await UiThread.Settle();
        try { Assert.True(Work.Contains(Bounds(w)), $"{Bounds(w)} / {Work}"); }
        finally { w.Close(); }
    });

    // ---------------------------------------------------------------- 상태 막대

    [Fact]
    public Task Footer_buttons_stay_inside_a_narrow_window_in_every_language() => UiThread.Run(async () =>
    {
        using TabRig rig = new();
        var tab = rig.Chat();
        TerminalWindow w = new(rig.Main) { Width = 560, ShowActivated = false };
        w.Show();
        string before = LocalizationManager.Instance.Culture;
        List<string> cut = [];
        try
        {
            foreach (var language in LocalizationManager.Available)
            {
                LocalizationManager.Instance.Culture = language.Culture;
                foreach (double width in new[] { 560d, 640, 800, 1400 })
                {
                    w.Width = width;
                    rig.Main.CommandsText = LocalizationManager.Instance.Tr("TermRunCommands", 3);
                    UsageMeter meter = new("Context", 42, "42%", SessionLevel.High, "3h 12m", null);
                    (rig.Main.ModelText, rig.Main.Context, rig.Main.PrimaryUsage, rig.Main.SecondaryUsage, rig.Main.IsLimitReached) = ("Opus 5.6 · high", meter, meter, meter, true);
                    await UiThread.Settle();
                    var footer = UiThread.All<FooterPanel>(w).Single();
                    foreach (var b in footer.Children.OfType<Button>().Where(b => b.IsVisible))
                    {
                        double right = b.TranslatePoint(new Point(b.ActualWidth, 0), w).X;
                        if (b.ActualWidth < 20 || right > w.ActualWidth || LayoutInformation.GetLayoutClip(b) is not null) cut.Add($"{language.Culture} {width}: {b.ActualWidth:0} → {right:0}");
                    }
                    Assert.Equal(2, footer.Children.OfType<Button>().Count(b => b.IsVisible));
                    if (width == 1400) Assert.All(footer.Children.OfType<ContentControl>().Where(c => c is not Button), c => Assert.True(c.ActualWidth > 0)); // 넓으면 다 보인다
                }
            }
        }
        finally { LocalizationManager.Instance.Culture = before; w.Close(); }
        Assert.Empty(cut);
    });

    // ---------------------------------------------------------------- 끝낼 때

    // 떼어 낸 창이 있는 채 앱을 끝낸다: 창이 닫히면서 배치를 흩뜨리지 않는다. 쓰는 중에 X 로 닫으면 탭이 대화 창으로 돌아간다(대조).
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task Exiting_keeps_the_detached_window_in_the_saved_layout(bool exiting) => UiThread.Run(async () =>
    {
        using TabRig rig = new();
        rig.Chat("a");
        var vm = rig.Workspace.Detach(rig.Chat("b"))!;
        var app = Application.Current;
        void Set(string name, object? value) => typeof(App).GetField(name, Any)!.SetValue(app, value);
        object? Call(string name, params object?[] args) => typeof(App).GetMethod(name, Any)!.Invoke(app, args);
        var windows = (Dictionary<TerminalWindowViewModel, TerminalWindow>)typeof(App).GetField("_terminalWindows", Any)!.GetValue(app)!;
        (string, object?)[] fields = [("_store", rig.Store), ("_terminals", rig.Terminals), ("_workspace", rig.Workspace)];
        foreach (var (name, value) in fields) Set(name, value);
        TerminalWindow window = new(vm) { ShowActivated = false };
        windows[vm] = window;
        Call("ReturnTabsOnClose", window, vm);
        window.Show();
        try
        {
            if (exiting) Call("BeginExit"); else Call("SaveTerminalLayout");
            string saved = JsonSerializer.Serialize(rig.Store.Data.TerminalLayout);
            window.Close();
            Call("SaveTerminalLayout");
            await UiThread.Settle();
            Assert.Equal(exiting, saved == JsonSerializer.Serialize(rig.Store.Data.TerminalLayout));
            Assert.Equal(exiting, rig.Workspace.Windows.Contains(vm));
        }
        finally
        {
            windows.Clear();
            Set("_exiting", false);
            foreach (var (name, _) in fields) Set(name, null);
        }
    });
}
