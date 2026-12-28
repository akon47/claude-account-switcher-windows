using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ClaudeAccountSwitcher.Services;

/// <summary>oauthAccount 에서 뽑은 계정 식별 정보. Raw 는 전환 시 ~/.claude.json 에 그대로 써넣을 원본 JSON.</summary>
/// <remarks>
/// <see cref="OrganizationType"/>(claude_pro / claude_max …)·<see cref="OrganizationRateLimitTier"/> 는 claude 가 서버에서 주기적으로
/// 다시 받아 두는 값이라(<see cref="FetchedAt"/>), 로그인 때 굳은 자격증명의 subscriptionType 보다 최신이다.
/// </remarks>
public sealed record OAuthAccountInfo(string Raw, string? Email, string? DisplayName, string? OrganizationName, string? PlanDisplayName,
    string? OrganizationType = null, string? OrganizationRateLimitTier = null, DateTime? FetchedAt = null);

/// <summary>
/// Claude Code 의 계정 정보(oauthAccount)를 다룬다.
/// - 기본 전역 설정은 ~/.claude.json
/// - CLAUDE_CONFIG_DIR 을 쓰면 그 폴더 안의 .claude.json
/// oauthAccount 에는 emailAddress / displayName / organizationName / planDisplayName 등 계정 식별 정보가 들어있다.
/// </summary>
public static class ClaudeConfig
{
    /// <summary>plain `claude` 가 사용하는 전역 설정 파일(~/.claude.json).</summary>
    public static string HomeConfigPath => Path.Combine(AppPaths.UserHome, ".claude.json");

    /// <summary>.claude.json(루트에 oauthAccount 키) 에서 계정 정보 추출.</summary>
    public static OAuthAccountInfo? FromClaudeJson(string claudeJsonPath)
    {
        try
        {
            if (!File.Exists(claudeJsonPath)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(claudeJsonPath));
            return doc.RootElement.TryGetProperty("oauthAccount", out var oa) && oa.ValueKind == JsonValueKind.Object
                ? Extract(oa) : null;
        }
        catch { return null; }
    }

