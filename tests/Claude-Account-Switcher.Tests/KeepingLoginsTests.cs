using System.IO;
using System.Text.Json.Nodes;
using ClaudeAccountSwitcher.Models;
using ClaudeAccountSwitcher.Services;
using Xunit;

namespace ClaudeAccountSwitcher.Tests;

/// <summary>로그인과 계정을 잃지 않는지: 지우기·되돌리기, 중간에 실패한 전환, 섞이는 로그인, 함께 든 MCP 로그인, 잠기거나 깨진 파일.</summary>
[Collection("AppPaths")]
public class KeepingLoginsTests
{
    private static ProfileStore NewStore()
    {
        ProfileStore store = new();
        store.Load();
        return store;
    }

    private static Profile Isolated(ProfileStore store, string name, string token, string email)
    {
        var p = store.CreateForLogin(name);
        FakeHome.LoginIsolated(p, token, email);
        store.RefreshMetadata(p);
        store.Save();
        return p;
    }

    private static string HomeCredentials => AppPaths.ClaudeCredentials;

    private static JsonObject Json(string path) => JsonNode.Parse(File.ReadAllText(path))!.AsObject();

    /// <summary>로그인 파일에 계정·조직과 기한을 적는다(지금의 claude 가 쓰는 꼴).</summary>
    private static void Stamp(string path, string account, string organization, long expires, long loginEnds = 1_900_000_000_000)
    {
        var root = Json(path);
        var login = root["claudeAiOauth"]!.AsObject();
        (login["accountUuid"], login["organizationUuid"], login["expiresAt"], login["refreshTokenExpiresAt"]) = (account, organization, expires, loginEnds);
        File.WriteAllText(path, root.ToJsonString());
    }

    private static void AddMcpLogin(string path, string server)
    {
        var root = Json(path);
        root["mcpOAuth"] = new JsonObject { [server] = new JsonObject { ["accessToken"] = "mcp-" + server, ["expiresAt"] = 5 } };
        File.WriteAllText(path, root.ToJsonString());
    }

    // ── 지우기와 되돌리기

    [Fact]
    public void An_account_made_long_ago_is_kept_for_thirty_days_after_it_is_deleted()
    {
        using var h = new FakeHome();
        var store = NewStore();
        var p = Isolated(store, "A", "tok-a", "a@example.com");
        Directory.SetCreationTimeUtc(p.ConfigDir, DateTime.UtcNow.AddDays(-200));

        var deleted = store.Delete(p);
        ProfileStore.PurgeDeleted();

        Assert.True(File.Exists(Path.Combine(deleted.ArchivedDir!, ".credentials.json")));
        string old = Path.Combine(AppPaths.BackupsDir, "deleted", $"{p.Id}-{DateTime.Now.AddDays(-31):yyyyMMdd-HHmmss}");
        Directory.CreateDirectory(old);
        ProfileStore.PurgeDeleted();
        Assert.False(Directory.Exists(old));
        Assert.True(Directory.Exists(deleted.ArchivedDir));
    }

    [Fact]
    public void Deleting_an_account_whose_files_are_in_use_keeps_them_and_can_be_undone()
    {
        using var h = new FakeHome();
        var store = NewStore();
        var p = Isolated(store, "A", "tok-a", "a@example.com");
        DeletedProfile deleted;
        using (File.Open(Path.Combine(p.ConfigDir, "talk.jsonl"), FileMode.Create, FileAccess.Write, FileShare.Read))
        {
            deleted = store.Delete(p);
            Assert.Equal("tok-a", FakeHome.StoredToken(p));
        }
        Assert.Empty(store.Data.Profiles);

        store.Restore(deleted);
        store.PruneOrphanDirs();

        Assert.Equal("tok-a", FakeHome.StoredToken(Assert.Single(store.Data.Profiles)));
        Assert.Empty(Directory.GetFiles(p.ConfigDir, ".cas-deleted"));
    }

