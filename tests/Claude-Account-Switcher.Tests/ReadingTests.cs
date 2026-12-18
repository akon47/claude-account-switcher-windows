using System.IO;
using ClaudeAccountSwitcher.Services;
using Xunit;

namespace ClaudeAccountSwitcher.Tests;

[Collection("AppPaths")]
public class ReadingTests
{
    [Fact]
    public void Credentials_metadata_is_read_without_touching_tokens()
    {
        using var h = new FakeHome();
        string path = Path.Combine(h.Root, "c.json");
        File.WriteAllText(path, FakeHome.Credentials("tok", "pro", "default_claude_pro", refreshExpiresMs: 1893456000000));

        var meta = CredentialsReader.Read(path);

        Assert.NotNull(meta);
        Assert.Equal("pro", meta!.SubscriptionType);
        Assert.Equal("default_claude_pro", meta.RateLimitTier);
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1893456000000).LocalDateTime, meta.LoginExpiresAt);
        Assert.Null(CredentialsReader.Read(Path.Combine(h.Root, "missing.json")));
        File.WriteAllText(path, "not json");
        Assert.Null(CredentialsReader.Read(path));
    }

    [Fact]
    public void Account_info_comes_from_oauthAccount()
    {
        using var h = new FakeHome();
        h.LoginHome("tok", "someone@example.com");

        var info = ClaudeConfig.FromClaudeJson(ClaudeConfig.HomeConfigPath);

        Assert.NotNull(info);
        Assert.Equal("someone@example.com", info!.Email);
        Assert.Equal("someone", info.DisplayName);
    }

    [Theory]
    [InlineData("max", "default_claude_max_20x", null, "Ultra")]
    [InlineData("max", "default_claude_max_5x", null, "Max")]
    [InlineData("max", null, null, "Max")]
    [InlineData("claude_max", "default_claude_max_20x", null, "Ultra")]
    [InlineData("pro", null, null, "Pro")]
    [InlineData("pro", null, "Ultra", "Ultra")]
    [InlineData(null, null, null, "—")]
    public void Plan_labels(string? sub, string? tier, string? display, string expected) =>
        Assert.Equal(expected, PlanFormatter.Format(sub, tier, display));
}
