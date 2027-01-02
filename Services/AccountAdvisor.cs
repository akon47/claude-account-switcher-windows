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

    /// <summary>스스로 바꿀 때는 이 안에 확인한 값만 믿는다. 오래된 값으로 바꾸면 그사이 다 쓴 계정일 수 있다.</summary>
    public static readonly TimeSpan FreshFor = TimeSpan.FromMinutes(15);

    /// <summary>
    /// 기본 계정(<paramref name="active"/>)의 한도가 바닥났을 때 대신 기본으로 삼을 계정. 기본 계정이 구독 계정이 아니거나, 아직 여유가 있거나,
    /// 넉넉히 남은 다른 계정이 없으면 null. <paramref name="usage"/> 는 방금 본 기본 계정의 한도다.
    /// </summary>
    /// <param name="model">기본 계정의 claude 가 쓰는 모델(<see cref="ClaudeModel"/>). 그 모델의 주간 한도도 함께 본다.</param>
    /// <param name="freshOnly">얼마 안에 확인한 계정만 고를지(<see cref="FreshFor"/>). false 는 "다시 확인해 볼 만한 계정이 있는지" 볼 때만.</param>
    public static Profile? SwitchTarget(Profile active, SessionUsage usage, IEnumerable<Profile> profiles, DateTimeOffset now, string? model = null, bool freshOnly = true)
    {
        if (active.IsApiKey || Headroom(usage, now, model) > SwitchAtPercent) return null;
        var candidates = freshOnly ? profiles.Where(p => p.LastUsage is { } u && IsFresh(u, now)) : profiles;
        return Best(candidates, now, active.Id, _ => model) is { LastUsage: { } other } best && Headroom(other, now, model) >= SwitchRoomPercent ? best : null;
    }

    // 언제 확인했는지 모르거나 앞날의 값(시계가 뒤로 갔다)이면 믿지 않는다.
    private static bool IsFresh(SessionUsage usage, DateTimeOffset now) => now - usage.AsOf is { } age && age >= TimeSpan.Zero && age <= FreshFor;

    /// <summary>실제로 더 쓸 수 있는 양: 5시간 한도와 주간 한도 중 먼저 바닥나는 쪽. 초기화 시각이 지난 한도는 가득 찬 것으로 본다.
    /// <paramref name="model"/> 을 알면 그 모델의 주간 한도까지 본다(다른 모델의 한도는 상관없다).</summary>
    public static double Headroom(SessionUsage usage, DateTimeOffset now, string? model = null) =>
        usage.Scoped.Where(s => s.IsModel && ClaudeModel.Uses(model, s.Label)).Select(s => Left(s, now))
            .Append(Left(usage.Session, now)).Append(Left(usage.Weekly, now)).Min();

    /// <summary>
    /// 구독 계정 중 가장 여유 있는 계정. 다시 로그인해야 하거나, 남은 양을 모르거나, 다 쓴 계정은 후보가 아니다. 없으면 null.
    /// 비슷하면(5%p 이내) 주간 한도가 더 많이 남은 쪽. 어느 모델을 쓰는지 모르는 계정은, 다 쓴 모델이 있으면 모든 모델을 쓸 수 있는
    /// 넉넉한 계정보다 뒤에 둔다.
    /// </summary>
    /// <param name="modelOf">그 계정으로 열면 쓰게 될 모델. 모르면 null 을 돌려준다.</param>
    public static Profile? Best(IEnumerable<Profile> profiles, DateTimeOffset now, string? exceptId = null, Func<Profile, string?>? modelOf = null) => profiles
        .Where(p => p is { IsApiKey: false, NeedsRelogin: false, LastUsage: not null } && p.Id != exceptId)
        .Select(p => (Profile: p, Usage: p.LastUsage!, Model: modelOf?.Invoke(p)))
        .Select(x => (x.Profile, Room: Headroom(x.Usage, now, x.Model), Weekly: Left(x.Usage.Weekly, now),
            AnyModel: ClaudeModel.IsKnown(x.Model) || !x.Usage.Scoped.Any(s => s.IsModel && Left(s, now) <= 0)))
        .Where(x => x.Room > 0)
        .OrderByDescending(x => x.AnyModel && x.Room >= SwitchRoomPercent)
        .ThenByDescending(x => Math.Round(x.Room / 5))
        .ThenByDescending(x => x.Weekly)
        .Select(x => x.Profile)
        .FirstOrDefault();

    private static double Left(UsageWindow? window, DateTimeOffset now) =>
        window is null || window.ResetsAt <= now ? 100 : window.RemainingPercent;

    private static double Left(ScopedLimit limit, DateTimeOffset now) => limit.ResetsAt <= now ? 100 : limit.RemainingPercent;
}
