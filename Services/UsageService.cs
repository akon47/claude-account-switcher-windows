using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ClaudeAccountSwitcher.Services;

/// <summary>사용량 한도 창 하나(5시간 세션 또는 7일 주간). RemainingPercent = 100 − 사용률(%).</summary>
public sealed record UsageWindow(double RemainingPercent, DateTimeOffset? ResetsAt);

/// <summary>
/// 범위가 좁은 한도(usage 응답의 <c>limits[]</c> 중 모델별 주간 한도 등). 예: "Fable 주간 4% 남음".
/// Severity 는 서버가 주는 값(normal / warning / critical …)을 그대로 담는다.
/// </summary>
public sealed record ScopedLimit(string Label, double RemainingPercent, DateTimeOffset? ResetsAt, string Severity)
{
    /// <summary>모델의 한도인지. false 면 쓰는 곳(surface)의 한도다.</summary>
    public bool IsModel { get; init; } = true;

    public bool IsWarning => !string.Equals(Severity, "normal", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// 계정 사용량. Session = 5시간 창, Weekly = 7일 창. 둘 다 null 일 수는 없다(그 경우 조회 결과 자체가 null).
/// <para>
/// <b>Session 이 null 인 계정</b>이 있다 — 인증된 Ultra 플랜은 5시간 세션 제한이 없어 서버가
/// <c>five_hour: null</c> 로 내려준다(2026-10-30 이후). 그런 계정은 주간 한도만 표시하고 세션 자동 유지는 의미가 없다.
/// </para>
/// </summary>
public sealed record SessionUsage(UsageWindow? Session, UsageWindow? Weekly, IReadOnlyList<ScopedLimit> Scoped)
{
    /// <summary>이보다 오래 새 값을 받지 못했으면 옛 값으로 본다(앱은 10분마다 묻는다 — 여러 번 실패한 것이다).</summary>
    private static readonly TimeSpan OutdatedAfter = TimeSpan.FromMinutes(30);

    /// <summary>이 값을 안 때. 모르면 null.</summary>
    public DateTimeOffset? AsOf { get; init; }

    /// <summary>남은 초기화권. 없거나 모르면 null.</summary>
    public LimitResets? Resets { get; init; }

    /// <summary>
    /// 이 한도(<see cref="Session"/> 또는 <see cref="Weekly"/>)의 값이 지금 것이 아닐 수 있는지: 초기화 시각이 지났거나(이미 다시 찼다) 한참 새로 받지 못했다.
    /// 조회에 잠깐 실패한 것만으로는 그렇게 보지 않는다.
    /// </summary>
    public bool IsOutdated(UsageWindow? window, DateTimeOffset now) => window?.ResetsAt <= now || now - AsOf > OutdatedAfter;

    /// <summary>화면의 주 표시가 지금 것이 아닐 수 있는지.</summary>
    public bool IsDisplayOutdated(DateTimeOffset now) => IsOutdated(DisplayIsWeekly ? Weekly : Session, now);

    /// <summary>이 플랜에 5시간 세션 창이 있는지. false = 주간 한도만 적용(인증된 Ultra 등).</summary>
    public bool HasSessionWindow => Session is not null;

    /// <summary>주간 한도 소진 여부. 소진되면 5시간 창이 남아 있어도 실제로는 쓸 수 없다.</summary>
    public bool WeeklyExhausted => Weekly is { RemainingPercent: <= 0 };

    /// <summary>화면의 주 표시가 주간 값인지(세션 창이 없거나 주간이 소진됐을 때).</summary>
    public bool DisplayIsWeekly => WeeklyExhausted || Session is null;

    /// <summary>화면 표시용 남은 비율: 주간 소진이면 0, 세션 창이 있으면 세션, 없으면 주간.</summary>
    public double DisplayPercent => WeeklyExhausted ? 0 : (Session ?? Weekly)?.RemainingPercent ?? 0;

    /// <summary>화면 표시용 리셋 시각(주 표시가 가리키는 창의 리셋 시각).</summary>
    public DateTimeOffset? DisplayResetsAt => DisplayIsWeekly ? Weekly?.ResetsAt : Session?.ResetsAt;

    /// <summary>
    /// 알고 있던 값에 새로 들은 값(탭의 claude 가 알려 준 것)을 합친다. 언제 들은 값인지는 믿을 수 없어 — claude 는 답이 오지 않아도
    /// 예전 값을 다시 알려 준다 — 값 자체로 어느 쪽이 새것인지 가린다: 초기화 시각이 지난 값은 지난 한도의 것이고, 초기화 시각이
    /// 더 뒤인 쪽이 지금 한도이며, 같은 한도 안에서는 남은 양이 줄기만 하므로 더 적게 남은 쪽이 새것이다. 바뀐 것이 없으면 받은 그대로.
    /// </summary>
    public static SessionUsage Merge(SessionUsage? known, UsageWindow? session, UsageWindow? weekly, DateTimeOffset now)
    {
        var s = Newer(known?.Session, session, now);
        var w = Newer(known?.Weekly, weekly, now);
        return known is not null && ReferenceEquals(s, known.Session) && ReferenceEquals(w, known.Weekly) ? known : new(s, w, known?.Scoped ?? []) { AsOf = now, Resets = known?.Resets };
    }

    private static UsageWindow? Newer(UsageWindow? known, UsageWindow? heard, DateTimeOffset now)
    {
        if (heard is null || known is null) return known ?? heard;
        bool knownOver = known.ResetsAt <= now, heardOver = heard.ResetsAt <= now;
        if (knownOver != heardOver) return heardOver ? known : heard;
        // 초기화 시각이 없는 값은 "아직 시작하지 않은 한도"다 — 시각이 있는 쪽이 그 뒤의 것이다. 조회와 탭의 시각은 조금 어긋날 수 있다.
        var gap = (heard.ResetsAt ?? DateTimeOffset.MinValue) - (known.ResetsAt ?? DateTimeOffset.MinValue);
        if (gap.Duration() > TimeSpan.FromMinutes(5)) return gap > TimeSpan.Zero ? heard : known;
        return heard.RemainingPercent < known.RemainingPercent ? heard : known;
    }

    /// <summary>경고 단계(normal 아님)인 범위 한도가 하나라도 있는지 — 목록에 ⚠ 를 붙일지 결정한다.</summary>
    public bool HasScopedWarning => Scoped.Any(s => s.IsWarning);
}

/// <summary>사용량 조회 결과의 상태.</summary>
public enum UsageState
{
    /// <summary>정상 조회.</summary>
    Ok,

    /// <summary>저장된 자격증명이 더 이상 유효하지 않다(리프레시 토큰 거부/토큰 없음) → 다시 로그인 필요.</summary>
    Unauthorized,

    /// <summary>일시적 실패(오프라인·429·서버 오류·무료 플랜 등). 자격증명 문제라고 단정할 수 없다.</summary>
    Unavailable,
}

/// <summary>서버(oauth/profile)가 알려 준 지금의 플랜: organization_type(claude_pro / claude_max …)·등급·표시 이름.</summary>
public sealed record PlanInfo(string? OrganizationType, string? RateLimitTier, string? DisplayName);

/// <summary>사용량 조회 결과. Usage 는 State == Ok 일 때만 채워진다. Plan 은 함께 받은 지금의 플랜(못 받았으면 null).</summary>
/// <param name="IsStale">이번 조회는 실패했고 직전 정상값을 대신 준 것이다. 화면에는 써도 되지만, 이 값의 초기화 시각이 지났다고
/// "한도가 풀렸다"고 판단하면 안 된다(세션 자동 시작·알림).</param>
public sealed record UsageResult(SessionUsage? Usage, UsageState State, PlanInfo? Plan = null, bool IsStale = false)
{
    /// <summary>서버가 너무 자주 묻는다고 했다(429): 이만큼 지난 뒤에 다시 묻는다.</summary>
    public TimeSpan? RetryAfter { get; init; }

    public static readonly UsageResult Unauthorized = new(null, UsageState.Unauthorized);
    public static readonly UsageResult Unavailable = new(null, UsageState.Unavailable);

    /// <summary>이 계정은 다시 로그인해야 한다(토큰 만료·폐기).</summary>
    public bool NeedsRelogin => State == UsageState.Unauthorized;
}

/// <summary>
/// 각 프로필의 Claude 사용량을 oauth/usage 엔드포인트에서 조회한다.
/// 저장된 액세스 토큰이 만료됐으면 refresh_token 으로 갱신한 뒤 자격증명 파일에 되돌려 저장한다
/// (토큰 회전·저장 방식은 claude 자신이 하는 것과 동일하다. 갱신은 성공 시에만 기록한다).
/// 갱신 자체가 거부되면(=재로그인 필요) Unauthorized 로 알려 목록이 "다시 로그인 필요"를 보여줄 수 있게 한다.
/// </summary>
public sealed class UsageService
{
    private const string UsageUrl = "https://api.anthropic.com/api/oauth/usage";

    // 계정·조직 정보(지금의 플랜). claude 도 이 값으로 플랜을 보여 준다 — 자격증명의 subscriptionType 은 로그인 때 값에 머문다.
    private const string ProfileUrl = "https://api.anthropic.com/api/oauth/profile";

    // 토큰 갱신 엔드포인트. 지금 claude 는 platform.claude.com 을 쓰고, api.anthropic.com 도 아직 같은 응답을 준다(2026-12 확인).
    // 이 앱의 헤더로 검증된 api.anthropic.com 을 먼저 쓰고, 404(옮겨 감)·403(막힘)이면 platform.claude.com 으로 넘어간다.
    // console.anthropic.com/v1/oauth/token 은 404 — 그리로 보내면 갱신이 조용히 실패한다.
    private static readonly string[] TokenUrls = ["https://api.anthropic.com/v1/oauth/token", "https://platform.claude.com/v1/oauth/token"];
    private const string ClientId = "9d1c250a-e61b-44d9-88ed-5944d1962f5e";
    private const string BetaHeader = "oauth-2025-04-20";

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };

    // 계정별 결과 캐시. 사용량은 자주 부를 필요가 없고 과도한 호출은 429 를 유발하므로 TTL 동안 캐시한다.
    private static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(5);
    private readonly Dictionary<string, (UsageResult Result, DateTime At, long Stamp, string? Account)> _cache = [];
    private readonly Lock _cacheLock = new();
    // 계정마다 한 번에 하나씩 묻는다: 관리 창과 감시자가 같은 순간에 물으면 같은 갱신 토큰을 두 번 써서 한쪽이 거부된다.
    private readonly Dictionary<string, SemaphoreSlim> _asking = [];

    /// <summary>
    /// 화면 확인용(--screenshot --demo): 서버에 묻지 않고 이 함수가 주는 결과를 쓴다(계정 Id → 결과). 평소에는 null.
    /// </summary>
    public Func<string, UsageResult?>? SampleSource { get; set; }

    /// <summary>서버에서 새 값을 받았다(계정 Id, 사용량). 캐시나 직전 값을 돌려줄 때는 오지 않는다.</summary>
    public event Action<string, SessionUsage>? Fetched;

    /// <summary>
    /// 캐시를 적용해 사용량을 조회한다. cacheKey 는 보통 프로필 Id.
    /// credentialsPaths 는 이 계정의 자격증명 후보(우선순위 순) — 활성 프로필이면 ~/.claude 의 라이브
    /// 토큰과 프로필 보관본이 모두 후보가 된다. 하나라도 살아 있으면 그 계정은 쓸 수 있는 것이다.
    /// force=true 면 TTL 을 무시하고 새로 조회한다(새로고침 버튼).
    /// 자격증명 파일이 바뀌면(재로그인·토큰 회전) TTL 이 남아 있어도 캐시를 버린다 —
    /// 로그인 직후까지 "다시 로그인 필요"가 남아 보이지 않게 한다.
    /// 일시적 실패(429 등) 시엔 직전 정상값을 유지하고 재시도 시점을 늦춘다. 서버가 언제 다시 물으라고 했으면 그때까지는 force 여도 묻지 않는다.
    /// </summary>
    public async Task<UsageResult> GetSessionUsageAsync(IReadOnlyList<string> credentialsPaths, string cacheKey, bool force = false)
    {
        if (SampleSource?.Invoke(cacheKey) is { } sample) return sample;
        if (credentialsPaths.Count == 0) return UsageResult.Unauthorized; // 저장된 자격증명 자체가 없음

        var askedAt = DateTime.UtcNow;
        if (Cached(credentialsPaths, cacheKey, force ? null : CacheTtl) is { } known) return known;

        SemaphoreSlim turn;
        lock (_cacheLock) turn = _asking.TryGetValue(cacheKey, out var t) ? t : _asking[cacheKey] = new(1, 1);
        await turn.WaitAsync();
        try
        {
            // 기다리는 사이에 다른 쪽이 받아 온 값이면 다시 묻지 않는다.
            if (Cached(credentialsPaths, cacheKey, force ? DateTime.UtcNow - askedAt : CacheTtl) is { } arrived) return arrived;
            return await AskAsync(credentialsPaths, cacheKey);
        }
        finally { turn.Release(); }
    }

    // 이 나이보다 어린 저장값(로그인 파일이 그대로일 때만). PC 의 시계가 뒤로 갔으면 나이가 음수다 — 믿지 않는다.
    private UsageResult? Cached(IReadOnlyList<string> paths, string key, TimeSpan? ttl)
    {
        if (ttl is null) return null;
        long stamp = Stamp(paths);
        lock (_cacheLock)
        {
            return _cache.TryGetValue(key, out var c) && c.Stamp == stamp && DateTime.UtcNow - c.At is var age && age >= TimeSpan.Zero && age < ttl ? c.Result : null;
        }
    }

    private async Task<UsageResult> AskAsync(IReadOnlyList<string> paths, string key)
    {
        long before = Stamp(paths);
        string? asked = Account();
        // 화면 스레드에서 돌리지 않는다 — 앱이 끝날 때 화면 스레드가 진행 중인 토큰 갱신을 기다린다(FinishRefreshes).
        var result = IsHeldOff(key, asked) ? UsageResult.Unavailable : await Task.Run(() => FetchFirstUsableAsync(paths));
        long after = Stamp(paths); // 조회 중 토큰이 갱신됐을 수 있다
        string? account = Account();
        if (after != before && (result.NeedsRelogin || account != asked))
        {
            // 묻는 사이에 로그인 파일이 바뀌었다(다시 로그인 · claude 의 갱신): 거부된 것은 옛 토큰이고, 계정까지 바뀌었으면 받은 값은
            // 앞 계정의 한도다 — 새것으로 한 번 더.
            result = await Task.Run(() => FetchFirstUsableAsync(paths));
            after = Stamp(paths);
            string? latest = Account();
            if (latest != account) result = UsageResult.Unavailable; // 또 바뀌었다 — 누구의 값인지 모른다
            account = latest;
        }

        if (result.Usage is { } received)
            result = result with { Usage = received with { Resets = await Task.Run(() => LimitResets.Read(paths, DateTimeOffset.Now)) } };

        lock (_cacheLock)
        {
            if (result.RetryAfter is { } wait) _heldOff[key] = (Environment.TickCount64 + (long)wait.TotalMilliseconds, account);
            if (result.State is UsageState.Unavailable && _cache.TryGetValue(key, out var prev))
            {
                // 일시적 실패: 마지막 정상값을 유지하되 At 을 갱신해 잠시 재시도하지 않는다(백오프). 그 사이 다른 계정으로 로그인했으면 남의 값이다.
                if (prev.Result.State is UsageState.Ok && (prev.Account is null || account is null || prev.Account == account))
                    result = prev.Result with { IsStale = true };
                // 거부됐던 로그인이 그대로면 물어보지 못했다고 되살아난 것이 아니다.
                else if (prev.Result.NeedsRelogin && prev.Stamp == after)
                    result = prev.Result;
            }
            _cache[key] = (result, DateTime.UtcNow, after, account);
        }
        if (result is { State: UsageState.Ok, IsStale: false, Usage: { } fresh }) Fetched?.Invoke(key, fresh);
        return result;

        string? Account() => paths.Select(CredentialsSync.AccountOf).FirstOrDefault(a => a is not null);
    }

    // 서버가 "나중에 다시 물으라"고 한 계정 → 그때(PC 를 켠 뒤로 흐른 시간 — 시계를 바꿔도 어긋나지 않는다)와 그때의 로그인.
    private readonly Dictionary<string, (long Until, string? Account)> _heldOff = [];

    // 다른 계정으로 로그인했으면 앞 계정의 기다림은 상관없다.
    private bool IsHeldOff(string key, string? account)
    {
        lock (_cacheLock)
        {
            if (!_heldOff.TryGetValue(key, out var h)) return false;
            if (Environment.TickCount64 < h.Until && (h.Account is null || account is null || h.Account == account)) return true;
            _heldOff.Remove(key);
            return false;
        }
    }

    /// <summary>
    /// 429 를 받은 뒤 기다릴 시간: 서버가 말한 시간에 그 4분의 1(15분까지)을 더한다 — 말한 시각에 맞춰 곧바로 물으면 다시 한 시간 막히는 일이
    /// 잦다고 알려져 있다. 말이 없거나 0 이면 5분, 아무리 길어도 2시간.
    /// </summary>
    public static TimeSpan WaitAfterTooMany(RetryConditionHeaderValue? header, DateTimeOffset now)
    {
        var said = header?.Delta ?? header?.Date - now ?? TimeSpan.Zero;
        if (said > TimeSpan.FromHours(2)) return TimeSpan.FromHours(2);
        var wait = said + TimeSpan.FromTicks(Math.Min(said.Ticks / 4, TimeSpan.FromMinutes(15).Ticks));
        return wait < CacheTtl ? CacheTtl : wait > TimeSpan.FromHours(2) ? TimeSpan.FromHours(2) : wait;
    }

    /// <summary>이 계정의 저장값을 버린다(다른 로그인으로 바꿔 넣었을 때 — 앞 로그인의 한도를 보이지 않게).</summary>
    public void Forget(string cacheKey)
    {
        lock (_cacheLock)
        {
            _cache.Remove(cacheKey);
            _heldOff.Remove(cacheKey);
        }
    }

    private readonly HashSet<Task> _refreshes = [];
    private readonly Lock _refreshLock = new();
    private bool _closing;

    /// <summary>
    /// 앱이 끝난다: 새 토큰 갱신을 시작하지 않고, 서버에 보내 둔 갱신은 답을 받아 파일에 적을 때까지 기다린다. 서버는 답을 보내면서 옛 토큰을
    /// 버리므로, 적지 않고 끝나면 그 계정은 다시 로그인해야 한다.
    /// </summary>
    /// <param name="closing">정말 끝나는 중인지. Windows 가 끝난다는 소식만 들었으면 false — 사용자가 종료를 취소하면 앱은 계속 돈다.</param>
    public void FinishRefreshes(TimeSpan limit, bool closing = true)
    {
        Task[] running;
        lock (_refreshLock)
        {
            _closing |= closing;
            running = [.. _refreshes];
        }
        try { Task.WaitAll(running, limit); } catch (AggregateException) { /* 실패한 갱신은 적을 것이 없다 */ }
        CredentialsSync.FlushAllUnsaved();
    }

    // 갱신하고 곧바로 적는 것까지를 한 덩어리로 지켜본다.
    private async Task<(RefreshedTokens? Tokens, bool Rejected)> RefreshAsync(string path, IReadOnlyList<string> siblings, string refresh)
    {
        Task<(RefreshedTokens?, bool)> work;
        lock (_refreshLock)
        {
            if (_closing) return (null, false);
            work = Task.Run(async () =>
            {
                var (tokens, rejected) = await TryRefreshAsync(refresh);
                if (tokens is not null) CredentialsSync.StoreRefreshed(path, siblings, refresh, tokens.Access, tokens.Refresh, tokens.ExpiresAtMs);
                return (tokens, rejected);
            });
            _refreshes.Add(work);
        }
        try { return await work; }
        finally { lock (_refreshLock) _refreshes.Remove(work); }
    }

    /// <summary>
    /// 탭의 claude 가 알려 준 한도를 이 계정의 값에 합친다(<see cref="SessionUsage.Merge"/>). 조회해 둔 값에도 반영하므로 다음 조회 전까지
    /// 어디서 물어도 같은 값이 나온다. 합친 값을 돌려준다.
    /// </summary>
    public SessionUsage Report(string cacheKey, SessionUsage? known, UsageWindow? session, UsageWindow? weekly)
    {
        lock (_cacheLock)
        {
            bool cached = _cache.TryGetValue(cacheKey, out var c) && c.Result is { State: UsageState.Ok, Usage: not null };
            var merged = SessionUsage.Merge(cached ? c.Result.Usage : known, session, weekly, DateTimeOffset.Now);
            if (cached && !ReferenceEquals(merged, c.Result.Usage)) _cache[cacheKey] = (c.Result with { Usage = merged }, c.At, c.Stamp, c.Account);
            return merged;
        }
    }

    /// <summary>자격증명 파일들의 마지막 쓰기 시각을 뭉친 값. 파일이 바뀌면 값이 달라져 캐시가 무효화된다.</summary>
    private static long Stamp(IReadOnlyList<string> paths)
    {
        long stamp = 0;
        foreach (string p in paths)
        {
            try { if (File.Exists(p)) stamp = (stamp * 31) + File.GetLastWriteTimeUtc(p).Ticks; }
            catch { /* 접근 실패는 0 으로 취급 */ }
        }
        return stamp;
    }

    /// <summary>
    /// 자격증명 후보를 순서대로 시도한다. 정상 결과가 나오면 그것으로 끝.
    /// 거부(Unauthorized)면 다음 후보로 넘어가고, 불확실(Unavailable)이면 거기서 멈춘다
    /// (오프라인·429 상황에서 후보마다 호출을 반복하지 않기 위해).
    /// **모든** 후보가 거부돼야 "다시 로그인 필요"로 확정한다 — 하나라도 살아 있으면 계정은 멀쩡하다.
    /// </summary>
    private async Task<UsageResult> FetchFirstUsableAsync(IReadOnlyList<string> paths)
    {
        // 같은 로그인의 사본(~/.claude 와 계정 폴더)이 어긋나 있으면 먼저 맞춘다 — 한쪽에서 갱신하면 다른 쪽은 죽은 토큰을 쥐고 있다.
        CredentialsSync.Sync(paths);

        var last = UsageResult.Unauthorized;
        foreach (string path in paths)
        {
            last = await FetchWithRefreshAsync(path, paths);
            if (last.State is UsageState.Ok or UsageState.Unavailable) return last;
        }
        return last;
    }

    /// <param name="siblings">같은 계정의 자격증명 사본들(이 경로 포함) — 갱신한 토큰을 함께 적고, 어느 사본에서든 claude 가 돌고 있는지 본다.</param>
    private async Task<UsageResult> FetchWithRefreshAsync(string credentialsPath, IReadOnlyList<string> siblings)
    {
        try
        {
            if (!File.Exists(credentialsPath)) return UsageResult.Unauthorized;

            // 지난번에 갱신해 놓고 파일에 적지 못한 토큰이 있으면 먼저 적는다. 아직도 못 적으면 파일의 토큰은 죽은 옛것이다 —
            // 그것으로 물으면 거부당해 멀쩡한 계정이 "다시 로그인 필요"로 보인다.
            if (!AppPaths.IsReadOnly && !CredentialsSync.FlushUnsaved(credentialsPath)) return UsageResult.Unavailable;

            if (ReadTokens(credentialsPath) is not var (token, refresh, expiresAt)) return UsageResult.Unavailable; // 쓰는 중이거나 잠겨 있다
            if (token is null) return UsageResult.Unauthorized; // 자격증명 파일에 토큰이 없다

            // 이 로그인을 쓰는 claude 가 돌고 있으면 갱신은 그쪽에 맡긴다 — 같은 리프레시 토큰으로 동시에 갱신하면
            // 한쪽이 거부돼 멀쩡한 계정이 "다시 로그인 필요"로 보이거나, 더 새 토큰을 덮어쓸 수 있다.
            // 같은 토큰을 쥔 다른 사본의 폴더에서 도는 claude 도 마찬가지다(기본 계정의 탭은 계정 폴더에서 돈다).
            bool claudeOwnsRefresh = AppPaths.IsReadOnly || CredentialsSync.SharedWithLiveClaude(credentialsPath, refresh, siblings);

            // 만료(또는 임박)면 먼저 갱신
            bool nearExpiry = expiresAt is null || expiresAt <= DateTimeOffset.UtcNow.AddMinutes(1);
            if (nearExpiry)
            {
                if (refresh is null) return UsageResult.Unauthorized; // 만료됐는데 갱신 수단이 없다
                if (claudeOwnsRefresh) return UsageResult.Unavailable; // 곧 claude 가 갱신해 파일에 쓴다(다음 조회 때 반영)

                var (tokens, rejected) = await RefreshAsync(credentialsPath, siblings, refresh);
                if (tokens is { } r1) (token, refresh) = (r1.Access, r1.Refresh);
                else if (rejected)
                {
                    return UsageResult.Unauthorized; // 리프레시 토큰이 폐기됨 → 재로그인만이 답
                }

                // 거부가 아니면 네트워크 문제일 수 있으니 기존 토큰으로 한 번 시도해 본다.
            }

            var (usage, unauthorized, wait) = await FetchUsageAsync(token);
            if (usage is not null) return new(usage, UsageState.Ok, await FetchPlanAsync(token));
            if (!unauthorized) return UsageResult.Unavailable with { RetryAfter = wait }; // 429·오프라인·무료 플랜 등

            // 토큰이 (예상과 달리) 거부됨 → 한 번 더 갱신 재시도
            if (refresh is null) return UsageResult.Unauthorized;
            if (claudeOwnsRefresh) return UsageResult.Unavailable;

            var (retry, retryRejected) = await RefreshAsync(credentialsPath, siblings, refresh);
            if (retry is not { } r2) return retryRejected ? UsageResult.Unauthorized : UsageResult.Unavailable;

            var (usage2, unauthorized2, wait2) = await FetchUsageAsync(r2.Access);
            if (usage2 is not null) return new(usage2, UsageState.Ok, await FetchPlanAsync(r2.Access));
            return unauthorized2 ? UsageResult.Unauthorized : UsageResult.Unavailable with { RetryAfter = wait2 };
        }
        catch { return UsageResult.Unavailable; }
    }

    /// <summary>usage 엔드포인트 호출. (결과, 인증실패여부, 429 면 기다릴 시간). 인증실패면 토큰 갱신이 필요하다는 신호.</summary>
    private static async Task<(SessionUsage? Usage, bool Unauthorized, TimeSpan? Wait)> FetchUsageAsync(string token)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, UsageUrl);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            AddCliHeaders(req);

