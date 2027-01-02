using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using ClaudeAccountSwitcher.Controls;
using ClaudeAccountSwitcher.Models;
using ClaudeAccountSwitcher.Services;
using ClaudeAccountSwitcher.Services.Git;
using ClaudeAccountSwitcher.Services.Terminal;
using ClaudeAccountSwitcher.ViewModels;
using ClaudeAccountSwitcher.Views;
using Xunit;

namespace ClaudeAccountSwitcher.Tests;

/// <summary>작업 패널에 쓰는 글이 엉뚱한 곳(돌고 있는 대화 · 셸)으로 들어가지 않는지.</summary>
[Collection("AppPaths")]
public sealed class TypingPlaceTests
{
    [DllImport("user32.dll")] private static extern nint GetFocus();

    /// <summary>입력칸에 쓰는 동안에는 무슨 일이 있어도 그 칸에 남고, 사용자가 다른 탭을 고르면 그 탭으로 간다.</summary>
    [Theory]
    [InlineData("comes back and clicks the box", true)]
    [InlineData("the tab ends", true)]
    [InlineData("a tab opens", true)]
    [InlineData("picks a tab", false)]
    [InlineData("cancels", false)]
    [InlineData("closes the panel", false)]
    public Task What_is_typed_stays_in_its_box(string what, bool stays) => UiThread.Run(async () =>
    {
        using TabRig rig = new();
        TerminalSession a = rig.Open(TerminalKind.Chat, "a"), b = rig.Open(TerminalKind.Chat, "b");
        rig.Main.SelectCommand.Execute(a);
        Grid grid = new();
        grid.ColumnDefinitions.Add(new());
        grid.ColumnDefinitions.Add(new() { Width = new(500) });
        void Add(TerminalSession s)
        {
            TerminalView view = new(s);
            view.SetBinding(UIElement.VisibilityProperty, new Binding("IsSelected") { Source = s, Converter = new BooleanToVisibilityConverter() });
            grid.Children.Add(view);
        }
        Add(a);
        Add(b);
        WorkPanel panel = new() { DataContext = rig.Main.Panel };
        panel.SetBinding(UIElement.VisibilityProperty, new Binding("IsOpen") { Converter = new BooleanToVisibilityConverter() });
        Grid.SetColumn(panel, 1);
        grid.Children.Add(panel);
        Window window = new() { Content = grid, Width = 1000, Height = 600 }, other = new() { Width = 100, Height = 100 };
        window.Show();
        window.Activate();
        try
        {
            await UiThread.Until(() => a.ScreenWindow != 0 && GetFocus() == a.ScreenWindow);
            rig.Main.Panel.Tasks.ComposeCommand.Execute(null);
            await UiThread.Until(() => FocusManager.GetFocusedElement(window) is TextBox { Name: "PromptBox" });
            await UiThread.Settle(); // 펴질 때 포커스를 두 번 받는다(놓일 때 · 보일 때)
            var box = (TextBox)FocusManager.GetFocusedElement(window);
            var expected = a;
            switch (what)
            {
                case "comes back and clicks the box":
                    a.RequestFocus(); // 쓰는 중에는 안 간다 → 터미널을 직접 누른 것처럼
                    Press(grid.Children[0]);
                    a.RequestFocus();
                    await UiThread.Until(() => GetFocus() == a.ScreenWindow);
                    other.Show();
                    other.Activate();
                    await UiThread.Settle();
                    window.Activate();
                    box.Focus();
                    break;
                case "the tab ends": rig.Terminals.Close(a); expected = b; break;
                case "a tab opens": Add(expected = rig.Open(TerminalKind.Chat, "c")); break;
                case "picks a tab": Press(window); rig.Main.SelectCommand.Execute(b); expected = b; break;
                case "cancels": rig.Main.Panel.Tasks.CancelComposeCommand.Execute(null); break;
                case "closes the panel": rig.Main.Panel.CloseCommand.Execute(null); break;
            }
            if (stays)
            {
                await UiThread.Settle();
                await Task.Delay(400);
                Assert.True(box.IsKeyboardFocused);
                Assert.NotEqual(expected.ScreenWindow, GetFocus());
            }
            else await UiThread.Until(() => expected.ScreenWindow != 0 && GetFocus() == expected.ScreenWindow, 5);
        }
        finally
        {
            other.Close();
            window.Close();
        }
    });

