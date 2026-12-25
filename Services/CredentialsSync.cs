using System.Collections.Concurrent;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ClaudeAccountSwitcher.Services;

/// <summary>
/// 같은 로그인의 사본들을 맞춘다. 기본 계정의 로그인은 두 곳에 있다 — <c>~/.claude</c>(평범한 <c>claude</c> · IDE 확장이 쓴다)와 계정 폴더
/// (앱의 탭·새 창이 쓴다). 로그인의 갱신 토큰은 <b>한 번 쓰면 새것으로 바뀌어서</b>, 한쪽에서 갱신하면 다른 쪽 사본은 죽은 토큰을 쥐게 된다:
/// 탭만 쓰는 동안 <c>~/.claude</c> 가 죽어 평범한 <c>claude</c> 가 로그인을 다시 묻거나, 앱이 <c>~/.claude</c> 쪽을 갱신해 열려 있는 탭의 로그인이 풀린다.
/// <list type="bullet">
/// <item><see cref="Sync"/>: 더 나중에 갱신된 사본의 로그인을 뒤처진 사본에 옮긴다(같은 계정일 때만 — <c>accountUuid</c> 로 확인한다).</item>
/// <item><see cref="StoreRefreshed"/>: 앱이 갱신해 받은 새 토큰을, 옛 토큰을 쥐고 있던 사본 모두에 적는다.</item>
/// <item><see cref="SharedWithLiveClaude"/>: 그 토큰을 쓰는 claude 가 어느 사본에서든 돌고 있으면 갱신은 claude 에 맡긴다.</item>
/// </list>
/// 로그인 말고 그 파일에 든 다른 것(MCP 서버의 로그인 등)은 건드리지 않는다.
/// </summary>
public static class CredentialsSync
{
    private const string Section = "claudeAiOauth";

    /// <summary>claude 가 갱신하는 동안 설정 폴더에 두는 잠금. 이보다 오래된 것은 죽은 프로세스가 남긴 것으로 본다.</summary>
    private const string RefreshLock = ".oauth_refresh.lock";

    private static readonly TimeSpan StaleLock = TimeSpan.FromMinutes(2);
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    // 갱신은 됐는데 파일에 적지 못한 새 토큰(파일이 잠겨 있었다). 옛 토큰은 이미 죽었으므로 버리면 그 계정은 다시 로그인해야 한다 —
    // 쥐고 있다가 다음에 그 파일을 볼 때 다시 적는다.
    private static readonly ConcurrentDictionary<string, Refreshed> Unsaved = new(StringComparer.OrdinalIgnoreCase);

    private sealed record Refreshed(string Replaces, string Access, string Refresh, long ExpiresAtMs);

    private sealed record Copy(string Path, JsonObject Root, JsonObject Login, string? Account, string? Refresh, long ExpiresAtMs);