            using var resp = await Http.SendAsync(req);
            // 401 만 "이 토큰은 못 쓴다"로 본다. 403 은 WAF 차단·권한 없음 등일 수 있어 재로그인 신호가 아니다.
            if (resp.StatusCode is HttpStatusCode.Unauthorized) return (null, true, null);
            if (resp.StatusCode is HttpStatusCode.TooManyRequests) return (null, false, WaitAfterTooMany(resp.Headers.RetryAfter, DateTimeOffset.UtcNow));
            if (!resp.IsSuccessStatusCode) return (null, false, null);

            return (Parse(await resp.Content.ReadAsStringAsync()), false, null);
        }
        catch { return (null, false, null); }
    }

    /// <summary>oauth/profile 에서 지금의 플랜을 읽는다. 실패하면 null(사용량 표시에는 영향 없음).</summary>
    private static async Task<PlanInfo?> FetchPlanAsync(string token)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, ProfileUrl);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            AddCliHeaders(req);
            using var resp = await Http.SendAsync(req);
            if (!resp.IsSuccessStatusCode) return null;

            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            if (!doc.RootElement.TryGetProperty("organization", out var org) || org.ValueKind != JsonValueKind.Object) return null;
            string? Str(string name) => org.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            return new PlanInfo(Str("organization_type"), Str("rate_limit_tier"), Str("plan_display_name"));
        }
        catch { return null; }
    }

    /// <summary>
    /// usage 응답을 해석한다. <c>five_hour</c> 가 null 이어도(세션 제한이 없는 플랜) 주간 창이 있으면 유효한 결과다.
    /// 두 창이 모두 없으면 null(무료 플랜 등 — 사용량 정보 없음).
    /// </summary>
    private static SessionUsage? Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;

            var session = ReadWindow(root, "five_hour");
            var weekly = ReadWindow(root, "seven_day");
            if (session is null && weekly is null) return null;

            return new SessionUsage(session, weekly, ReadScopedLimits(root)) { AsOf = DateTimeOffset.Now };
        }
        catch { return null; }
    }

    /// <summary>창 객체(five_hour/seven_day)를 읽는다. 없거나 null 이면 null.</summary>
    private static UsageWindow? ReadWindow(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var win) || win.ValueKind != JsonValueKind.Object) return null;

        double util = win.TryGetProperty("utilization", out var u) && u.ValueKind == JsonValueKind.Number ? u.GetDouble() : 0;
        return new UsageWindow(Math.Clamp(100 - util, 0, 100), ReadTime(win, "resets_at"));
    }

    /// <summary>
    /// <c>limits[]</c> 중 범위(scope)가 있는 항목 — 모델별 주간 한도 등 — 을 읽는다.
    /// 전체 창(five_hour/seven_day)과 중복되는 scope 없는 항목은 건너뛴다.
    /// </summary>
    private static IReadOnlyList<ScopedLimit> ReadScopedLimits(JsonElement root)
    {
        if (!root.TryGetProperty("limits", out var limits) || limits.ValueKind != JsonValueKind.Array) return [];

        List<ScopedLimit> list = [];
        foreach (var l in limits.EnumerateArray())
        {
            if (!l.TryGetProperty("scope", out var scope) || scope.ValueKind != JsonValueKind.Object) continue;

            string? label = scope.TryGetProperty("model", out var model) && model.ValueKind == JsonValueKind.Object
                && model.TryGetProperty("display_name", out var dn) ? dn.GetString() : null;
            bool isModel = label is not null;
            label ??= scope.TryGetProperty("surface", out var surface) ? surface.GetString() : null;
            if (string.IsNullOrWhiteSpace(label)) continue;

            double percent = l.TryGetProperty("percent", out var p) && p.ValueKind == JsonValueKind.Number ? p.GetDouble() : 0;
            string severity = l.TryGetProperty("severity", out var s) ? s.GetString() ?? "normal" : "normal";
            list.Add(new ScopedLimit(label, Math.Clamp(100 - percent, 0, 100), ReadTime(l, "resets_at"), severity) { IsModel = isModel });
        }
        return list;
    }

    private static DateTimeOffset? ReadTime(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var r) && r.ValueKind == JsonValueKind.String
            && DateTimeOffset.TryParse(r.GetString(), out var dt) ? dt : null;

    private sealed record RefreshedTokens(string Access, string Refresh, long ExpiresAtMs);

    /// <summary>
    /// 리프레시 토큰으로 액세스 토큰을 재발급한다.
    /// 반환: (토큰, 거부됨). 거부됨 = 리프레시 토큰이 폐기/만료 → 재로그인 필요.
    /// 네트워크 오류·5xx·429 는 거부가 아니라 일시적 실패로 본다.
    /// </summary>
    private static async Task<(RefreshedTokens? Tokens, bool Rejected)> TryRefreshAsync(string refreshToken)
    {
        try
        {
            string body = new JsonObject
            {
                ["grant_type"] = "refresh_token",
                ["refresh_token"] = refreshToken,
                ["client_id"] = ClientId,
            }.ToJsonString();

            HttpResponseMessage? resp = null;
            foreach (string url in TokenUrls)
            {
                resp?.Dispose();
                using var req = new HttpRequestMessage(HttpMethod.Post, url)
                {
                    Content = new StringContent(body, Encoding.UTF8, "application/json"),
                };
                AddCliHeaders(req); // User-Agent 가 없으면 Cloudflare 가 1010(403)으로 막는다
                resp = await Http.SendAsync(req);
                // 404 = 이 주소는 이제 없다, 403 = 이 주소가 요청을 막는다 → 다음 주소(마지막 주소의 응답으로 판정)
                if (resp.StatusCode is not (HttpStatusCode.NotFound or HttpStatusCode.Forbidden)) break;
            }
            using var _ = resp;
            if (resp is null) return (null, false);
            if (!resp.IsSuccessStatusCode)
            {
                // 상태코드만으로 판단하지 않는다 — 404(엔드포인트 이전)·403(WAF)·5xx·429 를 "재로그인 필요"로
                // 오인하면 멀쩡한 계정이 만료로 보인다. 서버가 OAuth 거부를 명시했을 때만 거부로 본다.
                return (null, IsOAuthRejection(await resp.Content.ReadAsStringAsync()));
            }

            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            var root = doc.RootElement;

            string? access = root.TryGetProperty("access_token", out var a) ? a.GetString() : null;
            if (string.IsNullOrEmpty(access)) return (null, false);

            // refresh_token 은 회전될 수 있다(없으면 기존 것 유지).
            string refresh = root.TryGetProperty("refresh_token", out var rt) && rt.GetString() is { Length: > 0 } s
                ? s : refreshToken;

            long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            long expiresAtMs = root.TryGetProperty("expires_in", out var ei) && ei.ValueKind == JsonValueKind.Number
                ? nowMs + (ei.GetInt64() * 1000)
                : nowMs + 3600_000;

            return (new RefreshedTokens(access, refresh, expiresAtMs), false);
        }
        catch { return (null, false); }
    }

    /// <summary>claude CLI 와 동일한 헤더. User-Agent 가 없으면 Cloudflare 가 요청을 막는다(오류 1010).</summary>
    private static void AddCliHeaders(HttpRequestMessage req)
    {
        req.Headers.TryAddWithoutValidation("anthropic-beta", BetaHeader);
        req.Headers.UserAgent.ParseAdd("claude-cli/2.0.0 (external, cli)");
        req.Headers.Accept.ParseAdd("application/json");
    }

    /// <summary>
    /// 응답 본문이 "이 자격증명은 더 이상 유효하지 않다"는 OAuth 거부인지 판정한다
    /// (invalid_grant = 리프레시 토큰 만료/폐기). 그 외의 오류는 일시적/인프라 문제로 본다.
    /// </summary>
    private static bool IsOAuthRejection(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;
            if (!doc.RootElement.TryGetProperty("error", out var e)) return false;

            string? code = e.ValueKind switch
            {
                JsonValueKind.String => e.GetString(),
                JsonValueKind.Object => e.TryGetProperty("type", out var t) ? t.GetString() : null,
                _ => null,
            };
            return code is "invalid_grant" or "invalid_client" or "unauthorized_client" or "invalid_token";
        }
        catch { return false; }
    }

    // 토큰을 읽는다. 다른 프로그램이 파일을 쥐고 있거나 쓰는 중이라 읽을 수 없으면 null — "토큰이 없다"(다시 로그인)와 다르다.
    private static (string? Token, string? Refresh, DateTimeOffset? ExpiresAt)? ReadTokens(string path)
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            if (attempt > 0) Thread.Sleep(60);
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("claudeAiOauth", out var o) || o.ValueKind != JsonValueKind.Object)
                    return (null, null, null);

                DateTimeOffset? exp = o.TryGetProperty("expiresAt", out var e) && e.ValueKind == JsonValueKind.Number && e.TryGetInt64(out long ms)
                    ? DateTimeOffset.FromUnixTimeMilliseconds(ms) : null;
                return (Text(o, "accessToken"), Text(o, "refreshToken"), exp);
            }
            catch (JsonException) when (attempt == 2) { return (null, null, null); } // 쓰는 중이 아니라 깨진 파일이다 — 다시 로그인해야 한다
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { /* 다시 */ }
        }
        return null;

        static string? Text(JsonElement o, string name) => o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;
    }
}
