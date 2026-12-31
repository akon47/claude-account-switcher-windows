using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ClaudeAccountSwitcher.Models;
using ClaudeAccountSwitcher.Services;
using ClaudeAccountSwitcher.Services.Terminal;
using ClaudeAccountSwitcher.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ClaudeAccountSwitcher.Tests;

/// <summary>
/// 셸로 claude 를 띄우는 명령이 어느 폴더 · 어느 설치에서도 <b>찾아 둔 그 claude</b> 를 <b>고른 그 폴더</b>에서 실행하는지, 그리고 탭에 소식을
/// 보내는 훅 · 상태줄 · 버전 읽기. 진짜 claude 는 띄우지 않는다: 시작할 때 가짜 경로로 돌려 두고, 그대로인지 확인한다.
/// </summary>
[Collection("AppPaths")]
public sealed class LaunchCommandTests : IDisposable
{
    private readonly FakeHome _home = new();
    private readonly Profile _p = new() { Id = "acct", Name = "A" };

    private string Proof => Path.Combine(_home.Root, "proof.txt");

    public LaunchCommandTests() => Pretend(Path.Combine(_home.Root, "no-claude-here.exe"));

    public void Dispose()
    {
        ClaudeCli.PathOverride = null;
        _home.Dispose();
    }

    private static void Pretend(string path)
    {
        ClaudeCli.PathOverride = path;
        Assert.Equal(path, ClaudeCli.Locate());
    }

