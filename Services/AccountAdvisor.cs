using ClaudeAccountSwitcher.Models;

namespace ClaudeAccountSwitcher.Services;

/// <summary>남은 한도로 "지금 쓰기 가장 여유 있는 계정"을 고른다. 추천일 뿐, 앱이 스스로 계정을 바꾸지는 않는다.</summary>
public static class AccountAdvisor
{
    /// <summary>실제로 더 쓸 수 있는 양: 5시간 한도와 주간 한도 중 먼저 바닥나는 쪽. 초기화 시각이 지난 한도는 가득 찬 것으로 본다.</summary>
    public static double Headroom(SessionUsage usage, DateTimeOffset now) =>
        Math.Min(Left(usage.Session, now), Left(usage.Weekly, now));

    /// <summary>
    /// 구독 계정 중 가장 여유 있는 계정. 다시 로그인해야 하거나, 남은 양을 모르거나, 다 쓴 계정은 후보가 아니다. 없으면 null.
    /// 비슷하면(5%p 이내) 주간 한도가 더 많이 남은 쪽.
    /// </summary>
    public static Profile? Best(IEnumerable<Profile> profiles, DateTimeOffset now, string? exceptId = null) => profiles
        .Where(p => p is { IsApiKey: false, NeedsRelogin: false, LastUsage: not null } && p.Id != exceptId)
        .Select(p => (Profile: p, Room: Headroom(p.LastUsage!, now), Weekly: Left(p.LastUsage!.Weekly, now)))
        .Where(x => x.Room > 0)
        .OrderByDescending(x => Math.Round(x.Room / 5))
        .ThenByDescending(x => x.Weekly)
        .Select(x => x.Profile)
        .FirstOrDefault();

    private static double Left(UsageWindow? window, DateTimeOffset now) =>
        window is null || window.ResetsAt <= now ? 100 : window.RemainingPercent;
}
