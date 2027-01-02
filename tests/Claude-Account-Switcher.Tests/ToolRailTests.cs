using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ClaudeAccountSwitcher.Behaviors;
using ClaudeAccountSwitcher.Controls;
using ClaudeAccountSwitcher.Localization;
using ClaudeAccountSwitcher.Services.Terminal;
using ClaudeAccountSwitcher.ViewModels;
using ClaudeAccountSwitcher.Views;
using Xunit;

namespace ClaudeAccountSwitcher.Tests;

/// <summary>대화 창의 도구 줄: 그림이 또렷하고 크기가 고른지, 표시가 펴 둔 쪽으로 옮겨 가는지, 쓸 수 없는 때를 아는지.</summary>
[Collection("AppPaths")]
public sealed class ToolRailTests
{
    private static Task With(double height, Func<TabRig, ToolRail, Task> act) => UiThread.Run(async () =>
    {
        using TabRig rig = new();
        ToolRail rail = new() { DataContext = rig.Main };
        rail.SetBinding(ToolRail.OpenPageProperty, "Panel.OpenPage");
        Window window = new() { Content = rail, SizeToContent = SizeToContent.Width, Height = height, ShowActivated = false };
        window.Show();
        try
        {
            await UiThread.Settle();
            await act(rig, rail);
        }
        finally { window.Close(); }
    });

    private static Button Tool(ToolRail rail, string key) => UiThread.All<Button>(rail).Single(b => ReferenceEquals(b.Tag, rail.FindResource(key)));

    [Fact]
    public Task Every_icon_is_the_same_size_and_lands_on_whole_pixels() => UiThread.Run(() =>
    {
        ResourceDictionary icons = new() { Source = new Uri("pack://application:,,,/Theme/Icons.xaml") };
        Assert.NotEmpty(icons);
        foreach (string key in icons.Keys)
        {
            var data = (Geometry)icons[key];
            var ink = data.Bounds;
            Assert.True(Math.Max(ink.Width, ink.Height) is >= 17.5 and <= 20.5, $"{key}: {ink}");
            Assert.True(Math.Abs(ink.X + ink.Width / 2 - 12) <= 0.5 && Math.Abs(ink.Y + ink.Height / 2 - 12) <= 1, $"{key}: {ink}");
            foreach (double dpi in (double[])[1, 1.25, 1.5, 1.75, 2, 3])
            {
                double width = Math.Round(1.5 * dpi, MidpointRounding.AwayFromZero), half = width % 2 / 2;
                foreach (var (source, p) in Points(data).Zip(Points(LineIcon.Snap(data, dpi, half, dpi))))
                {
                    Assert.True(IsWhole(p.X * dpi - half) || !IsWhole(source.X), $"{key} x{dpi}: {p}");
                    Assert.True(IsWhole(p.Y * dpi - half) || !IsWhole(source.Y), $"{key} x{dpi}: {p}");
                }
            }
        }
        return Task.CompletedTask;

        static bool IsWhole(double v) => Math.Abs(v - Math.Round(v)) < 1e-6;
        static IEnumerable<Point> Points(Geometry g) => ((PathGeometry)g).Figures.SelectMany(f => f.Segments.SelectMany(s => s switch
        {
            LineSegment l => [l.Point],
            PolyLineSegment l => l.Points,
            ArcSegment a => [a.Point],
            _ => (IEnumerable<Point>)[],
        }).Prepend(f.StartPoint));
    });

    [Fact]
    public Task The_mark_glides_to_the_open_page() => With(700, async (rig, rail) =>
    {
        var mark = (Border)rail.FindName("Mark");
        Button tasks = Tool(rail, "Icon_Tasks"), changes = Tool(rail, "Icon_Changes");
        double Y() => mark.TranslatePoint(default, rail).Y;
        Assert.False(rail.IsCompact);
        Assert.Equal(0, mark.Opacity);

        UiThread.Press(tasks);
        await UiThread.Until(() => mark.Opacity == 1);
        Assert.Equal(tasks.TranslatePoint(default, rail).Y, Y(), 0.1);

        double from = Y(), to = changes.TranslatePoint(default, rail).Y;
        UiThread.Press(changes);
        if (MotionBehavior.IsOn)
        {
            List<double> seen = [];
            await UiThread.Until(() => { seen.Add(Y()); return seen.Count > 20; });
            Assert.Contains(seen, y => y > from + 1 && y < to - 1); // 건너뛰지 않고 지나간다
        }
        else await UiThread.Settle(); // 누른 것은 한 박자 뒤에 처리된다
        Assert.Equal(to, Y(), 0.1);

        UiThread.Press(changes); // 펴 둔 쪽을 또 누르면 닫힌다
        await UiThread.Settle();
        Assert.False(rig.Main.Panel.IsOpen);
        Assert.Equal(0, mark.Opacity);
    });