    /// <summary>oauthAccount 객체만 담긴 파일(우리가 저장한 oauthAccount.json)에서 추출.</summary>
    public static OAuthAccountInfo? FromObjectFile(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            return doc.RootElement.ValueKind == JsonValueKind.Object ? Extract(doc.RootElement) : null;
        }
        catch { return null; }
    }

    private static OAuthAccountInfo Extract(JsonElement oa) => new(
        oa.GetRawText(),
        Str(oa, "emailAddress"),
        Str(oa, "displayName"),
        Str(oa, "organizationName"),
        Str(oa, "planDisplayName"),
        Str(oa, "organizationType"),
        Str(oa, "organizationRateLimitTier"),
        oa.TryGetProperty("profileFetchedAt", out var f) && f.ValueKind == JsonValueKind.Number && f.TryGetInt64(out long ms)
            ? DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime : null);

    private static string? Str(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary>
    /// 주어진 .claude.json 에서 oauthAccount 키만 제거한다(제거 전 백업). 나머지 상태(온보딩·폴더 신뢰 등)는 보존.
    /// 다시 로그인 준비용 — oauthAccount 가 남아 있으면 claude 가 "이미 로그인된 계정"으로 보고
    /// 로그인 화면 없이 REPL 로 들어가 버린다(첫 대화에서야 인증 오류가 난다).
    /// </summary>
    public static void RemoveOAuthAccount(string claudeJsonPath)
    {
        try
        {
            if (!File.Exists(claudeJsonPath)) return;

            string text = File.ReadAllText(claudeJsonPath);
            if (JsonNode.Parse(text) is not JsonObject root || !root.ContainsKey("oauthAccount")) return;

            Backup(claudeJsonPath, "claude.json-relogin");
            root.Remove("oauthAccount");
            SavePreservingStyle(claudeJsonPath, root, text);
        }
        catch { /* best effort — 실패해도 로그인 실행 자체는 진행한다 */ }
    }

    /// <summary>~/.claude.json 의 oauthAccount 를 주어진 JSON 객체로 교체한다(교체 전 백업).</summary>
    public static void PatchHomeOAuthAccount(string rawOAuthAccountJson) => PatchOAuthAccount(HomeConfigPath, rawOAuthAccountJson);

    /// <summary>주어진 .claude.json 의 oauthAccount 를 주어진 JSON 객체로 교체한다(교체 전 백업). 파일이 없으면 아무것도 하지 않는다.</summary>
    public static void PatchOAuthAccount(string path, string rawOAuthAccountJson)
    {
        if (!File.Exists(path)) return;

        string text = File.ReadAllText(path);
        Backup(path, "claude.json");

        if (JsonNode.Parse(text)?.AsObject() is not { } root) return;
        root["oauthAccount"] = JsonNode.Parse(rawOAuthAccountJson);
        SavePreservingStyle(path, root, text);
    }

    /// <summary>
    /// 이 설정 폴더에서 주어진 API 키를 "쓰기로 한 키"로 올려 둔다(<c>customApiKeyResponses.approved</c>, 키의 끝 20자).
    /// 대화형 claude 는 처음 보는 ANTHROPIC_API_KEY 를 "Do you want to use this API key?"(기본 선택이 "No")로 되묻고,
    /// 거절하면 구독 로그인 화면으로 넘어간다 — 앱에서 이미 고른 키라 그 질문이 뜨지 않게 한다. 파일이 없으면 이 값만 든
    /// 파일을 만든다(claude 가 나머지를 채운다 — 확인함). 읽을 수 없는 파일은 건드리지 않는다.
    /// </summary>
    public static void ApproveApiKey(string claudeJsonPath, string apiKey)
    {
        try
        {
            string tail = apiKey.Length > 20 ? apiKey[^20..] : apiKey;
            bool exists = File.Exists(claudeJsonPath);
            string text = exists ? File.ReadAllText(claudeJsonPath) : "";
            if ((exists ? JsonNode.Parse(text) : new JsonObject()) is not JsonObject root) return;

            if (root["customApiKeyResponses"] is not JsonObject responses)
            {
                responses = new JsonObject();
                root["customApiKeyResponses"] = responses;
            }
            if (responses["approved"] is not JsonArray approved)
            {
                approved = new JsonArray();
                responses["approved"] = approved;
            }
            if (responses["rejected"] is not JsonArray rejected)
            {
                rejected = new JsonArray();
                responses["rejected"] = rejected;
            }

            bool approvedAlready = approved.Any(IsTail);
            bool wasRejected = false;
            for (int i = rejected.Count - 1; i >= 0; i--)
            {
                if (!IsTail(rejected[i])) continue;
                rejected.RemoveAt(i);
                wasRejected = true;
            }
            if (approvedAlready && !wasRejected) return; // 이미 승인돼 있다 — 쓰지 않는다

            if (!approvedAlready) approved.Add(tail);
            if (Path.GetDirectoryName(claudeJsonPath) is { Length: > 0 } dir) Directory.CreateDirectory(dir);
            SavePreservingStyle(claudeJsonPath, root, text);

            bool IsTail(JsonNode? node) => node is JsonValue v && v.TryGetValue(out string? s) && s == tail;
        }
        catch { /* best effort — 못 올려도 claude 가 한 번 묻는 것으로 끝난다 */ }
    }

    /// <summary>
    /// .claude.json 을 읽어 <paramref name="mutate"/> 로 고치고, 바뀌었다고 하면(true) 임시 파일에 적어 바꿔 끼운다. 파일이 없으면 빈 객체에서 시작한다.
    /// 읽고 쓰는 데 문제가 없었으면(바뀐 것이 없어도) true, 읽을 수 없는 파일이면 건드리지 않고 false.
    /// claude 와 같은 잠금을 쥐고 하므로 돌고 있는 claude 가 있어도 된다(<see cref="ClaudeConfigLock"/>). 잠금을 못 쥐어도 false.
    /// </summary>
    public static bool Update(string path, Func<JsonObject, bool> mutate)
    {
        try
        {
            if (Path.GetDirectoryName(path) is { Length: > 0 } dir) Directory.CreateDirectory(dir);
            using var hold = ClaudeConfigLock.TryAcquire(path);
            if (hold is null) return false;
            bool exists = File.Exists(path);
            string text = exists ? File.ReadAllText(path) : "";
            if ((exists ? JsonNode.Parse(text) : new JsonObject()) is not JsonObject root) return false;
            if (!mutate(root)) return true;
            SavePreservingStyle(path, root, text);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return false; }
    }

    private static void Backup(string path, string prefix)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.BackupsDir);
            File.Copy(path, Path.Combine(AppPaths.BackupsDir, $"{prefix}-{DateTime.Now:yyyyMMdd-HHmmss}.bak"), overwrite: true);
            // 계정을 바꿀 때마다 하나씩 생긴다 — 새것 스무 개만 둔다(이름의 날짜 자리를 맞춰 다른 머리말의 백업과 섞이지 않게).
            SafeFile.Prune(AppPaths.BackupsDir, $"{prefix}-????????-??????.bak", BackupsToKeep);
        }
        catch { /* best effort */ }
    }

    private const int BackupsToKeep = 20;

    /// <summary>원본이 들여쓰기 형식이면 최대한 유지해서 저장한다(임시 파일에 적어 바꿔 끼운다 — 반쯤 적힌 파일이 남지 않게).</summary>
    private static void SavePreservingStyle(string path, JsonObject root, string original)
    {
        bool indented = original.Contains("\n  \"") || original.Contains("\n    \"");
        SafeFile.WriteAllText(path, root.ToJsonString(new JsonSerializerOptions { WriteIndented = indented }));
    }
}
