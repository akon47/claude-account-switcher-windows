using System.Diagnostics;
using System.IO;
using System.Text.Json.Nodes;
using ClaudeAccountSwitcher.Models;
using ClaudeAccountSwitcher.Services;
using ClaudeAccountSwitcher.Services.Terminal;
using ClaudeAccountSwitcher.ViewModels;
using Xunit;

namespace ClaudeAccountSwitcher.Tests;

/// <summary>MCP 서버가 바뀌었을 때: 돌고 있는 계정에도 맞추기 · 탭이 알아채기 · 같은 자리에서 대화를 이어 다시 시작하기.</summary>
[Collection("AppPaths")]
public class McpTests : IDisposable
{
    private const string SessionId = "0b6f3c1e-58a4-4f0e-9a51-6d2f0c7a9e11";
    private const string OneServer = """{"mcpServers":{"hq":{"type":"http","url":"http://127.0.0.1:9/mcp"}}}""";

    private readonly FakeHome _home = new();
    private readonly TerminalService _terminals = new();
    private readonly Profile _profile = new() { Id = "acct", Name = "A" };
    private readonly string _folder;

    public McpTests()
    {
        _folder = Path.Combine(_home.Root, "work", "shop");
        Directory.CreateDirectory(_folder);
        Directory.CreateDirectory(_profile.ConfigDir);
        File.WriteAllText(_profile.ClaudeJsonPath, """{"numStartups":3}""");
        File.WriteAllText(ClaudeConfig.HomeConfigPath, OneServer);
    }

    public void Dispose()
    {
        _terminals.Dispose();
        _home.Dispose();
    }

    private TerminalSession Open() => _terminals.Open(_profile, new ShellCommand("cmd.exe", "/D /C exit", _folder, null), TerminalKind.Chat);