    [Fact]
    public Task Names_go_when_the_window_is_low_and_nothing_is_cut_off() => With(700, async (rig, rail) =>
    {
        var window = Window.GetWindow(rail);
        foreach (var (height, compact) in ((double, bool)[])[(400, true), (700, false), (400, true), (380, true), (700, false)])
        {
            window.Height = height;
            await UiThread.Settle();
            Assert.Equal(compact, rail.IsCompact);
            FrameworkElement top = (FrameworkElement)rail.FindName("TopTools"), bottom = (FrameworkElement)rail.FindName("BottomTools");
            Assert.True(top.TranslatePoint(new(0, top.ActualHeight), rail).Y <= bottom.TranslatePoint(default, rail).Y + 0.5, $"{height}: 겹친다");
        }
    });

    [Fact]
    public Task No_word_is_broken_in_any_language() => With(700, async (rig, rail) =>
    {
        string before = LocalizationManager.Instance.Culture;
        try
        {
            foreach (var language in LocalizationManager.Available)
            {
                LocalizationManager.Instance.Culture = language.Culture;
                await UiThread.Settle();
                foreach (var label in UiThread.All<TextBlock>(rail).Where(t => t.Name == "Label"))
                {
                    Assert.NotEmpty(label.Text);
                    foreach (string word in label.Text.Split(' '))
                    {
                        TextBlock alone = new() { Text = word, FontSize = label.FontSize, FontFamily = label.FontFamily };
                        alone.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
                        Assert.True(alone.DesiredSize.Width <= label.ActualWidth, $"{language.Culture}: {word} {alone.DesiredSize.Width} > {label.ActualWidth}");
                    }
                }
            }
        }
        finally { LocalizationManager.Instance.Culture = before; }
    });

    [Fact]
    public Task Tips_say_what_the_tool_does() => With(700, async (rig, rail) =>
    {
        foreach (var button in UiThread.All<Button>(rail))
        {
            var tip = (ToolTip)button.ToolTip;
            (tip.PlacementTarget, tip.IsOpen) = (button, true);
            await UiThread.Settle();
            Assert.Contains(UiThread.All<WordWrapTextBlock>(tip), t => t.Text.Length > 1);
            Assert.DoesNotContain(UiThread.All<TextBlock>(tip), t => t.Text.StartsWith("System."));
            tip.IsOpen = false;
        }
    });

