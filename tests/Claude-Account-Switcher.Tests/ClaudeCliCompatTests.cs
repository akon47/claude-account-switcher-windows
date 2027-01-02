using System.Diagnostics;
using System.IO;
using System.Text.Json.Nodes;
using ClaudeAccountSwitcher.Services;
using Xunit;
using Xunit.Abstractions;

namespace ClaudeAccountSwitcher.Tests;

/// <summary>
/// 진짜 Claude Code 와 맞는지: 앱이 전환해 둔 가짜 홈을 실제 <c>claude auth status --json</c> 이 어떻게 읽는지 본다.
/// 네트워크에 나가지 않는다(파일만 읽는 명령). Claude Code 가 로그인 파일의 자리·이름·필드를 바꾸면 여기서 깨진다.
/// CAS_CLAUDE_EXE 에 claude.exe 경로가 있을 때만 돈다(없으면 아무것도 하지 않고 통과) — ci/vm-test.ps1 이 최신 claude 를 받아 넣어 준다.
/// </summary>
[Collection("AppPaths")]
public class ClaudeCliCompatTests(ITestOutputHelper output)
{
    private static readonly string? ClaudeExe = Environment.GetEnvironmentVariable("CAS_CLAUDE_EXE");

    private JsonObject AuthStatus(string home, string? configDir = null)
    {
        var psi = new ProcessStartInfo(ClaudeExe!, "auth status --json")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            WorkingDirectory = home,
        };
        // claude 는 홈을 USERPROFILE 로 찾는다. 시험 PC 의 진짜 로그인·키가 끼어들지 않게 관련 변수를 비운다.
        psi.Environment["USERPROFILE"] = home;
        psi.Environment["HOME"] = home;
        foreach (string v in new[] { "CLAUDE_CONFIG_DIR", "ANTHROPIC_API_KEY", "ANTHROPIC_AUTH_TOKEN", "ANTHROPIC_BASE_URL", "CLAUDE_CODE_OAUTH_TOKEN" })
            psi.Environment.Remove(v);
        if (configDir is not null) psi.Environment["CLAUDE_CONFIG_DIR"] = configDir;
        psi.Environment["DISABLE_AUTOUPDATER"] = "1";

