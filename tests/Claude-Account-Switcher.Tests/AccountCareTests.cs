using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using ClaudeAccountSwitcher.Models;
using ClaudeAccountSwitcher.Services;
using ClaudeAccountSwitcher.Services.Terminal;
using Xunit;

namespace ClaudeAccountSwitcher.Tests;

/// <summary>로그인 보호 · 공통 설정 · 폴더별 계정 · 추천 · 추이 · 권한 확인에 답하기 · 적어 준 명령.</summary>
[Collection("AppPaths")]
public sealed class AccountCareTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);

    private static string Login(string token, long expiresAt)
    {
        JsonNode root = JsonNode.Parse(FakeHome.Credentials(token))!;
        root["claudeAiOauth"]!["expiresAt"] = expiresAt;
        return root.ToJsonString();
    }

    private static void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    // ---------------- 로그인 보호 ----------------

    [Fact]
    public void Switching_away_does_not_replace_a_newer_saved_login_with_a_stale_home_login()
    {
        using var h = new FakeHome();
        h.LoginHome("old", "a@example.com");
        var store = new ProfileStore();
        store.Load();
        var a = store.CaptureCurrent("A");
        var b = store.CreateForLogin("B");
        FakeHome.LoginIsolated(b, "tok-b", "b@example.com");
        store.RefreshMetadata(b);

        // 새 창(계정 폴더)의 claude 가 토큰을 갱신했다. ~/.claude 는 예전 그대로인데 파일 시각만 더 새롭다.
        File.WriteAllText(a.CredentialsPath, Login("new", 1900000000000));
        File.WriteAllText(Path.Combine(h.Home, ".claude", ".credentials.json"), Login("old", 1800000000000));

        store.SwitchTo(b);
        Assert.Equal("new", FakeHome.StoredToken(a));
    }

    [Fact]
    public void Launching_takes_a_newer_home_login_of_the_same_account_and_backs_up_the_old_one()
    {
        using var h = new FakeHome();
        h.LoginHome("old", "a@example.com");
        var store = new ProfileStore();
        store.Load();
        var a = store.CaptureCurrent("A");
        string home = Path.Combine(h.Home, ".claude", ".credentials.json");

        File.WriteAllText(home, Login("newer", 1950000000000));
        store.RefreshLoginFromHome(a);
        Assert.Equal("newer", FakeHome.StoredToken(a));
        Assert.Contains(Directory.GetFiles(AppPaths.BackupsDir, "*", SearchOption.AllDirectories), f => File.ReadAllText(f).Contains("\"old\""));

        // ~/.claude 가 다른 사람의 로그인이면 가져오지 않는다.
        h.LoginHome("other", "z@example.com");
        File.WriteAllText(home, Login("other", 1990000000000));
        store.RefreshLoginFromHome(a);
        Assert.Equal("newer", FakeHome.StoredToken(a));
    }

    // ---------------- 공통 설정 ----------------

    private static Profile SharedSetup(FakeHome h)
    {
        string claude = Path.Combine(h.Home, ".claude");
        Write(Path.Combine(claude, "CLAUDE.md"), "be kind");
        Write(Path.Combine(claude, "skills", "mine", "SKILL.md"), "skill");
        Write(Path.Combine(claude, "skills", "synced", "x", "SKILL.md"), "cloud");
        Write(Path.Combine(claude, "agents", "helper.md"), "agent v1");
        Write(Path.Combine(claude, "commands", "taken.md"), "home");
        Write(Path.Combine(h.Home, ".claude.json"), """{"numStartups":1,"mcpServers":{"files":{"command":"files.exe"},"dup":{"command":"home.exe"}}}""");
        Profile p = new() { Id = "p1", Name = "A" };
        Write(Path.Combine(p.ConfigDir, "commands", "taken.md"), "account's own");
        Write(Path.Combine(p.ConfigDir, "CLAUDE.md"), "account memory");
        Write(p.ClaudeJsonPath, """{"oauthAccount":{"emailAddress":"a@example.com"},"mcpServers":{"dup":{"command":"own.exe"}}}""");
        return p;
    }

    [Fact]
    public void Shared_setup_adds_what_is_missing_follows_changes_and_leaves_no_trace_when_turned_off()
    {
        using var h = new FakeHome();
        Profile p = SharedSetup(h);
        string claude = Path.Combine(h.Home, ".claude");
        string beforeJson = File.ReadAllText(p.ClaudeJsonPath);
        Assert.True(SharedConfig.HasAnything());

        SharedConfig.Apply(p, true);
        Assert.Equal("skill", File.ReadAllText(Path.Combine(p.ConfigDir, "skills", "mine", "SKILL.md")));
        Assert.False(Directory.Exists(Path.Combine(p.ConfigDir, "skills", "synced")));
        Assert.Equal("agent v1", File.ReadAllText(Path.Combine(p.ConfigDir, "agents", "helper.md")));
        Assert.Equal("account's own", File.ReadAllText(Path.Combine(p.ConfigDir, "commands", "taken.md")));
        string memory = File.ReadAllText(Path.Combine(p.ConfigDir, "CLAUDE.md"));
        Assert.StartsWith("@", memory);
        Assert.EndsWith("account memory", memory);
        var servers = JsonNode.Parse(File.ReadAllText(p.ClaudeJsonPath))!["mcpServers"]!;
        Assert.Equal("files.exe", (string?)servers["files"]!["command"]);
        Assert.Equal("own.exe", (string?)servers["dup"]!["command"]);

        SharedConfig.Apply(p, true); // 다시 해도 늘어나지 않는다
        Assert.Equal(memory, File.ReadAllText(Path.Combine(p.ConfigDir, "CLAUDE.md")));

        Write(Path.Combine(claude, "agents", "helper.md"), "agent v2");
        Write(Path.Combine(claude, "agents", "second.md"), "second");
        SharedConfig.Apply(p, true);
        Assert.Equal("agent v2", File.ReadAllText(Path.Combine(p.ConfigDir, "agents", "helper.md")));

        Write(Path.Combine(p.ConfigDir, "agents", "second.md"), "edited here"); // 사용자가 고친 복사본은 사용자의 것
        SharedConfig.Apply(p, true);
        SharedConfig.Apply(p, false);
        Assert.Equal("edited here", File.ReadAllText(Path.Combine(p.ConfigDir, "agents", "second.md")));
        Assert.False(File.Exists(Path.Combine(p.ConfigDir, "agents", "helper.md")));
        Assert.False(Path.Exists(Path.Combine(p.ConfigDir, "skills", "mine")));
        Assert.Equal("account memory", File.ReadAllText(Path.Combine(p.ConfigDir, "CLAUDE.md")));
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(beforeJson), JsonNode.Parse(File.ReadAllText(p.ClaudeJsonPath))));
        Assert.False(File.Exists(Path.Combine(p.ConfigDir, ".cas-shared.json")));
        Assert.Equal("skill", File.ReadAllText(Path.Combine(claude, "skills", "mine", "SKILL.md"))); // 원본은 그대로
    }

    [Fact]
    public void Deleting_or_moving_an_account_folder_never_touches_the_shared_originals()
    {
        using var h = new FakeHome();
        Profile p = SharedSetup(h);
        SharedConfig.Apply(p, true);
        Assert.True(Junction.IsLink(Path.Combine(p.ConfigDir, "skills", "mine")));

        string moved = Path.Combine(h.Data, "moved");
        Directory.Move(p.ConfigDir, moved);       // 계정 삭제(되돌리기용 보관)
        Junction.DeleteTree(moved);               // 30일 뒤 정리
        Assert.False(Directory.Exists(moved));
        Assert.Equal("skill", File.ReadAllText(Path.Combine(h.Home, ".claude", "skills", "mine", "SKILL.md")));
    }

    // ---------------- 폴더별 계정 · 추천 · 추이 ----------------

    [Fact]
    public void A_folder_uses_the_nearest_assigned_account()
    {
        AppData data = new();
        data.Profiles.AddRange([new Profile { Id = "a", Name = "A" }, new Profile { Id = "b", Name = "B" }]);
        FolderAccounts.Set(data, @"C:\work\", "a");
        FolderAccounts.Set(data, @"C:\work\home", "b");
        FolderAccounts.Set(data, @"D:\", "gone");
        Assert.Equal("a", FolderAccounts.Find(data, @"c:\WORK\x")!.Id);
        Assert.Equal("b", FolderAccounts.Find(data, @"C:\work\home\deep")!.Id);
        Assert.Null(FolderAccounts.Find(data, @"C:\workshop"));
        Assert.Null(FolderAccounts.Find(data, @"D:\x")); // 지워진 계정
        FolderAccounts.Remove(data, @"C:\work\home\");
        Assert.Equal("a", FolderAccounts.Find(data, @"C:\work\home")!.Id);
    }

    private static SessionUsage Usage(double? session, double weekly) =>
        new(session is { } s ? new UsageWindow(s, Now.AddHours(2)) : null, new UsageWindow(weekly, Now.AddDays(2)), []);

    [Fact]
    public void The_suggested_account_is_the_one_whose_tightest_limit_has_most_room()
    {
        Profile a = new() { Id = "a", Name = "A", LastUsage = Usage(90, 5) }, b = new() { Id = "b", Name = "B", LastUsage = Usage(60, 70) };
        Profile gone = new() { Id = "c", Name = "C", LastUsage = Usage(100, 100), NeedsRelogin = true }, empty = new() { Id = "d", Name = "D", LastUsage = Usage(0, 50) };
        Assert.Equal("b", AccountAdvisor.Best([a, b, gone, empty], Now)!.Id);
        Assert.Equal("a", AccountAdvisor.Best([a, b, gone, empty], Now, "b")!.Id);
        Assert.Null(AccountAdvisor.Best([gone, empty], Now));
        Assert.Equal(50, AccountAdvisor.Headroom(new SessionUsage(new UsageWindow(0, Now.AddMinutes(-1)), new UsageWindow(50, Now.AddDays(1)), []), Now)); // 이미 풀렸다
    }

    [Fact]
    public void A_low_limit_is_announced_once_until_it_refills()
    {
        using var h = new FakeHome();
        var store = new ProfileStore();
        store.Load();
        Profile p = new() { Id = "a", Name = "A" };
        store.Data.Profiles.Add(p);
        UsageMonitor monitor = new(store, new UsageService(), new UsageHistory(), new TerminalService());
        List<LowUsageAlert> alerts = [];
        monitor.RunningLow += alerts.Add;

        monitor.Observe(p, Usage(8, 80)); // 켰을 때 이미 낮다 — 조용히
        monitor.Observe(p, Usage(100, 80));
        Assert.Empty(alerts);
        monitor.Observe(p, Usage(9, 80));
        monitor.Observe(p, Usage(11, 80)); // 언저리를 오가도
        monitor.Observe(p, Usage(9, 80));
        Assert.False(Assert.Single(alerts).Weekly);
        monitor.Observe(p, Usage(100, 80));
        monitor.Observe(p, Usage(7, 9));   // 둘 다면 주간을 말한다
        Assert.Equal(2, alerts.Count);
        Assert.True(alerts[1].Weekly);
    }

    [Fact]
    public void Usage_history_survives_a_restart_and_counts_how_often_the_limit_ran_out()
    {
        using var h = new FakeHome();
        UsageHistory history = new();
        double[] values = [50, 0, 0, 100, 40, 0];
        for (int i = 0; i < values.Length; i++) history.Add("a", Usage(values[i], 60), Now.AddMinutes(i * 40));
        history.Add("b", Usage(10, 10), Now);

        var samples = new UsageHistory().For("a", Now.AddDays(-1));
        Assert.Equal(2, UsageHistory.CountRunOuts(samples, weekly: false));
        Assert.Equal(0, UsageHistory.CountRunOuts(samples, weekly: true));
        Assert.NotEmpty(UsageHistory.Lines(samples, weekly: false));
        Assert.Empty(new UsageHistory().For("a", Now.AddDays(1)));
    }

    [Fact]
    public void Tabs_of_one_account_agree_on_the_newest_limit_any_of_them_heard()
    {
        UsageWindow W(double left, double resetsInHours) => new(left, Now.AddHours(resetsInHours));
        SessionUsage known = new(W(80, 3), W(60, 48), []);

        var merged = SessionUsage.Merge(known, W(55, 3), null, Now);              // 다른 탭이 답을 받았다: 같은 한도에서 더 줄었다
        Assert.Equal((55, 60), (merged.Session!.RemainingPercent, merged.Weekly!.RemainingPercent));
        Assert.Same(merged, SessionUsage.Merge(merged, W(80, 3), W(60, 48), Now)); // 오래 쉬던 탭이 예전 값을 다시 알려도 되돌아가지 않는다
        Assert.Equal(100, SessionUsage.Merge(merged, W(100, 5), null, Now).Session!.RemainingPercent);   // 새 5시간 한도가 시작됐다
        Assert.Equal(55, SessionUsage.Merge(merged, W(100, -1), null, Now).Session!.RemainingPercent);   // 이미 지난 한도의 값은 버린다
        Assert.Equal(30, SessionUsage.Merge(new(W(5, -1), null, []), W(30, 4), null, Now).Session!.RemainingPercent); // 알던 값이 지난 것
        Assert.Equal(70, SessionUsage.Merge(new(new UsageWindow(100, null), null, []), W(70, 5), null, Now).Session!.RemainingPercent); // 한도가 막 시작됐다
        Assert.Equal(40, SessionUsage.Merge(null, W(40, 2), null, Now).Session!.RemainingPercent);
    }

    [Fact]
    public void A_limit_heard_in_one_tab_shows_in_every_tab_of_that_account()
    {
        using var h = new FakeHome();
        var store = new ProfileStore();
        store.Load();
        Profile a = new() { Id = "a", Name = "A" }, b = new() { Id = "b", Name = "B" };
        store.Data.Profiles.AddRange([a, b]);
        using TerminalService terminals = new();
        ViewModels.TerminalWorkspace workspace = new(terminals, store, null!, new UsageService(), null!, null!);
        List<string> changed = [];
        workspace.UsageReported += p => changed.Add(p.Id);
        Directory.CreateDirectory(AppPaths.TerminalStatusDir);
        ShellCommand idle = new("cmd.exe", "/D /Q", h.Root, null);
        // 프로그램을 띄우지 않은 탭(상태 파일을 읽는 길만 본다).
        TerminalSession one = new(a, idle, TerminalKind.Chat), two = new(a, idle, TerminalKind.Chat), other = new(b, idle, TerminalKind.Chat);
        foreach (var session in (TerminalSession[])[one, two, other]) terminals.Sessions.Add(session);

        long reset = DateTimeOffset.Now.AddHours(3).ToUnixTimeSeconds();
        File.WriteAllText(two.StatusFile, """{"rate_limits":{"five_hour":{"used_percentage":37,"resets_at":RESET}}}""".Replace("RESET", reset.ToString()));
        terminals.ReadNow();

        Assert.Equal(["a"], changed);
        Assert.Null(one.Status);                                   // 첫 탭은 아무것도 듣지 못했지만
        Assert.Equal(63, a.LastUsage!.Session!.RemainingPercent);   // 계정의 값은 같다 — 막대는 이 값을 그린다
        Assert.Null(b.LastUsage);
        foreach (var session in (TerminalSession[])[one, two, other]) session.Dispose();
    }

    [Theory]
    [InlineData("""{"loggedIn":true,"authMethod":"claude.ai"}""", true)]
    [InlineData("""{"loggedIn":true,"authMethod":"api_key"}""", false)]
    [InlineData("""{"loggedIn":false}""", false)]
    [InlineData("not json", false)]
    public void Only_a_real_subscription_login_counts_as_moved_to_the_credential_store(string output, bool expected) =>
        Assert.Equal(expected, CredentialStoreCheck.ParseLoggedIn(output));

    // ---------------- 권한 확인에 답하기 ----------------

    [Theory]
    [InlineData("allow", "allow")]
    [InlineData("deny", "deny")]
    [InlineData("pass", null)]
    public void The_hook_waits_for_the_app_and_returns_its_decision(string answer, string? behavior)
    {
        using var h = new FakeHome();
        Profile p = new() { Id = "hook", Name = "A" };
        AttentionHooks.Ensure(p, enabled: true);
        string status = Path.Combine(h.Root, "tab.json");
        File.WriteAllText(AttentionHooks.OwnerFile(status), Environment.ProcessId.ToString());

        using var hook = StartHook(p, status, """{"hook_event_name":"PermissionRequest","tool_name":"Bash","tool_input":{"command":"echo 한글","description":"인사"}}""");
        string id = WaitForRequest(status);
        TerminalSession session = new(p, new ShellCommand("cmd.exe", "", h.Root, null), TerminalKind.Chat);
        var request = ApprovalRequest.Parse(session, id, File.ReadAllBytes(AttentionHooks.AskFile(status, id)), DateTime.Now)!;
        Assert.Equal(("Bash", "인사", "echo 한글"), (request.Tool, request.Summary, request.Detail));
        Assert.False(hook.HasExited);

        File.WriteAllText(AttentionHooks.AnswerFile(status, id), answer);
        string output = hook.StandardOutput.ReadToEnd().Trim();
        Assert.True(hook.WaitForExit(15000));
        Assert.Equal(behavior, output.Length == 0 ? null : (string?)JsonNode.Parse(output)!["hookSpecificOutput"]!["decision"]!["behavior"]);
        Assert.Empty(Directory.GetFiles(h.Root, "tab.json.a*"));
        session.Dispose();
    }

    [Fact]
    public void The_hook_does_not_wait_for_an_app_that_is_gone()
    {
        using var h = new FakeHome();
        Profile p = new() { Id = "hook", Name = "A" };
        AttentionHooks.Ensure(p, enabled: true);
        string status = Path.Combine(h.Root, "tab.json");
        using (var gone = Process.Start(new ProcessStartInfo("cmd.exe", "/c exit") { CreateNoWindow = true, UseShellExecute = false })!)
        {
            gone.WaitForExit();
            File.WriteAllText(AttentionHooks.OwnerFile(status), gone.Id.ToString());
        }
        using var hook = StartHook(p, status, """{"hook_event_name":"PermissionRequest","tool_name":"Bash","tool_input":{"command":"x"}}""");
        Assert.Equal("", hook.StandardOutput.ReadToEnd().Trim());
        Assert.True(hook.WaitForExit(15000));
        Assert.Null(AttentionHooks.ParseRequestId(File.ReadAllLines(AttentionHooks.EventsFile(status))[0]));
    }

    [Fact]
    public void Everything_that_would_run_is_shown_when_there_is_more_than_a_command()
    {
        using var h = new FakeHome();
        TerminalSession session = new(new Profile { Id = "p", Name = "A" }, new ShellCommand("cmd.exe", "", h.Root, null), TerminalKind.Chat);
        string Detail(string json) => ApprovalRequest.Parse(session, "1", Encoding.UTF8.GetBytes(json), DateTime.Now)!.Detail;
        Assert.Equal("command: x\ndangerouslyDisableSandbox: true", Detail("""{"tool_name":"Bash","tool_input":{"command":"x","description":"d","dangerouslyDisableSandbox":true}}"""));
        Assert.Equal("file_path: C:/a\ncontent: hi", Detail("""{"tool_name":"Write","tool_input":{"file_path":"C:/a","content":"hi"}}"""));
        Assert.Null(ApprovalRequest.Parse(session, "1", "{"u8.ToArray(), DateTime.Now));
        session.Dispose();
    }

    private static Process StartHook(Profile p, string status, string stdin)
    {
        ProcessStartInfo info = new("powershell.exe")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true,
            ArgumentList = { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", Path.Combine(p.ConfigDir, "cas-hook.ps1") },
        };
        info.Environment["CAS_STATUS_FILE"] = status;
        var process = Process.Start(info)!;
        process.StandardInput.BaseStream.Write(Encoding.UTF8.GetBytes(stdin));
        process.StandardInput.Close();
        return process;
    }

    private static string WaitForRequest(string status)
    {
        string events = AttentionHooks.EventsFile(status);
        for (int i = 0; i < 1200; i++, Thread.Sleep(100)) // 바쁜 기계에서는 PowerShell 이 켜지는 데만 십몇 초가 걸린다
        {
            if (File.Exists(events) && File.ReadAllText(events) is { Length: > 0 } text && text.EndsWith('\n')) return AttentionHooks.ParseRequestId(text.Split('\n')[0])!;
        }
        throw new TimeoutException();
    }

    // ---------------- 적어 준 명령 ----------------

    [Fact]
    public void Commands_come_from_shell_blocks_of_the_last_answer_only()
    {
        using var h = new FakeHome();
        string path = Path.Combine(h.Root, "chat.jsonl");
        static string Line(string type, string text) => new JsonObject
        {
            ["type"] = type, ["message"] = new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }) },
        }.ToJsonString();
        File.WriteAllLines(path,
        [
            Line("assistant", "```powershell\nold\n```"),
            Line("user", "다음은?"),
            Line("assistant", "1. 붙여 넣으세요\n\n   ```powershell\n   PS C:\\> $x = \"가 나\"\n   if ($x) {\n     $x\n   }\n   ```\n\n출력:\n```\nnot a command\n```\n```json\n{}\n```"),
            """{"type":"user","message":{"content":[{"type":"tool_result","content":"ok"}]}}""",
            Line("assistant", "```bash\n$ ls -la\n```\n```cmd\ndir\n```"),
        ]);
        Assert.Equal(
            [new(CommandShell.PowerShell, "$x = \"가 나\"\nif ($x) {\n  $x\n}"), new(CommandShell.Bash, "ls -la"), new(CommandShell.Cmd, "dir")],
            CommandBlocks.FromTranscript(path));
    }

    /// <summary>
    /// 셸이 남긴 글이 바란 것과 같아질 때까지 기다린다. PowerShell 은 바쁜 기계에서 처음 켜질 때 십몇 초가 걸리기도 한다 — 시간을 짧게 정해 두면
    /// 멀쩡한 셸이 떨어진다. 끝내 다르면 셸의 화면을 보여 준다.
    /// </summary>
    private static async Task WaitForText(string path, string expected, StringBuilder screen)
    {
        string? text = null;
        for (var watch = System.Diagnostics.Stopwatch.StartNew(); watch.Elapsed < TimeSpan.FromSeconds(120); await Task.Delay(100))
        {
            try
            {
                text = File.ReadAllText(path).Trim();
            }
            catch (IOException) // 아직 없거나 셸이 쓰는 중
            {
                continue;
            }
            if (text == expected) return;
        }
        lock (screen) Assert.Fail($"바란 것: {expected}\n남긴 것: {text ?? "(없음)"}\n화면: {screen}");
    }

    [Fact]
    public void A_command_number_is_never_read_as_a_number_by_the_shell()
    {
        using var h = new FakeHome();
        for (int i = 0; i < 200; i++)
            Assert.Matches("^\\. claude-run [a-z][0-9a-f]+$", CommandBlocks.Prepare(new CommandBlock(CommandShell.PowerShell, "ls")).Line);
    }

    [Fact]
    public async Task A_command_with_quotes_and_lines_runs_as_written_in_a_real_shell()
    {
        using var h = new FakeHome();
        Profile p = new() { Id = "run", Name = "A" };
        Directory.CreateDirectory(p.ConfigDir);
        foreach (var kind in (CommandShell[])[CommandShell.PowerShell, CommandShell.Cmd])
        {
            string proof = Path.Combine(h.Root, kind + ".txt");
            string text = kind == CommandShell.PowerShell
                ? $"$a = \"it's 가\"\n$a + '|' + $env:CLAUDE_CONFIG_DIR | Set-Content -Encoding utf8 '{proof}'"
                : $"set A=two words\n>\"{proof}\" echo %A%^|%CLAUDE_CONFIG_DIR%";
            var (shell, line) = CommandBlocks.Prepare(new CommandBlock(kind, text));
            var command = Launcher.PrepareShell(p, h.Root, shell, line);
            StringBuilder screen = new();
            using PseudoConsole console = PseudoConsole.Start(command.CommandLine, command.WorkingDirectory, null, 120, 30,
                data => { lock (screen) screen.Append(Encoding.UTF8.GetString(data.Span)); }, _ => { });
            await WaitForText(proof, (kind == CommandShell.PowerShell ? "it's 가" : "two words") + "|" + p.ConfigDir, screen);
        }
    }

    [Fact]
    public async Task The_next_command_runs_in_the_same_shell_and_keeps_its_variables()
    {
        using var h = new FakeHome();
        Profile p = new() { Id = "run", Name = "A" };
        Directory.CreateDirectory(p.ConfigDir);
        string proof = Path.Combine(h.Root, "second.txt");
        StringBuilder screen = new();
        var (_, first) = CommandBlocks.Prepare(new CommandBlock(CommandShell.PowerShell, "$who = '가나'; Write-Output ('first' + '-done')"));
        var command = Launcher.PrepareShell(p, h.Root, ShellKind.PowerShell, first);
        using PseudoConsole console = PseudoConsole.Start(command.CommandLine, command.WorkingDirectory, null, 120, 30,
            data => { lock (screen) screen.Append(Encoding.UTF8.GetString(data.Span)); }, _ => { });
        for (int i = 0; i < 1200; i++, await Task.Delay(100)) lock (screen) if (screen.ToString().Contains("PS ")) break;

        console.Write("half typed"u8); // 사용자가 치다 만 글
        for (int i = 0; i < 600; i++, await Task.Delay(100)) lock (screen) if (screen.ToString().Contains("half")) break; // 셸이 받아 화면에 비칠 때까지
        await Task.Delay(300);
        var (_, second) = CommandBlocks.Prepare(new CommandBlock(CommandShell.PowerShell, $"$who | Set-Content -Encoding utf8 '{proof}'"));
        console.Write(Encoding.UTF8.GetBytes(Launcher.ClearTypedKeys + second + "\r"));
        await WaitForText(proof, "가나", screen);
    }

    [Fact]
    public void A_worktree_tab_asks_claude_for_a_worktree()
    {
        using var h = new FakeHome();
        Profile p = new() { Id = "w", Name = "A" };
        Assert.Contains("--worktree", Launcher.PrepareInProfile(p, h.Root, ShellKind.PowerShell, false, false, worktree: true).Arguments);
        Assert.DoesNotContain("--worktree", Launcher.PrepareInProfile(p, h.Root, ShellKind.PowerShell, false, false).Arguments);
    }
}
