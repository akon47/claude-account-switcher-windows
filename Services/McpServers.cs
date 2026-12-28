using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ClaudeAccountSwitcher.Services;

/// <summary>
/// 어떤 폴더에서 연 claude 가 불러올 MCP 서버들을 한 줄로 만든다(서버마다 "곳:이름 해시:설정 해시"). 켠 뒤에 이 값이 달라졌으면 claude 가 다시 읽어야
/// 한다. 보는 곳: 계정의 .claude.json(모든 폴더용 · 이 폴더용)과 폴더의 .mcp.json. 값(주소 · 키)은 해시로만 남는다.
/// </summary>
public static class McpServers
{
    /// <summary>이 폴더에서 연 claude 가 읽는 파일들(없는 것도 — 새로 생기는 것을 알아채게).</summary>
    public static IEnumerable<string> Files(string claudeJson, string folder) =>
        Ancestors(folder).Select(f => Path.Combine(f, ".mcp.json")).Prepend(claudeJson);

    /// <summary>읽을 서버들. 읽을 수 없으면(쓰는 중 · 깨진 파일) null — "서버가 없다"와 다르다.</summary>
    public static string? Fingerprint(string claudeJson, string folder)
    {
        try
        {
            List<string> all = [];
            var folders = Ancestors(folder).Select(Normalize).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (Read(claudeJson) is { } root)
            {
                Append(all, Account, "user", root["mcpServers"]);
                if (root["projects"] is JsonObject projects)
                {
                    foreach (var (path, project) in projects.Where(p => folders.Contains(Normalize(p.Key))))
                        Append(all, Account, path, (project as JsonObject)?["mcpServers"]);
                }
            }
            foreach (string file in Files(claudeJson, folder).Skip(1)) Append(all, Project, file, Read(file)?["mcpServers"]);
            return string.Join(',', all.Order(StringComparer.Ordinal));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException) { return null; }
    }

    /// <summary>
    /// 켜져 있는 claude 가 다시 시작하지 않고 따라올 수 있는 변화인지: 계정 설정에 새 이름의 서버가 더해지기만 했다. 빼거나 고친 서버는 /reload-plugins 뒤에도
    /// 예전 것이 붙어 있고(2.1.358 에서 확인), .mcp.json 의 서버는 claude 가 켜질 때 써도 되는지 묻는다.
    /// </summary>
    public static bool OnlyAdded(string loaded, string now)
    {
        var before = Split(loaded);
        var after = Split(now);
        if (!before.All(after.Contains)) return false;
        var names = before.Select(Name).ToHashSet();
        return after.Where(s => !before.Contains(s)).All(s => s[0] == Account && !names.Contains(Name(s)));

        static HashSet<string> Split(string servers) => [.. servers.Split(',', StringSplitOptions.RemoveEmptyEntries)];
        static string Name(string server) => server.Split(':')[1];
    }

    private const char Account = 'a', Project = 'p';

    // 비어 있는 목록은 없는 것과 같다(claude 는 폴더마다 빈 mcpServers 를 적어 둔다).
    private static void Append(List<string> all, char kind, string where, JsonNode? servers)
    {
        if (servers is not JsonObject list) return;
        foreach (var (name, server) in list) all.Add($"{kind}:{Hash(name)}:{Hash(where + "\n" + server?.ToJsonString())}");

        static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)), 0, 12);
    }

    private static JsonObject? Read(string file) => File.Exists(file) ? JsonNode.Parse(File.ReadAllText(file)) as JsonObject : null;

    private static IEnumerable<string> Ancestors(string folder)
    {
        for (DirectoryInfo? dir = new(folder); dir is not null; dir = dir.Parent) yield return dir.FullName;
    }

    private static string Normalize(string path) => path.Replace('\\', '/').TrimEnd('/');
}
