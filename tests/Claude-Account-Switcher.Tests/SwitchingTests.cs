using System.IO;
using System.Text.Json.Nodes;
using ClaudeAccountSwitcher.Models;
using ClaudeAccountSwitcher.Services;
using Xunit;

namespace ClaudeAccountSwitcher.Tests;

/// <summary>
/// 가짜 홈(~/.claude, ~/.claude.json)과 가짜 앱 데이터 폴더. 파일 모양은 Claude Code 가 실제로 쓰는 것과 같다
/// (.credentials.json 의 claudeAiOauth, .claude.json 의 oauthAccount). 끝나면 지운다.
/// </summary>
public sealed class FakeHome : IDisposable
{
    public string Root { get; } = Path.Combine(Path.GetTempPath(), "cas-test-" + Guid.NewGuid().ToString("N"));
    public string Home => Path.Combine(Root, "home");
    public string Data => Path.Combine(Root, "data");

    public FakeHome()
    {
        Directory.CreateDirectory(Path.Combine(Home, ".claude"));
        Directory.CreateDirectory(Data);
        AppPaths.HomeOverride = Home;
        AppPaths.DataOverride = Data;
        AppPaths.IsReadOnly = false;
    }

    public static string Credentials(string token, string sub = "max", string tier = "default_claude_max_20x", long? refreshExpiresMs = null) =>
        new JsonObject
        {
            ["claudeAiOauth"] = new JsonObject
            {
                ["accessToken"] = token,
                ["refreshToken"] = token + "-refresh",
                ["expiresAt"] = 1900000000000,
                ["scopes"] = new JsonArray("user:inference", "user:profile"),
                ["subscriptionType"] = sub,
                ["rateLimitTier"] = tier,
                ["refreshTokenExpiresAt"] = refreshExpiresMs ?? 1900000000000,
            },
        }.ToJsonString();

    public static JsonObject Account(string email, string? planDisplayName = null) => new()
    {
        ["accountUuid"] = Guid.NewGuid().ToString(),
        ["emailAddress"] = email,
        ["organizationUuid"] = Guid.NewGuid().ToString(),
        ["displayName"] = email.Split('@')[0],
        ["organizationName"] = email + "'s Organization",
        ["planDisplayName"] = planDisplayName,
    };

    /// <summary>~/.claude 에 이 계정으로 로그인한 상태를 만든다. .claude.json 의 다른 값(projects 등)은 그대로 둔다.</summary>
    public void LoginHome(string token, string email)
    {
        File.WriteAllText(Path.Combine(Home, ".claude", ".credentials.json"), Credentials(token));
        string cfg = Path.Combine(Home, ".claude.json");
        JsonObject root = File.Exists(cfg) ? JsonNode.Parse(File.ReadAllText(cfg))!.AsObject() : new JsonObject
        {
            ["numStartups"] = 3,
            ["projects"] = new JsonObject { ["C:/work"] = new JsonObject { ["hasTrustDialogAccepted"] = true } },
        };
        root["oauthAccount"] = Account(email);
        File.WriteAllText(cfg, root.ToJsonString());
    }

    /// <summary>격리 로그인(CLAUDE_CONFIG_DIR=프로필 폴더)을 마친 상태 — claude 는 그 폴더 안에 두 파일을 모두 만든다.</summary>
    public static void LoginIsolated(Profile p, string token, string email)
    {
        Directory.CreateDirectory(p.ConfigDir);
        File.WriteAllText(p.CredentialsPath, Credentials(token));
        File.WriteAllText(p.ClaudeJsonPath, new JsonObject { ["oauthAccount"] = Account(email) }.ToJsonString());
    }

    public string HomeToken() =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(Home, ".claude", ".credentials.json")))!["claudeAiOauth"]!["accessToken"]!.GetValue<string>();

    public JsonObject HomeConfig() => JsonNode.Parse(File.ReadAllText(Path.Combine(Home, ".claude.json")))!.AsObject();

    public string? HomeEmail() => HomeConfig()["oauthAccount"]?["emailAddress"]?.GetValue<string>();

    public static string StoredToken(Profile p) =>
        JsonNode.Parse(File.ReadAllText(p.CredentialsPath))!["claudeAiOauth"]!["accessToken"]!.GetValue<string>();

    public void Dispose()
    {
        AppPaths.HomeOverride = null;
        AppPaths.DataOverride = null;
        try { Directory.Delete(Root, recursive: true); } catch { /* temp */ }
    }
}

