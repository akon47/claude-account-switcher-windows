using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using ClaudeAccountSwitcher.Models;
using ClaudeAccountSwitcher.Services;
using ClaudeAccountSwitcher.Services.Terminal;
using ClaudeAccountSwitcher.ViewModels;
using Xunit;

namespace ClaudeAccountSwitcher.Tests;

/// <summary>탭에서 claude 를 끝냈을 때의 셸, 관리자 권한으로 돌릴 명령(승격 없이 같은 명령줄을 돌린다), 오래된 한도 값, 기다리는 탭으로 가기.</summary>
[Collection("AppPaths")]
public sealed class ExitAndAdminTests : IDisposable
{
    private readonly FakeHome _home = new();
    private readonly Profile _p = new() { Id = "acct", Name = "it's A" };
    private static ClaudeAccountSwitcher.Localization.LocalizationManager L => ClaudeAccountSwitcher.Localization.LocalizationManager.Instance;

    public void Dispose()
    {
        ClaudeCli.PathOverride = null;
        _home.Dispose();
    }

    /// <summary>가상 콘솔에서 돌리고, <paramref name="until"/> 이 화면에 나오면 <paramref name="type"/> 을 친다.</summary>
    private static async Task<(int? Code, string Screen)> Run(ShellCommand c, string? until = null, string type = "", int patience = 30)
    {
        StringBuilder output = new();
        TaskCompletionSource<int> exited = new();
        string Text() { lock (output) return System.Text.RegularExpressions.Regex.Replace(output.ToString(), @"\x1b(\[[0-9;?]*[A-Za-z]|\][^\a]*\a)", ""); }
        using var pty = PseudoConsole.Start(c.CommandLine, c.WorkingDirectory, null, 200, 50,
            data => { lock (output) output.Append(Encoding.UTF8.GetString(data.Span)); }, code => exited.TrySetResult(code));
        var end = DateTime.UtcNow.AddSeconds(patience);
        bool typed = until is null;
        while (DateTime.UtcNow < end && !exited.Task.IsCompleted)
        {
            if (!typed && Text().Contains(until!)) { typed = true; await Task.Delay(300); pty.Write(Encoding.UTF8.GetBytes(type)); }
            await Task.Delay(50);
        }
        return (exited.Task.IsCompleted ? exited.Task.Result : null, Text());
    }

    private void Claude(string folder, int exitCode)
    {
        string dir = Directory.CreateDirectory(Path.Combine(_home.Root, folder)).FullName, path = Path.Combine(dir, "claude.cmd");
        File.WriteAllText(path, $"@echo off\r\necho CLAUDE-RAN\r\nexit /b {exitCode}\r\n");
        ClaudeCli.PathOverride = path;
        Assert.Equal(path, ClaudeCli.Locate());
    }

    [Theory]
    [InlineData(ShellKind.PowerShell)]
    [InlineData(ShellKind.Cmd)]
    public async Task Leaving_claude_closes_the_shell_of_a_tab_but_an_error_keeps_it(ShellKind shell)
    {
        Claude("it's here", 0);
        var (code, screen) = await Run(Launcher.PrepareInProfile(_p, _home.Root, shell, false, false, closeOnExit: true));
        Assert.Contains("CLAUDE-RAN", screen);
        Assert.Equal(0, code);

        // 오류로 끝나면 셸이 남아 이어서 칠 수 있다. 새 창(closeOnExit 없음)은 예전 그대로다.
        Claude("it's here", 1);
        (code, screen) = await Run(Launcher.PrepareInProfile(_p, _home.Root, shell, false, false, closeOnExit: true), "CLAUDE-RAN", "echo still-%OS%-here\rexit 5\r");
        Assert.Equal(5, code);
        Claude("it's here", 0);
        (code, _) = await Run(Launcher.PrepareInProfile(_p, _home.Root, shell, false, false), "CLAUDE-RAN", "exit 6\r");
        Assert.Equal(6, code);
    }