    [Fact]
    public Task A_new_task_is_always_typed_into_its_own_box() => UiThread.Run(async () =>
    {
        using TabRig rig = new();
        rig.Chat("a");
        TextBox elsewhere = new();
        DockPanel body = new() { Children = { elsewhere, new WorkPanel { DataContext = rig.Main.Panel } } };
        Window window = new() { Content = body, Width = 600, Height = 500, ShowActivated = false };
        window.Show();
        try
        {
            var tasks = rig.Main.Panel.Tasks;
            for (int i = 0; i < 4; i++)
            {
                elsewhere.Focus();
                tasks.ComposeCommand.Execute(null);
                await UiThread.Until(() => FocusManager.GetFocusedElement(window) is TextBox { Name: "PromptBox" });
                if (i == 0) tasks.Prompt = "draft";
                if (i % 2 == 0) tasks.CancelComposeCommand.Execute(null); // 닫았다 펴도, 펴 둔 채 다시 눌러도
            }
            var box = (TextBox)FocusManager.GetFocusedElement(window);
            Assert.Equal(("draft", 0, 5), (box.Text, box.SelectionLength, box.CaretIndex)); // 쓰던 글이 지워지지 않는다
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task Hints_stand_exactly_where_the_typed_text_will() => UiThread.Run(async () =>
    {
        using TabRig rig = new();
        using GitRig git = new();
        git.Write("a.txt", "x\n");
        rig.Chat(git.Work);
        var panel = rig.Main.Panel;
        Window window = new() { Content = new WorkPanel { DataContext = panel }, Width = 500, Height = 700, ShowActivated = false };
        window.Show();
        try
        {
            int seen = 0;
            foreach (var page in (WorkPage[])[WorkPage.Tasks, WorkPage.Changes])
            {
                if (page == WorkPage.Tasks) panel.Tasks.ComposeCommand.Execute(null);
                panel.Page = page;
                await panel.RefreshAsync();
                await Task.Delay(300); // 밀려 들어오는 것이 끝나게
                await UiThread.Settle();
                foreach (var hint in UiThread.All<TextBlock>(window).Where(t => t.IsVisible && VisualTreeHelper.GetParent(t) is Grid g && g.Children.Count == 2 && g.Children[0] is TextBox))
                {
                    var box = (TextBox)((Grid)VisualTreeHelper.GetParent(hint)).Children[0];
                    var caret = box.GetRectFromCharacterIndex(0);
                    var at = hint.TranslatePoint(default, box);
                    Assert.True(Math.Abs(at.X - caret.X) < 0.6 && Math.Abs(at.Y - caret.Y) < 1.1, $"Assert {box.Name}: {at} / {caret}");
                    seen++;
                }
            }
            Assert.Equal(4, seen);
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task A_wide_panel_never_pushes_the_rail_out() => UiThread.Run(async () =>
    {
        using TabRig rig = new();
        rig.Store.Data.WorkPanelWidth = 1400;
        TerminalWindow window = new(rig.Main) { ShowActivated = false };
        window.Show();
        try
        {
            rig.Main.Panel.IsOpen = true;
            foreach (double width in (double[])[1100, 560, 900])
            {
                window.Width = width;
                await UiThread.Settle();
                await UiThread.Settle();
                var rail = UiThread.All<ToolRail>(window).Single();
                Assert.True(rail.TranslatePoint(new(rail.ActualWidth, 0), window).X <= window.ActualWidth + 0.5, $"Assert {width}: {rail.TranslatePoint(new(rail.ActualWidth, 0), window).X} > {window.ActualWidth}");
                Assert.True(rail.ActualWidth > 70);
            }
            Assert.Equal(1400, rig.Store.Data.WorkPanelWidth); // 넓은 창으로 돌아가면 다시 그 너비
            Assert.False(UiThread.All<Button>(window).Single(b => Equals(b.Content, "\uE712") && b.IsVisible && b.ToolTip is string s && s == LocalizationManager.Instance["TermTabMenu"]).IsEnabled); // 빈 칸
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task The_badge_counts_waiting_tabs_even_while_the_panel_is_closed() => With(700, async (rig, rail) =>
    {
        TerminalSession a = rig.Chat("a"), b = rig.Chat("b");
        Assert.Equal(0, rig.Main.Panel.WaitingCount);
        a.Program = b.Program = new ProgramStatus(ProgramState.Blocked, ProgramStatus.Permission, null);
        Assert.Equal(2, rig.Main.Panel.WaitingCount);
        await UiThread.Settle();
        Assert.Contains(UiThread.All<TextBlock>(rail), t => t.Text == "2" && t.IsVisible);
        a.Program = null;
        Assert.Equal(1, rig.Main.Panel.WaitingCount);
        rig.Workspace.Main.CloseCommand.Execute(b);
        await UiThread.Until(() => rig.Main.Panel.WaitingCount == 0);
    });

    [Fact]
    public Task Tools_that_would_do_nothing_are_off() => With(700, async (rig, rail) =>
    {
        var main = rig.Main;
        Assert.False(Tool(rail, "Icon_Find").IsEnabled);
        Assert.False(main.SplitRightCommand.CanExecute(null) || main.ToggleZoomCommand.CanExecute(null) || main.EqualizePanesCommand.CanExecute(null));
        rig.Chat("a");
        var second = rig.Chat("b");
        await UiThread.Settle();
        Assert.True(Tool(rail, "Icon_Find").IsEnabled && main.SplitRightCommand.CanExecute(null));
        Assert.False(main.ToggleZoomCommand.CanExecute(null));
        main.MoveRightCommand.Execute(second);
        Assert.True(main.ToggleZoomCommand.CanExecute(null) && main.EqualizePanesCommand.CanExecute(null));
        main.ToggleZoomCommand.Execute(null);
        Assert.NotNull(main.Zoomed);
        Assert.True(main.ToggleZoomCommand.CanExecute(null)); // 되돌릴 수 있어야 한다
    });
}