[Collection("AppPaths")]
public class SwitchingTests
{
    [Fact]
    public void Capture_takes_the_current_login_and_its_account()
    {
        using var h = new FakeHome();
        h.LoginHome("tok-a", "a@example.com");
        var store = new ProfileStore();
        store.Load();

        var a = store.CaptureCurrent("A");

        Assert.Equal("a@example.com", a.Email);
        Assert.Equal(a.Id, store.Data.ActiveProfileId);
        Assert.Equal("tok-a", FakeHome.StoredToken(a));
        Assert.Equal("max", a.SubscriptionType);
        Assert.True(File.Exists(a.OAuthAccountPath));
    }

    [Fact]
    public void Switching_swaps_token_and_account_keeps_other_settings_and_saves_the_refreshed_token()
    {
        using var h = new FakeHome();
        h.LoginHome("tok-a", "a@example.com");
        var store = new ProfileStore();
        store.Load();
        var a = store.CaptureCurrent("A");
        var b = store.CreateForLogin("B");
        FakeHome.LoginIsolated(b, "tok-b", "b@example.com");
        store.RefreshMetadata(b);
        Assert.Equal("b@example.com", b.Email);

        // claude 가 쓰는 동안 토큰을 새로 받았다(같은 계정)
        File.WriteAllText(Path.Combine(h.Home, ".claude", ".credentials.json"), FakeHome.Credentials("tok-a2"));

        store.SwitchTo(b);
        Assert.Equal("tok-b", h.HomeToken());
        Assert.Equal("b@example.com", h.HomeEmail());
        Assert.Equal(3, h.HomeConfig()["numStartups"]!.GetValue<int>());
        Assert.NotNull(h.HomeConfig()["projects"]?["C:/work"]);
        Assert.Equal("tok-a2", FakeHome.StoredToken(a)); // 떠난 계정의 새 토큰을 보관본에 되돌려 놓는다
        Assert.Equal(b.Id, store.Data.ActiveProfileId);
        Assert.NotEmpty(Directory.GetFiles(AppPaths.BackupsDir, "*", SearchOption.AllDirectories));

        store.SwitchTo(a);
        Assert.Equal("tok-a2", h.HomeToken());
        Assert.Equal("a@example.com", h.HomeEmail());
    }

    [Fact]
    public void Signing_in_again_keeps_the_current_login_until_the_new_one_is_complete()
    {
        using var h = new FakeHome();
        h.LoginHome("tok-a", "a@example.com");
        var store = new ProfileStore();
        store.Load();
        var a = store.CaptureCurrent("A");                       // 기본 계정(~/.claude 도 이 계정)
        var b = store.CreateForLogin("B");
        FakeHome.LoginIsolated(b, "tok-b", "b@example.com");
        File.WriteAllText(b.ClaudeJsonPath, new JsonObject { ["hasCompletedOnboarding"] = true, ["oauthAccount"] = FakeHome.Account("b@example.com") }.ToJsonString());
        store.RefreshMetadata(b);

        // 다시 로그인을 열었다: 임시 폴더만 생기고 계정의 로그인은 그대로다.
        string staging = store.BeginRelogin(b);
        Assert.Equal(ProfileStore.ReloginDir(b), staging);
        Assert.Equal("tok-b", FakeHome.StoredToken(b));
        Assert.Null(ProfileStore.FinishedRelogin(b));

        // 브라우저를 닫아 버렸다(자격증명이 생기지 않았다) — 옮길 것이 없고 계정은 멀쩡하다.
        File.WriteAllText(Path.Combine(staging, ".claude.json"), "{}");
        store.CommitRelogin(b);
        Assert.Equal("tok-b", FakeHome.StoredToken(b));
        Assert.Null(ProfileStore.FinishedRelogin(b));

        // 로그인을 마쳤다: 새 로그인으로 바뀌고, 온보딩 같은 계정 폴더의 나머지 상태는 남고, 임시 폴더는 사라진다.
        File.WriteAllText(Path.Combine(staging, ".credentials.json"), FakeHome.Credentials("tok-b2", sub: "pro", tier: "default_claude_ai"));
        File.WriteAllText(Path.Combine(staging, ".claude.json"), new JsonObject { ["oauthAccount"] = FakeHome.Account("b@example.com", "Pro") }.ToJsonString());
        Assert.Equal("b@example.com", ProfileStore.FinishedRelogin(b)!.Email);
        store.CommitRelogin(b);
        Assert.Equal("tok-b2", FakeHome.StoredToken(b));
        Assert.Equal("pro", b.SubscriptionType);
        Assert.Equal("Pro", b.PlanDisplayName);
        Assert.True(JsonNode.Parse(File.ReadAllText(b.ClaudeJsonPath))!["hasCompletedOnboarding"]!.GetValue<bool>());
        Assert.False(Directory.Exists(staging));
        Assert.Equal("tok-a", h.HomeToken()); // 기본 계정이 아닌 계정의 다시 로그인은 ~/.claude 를 건드리지 않는다

        // 기본 계정의 다시 로그인은 ~/.claude 도 새 로그인으로 맞춘다 — 안 그러면 다른 계정으로 바꿀 때 옛 로그인이 되돌려 저장된다.
        staging = store.BeginRelogin(a);
        File.WriteAllText(Path.Combine(staging, ".credentials.json"), FakeHome.Credentials("tok-a2"));
        File.WriteAllText(Path.Combine(staging, ".claude.json"), new JsonObject { ["oauthAccount"] = FakeHome.Account("a@example.com") }.ToJsonString());
        store.CommitRelogin(a);
        Assert.Equal("tok-a2", FakeHome.StoredToken(a));
        Assert.Equal("tok-a2", h.HomeToken());
        Assert.Equal(3, h.HomeConfig()["numStartups"]!.GetValue<int>());
        store.SwitchTo(b);
        Assert.Equal("tok-a2", FakeHome.StoredToken(a));

        // 끝내지 않고 버려 둔 임시 폴더는 계정이 없어지면 시작할 때 치운다.
        staging = store.BeginRelogin(a);
        store.Data.Profiles.Remove(a);
        store.PruneOrphanDirs();
        Assert.False(Directory.Exists(staging));
    }