    [Theory]
    [InlineData(ShellKind.PowerShell)]
    [InlineData(ShellKind.Cmd)]
    public async Task A_command_tab_opens_an_empty_shell_in_that_folder(ShellKind shell)
    {
        string folder = Directory.CreateDirectory(Path.Combine(_home.Root, "my [work]")).FullName;
        var (code, screen) = await Run(Launcher.PrepareShell(_p, folder, shell), "my [work]>", "exit 4\r");
        Assert.Equal(4, code);
        Assert.Contains("my [work]>", screen);
    }

    public static TheoryData<CommandShell, string, string[]> AdminCommands => new()
    {
        { CommandShell.PowerShell, "$a = \"it's \\\"; $b = 'x\\'\n# 설명 \"따옴표\"\nWrite-Output \"[$a$b] $((Get-Location).Path)\"", ["[it's \\x\\]", "my work"] },
        { CommandShell.PowerShell, "1..2 | ForEach-Object { [pscustomobject]@{ Left = \"row$_\"; Right = $_ } }", ["row1", "row2"] },
        { CommandShell.PowerShell, "throw \"boom\"", ["boom"] },
        { CommandShell.Cmd, "for %i in (1 2) do @echo n%i-%CD%\necho \"a & b\"", ["n1-", "n2-", "my work", "\"a & b\""] },
    };

    [Theory]
    [MemberData(nameof(AdminCommands))]
    public async Task An_admin_command_runs_whole_in_its_folder_and_waits_to_be_read(CommandShell shell, string text, string[] expected)
    {
        string folder = Directory.CreateDirectory(Path.Combine(_home.Root, "it's my work")).FullName;
        var command = Launcher.PrepareAdmin(_p, folder, new CommandBlock(shell, text))!;
        string done = L["TermRunAdminDone"];
        var (code, screen) = await Run(command, done, "\r");
        Assert.Equal(0, code);
        int end = screen.IndexOf(done, StringComparison.Ordinal);
        foreach (string e in expected) Assert.True(screen.LastIndexOf(e, StringComparison.Ordinal) is >= 0 and var at && at < end, $"[{e}] 가 끝났다는 말보다 앞에 없다:\n{screen}");
        Assert.DoesNotContain(CommandBlocks.Folder, command.Arguments); // 일반 권한으로 고칠 수 있는 파일을 거치지 않는다
    }

    [Fact]
    public async Task An_admin_command_does_not_run_when_its_folder_cannot_be_entered()
    {
        string proof = Path.Combine(_home.Root, "proof.txt");
        var command = Launcher.PrepareAdmin(_p, Path.Combine(_home.Root, "gone"), new(CommandShell.PowerShell, $"Set-Content '{proof}' ran"))!;
        await Run(command, L["TermRunAdminDone"], "\r");
        Assert.False(File.Exists(proof));
        Assert.Null(Launcher.PrepareAdmin(_p, _home.Root, new(CommandShell.PowerShell, new string('x', 20000)))); // 명령줄에 실을 수 없다
    }

    // ---------------------------------------------------------------- 오래된 한도 값