    /// <summary>
    /// 사본들 가운데 가장 나중에 갱신된 로그인(액세스 토큰이 끝나는 시각이 가장 늦은 것)을 같은 계정의 뒤처진 사본에 옮긴다.
    /// 어느 계정의 것인지 모르는 사본(예전 로그인 파일에는 <c>accountUuid</c> 가 없다)과 조직이 다른 사본은 건드리지 않는다.
    /// </summary>
    public static void Sync(IReadOnlyList<string> paths)
    {
        if (paths.Count < 2 || AppPaths.IsReadOnly) return;
        try
        {
            var copies = paths.Select(Read).OfType<Copy>().Where(c => c.Account is not null && c.ExpiresAtMs > 0).ToList();
            if (copies.Count < 2) return;
            var newest = copies.MaxBy(c => c.ExpiresAtMs)!;
            foreach (var copy in copies)
            {
                if (copy.ExpiresAtMs >= newest.ExpiresAtMs || copy.Account != newest.Account || IsRefreshing(copy.Path)) continue;
                copy.Root[Section] = newest.Login.DeepClone();
                Write(copy.Path, copy.Root);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { /* 다음에 다시 */ }
    }

    /// <summary>
    /// 앱이 <paramref name="replaces"/>(옛 갱신 토큰)로 갱신해 받은 새 토큰을 적는다 — 그 옛 토큰을 쥐고 있는 사본 모두에, 토큰 세 값만.
    /// 그 사이 다른 로그인으로 바뀐 파일(다시 로그인 · claude 가 먼저 갱신)은 덮지 않는다. <paramref name="path"/> 에 적지 못하면 쥐고 있다가
    /// 다음에 다시 적는다(<see cref="FlushUnsaved"/>).
    /// </summary>
    public static void StoreRefreshed(string path, IReadOnlyList<string> siblings, string replaces, string access, string refresh, long expiresAtMs)
    {
        Refreshed tokens = new(replaces, access, refresh, expiresAtMs);
        if (!Apply(path, tokens)) Unsaved[path] = tokens;
        foreach (string sibling in siblings)
        {
            if (!SamePath(sibling, path)) Apply(sibling, tokens);
        }
    }

    /// <summary>적지 못해 쥐고 있던 새 토큰을 다시 적어 본다. 쥔 것이 없거나 적었으면 true — false 면 그 파일의 토큰은 이미 죽은 옛것이다.</summary>
    public static bool FlushUnsaved(string path)
    {
        if (!Unsaved.TryGetValue(path, out var tokens)) return true;
        if (!Apply(path, tokens)) return false;
        Unsaved.TryRemove(path, out _);
        return true;
    }

    /// <summary>
    /// 이 로그인을 쓰는 claude 가 돌고 있는지: 이 설정 폴더에서, 또는 <b>같은 갱신 토큰</b>을 쥔 다른 사본의 폴더에서. 그렇다면 앱이 갱신하면 안 된다 —
    /// 같은 토큰으로 양쪽이 갱신하면 한쪽이 거부되고, 앱이 먼저 하면 돌고 있는 claude 의 로그인이 풀린다.
    /// </summary>
    public static bool SharedWithLiveClaude(string path, string? refresh, IReadOnlyList<string> siblings)
    {
        if (IsLive(path)) return true;
        if (refresh is null) return false;
        return siblings.Any(s => !SamePath(s, path) && IsLive(s) && Read(s)?.Refresh == refresh);

        static bool IsLive(string credentials) => Path.GetDirectoryName(credentials) is { } dir && ClaudeSessions.LiveCount(dir) > 0;
    }

    // 토큰 세 값만 바꿔 적는다. 그 파일이 옛 토큰을 쥐고 있을 때만 — 적었거나 적을 필요가 없으면 true, 적지 못했으면 false.
    private static bool Apply(string path, Refreshed tokens)
    {
        try
        {
            if (Read(path) is not { } copy || copy.Refresh != tokens.Replaces) return true; // 그 사이 다른 로그인이 들어왔다 — 그것이 새것이다
            copy.Login["accessToken"] = tokens.Access;
            copy.Login["refreshToken"] = tokens.Refresh;
            copy.Login["expiresAt"] = tokens.ExpiresAtMs;
            return Write(path, copy.Root);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return false; }
    }

    private static Copy? Read(string path)
    {
        if (!File.Exists(path)) return null;
        if (JsonNode.Parse(File.ReadAllText(path)) is not JsonObject root || root[Section] is not JsonObject login) return null;
        long expires = login["expiresAt"] is JsonValue value && value.TryGetValue(out long ms) ? ms : 0;
        // 로그인은 계정과 조직에 묶인다: 같은 사람이 개인·팀 조직으로 따로 로그인한 사본은 서로 다른 로그인이다.
        string? account = Text(login, "accountUuid") is { } uuid ? $"{uuid}/{Text(login, "organizationUuid")}" : null;
        return new(path, root, login, account, Text(login, "refreshToken"), expires);

        static string? Text(JsonObject o, string name) => o[name] is JsonValue v && v.TryGetValue(out string? s) && s.Length > 0 ? s : null;
    }

    // 임시 파일에 적은 뒤 바꿔 끼운다(claude 와 같은 방식 — 읽는 쪽이 반쯤 적힌 파일을 보지 않는다). 다른 프로그램이 잠깐 쥐고 있으면
    // 몇 번 다시 해 보고, 바꿔 끼우기가 끝내 안 되면 제자리에 덮어쓴다.
    private static bool Write(string path, JsonObject root)
    {
        string text = root.ToJsonString(Indented);
        string temp = path + ".cas-tmp";
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                File.WriteAllText(temp, text);
                File.Replace(temp, path, null, ignoreMetadataErrors: true);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(40 * (attempt + 1));
            }
        }
        try
        {
            File.WriteAllText(path, text);
            File.Delete(temp);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private static bool IsRefreshing(string credentials)
    {
        if (Path.GetDirectoryName(credentials) is not { } dir) return false;
        string held = Path.Combine(dir, RefreshLock);
        DateTime? written = File.Exists(held) ? File.GetLastWriteTimeUtc(held) : Directory.Exists(held) ? Directory.GetLastWriteTimeUtc(held) : null;
        return written is { } at && DateTime.UtcNow - at < StaleLock;
    }

    private static bool SamePath(string a, string b) => string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
}
