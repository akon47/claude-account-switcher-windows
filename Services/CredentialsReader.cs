using System.IO;
using System.Text.Json;

namespace ClaudeAccountSwitcher.Services;

/// <summary>
/// .credentials.json 의 표시용 메타데이터. <see cref="LoginExpiresAt"/> 은 로그인 자체가 끝나는 시각(refreshTokenExpiresAt) —
/// Claude Code 를 계속 써도 늘어나지 않으므로, 그 전에 다시 로그인해야 한다(구버전 로그인 파일엔 없다).
/// </summary>
/// <remarks><see cref="AccessExpiresAt"/> 은 액세스 토큰이 끝나는 시각(expiresAt) — 토큰을 갱신할 때마다 뒤로 밀리므로, 같은 계정의 두 사본 중
/// 어느 쪽이 더 나중에 갱신됐는지를 이 값으로 가린다.</remarks>
public sealed record CredentialsMeta(string? SubscriptionType, string? RateLimitTier, DateTime? LoginExpiresAt = null, DateTimeOffset? AccessExpiresAt = null);

/// <summary>.credentials.json 에서 표시용 메타데이터만 읽는다(토큰 값은 다루지 않음).</summary>
public static class CredentialsReader
{
    public static CredentialsMeta? Read(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (!doc.RootElement.TryGetProperty("claudeAiOauth", out var o) || o.ValueKind != JsonValueKind.Object)
                return null;

            return new CredentialsMeta(
                o.TryGetProperty("subscriptionType", out var s) ? s.GetString() : null,
                o.TryGetProperty("rateLimitTier", out var t) ? t.GetString() : null,
                o.TryGetProperty("refreshTokenExpiresAt", out var r) && r.ValueKind == JsonValueKind.Number && r.TryGetInt64(out long ms)
                    ? DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime : null,
                o.TryGetProperty("expiresAt", out var a) && a.ValueKind == JsonValueKind.Number && a.TryGetInt64(out long access)
                    ? DateTimeOffset.FromUnixTimeMilliseconds(access) : null);
        }
        catch { return null; }
    }

    /// <summary>
    /// 같은 계정의 두 사본 중 <paramref name="candidate"/> 가 <paramref name="current"/> 보다 나중에 갱신됐는지. 읽을 수 없는 후보는 새것이 아니고,
    /// 지금 것이 없거나 읽을 수 없으면 후보가 새것이다.
    /// </summary>
    public static bool IsNewer(string candidate, string current)
    {
        if (Read(candidate) is not { } a) return false;
        if (Read(current) is not { } b) return true;
        // 끝나는 시각이 같거나 둘 다 없으면 나중에 쓰인 파일이 새것이다.
        int order = Nullable.Compare(a.AccessExpiresAt, b.AccessExpiresAt);
        return order != 0 ? order > 0 : File.GetLastWriteTimeUtc(candidate) > File.GetLastWriteTimeUtc(current);
    }
}