    [Fact]
    public void An_old_usage_value_says_how_old_it_is()
    {
        var now = DateTimeOffset.Now;
        SessionUsage Usage(double resetsInMinutes, double ageMinutes) =>
            new(new UsageWindow(7, now.AddMinutes(resetsInMinutes)), new UsageWindow(60, now.AddDays(3)), []) { AsOf = now.AddMinutes(-ageMinutes) };

        Assert.False(Usage(90, 5).IsDisplayOutdated(now));
        Assert.Equal("7%", UsageFormatter.InlineWithAge(Usage(90, 20)));           // 한두 번 실패한 것으로는 말하지 않는다
        Assert.True(Usage(-1, 5).IsDisplayOutdated(now));                          // 초기화가 지났다 — 이미 다시 찼다
        Assert.True(Usage(90, 45).IsDisplayOutdated(now));
        string ago = L.Tr("UsageAgo", UsageFormatter.Remaining(TimeSpan.FromMinutes(45)));
        Assert.Equal($"7% ({ago})", UsageFormatter.InlineWithAge(Usage(90, 45)));
        Assert.EndsWith(L.Tr("UsageTipOutdated", UsageFormatter.Remaining(TimeSpan.FromMinutes(45))), UsageFormatter.Detail(Usage(90, 45)));
        Assert.DoesNotContain("\n\n", UsageFormatter.Detail(Usage(90, 5)));

        // 탭의 claude 에게 새 값을 들으면 다시 지금 값이다. 달라진 것이 없으면 나이도 그대로다.
        var old = Usage(90, 45);
        Assert.Same(old, SessionUsage.Merge(old, old.Session, null, now));
        Assert.False(SessionUsage.Merge(old, old.Session! with { RemainingPercent = 5 }, null, now).IsDisplayOutdated(now));

        ProfileItemViewModel row = new() { Profile = _p, Owner = null!, SessionPercent = 7 };
        Assert.Equal(SessionLevel.Low, row.SessionLevel);
        row.IsUsageOutdated = true;
        Assert.Equal(SessionLevel.Unknown, row.SessionLevel);
    }

    // ---------------------------------------------------------------- 도는 claude 가 바뀐 계정을 따라오는지

    [Theory]
    [InlineData("2.1.358", false, "SwitchNoteLive")]
    [InlineData("2.1.300", false, "SwitchNoteRestart")]
    [InlineData("2.1.358", true, "SwitchNoteRestart")]
    public void Switching_says_what_happens_to_running_claude(string version, bool toApiKey, string expected)
    {
        Profile to = new() { Name = "B", Kind = toApiKey ? AccountKind.ApiKey : AccountKind.Subscription };
        Assert.Null(MainViewModel.RunningSwitchNote(_p, to)); // 도는 claude 가 없다
        using var me = System.Diagnostics.Process.GetCurrentProcess();
        string dir = Directory.CreateDirectory(Path.Combine(AppPaths.ClaudeHome, "sessions")).FullName;
        File.WriteAllText(Path.Combine(dir, me.Id + ".json"), new JsonObject
        {
            ["pid"] = me.Id, ["procStart"] = me.StartTime.ToFileTimeUtc().ToString(), ["sessionId"] = "s", ["cwd"] = _home.Root, ["version"] = version,
        }.ToJsonString());
        Assert.Equal(L[expected], MainViewModel.RunningSwitchNote(_p, to));
    }

    // ---------------------------------------------------------------- 기다리는 탭으로

    [Fact]
    public Task The_shortcut_walks_the_waiting_tabs_then_the_finished_ones() => UiThread.Run(() =>
    {
        using TabRig rig = new();
        var (a, b, c, d) = (rig.Chat("a"), rig.Chat("b"), rig.Chat("c"), rig.Chat("d"));
        rig.Workspace.Detach(c);
        List<TerminalWindowViewModel> shown = [];
        rig.Workspace.ShowRequested += shown.Add;
        rig.Main.SelectCommand.Execute(a);
        rig.Main.NextWaitingCommand.Execute(null);
        Assert.Same(a, rig.Main.Selected); // 갈 곳이 없으면 그대로
        Assert.Empty(shown);

        d.HasUnread = true;
        b.Program = c.Program = new ProgramStatus(ProgramState.Blocked, null, null);
        rig.Main.NextWaitingCommand.Execute(null);
        Assert.Same(b, rig.Main.Selected);
        rig.Main.NextWaitingCommand.Execute(null); // 떼어 낸 창으로(끝난 탭 d 는 건너뛴다)
        Assert.Same(rig.Workspace.Find(c)!.Window, shown[^1]);
        rig.Workspace.Find(c)!.Window.NextWaitingCommand.Execute(null);
        Assert.Same(b, rig.Main.Selected);

        b.Program = c.Program = null;
        rig.Main.NextWaitingCommand.Execute(null);
        Assert.Same(d, rig.Main.Selected);
        return Task.CompletedTask;
    });
}
