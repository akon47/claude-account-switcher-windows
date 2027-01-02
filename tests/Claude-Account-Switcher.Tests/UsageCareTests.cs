using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using ClaudeAccountSwitcher.Models;
using ClaudeAccountSwitcher.Services;
using ClaudeAccountSwitcher.Services.Terminal;
using Xunit;

namespace ClaudeAccountSwitcher.Tests;

/// <summary>한도를 얼마나 자주 묻는지 · 계정을 고를 때 오래된 값과 모델별 한도를 어떻게 보는지.</summary>
[Collection("AppPaths")]
public sealed class UsageCareTests
{
    private const BindingFlags Hidden = BindingFlags.NonPublic | BindingFlags.Instance;

    private static SessionUsage Usage(double session, double weekly, DateTimeOffset now, double minutesOld = 0, params ScopedLimit[] scoped) =>
        new(new UsageWindow(session, now.AddHours(2)), new UsageWindow(weekly, now.AddDays(2)), scoped) { AsOf = now.AddMinutes(-minutesOld) };

    private static ScopedLimit Fable(double left, DateTimeOffset now) => new("Fable", left, now.AddDays(3), "normal");

    /// <summary>늘 429 로 답하거나, 정해 준 답을 하는 서버.</summary>
    private sealed class Server : HttpMessageHandler, IDisposable
    {
        private static readonly FieldInfo Inner = typeof(HttpMessageInvoker).GetField("_handler", Hidden)!;
        private readonly HttpClient _client = (HttpClient)typeof(UsageService).GetField("Http", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
        private readonly object? _before;

        public Server()
        {
            _before = Inner.GetValue(_client);
            Inner.SetValue(_client, this);
        }

        public int Asked { get; private set; }
        public bool TooMany { get; set; }
        public int Used { get; set; } = 10;

        void IDisposable.Dispose() => Inner.SetValue(_client, _before);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (!request.RequestUri!.AbsolutePath.EndsWith("/usage", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") });
            Asked++;
            if (!TooMany)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent($$"""{ "five_hour": { "utilization": {{Used}}, "resets_at": "{{DateTimeOffset.UtcNow.AddHours(3):O}}" } }"""),
                });
            HttpResponseMessage busy = new(HttpStatusCode.TooManyRequests) { Content = new StringContent("{}") };
            busy.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromHours(1));
            return Task.FromResult(busy);
        }
    }

    private static void Age(UsageService usage, string key, int minutes)
    {
        var cache = (Dictionary<string, (UsageResult Result, DateTime At, long Stamp, string? Account)>)typeof(UsageService).GetField("_cache", Hidden)!.GetValue(usage)!;
        cache[key] = cache[key] with { At = cache[key].At.AddMinutes(-minutes) };
    }

    private static void EndWait(UsageService usage, string key)
    {
        var held = (Dictionary<string, (long Until, string? Account)>)typeof(UsageService).GetField("_heldOff", Hidden)!.GetValue(usage)!;
        held[key] = held[key] with { Until = Environment.TickCount64 - 1 };
    }

    [Fact]
    public async Task After_too_many_requests_the_server_is_left_alone_until_it_said()
    {
        using var h = new FakeHome();
        using Server server = new();
        string path = Path.Combine(h.Root, "c.json");
        File.WriteAllText(path, FakeHome.Credentials("tok"));
        UsageService usage = new();
        await usage.GetSessionUsageAsync([path], "id");

        server.TooMany = true;
        for (int i = 0; i < 6; i++) // 10분마다의 확인 한 시간
        {
            Age(usage, "id", 10);
            await usage.GetSessionUsageAsync([path], "id");
        }
        UsageResult last = UsageResult.Unavailable;
        for (int i = 0; i < 5; i++) last = await usage.GetSessionUsageAsync([path], "id", force: true); // [새로고침]
        Assert.Equal(2, server.Asked);
        Assert.Equal((90d, true), (last.Usage!.DisplayPercent, last.IsStale)); // 알던 값은 그대로 보인다

        server.TooMany = false;
        server.Used = 60;
        EndWait(usage, "id");
        last = await usage.GetSessionUsageAsync([path], "id", force: true);
        Assert.Equal((3, 40d, false), (server.Asked, last.Usage!.DisplayPercent, last.IsStale));
    }

    [Fact]
    public async Task One_busy_account_does_not_hold_back_another_or_a_new_login()
    {
        using var h = new FakeHome();
        using Server server = new() { TooMany = true };
        string a = Path.Combine(h.Root, "a.json"), b = Path.Combine(h.Root, "b.json");
        File.WriteAllText(a, FakeHome.Credentials("tok-a"));
        File.WriteAllText(b, FakeHome.Credentials("tok-b"));
        UsageService usage = new();
        await usage.GetSessionUsageAsync([a], "a");

        await usage.GetSessionUsageAsync([b], "b");
        Assert.Equal(2, server.Asked);

        usage.Forget("a"); // 다른 로그인으로 바꿔 넣었다
        await usage.GetSessionUsageAsync([a], "a");
        Assert.Equal(3, server.Asked);
    }

    [Theory]
    [InlineData(null, 5)]
    [InlineData(0, 5)]
    [InlineData(60, 75)]
    [InlineData(20, 25)]
    [InlineData(600, 120)]
    public void The_wait_follows_what_the_server_said(int? saidMinutes, int expectedMinutes)
    {
        RetryConditionHeaderValue? header = saidMinutes is { } m ? new(TimeSpan.FromMinutes(m)) : null;
        Assert.Equal(TimeSpan.FromMinutes(expectedMinutes), UsageService.WaitAfterTooMany(header, DateTimeOffset.UtcNow));
    }

    [Fact]
    public void Only_a_recently_checked_account_replaces_the_default()
    {
        var now = DateTimeOffset.Now;
        Profile active = new() { Id = "a" }, old = new() { Id = "b", LastUsage = Usage(90, 90, now, minutesOld: 20) }, recent = new() { Id = "c", LastUsage = Usage(40, 60, now, minutesOld: 10) };
        var spent = Usage(0, 50, now);

        Assert.Same(recent, AccountAdvisor.SwitchTarget(active, spent, [active, old, recent], now));
        Assert.Null(AccountAdvisor.SwitchTarget(active, spent, [active, old], now));
        Assert.Same(old, AccountAdvisor.SwitchTarget(active, spent, [active, old], now, freshOnly: false));
        old.LastUsage = old.LastUsage! with { AsOf = now.AddHours(3) }; // 시계가 뒤로 갔다
        Assert.Null(AccountAdvisor.SwitchTarget(active, spent, [active, old], now));
    }

    [Theory]
    [InlineData(10, true)]  // 다시 물으니 정말 90% 남았다
    [InlineData(100, false)] // 그사이 다 썼다
    public Task An_old_value_is_checked_again_before_changing_the_default(int used, bool changes) => UiThread.Run(async () =>
    {
        using var h = new FakeHome();
        using Server server = new() { Used = used };
        ProfileStore store = new();
        store.Load();
        var now = DateTimeOffset.Now;
        Profile a = new() { Id = "a", Name = "A" }, b = new() { Id = "b", Name = "B", LastUsage = Usage(90, 60, now, minutesOld: 20 * 60) };
        FakeHome.LoginIsolated(a, "ta", "a@example.com");
        FakeHome.LoginIsolated(b, "tb", "b@example.com");
        store.Data.Profiles.AddRange([a, b]);
        store.Data.ActiveProfileId = a.Id;
        store.Data.AutoSwitchDefault = true;
        UsageMonitor monitor = new(store, new UsageService(), new UsageHistory(), new TerminalService());
        List<Profile> due = [];
        monitor.AutoSwitchDue += (_, to) => due.Add(to);

        monitor.Observe(a, Usage(0, 50, now));
        Assert.Empty(due); // 20시간 전 값만 믿고 바로 바꾸지 않는다
        for (int i = 0; i < 50 && server.Asked < 2; i++) await Task.Delay(50);
        await Task.Delay(200);

        Assert.Equal(changes ? [b] : [], due);
    });

    [Theory]
    [InlineData("fable", "Fable", true)]
    [InlineData("claude-fable-5-2[1m]", "Claude Fable 5", true)]
    [InlineData("opusplan", "Opus", true)]
    [InlineData("claude-opus-5-6", "Fable", false)]
    [InlineData("claude-opus-5-6", "Claude Fable 5", false)] // 버전 숫자가 같다고 같은 모델은 아니다
    [InlineData("default", "Fable", false)]
    [InlineData(null, "Fable", false)]
    public void A_model_limit_counts_only_for_those_who_use_that_model(string? model, string label, bool counts) =>
        Assert.Equal(counts, ClaudeModel.Uses(model, label));

    [Fact]
    public void A_used_up_model_limit_is_taken_into_account()
    {
        var now = DateTimeOffset.Now;
        Profile spent = new() { Id = "a", LastUsage = Usage(90, 90, now, 0, Fable(0, now)) }, fine = new() { Id = "b", LastUsage = Usage(50, 50, now, 0, Fable(60, now)) };

        Assert.Same(fine, AccountAdvisor.Best([spent, fine], now, modelOf: _ => "fable"));
        Assert.Same(spent, AccountAdvisor.Best([spent, fine], now, modelOf: _ => "opus")); // Fable 을 쓰지 않는다
        Assert.Same(fine, AccountAdvisor.Best([spent, fine], now));                        // 모르면 어느 모델이든 되는 쪽
        Assert.Same(spent, AccountAdvisor.Best([spent], now));                             // 그것뿐이면 그것이라도

        Assert.Same(fine, AccountAdvisor.SwitchTarget(spent, spent.LastUsage!, [spent, fine], now, "fable"));
        Assert.Null(AccountAdvisor.SwitchTarget(spent, spent.LastUsage!, [spent, fine], now, "opus"));
        Assert.Null(AccountAdvisor.SwitchTarget(spent, spent.LastUsage!, [spent, fine], now));
    }

    [Fact]
    public void The_model_is_read_from_the_settings_of_claude()
    {
        using var h = new FakeHome();
        Assert.Null(ClaudeModel.In(h.Root));
        File.WriteAllText(Path.Combine(h.Root, "settings.json"), """{ "model": "fable", }""");
        Assert.Equal("fable", ClaudeModel.In(h.Root));
        File.WriteAllText(Path.Combine(h.Root, "settings.json"), """{ "model": "fable", "env": { "ANTHROPIC_MODEL": "claude-opus-5-6" } }""");
        Assert.Equal("claude-opus-5-6", ClaudeModel.In(h.Root));
        File.WriteAllText(Path.Combine(h.Root, "settings.json"), """{ "model": 3, "env": 1 }""");
        Assert.Null(ClaudeModel.In(h.Root));
    }
}
