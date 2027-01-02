using System.IO;
using System.IO.Compression;
using System.Text.Json.Nodes;
using ClaudeAccountSwitcher.Models;
using ClaudeAccountSwitcher.Services;
using ClaudeAccountSwitcher.Services.Terminal;
using Xunit;

namespace ClaudeAccountSwitcher.Tests;

/// <summary>
/// 밖에서 온 글이 명령·경로가 되지 않게 막는 것들(남에게 받은 대화 번들 · 화면에 비친 경로 · 계정 이름)과, 같은 로그인의 두 사본
/// (~/.claude 와 계정 폴더)을 어긋나지 않게 맞추는 것, 기본 계정을 스스로 바꾸는 규칙.
/// </summary>
[Collection("AppPaths")]
public class HardeningTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Now;

    // ── 대화 번들 ────────────────────────────────────────────────────────────────

    private static string Bundle(FakeHome h, params (string Id, string Folder)[] sessions)
    {
        string path = Path.Combine(h.Root, Guid.NewGuid().ToString("N") + SessionBundle.FileExtension);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        JsonArray listed = [];
        foreach (var (id, folder) in sessions)
        {
            listed.Add(new JsonObject { ["id"] = id, ["projectFolder"] = folder, ["cwd"] = @"C:\work\shop", ["name"] = "n" });
            if (id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || folder.Contains("..")) continue;
            using var body = new StreamWriter(zip.CreateEntry($"projects/{folder}/{id}.jsonl").Open());
            body.WriteLine("""{"type":"user","cwd":"C:\\work\\shop","message":{"role":"user","content":"hi"}}""");
        }
        using var manifest = new StreamWriter(zip.CreateEntry("manifest.json").Open());
        manifest.Write(new JsonObject { ["format"] = "claude-account-switcher/session-bundle", ["version"] = 1, ["sessions"] = listed }.ToJsonString());
        return path;
    }

    [Fact]
    public void A_bundle_only_yields_sessions_whose_id_and_folder_look_like_claudes()
    {
        using var h = new FakeHome();
        string good = Guid.NewGuid().ToString();
        // 대화 ID 는 claude 의 명령줄(--resume)에, 폴더 이름은 계정 폴더 안의 경로에 그대로 쓰인다.
        string bundle = Bundle(h, (good, "C--work-shop"), ("a; calc", "C--work-shop"), ("a&calc", "C--work-shop"),
            (Guid.NewGuid().ToString(), @"..\..\elsewhere"), (Guid.NewGuid().ToString(), "has space"));

        var read = SessionBundle.Read(bundle);

        Assert.Equal(good, Assert.Single(read).SessionId);
    }

    [Theory]
    [InlineData("not-a-guid; calc", "C--work-shop")]
    [InlineData("5f0c2f0e-8f43-4c57-9d0a-0d6c4c2c7a11", @"..\outside")]
    [InlineData("5f0c2f0e-8f43-4c57-9d0a-0d6c4c2c7a11", "a/b")]
    public void Importing_refuses_an_id_or_folder_that_could_leave_the_account_folder(string id, string folder)
    {
        using var h = new FakeHome();
        string file = Path.Combine(h.Root, "s.jsonl");
        File.WriteAllText(file, "{}\n");
        Profile dest = new() { Id = "dest", Name = "Dest" };
        SessionEntry entry = new() { SessionId = id, ProjectFolder = folder, Cwd = @"C:\work\shop", FilePath = file, ProfileId = "x", ProfileName = "X" };

        Assert.Throws<InvalidDataException>(() => new SessionStore().ImportInto(entry, dest));
        Assert.False(Directory.Exists(Path.Combine(h.Data, "profiles", "outside")));
    }

    // ── 띄우는 명령 ──────────────────────────────────────────────────────────────

    [Fact]
    public void Only_a_session_id_is_put_after_resume()
    {
        using var h = new FakeHome();
        Profile p = new() { Id = "p", Name = "A" };
        string id = Guid.NewGuid().ToString();

        Assert.Contains("--resume " + id, Launcher.PrepareInProfile(p, h.Root, ShellKind.PowerShell, false, statusLine: false, resumeSessionId: id).Arguments);
        Assert.Throws<ArgumentException>(() => Launcher.PrepareInProfile(p, h.Root, ShellKind.PowerShell, false, statusLine: false, resumeSessionId: "x; calc"));
    }

    [Theory]
    [InlineData(ShellKind.PowerShell)]
    [InlineData(ShellKind.Cmd)]
    public void The_shell_is_started_by_its_full_path(ShellKind shell)
    {
        using var h = new FakeHome();
        var command = Launcher.PrepareInProfile(new Profile { Id = "p", Name = "A" }, h.Root, shell, false, statusLine: false);

        // 이름만 주면 Windows 가 작업 폴더(탐색기에서 우클릭한 폴더일 수 있다)에서 먼저 찾는다.
        Assert.True(Path.IsPathFullyQualified(command.FileName));
        Assert.True(File.Exists(command.FileName));
        Assert.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows), command.FileName, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void An_account_name_with_quotes_cannot_end_the_window_title_early()
    {
        using var h = new FakeHome();
        // PowerShell 은 굽은 따옴표(’)도 작은따옴표로 읽고, 큰따옴표는 명령줄의 인자를 끊는다.
        Profile p = new() { Id = "p", Name = "Kim\u2019s \"work\"; calc" };

        string arguments = Launcher.PrepareInProfile(p, h.Root, ShellKind.PowerShell, false, statusLine: false).Arguments;

        Assert.Contains("Kim\u2019\u2019s 'work'; calc", arguments.Replace("''work''", "'work'")); // 굽은 따옴표는 두 번, 큰따옴표는 작은따옴표(두 번)로
        Assert.Equal(2, arguments.Count(c => c == '"')); // -Command "…" 를 감싼 한 쌍뿐
    }

    // ── 화면에 비친 경로 ─────────────────────────────────────────────────────────

    [Theory]
    [InlineData(@"C:\work\shop\a.txt", @"C:\work\shop", true)]
    [InlineData(@"\\evil.example\share\a.txt", @"C:\work\shop", false)] // 있는지 묻는 것만으로 그 서버에 로그인 정보를 내민다
    [InlineData(@"\\.\pipe\x", @"C:\work\shop", false)]
    [InlineData(@"\\?\C:\work\a.txt", @"C:\work\shop", false)]
    [InlineData(@"\\wsl.localhost\Ubuntu\home\me\a.txt", @"C:\work\shop", true)]
    [InlineData(@"\\wsl$\Ubuntu\home\me", @"C:\work\shop", true)]
    [InlineData(@"\\nas\team\docs\a.txt", @"\\nas\team\project", true)] // 사용자가 이미 쓰고 있는 공유
    [InlineData(@"\\nas\other\a.txt", @"\\nas\team\project", false)]
    [InlineData(@"\\nas2\team\a.txt", @"\\nas\team", false)]
    public void Network_paths_are_only_probed_where_the_user_already_works(string path, string workingDirectory, bool expected) =>
        Assert.Equal(expected, TerminalPaths.MayProbe(path, workingDirectory));

    [Fact]
    public void A_network_path_on_screen_is_not_even_asked_about()
    {
        List<string> asked = [];
        string line = @"see \\evil.example\share\report.pdf and C:\work\shop\README.md";

        var found = TerminalPaths.Find(line, line.IndexOf("report", StringComparison.Ordinal), null, null, @"C:\work\shop", path =>
        {
            asked.Add(path);
            return false;
        });

        Assert.Null(found);
        Assert.DoesNotContain(asked, p => p.StartsWith(@"\\", StringComparison.Ordinal));
    }

    // ── 같은 로그인의 두 사본 ────────────────────────────────────────────────────

    private static string Login(string account, string token, long expiresAtMs, JsonObject? extra = null)
    {
        JsonObject root = new()
        {
            ["claudeAiOauth"] = new JsonObject
            {
                ["accessToken"] = token, ["refreshToken"] = token + "-refresh", ["expiresAt"] = expiresAtMs, ["accountUuid"] = account,
                ["subscriptionType"] = "max",
            },
        };
        foreach (var (key, value) in extra ?? []) root[key] = value?.DeepClone();
        return root.ToJsonString();
    }

    private static (string Access, string Refresh) Tokens(string path)
    {
        var login = JsonNode.Parse(File.ReadAllText(path))!["claudeAiOauth"]!;
        return (login["accessToken"]!.GetValue<string>(), login["refreshToken"]!.GetValue<string>());
    }

    [Fact]
    public void The_copy_that_fell_behind_gets_the_later_login_and_keeps_its_other_contents()
    {
        using var h = new FakeHome();
        string home = Path.Combine(h.Root, "home.json"), profile = Path.Combine(h.Root, "profile.json");
        File.WriteAllText(home, Login("acct-1", "old", 1_000, new JsonObject { ["mcpOAuth"] = new JsonObject { ["server"] = "kept" } }));
        File.WriteAllText(profile, Login("acct-1", "new", 2_000)); // 탭의 claude 가 갱신했다 — ~/.claude 의 토큰은 이제 죽은 것이다

        CredentialsSync.Sync([home, profile]);

        Assert.Equal(("new", "new-refresh"), Tokens(home));
        Assert.Equal("kept", JsonNode.Parse(File.ReadAllText(home))!["mcpOAuth"]!["server"]!.GetValue<string>());
        Assert.Equal(("new", "new-refresh"), Tokens(profile));
        Assert.False(File.Exists(home + ".cas-tmp"));
    }

    [Fact]
    public void Copies_of_different_or_unknown_accounts_are_left_alone()
    {
        using var h = new FakeHome();
        string home = Path.Combine(h.Root, "home.json"), profile = Path.Combine(h.Root, "profile.json"), legacy = Path.Combine(h.Root, "legacy.json");
        File.WriteAllText(home, Login("acct-1", "mine", 1_000));
        File.WriteAllText(profile, Login("acct-2", "theirs", 2_000));
        File.WriteAllText(legacy, FakeHome.Credentials("legacy")); // 예전 로그인 파일: 어느 계정인지 적혀 있지 않다

        CredentialsSync.Sync([home, profile, legacy]);

        Assert.Equal("mine", Tokens(home).Access);
        Assert.Equal("theirs", Tokens(profile).Access);
        Assert.Equal("legacy", Tokens(legacy).Access);
    }

    [Fact]
    public void The_same_person_signed_in_to_another_organization_is_a_different_login()
    {
        using var h = new FakeHome();
        string personal = Path.Combine(h.Root, "personal.json"), team = Path.Combine(h.Root, "team.json");
        File.WriteAllText(personal, Login("acct-1", "personal", 2_000, new JsonObject()).Replace("\"accountUuid\"", "\"organizationUuid\":\"org-1\",\"accountUuid\""));
        File.WriteAllText(team, Login("acct-1", "team", 1_000, new JsonObject()).Replace("\"accountUuid\"", "\"organizationUuid\":\"org-2\",\"accountUuid\""));

        CredentialsSync.Sync([personal, team]);

        Assert.Equal("team", Tokens(team).Access);
    }

    [Fact]
    public void A_copy_claude_is_refreshing_right_now_is_not_touched()
    {
        using var h = new FakeHome();
        string dir = Path.Combine(h.Root, "busy");
        Directory.CreateDirectory(Path.Combine(dir, ".oauth_refresh.lock"));
        string busy = Path.Combine(dir, ".credentials.json"), other = Path.Combine(h.Root, "other.json");
        File.WriteAllText(busy, Login("acct-1", "old", 1_000));
        File.WriteAllText(other, Login("acct-1", "new", 2_000));

        CredentialsSync.Sync([busy, other]);

        Assert.Equal("old", Tokens(busy).Access);
    }

    [Fact]
    public void Refreshed_tokens_go_to_every_copy_that_held_the_old_one_and_to_no_other()
    {
        using var h = new FakeHome();
        string home = Path.Combine(h.Root, "home.json"), profile = Path.Combine(h.Root, "profile.json"), relogged = Path.Combine(h.Root, "relogged.json");
        File.WriteAllText(home, Login("acct-1", "old", 1_000));
        File.WriteAllText(profile, Login("acct-1", "old", 1_000));
        File.WriteAllText(relogged, Login("acct-1", "fresh-login", 5_000)); // 그 사이 다시 로그인한 사본 — 덮으면 안 된다

        CredentialsSync.StoreRefreshed(home, [home, profile, relogged], "old-refresh", "a2", "r2", 3_000);

        Assert.Equal(("a2", "r2"), Tokens(home));
        Assert.Equal(("a2", "r2"), Tokens(profile));
        Assert.Equal("fresh-login", Tokens(relogged).Access);
        Assert.True(CredentialsSync.FlushUnsaved(home));
    }

    [Fact]
    public void Refreshed_tokens_that_could_not_be_written_are_kept_and_written_later()
    {
        using var h = new FakeHome();
        string path = Path.Combine(h.Root, "locked.json");
        File.WriteAllText(path, Login("acct-1", "old", 1_000));

        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)) // 다른 프로그램이 쥐고 있다
        {
            CredentialsSync.StoreRefreshed(path, [path], "old-refresh", "a2", "r2", 3_000);
            Assert.False(CredentialsSync.FlushUnsaved(path)); // 파일의 토큰은 이미 죽은 옛것 — 그것으로 서버에 물으면 안 된다
        }

        Assert.True(CredentialsSync.FlushUnsaved(path));
        Assert.Equal(("a2", "r2"), Tokens(path));
    }

    // ── 기본 계정을 스스로 바꾸기 ────────────────────────────────────────────────

    private static SessionUsage Usage(double session, double weekly) =>
        new(new UsageWindow(session, Now.AddHours(2)), new UsageWindow(weekly, Now.AddDays(2)), []) { AsOf = Now };

    [Fact]
    public void The_default_account_is_only_replaced_when_it_is_out_and_another_has_real_room()
    {
        Profile active = new() { Id = "a", Name = "A" };
        Profile roomy = new() { Id = "b", Name = "B", LastUsage = Usage(60, 70) }, tight = new() { Id = "c", Name = "C", LastUsage = Usage(12, 90) };

        Assert.Same(roomy, AccountAdvisor.SwitchTarget(active, Usage(2, 50), [active, roomy, tight], Now));
        Assert.Same(roomy, AccountAdvisor.SwitchTarget(active, Usage(80, 0), [active, roomy, tight], Now)); // 주간을 다 썼다
        Assert.Null(AccountAdvisor.SwitchTarget(active, Usage(9, 50), [active, roomy, tight], Now)); // 아직 남았다
        Assert.Null(AccountAdvisor.SwitchTarget(active, Usage(0, 50), [active, tight], Now)); // 바꿔 봐야 곧 또 바닥난다
        Assert.Null(AccountAdvisor.SwitchTarget(new Profile { Id = "k", Kind = AccountKind.ApiKey }, Usage(0, 0), [roomy], Now));
    }

    [Fact]
    public void Switching_by_itself_happens_only_when_turned_on_and_not_again_right_away()
    {
        using var h = new FakeHome();
        var store = new ProfileStore();
        store.Load();
        Profile a = new() { Id = "a", Name = "A" }, b = new() { Id = "b", Name = "B", LastUsage = Usage(60, 70) };
        FakeHome.LoginIsolated(a, "ta", "a@example.com");
        FakeHome.LoginIsolated(b, "tb", "b@example.com");
        store.Data.Profiles.AddRange([a, b]);
        store.Data.ActiveProfileId = a.Id;
        UsageMonitor monitor = new(store, new UsageService(), new UsageHistory(), new TerminalService());
        List<(Profile From, Profile To)> due = [];
        monitor.AutoSwitchDue += (from, to) => due.Add((from, to));

        monitor.Observe(a, Usage(0, 50));
        Assert.Empty(due); // 꺼져 있다(기본값)

        store.Data.AutoSwitchDefault = true;
        monitor.Observe(b, Usage(0, 50)); // 기본 계정이 아닌 계정의 한도는 상관없다
        Assert.Empty(due);
        monitor.Observe(a, Usage(0, 50));
        monitor.Observe(a, Usage(0, 50)); // 사용자가 되돌렸더라도 곧바로 또 바꾸지 않는다
        Assert.Equal((a, b), Assert.Single(due));
    }
}
