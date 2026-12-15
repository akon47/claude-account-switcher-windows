using System.IO;
using System.Text.Json;

namespace ClaudeAccountSwitcher.Services;

/// <summary>
/// .credentials.json 의 표시용 메타데이터. <see cref="LoginExpiresAt"/> 은 로그인 자체가 끝나는 시각(refreshTokenExpiresAt) —
/// Claude Code 를 계속 써도 늘어나지 않으므로, 그 전에 다시 로그인해야 한다(구버전 로그인 파일엔 없다).
/// </summary>
public sealed record CredentialsMeta(string? SubscriptionType, string? RateLimitTier, DateTime? LoginExpiresAt = null);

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
                    ? DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime : null);
        }
        catch { return null; }
    }
}