    [Fact]
    public void History_search_finds_words_in_what_was_said_but_not_in_tool_output()
    {
        using var h = new FakeHome();
        string file = Path.Combine(h.Root, "chat.jsonl");
        File.WriteAllLines(file,
        [
            """{"type":"user","message":{"role":"user","content":"결제 모듈에서 NullReferenceException 이 나요.\n어제부터 그래요"},"cwd":"C:/work"}""",
            """{"type":"assistant","message":{"role":"assistant","content":[{"type":"text","text":"PaymentService 의 초기화 순서를 먼저 볼게요."},{"type":"tool_use","id":"t1","name":"Read","input":{"file_path":"Secret.cs"}}]}}""",
            """{"type":"user","message":{"role":"user","content":[{"type":"tool_result","tool_use_id":"t1","content":"class Secret { string OnlyInToolOutput; }"}]}}""",
            """{"type":"user","isMeta":true,"message":{"role":"user","content":"OnlyInMeta"}}""",
            """{"type":"user","message":{"role":"user","content":"<system-reminder>OnlyInjected</system-reminder>"}}""",
            """{"type":"assistant","message":{"role":"assistant","content":[{"type":"text","text":"반쯤 적힌 줄""",
        ]);

        Assert.Contains("NullReferenceException", SessionSearch.FindSnippet(file, ["nullreference"])!); // 대소문자 무시, 찾은 자리의 글
        Assert.DoesNotContain("\n", SessionSearch.FindSnippet(file, ["결제"])!);                         // 한 줄로
        Assert.NotNull(SessionSearch.FindSnippet(file, ["결제", "paymentservice"]));                    // 낱말이 서로 다른 글에 있어도 된다
        Assert.Null(SessionSearch.FindSnippet(file, ["결제", "없는낱말"]));                              // 하나라도 없으면 아니다
        Assert.Null(SessionSearch.FindSnippet(file, ["OnlyInToolOutput"]));                             // 도구가 읽은 내용
        Assert.Null(SessionSearch.FindSnippet(file, ["Secret.cs"]));                                    // 도구 호출의 인자
        Assert.Null(SessionSearch.FindSnippet(file, ["OnlyInMeta"]));
        Assert.Null(SessionSearch.FindSnippet(file, ["OnlyInjected"]));
        Assert.Null(SessionSearch.FindSnippet(Path.Combine(h.Root, "none.jsonl"), ["결제"]));
    }

