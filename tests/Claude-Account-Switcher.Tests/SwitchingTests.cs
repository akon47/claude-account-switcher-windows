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