    [Fact]
    public void A_folder_left_behind_by_a_delete_is_archived_the_next_time()
    {
        using var h = new FakeHome();
        var store = NewStore();
        var p = Isolated(store, "A", "tok-a", "a@example.com");
        using (File.Open(Path.Combine(p.ConfigDir, "talk.jsonl"), FileMode.Create, FileAccess.Write, FileShare.Read)) store.Delete(p);

        store.PruneOrphanDirs();

        Assert.False(Directory.Exists(p.ConfigDir));
        string kept = Assert.Single(Directory.GetDirectories(Path.Combine(AppPaths.BackupsDir, "deleted")));
        Assert.True(File.Exists(Path.Combine(kept, ".credentials.json")));
    }

    [Fact]
    public void Undoing_a_delete_brings_the_login_back_even_if_the_folder_was_made_again()
    {
        using var h = new FakeHome();
        var store = NewStore();
        var p = Isolated(store, "A", "tok-a", "a@example.com");
        var deleted = store.Delete(p);
        Directory.CreateDirectory(Path.Combine(p.ConfigDir, "sessions")); // 돌고 있던 claude 가 다시 만들었다

        store.Restore(deleted);

        Assert.Equal("tok-a", FakeHome.StoredToken(p));
    }

    // ── 전환

    [Fact]
    public void A_switch_that_cannot_finish_leaves_everything_as_it_was()
    {
        using var h = new FakeHome();
        h.LoginHome("tok-a", "a@example.com");
        var store = NewStore();
        var a = store.CaptureCurrent("A");
        var b = Isolated(store, "B", "tok-b", "b@example.com");

        using (File.Open(HomeCredentials, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.ThrowsAny<Exception>(() => store.SwitchTo(b));

        Assert.Equal(("tok-a", "a@example.com", a.Id), (h.HomeToken(), h.HomeEmail(), store.Data.ActiveProfileId));
        store.SwitchTo(b);
        Assert.Equal(("tok-b", "b@example.com"), (h.HomeToken(), h.HomeEmail()));
        Assert.Equal("tok-a", FakeHome.StoredToken(a));
    }

    [Fact]
    public void A_broken_home_config_stops_the_switch_before_any_token_moves()
    {
        using var h = new FakeHome();
        h.LoginHome("tok-a", "a@example.com");
        var store = NewStore();
        var a = store.CaptureCurrent("A");
        var b = Isolated(store, "B", "tok-b", "b@example.com");
        File.WriteAllText(ClaudeConfig.HomeConfigPath, "{ broken");

        Assert.ThrowsAny<Exception>(() => store.SwitchTo(b));

        Assert.Equal("tok-a", h.HomeToken());
        Assert.Equal(a.Id, store.Data.ActiveProfileId);
    }

    [Fact]
    public void A_switch_cut_off_halfway_is_finished_the_next_time()
    {
        using var h = new FakeHome();
        h.LoginHome("tok-a", "a@example.com");
        var store = NewStore();
        var a = store.CaptureCurrent("A");
        var b = Isolated(store, "B", "tok-b", "b@example.com");
        store.Data.SwitchingToId = b.Id;
        store.Save();
        File.Copy(b.CredentialsPath, HomeCredentials, overwrite: true); // 여기서 꺼졌다

        var next = NewStore();
        next.FinishInterruptedSwitch();

        Assert.Equal((b.Id, "tok-b", "b@example.com"), (next.Data.ActiveProfileId, h.HomeToken(), h.HomeEmail()));
        Assert.Equal("tok-a", FakeHome.StoredToken(a));
    }

    [Fact]
    public void Undoing_a_switch_brings_back_a_login_that_was_not_in_the_list()
    {
        using var h = new FakeHome();
        h.LoginHome("tok-x", "x@example.com");
        var store = NewStore();
        var b = Isolated(store, "B", "tok-b", "b@example.com");

        var before = store.SwitchTo(b);
        Assert.True(before.CanRestore);
        store.RestoreHome(before);

        Assert.Equal(("tok-x", "x@example.com", null), (h.HomeToken(), h.HomeEmail(), store.Data.ActiveProfileId));
        Assert.Equal("tok-b", FakeHome.StoredToken(b));
    }

    [Fact]
    public void Undoing_a_switch_brings_back_settings_the_user_typed()
    {
        using var h = new FakeHome();
        h.LoginHome("tok-a", "a@example.com");
        string settings = Path.Combine(AppPaths.ClaudeHome, "settings.json");
        File.WriteAllText(settings, """{ "env": { "ANTHROPIC_MODEL": "opus", "MY_VAR": "1" } }""");
        var store = NewStore();
        store.CaptureCurrent("A");
        var api = store.CreateApiKey("API", new ApiKeySettings("sk-test-0123456789abcdef"));

        var before = store.SwitchTo(api);
        store.RestoreHome(before);

        var env = Json(settings)["env"]!.AsObject();
        Assert.Equal(("opus", "1", null), ((string?)env["ANTHROPIC_MODEL"], (string?)env["MY_VAR"], (string?)env["ANTHROPIC_API_KEY"]));
    }

    [Fact]
    public void A_login_made_in_the_terminal_is_saved_to_the_account_it_belongs_to()
    {
        using var h = new FakeHome();
        h.LoginHome("tok-a", "a@example.com");
        var store = NewStore();
        store.CaptureCurrent("A");
        var b = Isolated(store, "B", "tok-b-old", "b@example.com");
        h.LoginHome("tok-b-new", "b@example.com"); // 터미널에서 /login 으로 B 에 새로 로그인
        var account = ProfileStore.SavedAccount(b)!;
        Stamp(HomeCredentials, account.AccountUuid!, account.OrganizationUuid!, 1_900_000_100_000, 1_950_000_000_000);

        store.SwitchTo(b);

        Assert.Equal("tok-b-new", h.HomeToken());
        Assert.Equal("tok-b-new", FakeHome.StoredToken(b));
    }

    [Fact]
    public void The_same_email_in_another_organization_never_overwrites_the_saved_login()
    {
        using var h = new FakeHome();
        h.LoginHome("tok-team", "a@example.com");
        var store = NewStore();
        var team = store.CaptureCurrent("Team");
        var b = Isolated(store, "B", "tok-b", "b@example.com");
        h.LoginHome("tok-personal", "a@example.com"); // 같은 이메일, 다른 조직(Account 가 새 조직을 만든다)
        File.SetLastWriteTimeUtc(HomeCredentials, DateTime.UtcNow.AddMinutes(5));

        store.SwitchTo(b);

        Assert.Equal("tok-team", FakeHome.StoredToken(team));
        Assert.Null(store.FindAccount(new OAuthAccountInfo("{}", "a@example.com", null, null, null, OrganizationUuid: "elsewhere")));
    }

    [Fact]
    public void An_unreadable_home_config_never_lets_an_unknown_login_overwrite_the_saved_one()
    {
        using var h = new FakeHome();
        h.LoginHome("tok-a", "a@example.com");
        var store = NewStore();
        var a = store.CaptureCurrent("A");
        h.LoginHome("tok-x", "x@example.com");
        File.SetLastWriteTimeUtc(HomeCredentials, DateTime.UtcNow.AddMinutes(5));
        File.WriteAllText(ClaudeConfig.HomeConfigPath, "{ broken");

        store.RefreshLoginFromHome(a);

        Assert.Equal("tok-a", FakeHome.StoredToken(a));
    }

    // ── MCP 서버의 로그인

    [Fact]
    public void Everyday_use_keeps_the_mcp_logins_in_the_account_folder()
    {
        using var h = new FakeHome();
        h.LoginHome("tok-a", "a@example.com");
        var store = NewStore();
        var a = store.CaptureCurrent("A");
        AddMcpLogin(a.CredentialsPath, "figma");
        File.SetLastWriteTimeUtc(HomeCredentials, DateTime.UtcNow.AddMinutes(5)); // 시각만 더 새것

        store.RefreshLoginFromHome(a);
        Assert.NotNull(Json(a.CredentialsPath)["mcpOAuth"]!["figma"]);

        var root = Json(HomeCredentials); // 이번에는 정말 갱신됐다
        (root["claudeAiOauth"]!["accessToken"], root["claudeAiOauth"]!["refreshToken"], root["claudeAiOauth"]!["expiresAt"]) = ("tok-a2", "r2", 1_900_000_100_000);
        root["mcpOAuth"] = new JsonObject { ["linear"] = new JsonObject { ["accessToken"] = "mcp-linear" } };
        File.WriteAllText(HomeCredentials, root.ToJsonString());
        store.SwitchTo(Isolated(store, "B", "tok-b", "b@example.com"));

        Assert.Equal("tok-a2", FakeHome.StoredToken(a));
        Assert.NotNull(Json(a.CredentialsPath)["mcpOAuth"]!["figma"]);
        Assert.NotNull(Json(a.CredentialsPath)["mcpOAuth"]!["linear"]); // 터미널에서 해 둔 것도 가져온다
    }

    [Fact]
    public void Signing_in_again_keeps_the_mcp_logins_and_forgets_the_old_plan()
    {
        using var h = new FakeHome();
        var store = NewStore();
        var p = Isolated(store, "A", "tok-old", "a@example.com");
        AddMcpLogin(p.CredentialsPath, "figma");
        p.PlanType = "claude_pro";
        SignInAgain(store, p, "tok-new", "a@example.com");

        store.CommitRelogin(p);

        Assert.Equal("tok-new", FakeHome.StoredToken(p));
        Assert.NotNull(Json(p.CredentialsPath)["mcpOAuth"]!["figma"]);
        Assert.Null(p.PlanType);
    }

    [Fact]
    public void Signing_in_again_works_when_the_account_file_is_broken()
    {
        using var h = new FakeHome();
        var store = NewStore();
        var p = Isolated(store, "A", "tok-old", "a@example.com");
        SignInAgain(store, p, "tok-new", "a@example.com");
        File.WriteAllText(p.ClaudeJsonPath, "{ broken");

        store.CommitRelogin(p);

        Assert.Equal(("tok-new", "a@example.com"), (FakeHome.StoredToken(p), ClaudeConfig.FromClaudeJson(p.ClaudeJsonPath)?.Email));
    }

    private static void SignInAgain(ProfileStore store, Profile p, string token, string email)
    {
        string dir = store.BeginRelogin(p);
        File.WriteAllText(Path.Combine(dir, ".credentials.json"), FakeHome.Credentials(token));
        File.WriteAllText(Path.Combine(dir, ".claude.json"), new JsonObject { ["oauthAccount"] = FakeHome.Account(email) }.ToJsonString());
        Assert.NotNull(ProfileStore.FinishedRelogin(p));
    }

    // ── API 키 계정

    [Fact]
    public void Adding_this_pcs_login_takes_the_apps_api_key_off()
    {
        using var h = new FakeHome();
        h.LoginHome("tok-a", "a@example.com");
        var store = NewStore();
        var api = store.CreateApiKey("API", new ApiKeySettings("sk-test-0123456789abcdef"));
        store.SwitchTo(api);

        store.CaptureCurrent("A");

        Assert.Null(ApiKeyAccount.Read(AppPaths.ClaudeHome));
    }

    [Fact]
    public void Changing_the_key_of_the_default_account_can_be_tried_again_after_a_failure()
    {
        using var h = new FakeHome();
        var store = NewStore();
        var api = store.CreateApiKey("API", new ApiKeySettings("sk-old-0123456789abcdef"));
        store.SwitchTo(api);
        ApiKeySettings changed = new("sk-new-0123456789abcdef");

        using (File.Open(Path.Combine(AppPaths.ClaudeHome, "settings.json"), FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.ThrowsAny<Exception>(() => store.UpdateApiKey(api, "API", changed));
        store.UpdateApiKey(api, "API", changed);

        Assert.Equal(changed.Key, ApiKeyAccount.Read(AppPaths.ClaudeHome)?.Key);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Leaving_an_api_key_account_never_claims_success_while_the_key_stays(bool locked)
    {
        using var h = new FakeHome();
        h.LoginHome("tok-a", "a@example.com");
        var store = NewStore();
        var a = store.CaptureCurrent("A");
        var api = store.CreateApiKey("API", new ApiKeySettings("sk-test-0123456789abcdef"));
        store.SwitchTo(api);

        if (locked)
        {
            using (File.Open(Path.Combine(AppPaths.ClaudeHome, "settings.json"), FileMode.Open, FileAccess.Read, FileShare.Read))
                Assert.ThrowsAny<Exception>(() => store.SwitchTo(a));
            Assert.Equal(api.Id, store.Data.ActiveProfileId);
        }
        else
        {
            File.WriteAllText(Path.Combine(api.ConfigDir, "settings.json"), "{ broken"); // 계정 폴더의 설정이 깨졌어도 앱의 키인 줄 안다
        }
        store.SwitchTo(a);
        Assert.Null(ApiKeyAccount.Read(AppPaths.ClaudeHome));
    }

    [Fact]
    public void A_key_the_user_typed_is_left_alone()
    {
        using var h = new FakeHome();
        h.LoginHome("tok-a", "a@example.com");
        File.WriteAllText(Path.Combine(AppPaths.ClaudeHome, "settings.json"), """{ "env": { "ANTHROPIC_API_KEY": "sk-mine-0123456789" } }""");
        var store = NewStore();
        store.CaptureCurrent("A");

        store.SwitchTo(Isolated(store, "B", "tok-b", "b@example.com"));

        Assert.Equal("sk-mine-0123456789", ApiKeyAccount.Read(AppPaths.ClaudeHome)?.Key);
    }

    // ── 목록 파일

    [Fact]
    public async Task A_list_that_is_briefly_locked_is_waited_for()
    {
        using var h = new FakeHome();
        var store = NewStore();
        store.CreateForLogin("A");
        store.CreateForLogin("B"); // .bak 에는 A 만 있다

        var held = File.Open(AppPaths.DataFile, FileMode.Open, FileAccess.Read, FileShare.None);
        var release = Task.Run(async () => { await Task.Delay(400); held.Dispose(); });
        var next = NewStore();
        await release;

        Assert.Equal(2, next.Data.Profiles.Count);
    }

    [Fact]
    public void Saving_while_the_list_is_locked_does_not_fail_and_is_written_later()
    {
        using var h = new FakeHome();
        var store = NewStore();
        var p = store.CreateForLogin("A");
        using (File.Open(AppPaths.DataFile, FileMode.Open, FileAccess.Read, FileShare.Read)) store.Rename(p, "B");

        store.FlushSave();

        Assert.Equal("B", Assert.Single(NewStore().Data.Profiles).Name);
    }

    [Fact]
    public void A_settings_file_with_the_same_key_twice_is_read_like_claude_reads_it()
    {
        var root = JsonTree.ParseObject("""{ "hooks": { "a": 1 }, "hooks": { "a": 2, "a": 3 } }""");
        Assert.Equal(3, (int)root!["hooks"]!["a"]!);
    }

    // ── 갱신한 토큰

    [Fact]
    public void A_refreshed_token_also_reaches_home_when_the_account_became_the_default_meanwhile()
    {
        using var h = new FakeHome();
        var store = NewStore();
        var b = Isolated(store, "B", "tok-b", "b@example.com");
        string[] asked = [b.CredentialsPath]; // 묻기 시작할 때는 기본 계정이 아니었다
        store.SwitchTo(b);

        CredentialsSync.StoreRefreshed(b.CredentialsPath, asked, "tok-b-refresh", "fresh", "fresh-refresh", 1_900_000_100_000);

        Assert.Equal(("fresh", "fresh"), (h.HomeToken(), FakeHome.StoredToken(b)));
    }

    [Fact]
    public async Task A_locked_login_file_is_not_an_expired_login()
    {
        using var h = new FakeHome();
        var store = NewStore();
        var b = Isolated(store, "B", "tok-b", "b@example.com");
        using var held = File.Open(b.CredentialsPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        var result = await new UsageService().GetSessionUsageAsync([b.CredentialsPath], b.Id);

        Assert.Equal(UsageState.Unavailable, result.State);
    }

    [Fact]
    public void Repeating_an_old_limit_does_not_warn_twice()
    {
        using var h = new FakeHome();
        var store = NewStore();
        var p = Isolated(store, "A", "tok-a", "a@example.com");
        UsageMonitor monitor = new(store, new UsageService(), new UsageHistory(), new Services.Terminal.TerminalService());
        int warned = 0;
        monitor.RunningLow += _ => warned++;
        var reset = DateTimeOffset.Now.AddHours(2);

        foreach (double left in (double[])[60, 8, 60, 7]) monitor.Observe(p, new(new UsageWindow(left, reset), null, []));
        Assert.Equal(1, warned);
        monitor.Observe(p, new(new UsageWindow(90, reset.AddHours(5)), null, []));
        monitor.Observe(p, new(new UsageWindow(5, reset.AddHours(5)), null, []));
        Assert.Equal(2, warned);
    }
}