    // 이 시험 프로세스를 그 계정에서 돌고 있는 claude 인 것처럼 적는다.
    private void PretendRunning(string sessionId = SessionId, string version = "2.1.358", string status = "idle")
    {
        using var me = Process.GetCurrentProcess();
        string dir = Path.Combine(_profile.ConfigDir, "sessions");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, me.Id + ".json"), new JsonObject
        {
            ["pid"] = me.Id, ["sessionId"] = sessionId, ["cwd"] = _folder, ["version"] = version, ["status"] = status, ["procStart"] = me.StartTime.ToFileTimeUtc().ToString(),
        }.ToJsonString());
    }

    private JsonNode? Server(string name) => JsonNode.Parse(File.ReadAllText(_profile.ClaudeJsonPath))!["mcpServers"]?[name];

    [Fact]
    public void Servers_reach_an_account_whose_claude_is_running_and_follow_removal()
    {
        PretendRunning();
        Assert.Equal(1, ClaudeSessions.LiveCount(_profile.ConfigDir));

        Assert.True(SharedConfig.ApplyMcp(_profile));
        Assert.Equal("http://127.0.0.1:9/mcp", (string?)Server("hq")!["url"]);
        Assert.Equal(3, (int)JsonNode.Parse(File.ReadAllText(_profile.ClaudeJsonPath))!["numStartups"]!);
        Assert.False(Directory.Exists(_profile.ClaudeJsonPath + ".lock"));

        File.WriteAllText(ClaudeConfig.HomeConfigPath, "{}");
        Assert.True(SharedConfig.ApplyMcp(_profile));
        Assert.Null(Server("hq"));
    }

    [Fact]
    public void Nothing_is_written_while_claude_holds_the_lock_and_an_abandoned_lock_is_cleared()
    {
        string held = _profile.ClaudeJsonPath + ".lock";
        Directory.CreateDirectory(held);
        Assert.False(SharedConfig.ApplyMcp(_profile));
        Assert.Null(Server("hq"));
        Assert.True(Directory.Exists(held)); // 남의 잠금은 치우지 않는다

        Directory.SetLastWriteTimeUtc(held, DateTime.UtcNow.AddSeconds(-30));
        Assert.True(SharedConfig.ApplyMcp(_profile));
        Assert.NotNull(Server("hq"));
    }

    [Fact]
    public void The_fingerprint_covers_every_place_claude_reads_and_nothing_else()
    {
        string Print() => McpServers.Fingerprint(_profile.ClaudeJsonPath, _folder)!;
        string start = Print();

        string key = _folder.Replace('\\', '/');
        File.WriteAllText(_profile.ClaudeJsonPath, """{"numStartups":4,"projects":{"KEY":{"mcpServers":{}},"C:/elsewhere":{"mcpServers":{"x":{"command":"x"}}}}}""".Replace("KEY", key));
        Assert.Equal(start, Print());

        File.WriteAllText(_profile.ClaudeJsonPath, """{"projects":{"KEY":{"mcpServers":{"x":{"command":"x"}}}}}""".Replace("KEY", key));
        string local = Print();
        Assert.NotEqual(start, local);

        File.WriteAllText(Path.Combine(_folder, ".mcp.json"), OneServer);
        Assert.NotEqual(local, Print());

        File.WriteAllText(_profile.ClaudeJsonPath, """{"projects":""");
        Assert.Null(McpServers.Fingerprint(_profile.ClaudeJsonPath, _folder)); // 쓰는 중인 파일을 "서버가 없다"로 읽지 않는다
    }

    [Fact]
    public async Task A_tab_learns_that_servers_changed_after_it_started()
    {
        ProfileStore store = new();
        store.Load();
        store.Data.ShareConfig = null;
        store.Data.Profiles.Add(_profile);
        using McpWatchService watch = new(_terminals, store);
        var tab = Open();
        await watch.CheckAsync();
        Assert.False(tab.McpChanged);

        string before = File.ReadAllText(_profile.ClaudeJsonPath);
        File.WriteAllText(_profile.ClaudeJsonPath, OneServer);
        await watch.CheckAsync();
        Assert.True(tab.McpChanged);

        File.WriteAllText(_profile.ClaudeJsonPath, before); // 되돌렸으면 다시 시작할 까닭이 없다
        await watch.CheckAsync();
        Assert.False(tab.McpChanged);

        store.Data.ShareConfig = true; // 이제 ~/.claude.json 의 서버가 이 계정에 들어오고, 탭도 그것을 안다
        await watch.CheckAsync();
        await watch.CheckAsync();
        Assert.NotNull(Server("hq"));
        Assert.True(tab.McpChanged);
    }

    [Fact]
    public void Restarting_keeps_the_place_the_name_and_the_conversation()
    {
        TerminalWorkspace workspace = new(_terminals, null!, null!, null!, null!, null!);
        var a = Open();
        var b = Open();
        var c = Open();
        b.CustomName = "결제";
        b.Status = new TerminalStatus(null, null, null, null, null, SessionId);
        workspace.Split(c, workspace.Find(a)!, SplitSide.Right);
        var group = workspace.Find(b)!;

        var fresh = workspace.Replace(b, b.Command, _terminals.Describe(b));
        Assert.Equal([a, fresh], group.Tabs);
        Assert.Same(fresh, group.Selected);
        Assert.Equal("결제", fresh.CustomName);
        Assert.Null(workspace.LastClosed); // 같은 대화를 [닫은 탭 다시 열기]로 두 번 열지 않게
        var remembered = RememberedTab.LoadAll().Single(t => t.Id == fresh.Id);
        Assert.Equal((SessionId, "결제"), (remembered.SessionId, remembered.Name));
        Assert.DoesNotContain(RememberedTab.LoadAll(), t => t.Id == b.Id);

        // 탭 하나뿐인 떼어 낸 창도 닫히지 않는다.
        var window = workspace.Detach(c)!;
        var again = workspace.Replace(c, c.Command, _terminals.Describe(c));
        Assert.Contains(window, workspace.Windows);
        Assert.Same(window, workspace.Find(again)!.Window);
    }

    [Fact]
    public void A_running_conversation_is_found_by_its_folder()
    {
        Assert.Empty(ClaudeSessions.LiveSessions(_profile.ConfigDir));
        PretendRunning();
        var live = ClaudeSessions.LiveSessions(_profile.ConfigDir);
        Assert.Equal(new LiveSession(SessionId, _folder, "2.1.358", RunsShell: false, Pid: live[0].Pid), Assert.Single(live));
        Assert.Same(live[0], ClaudeSessions.Find(live, null, _folder + "\\"));
        Assert.Null(ClaudeSessions.Find(live, "another", _folder)); // 다른 대화의 것을 이 탭의 것으로 보지 않는다

        PretendRunning(status: "shell"); // 뒤에서 명령이 돈다 — 다시 시작하기 전에 물어야 한다
        Assert.True(ClaudeSessions.LiveSessions(_profile.ConfigDir)[0].RunsShell);
    }

    [Theory]
    [InlineData("2.1.357", true)]
    [InlineData("2.1.358", false)]
    [InlineData("2.1.359", false)] // 설치된 것이 더 옛것이면 권하지 않는다
    [InlineData("?", false)]
    public async Task A_tab_offers_a_restart_only_when_a_newer_claude_is_installed(string running, bool offered)
    {
        var tab = Open();
        tab.Status = new TerminalStatus(null, null, null, null, null, SessionId);
        PretendRunning(version: running);
        ClaudeUpdateWatchService watch = new(_terminals, null!);

        await watch.CheckAsync(new Version(2, 1, 358));
        Assert.Equal(offered ? new ClaudeUpdate(running, "2.1.358") : null, tab.Update);

        await watch.CheckAsync(null); // 업데이트가 파일을 바꾸는 순간 — 알던 것을 지우지 않는다
        Assert.Equal(offered, tab.Update is not null);

        PretendRunning(version: "2.1.358");
        await watch.CheckAsync(new Version(2, 1, 358));
        Assert.Null(tab.Update);
    }

    [Theory]
    [InlineData("answer\r\n────❯\u00a0/reload-plugins      \r\n────\r\n  auto mode on", true)]
    [InlineData("────❯\u00a0my half written/reload-plugins   \r\n────", false)]
    [InlineData("────❯\u00a0/reload-plugins now\r\n────", false)]
    [InlineData("❯ /reload-plugins   \r\n  Reloaded\r\n────❯\u00a0  \r\n────", false)] // 지난번에 친 것이 위에 남아 있다
    public void Enter_is_sent_only_when_the_prompt_holds_nothing_but_the_command(string screen, bool expected)
    {
        Assert.Equal(expected, TerminalSession.PromptShows(screen, "/reload-plugins"));
        Assert.True(TerminalSession.PromptShows(screen, ""));
    }

    [Fact]
    public void Loading_in_place_makes_the_new_servers_the_starting_point()
    {
        var tab = Open();
        tab.ReportMcp("a:one:1");
        tab.ReportMcp("a:one:1,a:two:1");
        Assert.True(tab.McpChanged);
        Assert.False(tab.McpNeedsRestart);
        tab.MarkMcpLoaded();
        tab.ReportMcp("a:one:1,a:two:1");
        Assert.False(tab.McpChanged);
        tab.ReportMcp("a:one:1");
        Assert.True(tab.McpChanged && tab.McpNeedsRestart); // 뺀 서버는 불러오기로 떨어지지 않는다
    }

    [Theory]
    [InlineData("""{"mcpServers":{"a":{"url":"1"},"b":{"url":"2"}}}""", null, true)]
    [InlineData("""{"mcpServers":{"a":{"url":"1"}},"projects":{"KEY":{"mcpServers":{"b":{"url":"2"}}}}}""", null, true)] // claude mcp add 의 기본값(이 폴더만)
    [InlineData("""{"mcpServers":{}}""", null, false)]
    [InlineData("""{"mcpServers":{"a":{"url":"other"}}}""", null, false)]
    [InlineData("""{"mcpServers":{"a":{"url":"1"}},"projects":{"KEY":{"mcpServers":{"a":{"url":"2"}}}}}""", null, false)] // 같은 이름을 이 폴더 것으로 덮었다
    [InlineData("""{"mcpServers":{"a":{"url":"1"}}}""", """{"mcpServers":{"b":{"url":"2"}}}""", false)] // .mcp.json 은 켜질 때 묻는다
    public void Only_added_servers_can_be_loaded_without_a_restart(string account, string? project, bool expected)
    {
        string Print() => McpServers.Fingerprint(_profile.ClaudeJsonPath, _folder)!;
        File.WriteAllText(_profile.ClaudeJsonPath, """{"mcpServers":{"a":{"url":"1"}}}""");
        string loaded = Print();
        File.WriteAllText(_profile.ClaudeJsonPath, account.Replace("KEY", _folder.Replace('\\', '/')));
        if (project is not null) File.WriteAllText(Path.Combine(_folder, ".mcp.json"), project);
        Assert.NotEqual(loaded, Print());
        Assert.Equal(expected, McpServers.OnlyAdded(loaded, Print()));
    }

    // 진짜 claude 와 앱이 같은 파일을 동시에 고쳐도 어느 쪽 것도 사라지지 않아야 한다(CAS_CLAUDE_EXE 가 있을 때만).
    // claude 는 잠금을 오래 못 얻으면 "저장하지 못했다"(exit 1)고 말한다 — 저장했다고 한 것이 모두 남아 있는지 본다.
    [Fact]
    public async Task Claude_and_the_app_can_write_at_the_same_time()
    {
        if (Environment.GetEnvironmentVariable("CAS_CLAUDE_EXE") is not { } exe) return;
        const int Count = 6;
        System.Collections.Concurrent.ConcurrentQueue<(int Index, string Said)> saved = [];
        var claude = Task.Run(() =>
        {
            for (int i = 0; i < Count; i++)
            {
                ProcessStartInfo psi = new(exe, $"mcp add --scope user --transport http claude{i} http://127.0.0.1:9/mcp") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardInput = true, RedirectStandardError = true };
                foreach (string v in psi.Environment.Keys.Where(k => k.StartsWith("CLAUDE", StringComparison.Ordinal) || k.StartsWith("ANTHROPIC", StringComparison.Ordinal)).ToList()) psi.Environment.Remove(v);
                psi.Environment["USERPROFILE"] = psi.Environment["HOME"] = _home.Home;
                psi.Environment["CLAUDE_CONFIG_DIR"] = _profile.ConfigDir;
                psi.Environment["DISABLE_AUTOUPDATER"] = "1";
                using var p = Process.Start(psi)!;
                p.StandardInput.Close();
                string said = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
                p.WaitForExit();
                if (p.ExitCode == 0) saved.Enqueue((i, said));
            }
        });
        int written = 0;
        while (!claude.IsCompleted)
        {
            if (ClaudeConfig.Update(_profile.ClaudeJsonPath, root => { root["app" + written] = true; return true; })) written++;
            await Task.Delay(100);
        }
        await claude;

        var final = JsonNode.Parse(File.ReadAllText(_profile.ClaudeJsonPath))!;
        Assert.True(written > 10, $"only {written} writes overlapped");
        Assert.True(saved.Count >= Count / 2, $"claude saved only {saved.Count} of {Count}");
        foreach (var (i, said) in saved) Assert.True(final["mcpServers"]?["claude" + i] is not null, said);
        for (int i = 0; i < written; i++) Assert.NotNull(final["app" + i]);
    }
}