        using var p = Process.Start(psi)!;
        string stdout = p.StandardOutput.ReadToEnd();
        string stderr = p.StandardError.ReadToEnd();
        Assert.True(p.WaitForExit(60_000), "claude auth status did not finish in 60s");
        output.WriteLine(stdout);
        if (stderr.Length > 0) output.WriteLine("stderr: " + stderr);
        return JsonNode.Parse(stdout)!.AsObject();
    }

    [Fact]
    public void Claude_reads_the_account_the_app_switched_to()
    {
        if (ClaudeExe is null) return;
        using var h = new FakeHome();
        h.LoginHome("sk-ant-oat01-fake-a", "a@example.com");
        var store = new ProfileStore();
        store.Load();
        var a = store.CaptureCurrent("A");
        var b = store.CreateForLogin("B");
        FakeHome.LoginIsolated(b, "sk-ant-oat01-fake-b", "b@example.com");
        store.RefreshMetadata(b);

        store.SwitchTo(b);
        var status = AuthStatus(h.Home);
        Assert.True(status["loggedIn"]!.GetValue<bool>());
        Assert.Equal("b@example.com", status["email"]?.GetValue<string>());
        Assert.Equal("max", status["subscriptionType"]?.GetValue<string>());

        store.SwitchTo(a);
        Assert.Equal("a@example.com", AuthStatus(h.Home)["email"]?.GetValue<string>());
    }

    [Fact]
    public void Claude_reads_an_isolated_profile_folder()
    {
        if (ClaudeExe is null) return;
        using var h = new FakeHome();
        var store = new ProfileStore();
        store.Load();
        var b = store.CreateForLogin("B");
        FakeHome.LoginIsolated(b, "sk-ant-oat01-fake-b", "b@example.com");

        var status = AuthStatus(h.Home, b.ConfigDir);
        Assert.True(status["loggedIn"]!.GetValue<bool>());
        Assert.Equal("b@example.com", status["email"]?.GetValue<string>());
        // claude 가 보는 로그인 만료일 = 앱이 refreshTokenExpiresAt 에서 읽는 값
        Assert.Equal(
            DateTimeOffset.FromUnixTimeMilliseconds(1900000000000).UtcDateTime,
            DateTime.Parse(status["loginExpiresAt"]!.GetValue<string>(), null, System.Globalization.DateTimeStyles.AdjustToUniversal));
    }

    [Fact]
    public void Claude_uses_the_api_key_the_app_put_on_home()
    {
        if (ClaudeExe is null) return;
        using var h = new FakeHome();
        h.LoginHome("sk-ant-oat01-fake-a", "a@example.com");
        var store = new ProfileStore();
        store.Load();
        store.CaptureCurrent("A");
        var api = store.CreateApiKey("API", new ApiKeySettings("sk-ant-api03-fake-key-000000000000"));

        store.SwitchTo(api);
        var status = AuthStatus(h.Home);
        Assert.True(status["loggedIn"]!.GetValue<bool>());
        Assert.NotEqual("claude.ai", status["authMethod"]?.GetValue<string>());
    }

    /// <summary>탭에서 claude 를 스스로 끝내면 셸도 끝난다(그래서 탭이 닫힌다). claude 가 이때 종료 코드를 바꾸면 여기서 깨진다.</summary>
    [Theory]
    [InlineData("exit\r")]
    [InlineData("/exit\r")]
    [InlineData("\u0003", "\u0003")]
    public async Task Leaving_claude_ends_the_shell_of_its_tab(params string[] keys)
    {
        if (ClaudeExe is null) return;
        using var h = new FakeHome();
        Models.Profile p = new() { Id = "p", Name = "A" };
        string work = Directory.CreateDirectory(Path.Combine(h.Root, "work")).FullName, config = Path.Combine(p.ConfigDir, ".claude.json");
        Directory.CreateDirectory(p.ConfigDir);
        File.WriteAllText(config, new JsonObject
        {
            ["hasCompletedOnboarding"] = true, ["theme"] = "dark",
            ["projects"] = new JsonObject { [work.Replace('\\', '/')] = new JsonObject { ["hasTrustDialogAccepted"] = true } },
        }.ToJsonString());
        ApiKeyAccount.Write(p.ConfigDir, new ApiKeySettings("sk-ant-api03-fake-0000000000000000000000", BaseUrl: "http://127.0.0.1:9"));
        ClaudeCli.PathOverride = ClaudeExe;
        try
        {
            var command = Launcher.PrepareInProfile(p, work, Models.ShellKind.PowerShell, false, false, closeOnExit: true);
            Dictionary<string, string?> environment = Environment.GetEnvironmentVariables().Keys.Cast<string>()
                .Where(k => k.StartsWith("CLAUDE", StringComparison.OrdinalIgnoreCase) || k.StartsWith("ANTHROPIC", StringComparison.OrdinalIgnoreCase)).ToDictionary(k => k, _ => (string?)null);
            (environment["USERPROFILE"], environment["DISABLE_AUTOUPDATER"], environment["CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC"]) = (h.Home, "1", "1");
            System.Text.StringBuilder screen = new();
            TaskCompletionSource<int> exited = new();
            string Text() { lock (screen) return screen.ToString(); }
            using var pty = Services.Terminal.PseudoConsole.Start(command.CommandLine, work, environment, 120, 40,
                data => { lock (screen) screen.Append(System.Text.Encoding.UTF8.GetString(data.Span)); }, code => exited.TrySetResult(code));
            for (int i = 0; i < 300 && !Text().Contains('❯'); i++) await Task.Delay(100);
            await Task.Delay(1500); // 입력칸이 뜬 뒤에도 잠깐은 키를 받지 않는다
            Assert.False(exited.Task.IsCompleted, Text());
            foreach (string key in keys)
            {
                foreach (char c in key) { pty.Write(System.Text.Encoding.UTF8.GetBytes(c.ToString())); await Task.Delay(60); }
                await Task.Delay(300);
            }
            output.WriteLine(Text());
            Assert.Equal(0, await exited.Task.WaitAsync(TimeSpan.FromSeconds(20)));
        }
        finally { ClaudeCli.PathOverride = null; }
    }
}
