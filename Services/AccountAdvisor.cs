using ClaudeAccountSwitcher.Models;

namespace ClaudeAccountSwitcher.Services;

/// <summary>
/// 남은 한도로 "지금 쓰기 가장 여유 있는 계정"을 고른다. 추천일 뿐이다 — 앱이 스스로 계정을 바꾸는 것은 사용자가 설정에서 켰을 때
/// (<see cref="SwitchTarget"/>)뿐이다.
/// </summary>
public static class AccountAdvisor
{
    /// <summary>기본 계정의 남은 한도가 이 아래면(%) 바닥난 것으로 보고 바꿀 계정을 찾는다.</summary>
    public const double SwitchAtPercent = 3;

    /// <summary>바꿀 계정은 적어도 이만큼(%) 남아 있어야 한다 — 비슷하게 바닥난 계정으로 바꿔 봐야 곧 또 바꿔야 한다(둘 사이를 오가지 않게).</summary>
    public const double SwitchRoomPercent = 20;

    /// <summary>
    /// 기본 계정(<paramref name="active"/>)의 한도가 바닥났을 때 대신 기본으로 삼을 계정. 기본 계정이 구독 계정이 아니거나, 아직 여유가 있거나,
    /// 넉넉히 남은 다른 계정이 없으면 null. <paramref name="usage"/> 는 방금 본 기본 계정의 한도다.
    /// </summary>
    public static Profile? SwitchTarget(Profile active, SessionUsage usage, IEnumerable<Profile> profiles, DateTimeOffset now)
    {
        if (active.IsApiKey || Headroom(usage, now) > SwitchAtPercent) return null;
        return Best(profiles, now, active.Id) is { LastUsage: { } other } best && Headroom(other, now) >= SwitchRoomPercent ? best : null;
    }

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