    /// <summary>실행되면 누구인지와 폴더를 적는 배치 파일.</summary>
    private string Script(string dir, string file, string who)
    {
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, file);
        File.WriteAllText(path, $"@echo off\r\nchcp 65001 >nul\r\n>>\"{Proof}\" echo {who}\r\n>>\"{Proof}\" cd\r\n");
        return path;
    }

    /// <summary>네이티브 설치의 꼴(claude.exe): cmd 의 사본이라, 돌면 지금 폴더를 프롬프트로 보여 준다.</summary>
    private string FakeExe()
    {
        string dir = Path.Combine(_home.Root, "it's native");
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "claude.exe");
        File.Copy(SystemTools.Cmd, path, true);
        return path;
    }

    // Launcher.Start 와 같은 시작 정보로 돌리고(창만 없다) 화면에 나온 글을 돌려준다.
    private static string RunShell(ShellCommand c)
    {
        ProcessStartInfo psi = new(c.FileName, c.Arguments)
        {
            WorkingDirectory = c.WorkingDirectory, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        if (c.PathWithBin is { } path) psi.Environment["PATH"] = path;
        psi.Environment.Remove("NoDefaultCurrentDirectoryInExePath");
        psi.Environment.Remove("PSExecutionPolicyPreference");
        using var shell = Process.Start(psi)!;
        shell.StandardInput.Close();
        var output = shell.StandardOutput.ReadToEndAsync();
        var error = shell.StandardError.ReadToEndAsync();
        if (!shell.WaitForExit(120_000)) { shell.Kill(entireProcessTree: true); Assert.Fail("셸이 끝나지 않는다"); }
        return output.Result + error.Result;
    }

    private string Ran => File.Exists(Proof) ? File.ReadAllText(Proof) : "";

    [Theory]
    [InlineData(ShellKind.Cmd)]
    [InlineData(ShellKind.PowerShell)]
    public void A_claude_planted_in_the_folder_is_not_run(ShellKind shell)
    {
        Pretend(FakeExe());
        string repo = Path.Combine(_home.Root, "repo");
        Script(repo, "claude.bat", "PLANTED");

        string screen = RunShell(Launcher.PrepareInProfile(_p, repo, shell, false, statusLine: false));

        Assert.Equal("", Ran);
        Assert.Contains(repo + ">", screen); // 진짜(라고 해 둔 것)는 그 폴더에서 돌았다
    }

    [Theory]
    [InlineData("plain")]
    [InlineData("[2026] 프로젝트")]
    [InlineData("app[b]")] // 와일드카드로 읽으면 옆의 "appb" 가 된다
    public void PowerShell_starts_claude_in_a_folder_whose_name_has_brackets(string name)
    {
        Pretend(Script(Path.Combine(_home.Root, "bin"), "claude.cmd", "REAL"));
        string dir = Path.Combine(_home.Root, name);
        Directory.CreateDirectory(dir);
        Directory.CreateDirectory(Path.Combine(_home.Root, "appb"));

        RunShell(Launcher.PrepareInProfile(_p, dir, ShellKind.PowerShell, false, statusLine: false));

        Assert.Equal($"REAL\r\n{dir}\r\n", Ran);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_npm_install_starts_even_where_scripts_are_blocked(bool login)
    {
        string npm = Path.Combine(_home.Root, "npm");
        Pretend(Script(npm, "claude.cmd", "REAL"));
        File.WriteAllText(Path.Combine(npm, "claude.ps1"), $"Set-Content -Path '{Proof}' -Value 'PS1'\r\n"); // npm 은 둘을 나란히 둔다

        RunShell(login ? Launcher.PrepareLogin(_p, ShellKind.PowerShell) : Launcher.PrepareInProfile(_p, _home.Root, ShellKind.PowerShell, false, statusLine: false));

        Assert.StartsWith("REAL", Ran);
    }

    [Fact]
    public void A_network_folder_is_never_handed_to_cmd()
    {
        string share = @"\\localhost\" + char.ToLowerInvariant(_home.Root[0]) + "$" + _home.Root[2..];
        if (!Directory.Exists(share)) return; // 관리 공유를 꺼 둔 PC
        Pretend(FakeExe());

        Assert.Contains(share + ">", RunShell(Launcher.PrepareInProfile(_p, share, ShellKind.Cmd, false, statusLine: false)));
    }

    [Fact]
    public void A_cmd_command_tab_enters_the_network_folder_through_a_drive() =>
        Assert.Contains(@"pushd ""\\nas\team"" & ""C:\x.cmd""", Launcher.PrepareShell(_p, @"\\nas\team", ShellKind.Cmd, "\"C:\\x.cmd\"").Arguments);

    // ── 훅 ─────────────────────────────────────────────────────────────────────────

    private string Settings => Path.Combine(_p.ConfigDir, "settings.json");

    [Fact]
    public void Removing_our_hook_keeps_the_one_the_user_added_to_the_same_group()
    {
        AttentionHooks.Ensure(_p, enabled: true);
        var root = JsonNode.Parse(File.ReadAllText(Settings))!;
        root["hooks"]!["PermissionRequest"]![0]!["hooks"]!.AsArray().Add(new JsonObject { ["type"] = "command", ["command"] = "my-notify" });
        File.WriteAllText(Settings, root.ToJsonString());
        Assert.True(AttentionHooks.IsInstalled(_p));

        AttentionHooks.Ensure(_p, enabled: true); // 다시 맞춰도 사용자의 것이 남고 우리 것이 늘지 않는다
        string text = File.ReadAllText(Settings);
        Assert.Contains("my-notify", text);
        Assert.Equal(3, Regex.Matches(text, "cas-hook.ps1").Count);

        AttentionHooks.Ensure(_p, enabled: false);
        text = File.ReadAllText(Settings);
        Assert.Contains("my-notify", text);
        Assert.DoesNotContain("cas-hook.ps1", text); // 남으면 없는 스크립트를 부른다
        Assert.False(AttentionHooks.IsInstalled(_p));
    }

    [Fact]
    public async Task Two_hooks_at_once_both_report()
    {
        AttentionHooks.Ensure(_p, enabled: true);
        string status = Path.Combine(_home.Root, "tab.json"), events = AttentionHooks.EventsFile(status);

        // 먼저 적던 훅이 파일을 쥐고 있는 순간을 길게 늘여 만든다.
        FileStream busy = new(events, FileMode.Append, FileAccess.Write, FileShare.Read);
        ProcessStartInfo psi = new(SystemTools.PowerShell, $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{Path.Combine(_p.ConfigDir, "cas-hook.ps1")}\"")
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true };
        psi.Environment["CAS_STATUS_FILE"] = status;
        using var hook = Process.Start(psi)!;
        await hook.StandardInput.WriteAsync("""{"hook_event_name":"PermissionRequest","tool_name":"Bash","tool_input":{}}""");
        hook.StandardInput.Close();
        // 훅이 적으려 할 때까지 쥐고 있다: PowerShell 이 뜨는 동안의 CPU 시간이 멎으면 스크립트에 들어온 것이다.
        await Task.Delay(400);
        for (int i = 0; i < 200 && !hook.HasExited && hook.TotalProcessorTime.TotalMilliseconds < 150; i++) await Task.Delay(25);
        await Task.Delay(500);
        busy.Write("PermissionRequest\tRead\t\n"u8);
        busy.Dispose();
        await hook.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(60));

        Assert.Equal(2, File.ReadAllLines(events).Length);
    }

    [Theory]
    [InlineData("""{"description":[{"type":"text","text":"HIDDEN"}]}""")]
    [InlineData("""{"command":"dir","description":{"note":"HIDDEN"}}""")]
    public void A_description_that_is_not_plain_text_is_shown_with_the_request(string input)
    {
        TerminalSession tab = new(_p, new("powershell.exe", "x", _home.Root, null), TerminalKind.Chat);
        var request = ApprovalRequest.Parse(tab, "1", Encoding.UTF8.GetBytes($$"""{"tool_name":"mcp__x__y","tool_input":{{input}}}"""), DateTime.Now)!;
        Assert.Contains("HIDDEN", request.Summary + request.Detail);
    }

    [Fact] // 같은 이름이 두 번 적힌 settings.json — claude 는 읽는다
    public void Settings_with_a_repeated_name_do_not_stop_anything()
    {
        Profile good = new() { Id = "good", Name = "B" };
        foreach (var p in new[] { _p, good }) AttentionHooks.Ensure(p, enabled: true);
        string text = File.ReadAllText(Settings).TrimEnd();
        File.WriteAllText(Settings, text[..^1].TrimEnd() + ",\"model\":\"opus\",\"model\":\"sonnet\",\"env\":{\"A\":\"1\",\"A\":\"2\"}}");

        Assert.True(AttentionHooks.IsInstalled(_p));
        StatusLineProvisioner.Ensure(_p, showLine: true, bridge: true);
        Assert.Contains("cas-statusline.ps1", File.ReadAllText(Settings));
        ApiKeyAccount.Read(_p.ConfigDir); // 던지지 않는다

        ShellCommand command = new("powershell.exe", "x", _home.Root, null);
        TerminalService before = new();
        before.Open(_p, command, TerminalKind.Chat);
        before.Open(good, command, TerminalKind.Chat);
        before.SystemShuttingDown = true;
        before.Dispose();
        using TerminalService after = new();
        Assert.Equal(2, after.RestoreSessions([_p, good], (_, _) => command));
    }

    // ── 탭이 열려 있는 동안 설정을 끈다 ─────────────────────────────────────────────

    private ServiceProvider Services()
    {
        ServiceCollection services = new();
        services.AddSingleton<ProfileStore>().AddSingleton<ClaudeCliService>().AddSingleton<SessionStore>().AddSingleton<UsageService>()
            .AddSingleton<UsageHistory>().AddSingleton<TerminalService>().AddSingleton<LaunchService>().AddSingleton<UpdateCoordinator>()
            .AddSingleton<UsageMonitor>().AddSingleton<TerminalWorkspace>().AddSingleton<ApprovalService>().AddSingleton<McpWatchService>()
            .AddSingleton(_ => DispatchProxy.Create<IDialogService, Silent>()).AddSingleton<MainViewModel>();
        var provider = services.BuildServiceProvider();
        var store = provider.GetRequiredService<ProfileStore>();
        store.Load();
        store.Data.AutoUpdateCli = false;
        store.Data.ShareConfig = false;
        return provider;
    }

    public class Silent : DispatchProxy
    {
        public static readonly List<string> Errors = [];

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method!.Name == nameof(IDialogService.ShowError)) Errors.Add((string)args![0]!);
            if (method.Name == nameof(IDialogService.RunWithReport))
            {
                var work = (Func<IProgress<ProgressReport>, CancellationToken, Task>)args![2]!;
                return Finish(work(new Progress<ProgressReport>(), CancellationToken.None));
            }
            var type = method.ReturnType;
            if (type == typeof(Task<bool>)) return Task.FromResult(false);
            return type == typeof(void) || !type.IsValueType ? null : Activator.CreateInstance(type);

            static async Task<bool> Finish(Task work) { await work; return true; }
        }
    }

    [Fact]
    public void An_open_tab_keeps_its_hooks_and_status_when_the_settings_are_turned_off()
    {
        using var services = Services();
        var store = services.GetRequiredService<ProfileStore>();
        var launch = services.GetRequiredService<LaunchService>();
        var terminals = services.GetRequiredService<TerminalService>();
        store.Data.Profiles.Add(_p);
        store.Data.StatusLine = true;
        launch.SetOpensTabs(true);
        AttentionHooks.Ensure(_p, enabled: true);
        var tab = terminals.Open(_p, new ShellCommand("powershell.exe", "x", _home.Root, null), TerminalKind.Chat, attentionHooks: true);

        launch.SetOpensTabs(false);
        store.Data.StatusLine = false;
        launch.EnsureStatusLines();
        Assert.True(AttentionHooks.IsInstalled(_p));
        Assert.Contains("cas-statusline.ps1", File.ReadAllText(Settings));

        terminals.Close(tab); // 듣는 탭이 없으면 다음에 맞출 때 걷어 낸다
        launch.SetOpensTabs(false);
        Assert.False(AttentionHooks.IsInstalled(_p));
        Assert.False(File.Exists(Path.Combine(_p.ConfigDir, "cas-statusline.ps1")));
    }

    [Fact]
    public async Task Asking_again_while_claude_is_being_installed_adds_one_account()
    {
        using var services = Services();
        services.GetRequiredService<ProfileStore>().Data.OpenInApp = true;
        services.GetRequiredService<LaunchService>().CanHostTabs = true; // 로그인은 탭으로 연다(메시지 루프가 없어 띄우지 않는다)
        Assert.True(services.GetRequiredService<LaunchService>().OpensTabs);
        TaskCompletionSource<bool> install = new();
        typeof(ClaudeCliService).GetField("_installTask", BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(services.GetRequiredService<ClaudeCliService>(), install.Task);
        var main = services.GetRequiredService<MainViewModel>();

        for (int i = 0; i < 3; i++) main.CaptureCommand.Execute(null); // [이 PC 로그인 가져오기] — 로그인이 없어 새 계정 추가로 넘어간다
        install.SetResult(true);
        for (int i = 0; i < 100 && main.AddNewCommand.IsRunning; i++) await Task.Delay(20);

        Assert.Single(services.GetRequiredService<ProfileStore>().Data.Profiles);
    }

    // ── 설치된 버전 ────────────────────────────────────────────────────────────────

    private string FakeNative(string body)
    {
        Directory.CreateDirectory(ClaudeCli.NativeBinDir);
        string path = Path.Combine(ClaudeCli.NativeBinDir, "claude.cmd");
        File.WriteAllText(path, body);
        Pretend(path);
        return path;
    }

    private static async Task Until(Func<bool> done)
    {
        for (int i = 0; i < 400 && !done(); i++) await Task.Delay(50);
        Assert.True(done());
    }

    [Fact]
    public async Task The_shown_version_follows_the_file()
    {
        string path = FakeNative("@exit /b 1\r\n"); // 업데이트가 파일을 바꾸는 순간
        using var services = Services();
        var cli = services.GetRequiredService<ClaudeCliService>();
        await cli.RefreshAsync();
        await Task.Delay(1000);
        Assert.Null(cli.Version);

        File.WriteAllText(path, "@echo 2.1.340 (Claude Code)\r\n");
        await cli.RefreshAsync(); // 창을 다시 여는 것만으로
        await Until(() => cli.Version == "2.1.340");

        File.WriteAllText(path, "@echo 2.1.360 (Claude Code)\r\n"); // claude 가 스스로 업데이트했다
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));
        await cli.RefreshAsync();
        await Until(() => cli.Version == "2.1.360");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_update_that_changed_nothing_is_not_announced(bool changes)
    {
        string dir = ClaudeCli.NativeBinDir, version = Path.Combine(dir, "version.txt");
        FakeNative("@if \"%1\"==\"update\" (" + (changes ? $"echo 99.0.1>\"{version}\"& copy /b \"%~f0\"+,, \"%~f0\" >nul" : "rem") + ") else (type \"" + version + "\")\r\n");
        File.WriteAllText(version, "0.0.1\r\n");
        int port;
        using (TcpListener probe = new(IPAddress.Loopback, 0)) { probe.Start(); port = ((IPEndPoint)probe.LocalEndpoint).Port; }
        using HttpListener feed = new();
        feed.Prefixes.Add($"http://127.0.0.1:{port}/");
        feed.Start();
        _ = Task.Run(async () =>
        {
            var context = await feed.GetContextAsync();
            context.Response.OutputStream.Write("99.0.1"u8);
            context.Response.Close();
        });
        string real = ClaudeInstaller.ReleasesUrl;
        ClaudeInstaller.ReleasesUrl = $"http://127.0.0.1:{port}";
        try
        {
            using var services = Services();
            var cli = services.GetRequiredService<ClaudeCliService>();
            List<string> told = [];
            cli.Updated += told.Add;
            Silent.Errors.Clear();
            await cli.RefreshAsync();
            await cli.UpdateAsync();

            Assert.Equal(changes ? ["99.0.1"] : [], told);
            Assert.Equal(changes ? 0 : 1, Silent.Errors.Count); // 직접 누른 확인이면 안 됐다고 말한다
        }
        finally { ClaudeInstaller.ReleasesUrl = real; }
    }

    [Theory]
    [InlineData("{}", false)]
    [InlineData("""{"env":{"DISABLE_AUTOUPDATER":"1"}}""", true)] // 공식 문서가 알려 주는 끄는 방법
    [InlineData("""{"env":{"DISABLE_AUTOUPDATER":1}}""", true)]
    [InlineData("""{"env":{"DISABLE_UPDATES":"1"}}""", true)]
    [InlineData("""{"env":"?"}""", false)]
    public void Updates_the_user_turned_off_in_the_settings_file_stay_off(string settings, bool off)
    {
        File.WriteAllText(Path.Combine(_home.Home, ".claude", "settings.json"), settings);
        Assert.Equal(off, ClaudeCli.IsAutoUpdateDisabled());
    }

    [Fact]
    public void An_abandoned_download_is_cleaned_up_before_the_next_install()
    {
        string dir = Path.Combine(_home.Root, "downloads");
        Directory.CreateDirectory(dir);
        string old = Path.Combine(dir, "claude-2.1.340-win32-x64-1234.exe"), now = Path.Combine(dir, "claude-2.1.341-win32-x64-99.exe"),
            theirs = Path.Combine(dir, "claude-2.1.340-win32-x64.exe");
        foreach (string file in new[] { old, now, theirs }) File.WriteAllText(file, "");
        foreach (string file in new[] { old, theirs }) File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddDays(-2));

        ClaudeInstaller.RemoveLeftovers(dir);

        Assert.Equal([theirs, now], Directory.GetFiles(dir).Order()); // 다른 프로세스가 받는 중인 것과 claude 가 둔 것은 그대로
    }
}
