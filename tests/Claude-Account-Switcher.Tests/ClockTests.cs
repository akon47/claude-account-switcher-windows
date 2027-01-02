using System.Globalization;
using System.IO;
using System.Reflection;
using ClaudeAccountSwitcher.Localization;
using ClaudeAccountSwitcher.Models;
using ClaudeAccountSwitcher.Services;
using Xunit;

namespace ClaudeAccountSwitcher.Tests;

/// <summary>PC 의 시계가 뒤로 간 뒤(앞서 있던 시계를 맞춤)에도 한도를 다시 묻고 알맞게 다루는 것 · 처음 고르는 언어.</summary>
[Collection("AppPaths")]
public sealed class ClockTests
{
    private const BindingFlags Hidden = BindingFlags.NonPublic | BindingFlags.Instance;

    private static SessionUsage Left(double percent) => new(new UsageWindow(percent, DateTimeOffset.Now.AddHours(4)), null, []);

    [Theory]
    [InlineData(-10)] // 오래된 값
    [InlineData(300)] // 시계가 다섯 시간 앞서 있을 때 물은 값
    public async Task The_limit_is_asked_again(int askedMinutesFromNow)
    {
        using var h = new FakeHome();
        int used = 10;
        using FakeServer server = new(request => request.RequestUri!.AbsolutePath.EndsWith("/usage", StringComparison.Ordinal)
            ? $$"""{ "five_hour": { "utilization": {{used}}, "resets_at": "{{DateTimeOffset.UtcNow.AddHours(3):O}}" } }""" : "{}");
        string path = Path.Combine(h.Root, "c.json");
        File.WriteAllText(path, FakeHome.Credentials("tok"));
        UsageService usage = new();
        Assert.Equal(90, (await usage.GetSessionUsageAsync([path], "id")).Usage!.DisplayPercent);

        var cache = (Dictionary<string, (UsageResult Result, DateTime At, long Stamp, string? Account)>)typeof(UsageService).GetField("_cache", Hidden)!.GetValue(usage)!;
        cache["id"] = cache["id"] with { At = DateTime.UtcNow.AddMinutes(askedMinutesFromNow) };
        used = 95;

        Assert.Equal(5, (await usage.GetSessionUsageAsync([path], "id")).Usage!.DisplayPercent);
    }

    [Fact]
    public void The_history_ends_with_the_newest_value()
    {
        using var h = new FakeHome();
        var now = DateTimeOffset.Now;
        UsageHistory history = new();
        history.Add("a", Left(20), now.AddHours(5)); // 시계가 앞서 있었다
        history.Add("a", Left(20), now);             // 맞춘 뒤: 같은 값이라도 적는다
        Assert.Equal(now.ToUnixTimeSeconds(), Assert.Single(new UsageHistory().For("a", now.AddDays(-7))).Time);
    }

    [Fact]
    public void Changing_the_default_account_by_itself_is_not_blocked_for_hours()
    {
        using var h = new FakeHome();
        h.LoginHome("tok-a", "a@example.com");
        ProfileStore store = new();
        store.Load();
        var a = store.CaptureCurrent("A");
        var b = store.CreateForLogin("B");
        FakeHome.LoginIsolated(b, "tok-b", "b@example.com");
        store.RefreshMetadata(b);
        store.Data.AutoSwitchDefault = true;
        UsageMonitor monitor = new(store, new UsageService(), new UsageHistory(), new Services.Terminal.TerminalService());
        int due = 0;
        monitor.AutoSwitchDue += (_, _) => due++;
        void Check(DateTimeOffset now)
        {
            b.LastUsage = Left(90) with { AsOf = now };
            typeof(UsageMonitor).GetMethod("CheckAutoSwitch", Hidden)!.Invoke(monitor, [a, Left(1), now, false]);
        }
        var now = DateTimeOffset.Now;

        Check(now.AddHours(1)); // 시계가 한 시간 앞서 있었다
        Check(now);             // 맞춘 뒤
        Check(now.AddMinutes(5)); // 방금 바꿨다

        Assert.Equal(2, due);
    }

    [Fact]
    public void The_first_language_is_the_display_language_of_windows_not_the_region()
    {
        var (format, display) = (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture);
        try
        {
            (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture) = (new CultureInfo("de-DE"), new CultureInfo("ko-KR"));
            Assert.Equal("ko-KR", LocalizationManager.ResolveDefaultCulture());
        }
        finally { (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture) = (format, display); }
    }
}