    [Fact]
    public void Diagnostics_describe_the_setup_without_naming_the_person()
    {
        AppData data = new() { OpenInApp = true, Language = "ko-KR", LastWorkingDir = @"C:\secret-project" };
        data.Profiles.Add(new Profile { Name = "회사 계정", Email = "someone@example.com" });
        data.Profiles.Add(new Profile { Name = "Gateway", Kind = AccountKind.ApiKey, ApiKeyHint = "x7Qk", ApiBaseUrl = "https://gateway.example" });
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        string text = Diagnostics.Build(data, "9.9.9", "2.1.355", Path.Combine(home, ".local", "bin", "claude.exe"), hasGitBash: true, openTabs: 2, hostAvailable: true);

        Assert.Contains("Claude Account Switcher 9.9.9", text);
        Assert.Contains(@"2.1.355 — %USERPROFILE%\.local\bin\claude.exe", text);
        Assert.Contains("Accounts: 1 subscription, 1 API key", text);
        Assert.Contains("Tabs in app: on (open: 2, host: available)", text);
        foreach (string personal in new[] { "someone@example.com", "회사 계정", "x7Qk", "gateway.example", "secret-project", home })
            Assert.DoesNotContain(personal, text);
    }

    [Fact]
    public void A_foreign_login_in_home_never_overwrites_the_saved_copy()
    {
        using var h = new FakeHome();
        h.LoginHome("tok-a", "a@example.com");
        var store = new ProfileStore();
        store.Load();
        var a = store.CaptureCurrent("A");
        var b = store.CreateForLogin("B");
        FakeHome.LoginIsolated(b, "tok-b", "b@example.com");
        store.RefreshMetadata(b);

        // 사용자가 터미널에서 직접 다른 계정으로 로그인해 버렸다
        h.LoginHome("tok-x", "x@example.com");
        store.SwitchTo(b);

        Assert.Equal("tok-a", FakeHome.StoredToken(a));
        Assert.Equal("tok-b", h.HomeToken());
    }

    [Fact]
    public void Profiles_survive_reload_and_a_broken_list_falls_back_to_the_backup()
    {
        using var h = new FakeHome();
        h.LoginHome("tok-a", "a@example.com");
        var store = new ProfileStore();
        store.Load();
        store.CaptureCurrent("A");
        store.CreateForLogin("B"); // 두 번째 저장 → 첫 저장이 .bak 로 남는다

        var again = new ProfileStore();
        again.Load();
        Assert.Equal(2, again.Data.Profiles.Count);

        File.WriteAllText(AppPaths.DataFile, "{ broken");
        var fallback = new ProfileStore();
        fallback.Load();
        Assert.Single(fallback.Data.Profiles);
        Assert.Equal("A", fallback.Data.Profiles[0].Name);
    }

    [Fact]
    public void A_fresh_install_opens_chats_as_tabs_and_an_existing_user_keeps_new_windows_until_they_choose()
    {
        using var h = new FakeHome();
        var fresh = new ProfileStore();
        fresh.Load();
        Assert.True(fresh.Data.OpenInApp); // 처음 설치: 켜진 채로 시작

        // 이 기능이 생기기 전에 쓰던 사용자의 파일에는 그 값이 없다 → "아직 고르지 않음"(꺼진 것으로 다루고 안내한다).
        File.WriteAllText(AppPaths.DataFile, """{ "Profiles": [], "Shell": 0 }""");
        var existing = new ProfileStore();
        existing.Load();
        Assert.Null(existing.Data.OpenInApp);

        // 고른 값은 그대로 남는다(끈 사용자에게 다시 켜지지 않는다).
        existing.Data.OpenInApp = false;
        existing.Save();
        var again = new ProfileStore();
        again.Load();
        Assert.False(again.Data.OpenInApp);
    }

    [Fact]
    public void Api_key_account_puts_the_key_on_home_and_a_subscription_switch_takes_it_off()
    {
        using var h = new FakeHome();
        h.LoginHome("tok-a", "a@example.com");
        var store = new ProfileStore();
        store.Load();
        var a = store.CaptureCurrent("A");
        var settings = new ApiKeySettings("sk-ant-api03-test-key-000000000000", BaseUrl: "https://llm.example.com", Model: "claude-sonnet-5-5");
        var api = store.CreateApiKey("API", settings);

        store.SwitchTo(api);
        Assert.Equal(settings, ApiKeyAccount.Read(AppPaths.ClaudeHome));
        Assert.Equal("tok-a", h.HomeToken()); // 구독 로그인은 그대로

        store.SwitchTo(a);
        Assert.Null(ApiKeyAccount.Read(AppPaths.ClaudeHome));
    }
}

[CollectionDefinition("AppPaths", DisableParallelization = true)]
public class AppPathsCollection { }
