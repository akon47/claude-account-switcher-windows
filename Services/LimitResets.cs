using System.Globalization;
using System.IO;
using System.Text.Json;

namespace ClaudeAccountSwitcher.Services;

/// <summary>
/// 이 계정에 남은 초기화권(한도를 바로 다시 채우는 것 — 대화에서 <c>/limit-reset</c> 으로 쓴다)의 수와, 가장 먼저 끝나는 날.
/// <para>서버는 Claude Code 에만 이것을 알려 준다. 앱이 Claude Code 인 척 묻지 않고, claude 가 제 설정 파일(<c>.claude.json</c> 의
/// <c>cachedUsageUtilization</c>)에 적어 둔 것만 읽는다 — 그래서 그 계정으로 claude 를 쓴 적이 있어야 보인다. 보이기만 하고 쓰지는 않는다.</para>
/// </summary>
public sealed record LimitResets(int Left, DateTimeOffset? EndsAt)
{
    // 이보다 오래된 기록은 그 사이에 썼거나 사라졌을 수 있다.
    private static readonly TimeSpan TrustFor = TimeSpan.FromDays(7);

    /// <summary>자격증명 사본들 옆의 설정 파일 가운데 가장 나중에 받은 기록에서 읽는다. 없거나, 다른 계정의 것이거나, 오래됐으면 null.</summary>
    public static LimitResets? Read(IEnumerable<string> credentialsPaths, DateTimeOffset now)
    {
        (DateTimeOffset At, LimitResets? Resets)? latest = null;
        foreach (string path in credentialsPaths)
        {
            if (ReadOne(path, now) is { } found && (latest is null || found.At > latest.Value.At)) latest = found;
        }
        return latest?.Resets;
    }

    private static (DateTimeOffset At, LimitResets? Resets)? ReadOne(string credentialsPath, DateTimeOffset now)
    {
        string config = string.Equals(credentialsPath, AppPaths.ClaudeCredentials, StringComparison.OrdinalIgnoreCase)
            ? ClaudeConfig.HomeConfigPath
            : Path.Combine(Path.GetDirectoryName(credentialsPath) ?? "", ".claude.json");
        try
        {
            if (!File.Exists(config)) return null;
            using FileStream stream = SharedFile.Open(config);
            using var doc = JsonDocument.Parse(stream);
            if (Object(doc.RootElement, "oauthAccount") is not { } account || Object(doc.RootElement, "cachedUsageUtilization") is not { } cached) return null;
            if (Text(account, "accountUuid") is not { } owner || Text(cached, "accountUuid") != owner) return null;
            // 로그인 파일의 계정과도 맞아야 한다(다른 계정으로 로그인한 직후에는 설정 파일이 아직 앞 계정의 것일 수 있다).
            if (CredentialsSync.AccountOf(credentialsPath) is { } login && login != $"{owner}/{Text(account, "organizationUuid")}") return null;
            if (Number(cached, "fetchedAtMs") is not (> 0 and < 253_402_300_799_000 and var ms)) return null;
            var at = DateTimeOffset.FromUnixTimeMilliseconds((long)ms);
            if (at > now.AddMinutes(5) || now - at > TrustFor) return null;
            return (at, Object(cached, "utilization") is { } usage && Object(usage, "cedar_ember") is { } grants ? Count(grants, now) : null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { return null; }
    }

    private static LimitResets? Count(JsonElement source, DateTimeOffset now)
    {
        if (Is(source, "eligible", JsonValueKind.False) || !source.TryGetProperty("grants", out var grants) || grants.ValueKind != JsonValueKind.Array) return null;
        int left = 0;
        DateTimeOffset? first = null;
        foreach (var grant in grants.EnumerateArray())
        {
            if (grant.ValueKind != JsonValueKind.Object || Is(grant, "paused", JsonValueKind.True)) continue;
            if (Number(grant, "resets_left") is not (>= 1 and <= 1000 and var some)) continue;
            DateTimeOffset? ends = Text(grant, "ends_at") is { } s && DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var e) ? e : null;
            if (ends <= now) continue;
            left += (int)some;
            if (ends is not null && (first is null || ends < first)) first = ends;
        }
        return left > 0 ? new(left, first) : null;
    }

    private static bool Is(JsonElement o, string name, JsonValueKind kind) => o.TryGetProperty(name, out var v) && v.ValueKind == kind;

    private static JsonElement? Object(JsonElement o, string name) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Object ? v : null;

    private static string? Text(JsonElement o, string name) => o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static double? Number(JsonElement o, string name) =>
        o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out double d) ? d : null;
}