    private static void Press(UIElement at) =>
        at.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = Mouse.PreviewMouseDownEvent });

    /// <summary>claude 가 오류로 끝나 셸만 남은 탭에는 메모를 넣지 않는다 — 인용한 소스 줄이 명령으로 실행된다.</summary>
    [Fact]
    public Task Notes_never_reach_a_shell() => UiThread.Run(async () =>
    {
        using TabRig rig = new();
        using GitRig git = new();
        string mark = Path.Combine(git.Root, "ran.txt"), body = $"# a\n  Set-Content '{mark}' x\n";
        git.Write("build.ps1", body + "# c\n");
        git.Git("add", "-A");
        git.Git("commit", "-m", "s");
        git.Write("build.ps1", body + "# changed\n");
        File.WriteAllText(ClaudeCli.Locate()!, "@exit /b 3\r\n");
        var tab = rig.Terminals.Open(rig.P, Launcher.PrepareInProfile(rig.P, git.Work, ShellKind.PowerShell, false, false, closeOnExit: true), TerminalKind.Chat);
        await Task.Delay(5000);
        Assert.False(tab.IsExited);
        var changes = await NoteAsync(rig);
        await changes.SendNotesCommand.ExecuteAsync(null);
        await Task.Delay(1500);
        Assert.False(File.Exists(mark));
        Assert.True(changes.HasNotes); // 적은 말은 남는다
        Assert.StartsWith("INFO", Assert.Single(rig.Script.Asked));
        rig.Terminals.Close(tab);
    });

    /// <summary>claude 가 입력을 받고 있으면 넣고, 무엇을 묻고 있으면(훅이 아직 안 왔어도) 넣지 않는다. 같은 폴더의 다른 탭에서 도는 claude 는 이 탭의 것이 아니다.</summary>
    [Theory]
    [InlineData("idle", true)]
    [InlineData("waiting", false)]
    [InlineData("idle", false, true)]
    [InlineData(null, false)]
    public Task Notes_go_to_a_claude_that_is_listening(string? status, bool sent, bool elsewhere = false) => UiThread.Run(async () =>
    {
        using TabRig rig = new();
        using GitRig git = new();
        git.Write("a.txt", "changed\n");
        // 셸이 띄운, 묶음 붙여넣기를 켠 프로그램 흉내
        string pid = Path.Combine(git.Root, "pid.txt");
        var tab = rig.Terminals.Open(rig.P, new ShellCommand("cmd.exe",
            $"/D /C powershell.exe -NoProfile -Command \"[Console]::Write([char]27 + '[?2004h'); [IO.File]::WriteAllText('{pid}', $PID); Start-Sleep 30\"", git.Work, null), TerminalKind.Chat);
        await UiThread.Until(() => File.Exists(pid) && new FileInfo(pid).Length > 0);
        if (status is not null)
        {
            using var me = elsewhere ? System.Diagnostics.Process.GetCurrentProcess() : System.Diagnostics.Process.GetProcessById(int.Parse(File.ReadAllText(pid)));
            string dir = Directory.CreateDirectory(Path.Combine(rig.P.ConfigDir, "sessions")).FullName;
            File.WriteAllText(Path.Combine(dir, me.Id + ".json"), new JsonObject
            {
                ["pid"] = me.Id, ["procStart"] = me.StartTime.ToFileTimeUtc().ToString(), ["sessionId"] = "s", ["cwd"] = git.Work, ["status"] = status,
            }.ToJsonString());
        }
        await Task.Delay(1500);
        var changes = await NoteAsync(rig);
        await changes.SendNotesCommand.ExecuteAsync(null);
        Assert.Equal(!sent, changes.HasNotes);
        Assert.Equal(sent ? 0 : 1, rig.Script.Asked.Count);
        rig.Terminals.Close(tab);
    });

    private static async Task<ChangesViewModel> NoteAsync(TabRig rig)
    {
        var changes = rig.Main.Panel.Changes;
        await rig.Main.Panel.RefreshAsync();
        foreach (var line in changes.Lines.Where(l => l.Kind == DiffLineKind.Context)) changes.SelectedLines.Add(line);
        changes.NoteText = "please fix";
        changes.AddNoteCommand.Execute(null);
        Assert.True(changes.HasNotes);
        return changes;
    }

    [Fact]
    public void Prompts_that_were_never_read_are_cleared_and_ones_too_long_for_a_command_line_are_refused()
    {
        using FakeHome home = new();
        string dir = Directory.CreateDirectory(Path.Combine(AppPaths.AppDataDir, "terminal", "tasks")).FullName, old = Path.Combine(dir, "old.txt"), fresh = Path.Combine(dir, "new.txt");
        File.WriteAllText(old, "x");
        File.WriteAllText(fresh, "x");
        File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-2));
        Launcher.PrunePrompts();
        Assert.Equal((false, true), (File.Exists(old), File.Exists(fresh)));
        Assert.True(Launcher.FitsPrompt(new string('a', 20_000)));
        Assert.False(Launcher.FitsPrompt(new string('"', 17_000)));
    }
}
