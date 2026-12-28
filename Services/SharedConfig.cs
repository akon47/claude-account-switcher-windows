using System.ComponentModel;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ClaudeAccountSwitcher.Models;

namespace ClaudeAccountSwitcher.Services;

/// <summary>
/// ~/.claude 에 꾸며 둔 것(지침 CLAUDE.md · 스킬 · 에이전트 · 명령 · 규칙 · 출력 스타일 · 단축키 · MCP 서버)을 모든 계정에서 쓰게 한다.
/// 계정마다 설정 폴더가 따로라(CLAUDE_CONFIG_DIR) 원래는 계정을 바꾸면 이것들이 사라진다 — 2.1.347 부터는 ~/.claude/CLAUDE.md 도 읽지 않는다.
/// <para>
/// 방식: 폴더(스킬 하나하나, 하위 폴더)는 연결(정션)하고, 낱개 파일은 복사하고, 지침은 <c>@~/.claude/CLAUDE.md</c> 불러오기 한 줄을 넣고
/// (공식 문서가 권하는 방법), MCP 서버는 .claude.json 에 항목만 더한다. settings.json 은 나누지 않는다 — API 키와 앱의 훅이 계정마다 다르다.
/// </para>
/// <para>
/// <b>계정에 이미 있는 것은 건드리지 않는다.</b> 우리가 넣은 것만 <c>.cas-shared.json</c> 에 적어 두고, 원본이 바뀌면 따라 바꾸고, 원본이 없어지거나
/// 기능을 끄면 걷어 낸다. 복사본을 사용자가 고쳤으면 그때부터는 사용자의 것이다(더 바꾸거나 지우지 않는다).
/// </para>
/// </summary>
public static class SharedConfig
{
    private const string ManifestName = ".cas-shared.json";
    private const string MemoryFile = "CLAUDE.md";

    private static readonly string[] Folders = ["skills", "agents", "commands", "rules", "output-styles"];
    private static readonly string[] Files = ["keybindings.json"];

    // claude 가 계정마다 스스로 관리하는 것(claude.ai 에서 받아 온 스킬)은 나누지 않는다.
    private static readonly HashSet<string> Excluded = new(StringComparer.OrdinalIgnoreCase) { "synced" };

    /// <summary>우리가 넣은 것의 기록. 파일·MCP 는 넣을 때의 해시를 함께 적어 사용자가 고쳤는지 안다.</summary>
    private sealed class Manifest
    {
        public List<string> Links { get; set; } = [];
        public Dictionary<string, string> Files { get; set; } = [];
        public Dictionary<string, string> Mcp { get; set; } = [];
        public bool Memory { get; set; }

        [System.Text.Json.Serialization.JsonIgnore]
        public bool IsEmpty => Links.Count == 0 && Files.Count == 0 && Mcp.Count == 0 && !Memory;
    }

    /// <summary>지침 불러오기 한 줄. 화면 확인·시험처럼 홈을 돌렸으면 그 폴더의 전체 경로로(빈칸은 \ 로 적는다).</summary>
    private static string ImportLine => AppPaths.HomeOverride is null
        ? "@~/.claude/" + MemoryFile
        : "@" + Path.Combine(AppPaths.ClaudeHome, MemoryFile).Replace('\\', '/').Replace(" ", "\\ ");

    /// <summary>~/.claude 에 나눌 만한 것이 있는지(없으면 안내할 것도 없다).</summary>
    public static bool HasAnything()
    {
        try
        {
            return File.Exists(Path.Combine(AppPaths.ClaudeHome, MemoryFile))
                || Files.Any(f => File.Exists(Path.Combine(AppPaths.ClaudeHome, f)))
                || Folders.Any(f => Entries(f).Any())
                || ReadMcp(ClaudeConfig.HomeConfigPath).Count > 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    public static void ApplyAll(IEnumerable<Profile> profiles, bool enabled)
    {
        foreach (var p in profiles) Apply(p, enabled);
    }

    /// <summary>이 계정 폴더를 ~/.claude 에 맞춘다(<paramref name="enabled"/> 가 false 면 우리가 넣은 것을 걷어 낸다). 일부가 실패해도 나머지는 한다.</summary>
    public static void Apply(Profile p, bool enabled)
    {
        if (AppPaths.IsReadOnly) return;
        lock (Gate) ApplyCore(p, enabled);
    }

    /// <summary>MCP 서버만 ~/.claude.json 에 맞춘다(켜 둔 채 서버가 바뀌었을 때). 못 했으면(쓰는 중이라 읽지 못함 · 잠금을 못 쥠) false.</summary>
    public static bool ApplyMcp(Profile p)
    {
        if (AppPaths.IsReadOnly) return true;
        lock (Gate)
        {
            string manifestPath = Path.Combine(p.ConfigDir, ManifestName);
            if (ReadManifest(manifestPath) is not { } manifest) return false;
            string before = JsonSerializer.Serialize(manifest);
            bool ok = false;
            return Try(() => ok = SyncMcp(p.ClaudeJsonPath, manifest, enabled: true)) && ok && SaveManifest(manifestPath, manifest, before);
        }
    }

    // 실행 직전에 맞추는 일과 켜 둔 채 맞추는 일이 겹쳐 기록을 서로 덮지 않게.
    private static readonly Lock Gate = new();

    private static bool SaveManifest(string path, Manifest manifest, string before)
    {
        if (manifest.IsEmpty) return !File.Exists(path) || Try(() => File.Delete(path));
        string after = JsonSerializer.Serialize(manifest);
        return after == before || Try(() => File.WriteAllText(path, after));
    }

    private static void ApplyCore(Profile p, bool enabled)
    {
        string manifestPath = Path.Combine(p.ConfigDir, ManifestName);
        if (!enabled && !File.Exists(manifestPath)) return;
        if (ReadManifest(manifestPath) is not { } manifest) return; // 기록을 못 읽으면 무엇이 우리 것인지 모른다 — 손대지 않는다
        string before = JsonSerializer.Serialize(manifest);

        try { Directory.CreateDirectory(p.ConfigDir); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; }

        Dictionary<string, string> links = new(StringComparer.OrdinalIgnoreCase), files = new(StringComparer.OrdinalIgnoreCase);
        if (enabled && !Try(() => Collect(links, files))) return; // 원본을 다 읽지 못했으면 "없어졌다"고 오해해 지우지 않게 그만둔다

        SyncLinks(p.ConfigDir, manifest, links);
        SyncFiles(p.ConfigDir, manifest, files);
        Try(() => SyncMemory(p.ConfigDir, manifest, enabled && File.Exists(Path.Combine(AppPaths.ClaudeHome, MemoryFile))));
        Try(() => SyncMcp(p.ClaudeJsonPath, manifest, enabled)); // claude 와 같은 잠금을 쥐고 고치므로 돌고 있어도 된다

        SaveManifest(manifestPath, manifest, before);
    }

    // 나눌 것: 계정 폴더 안의 자리(상대 경로) → 원본의 전체 경로.
    private static void Collect(Dictionary<string, string> links, Dictionary<string, string> files)
    {
        foreach (string folder in Folders)
        {
            foreach (var entry in Entries(folder))
            {
                string relative = Path.Combine(folder, entry.Name);
                if (entry is DirectoryInfo) links[relative] = entry.FullName;
                else files[relative] = entry.FullName;
            }
        }
        foreach (string file in Files)
        {
            string source = Path.Combine(AppPaths.ClaudeHome, file);
            if (File.Exists(source)) files[file] = source;
        }
    }

    private static IEnumerable<FileSystemInfo> Entries(string folder)
    {
        DirectoryInfo dir = new(Path.Combine(AppPaths.ClaudeHome, folder));
        return dir.Exists ? dir.EnumerateFileSystemInfos().Where(e => !Excluded.Contains(e.Name) && !e.Name.StartsWith('.')) : [];
    }

    private static void SyncLinks(string root, Manifest manifest, Dictionary<string, string> wanted)
    {
        foreach (string relative in manifest.Links.ToList())
        {
            string path = Path.Combine(root, relative);
            bool keep = wanted.TryGetValue(relative, out string? target) && SamePath(Junction.TargetOf(path), target);
            if (keep) continue;
            // 사용자가 연결을 지우고 자기 폴더를 두었으면 Remove 는 아무것도 하지 않는다.
            if (Try(() => Junction.Remove(path))) manifest.Links.Remove(relative);
        }
        foreach (var (relative, target) in wanted)
        {
            string path = Path.Combine(root, relative);
            if (Path.Exists(path) || Junction.IsLink(path)) continue; // 우리 것이거나 계정에 원래 있던 것
            if (Try(() => { Directory.CreateDirectory(Path.GetDirectoryName(path)!); Junction.Create(path, target); })) manifest.Links.Add(relative);
        }
    }

    private static void SyncFiles(string root, Manifest manifest, Dictionary<string, string> wanted)
    {
        foreach (string relative in manifest.Files.Keys.Where(k => !wanted.ContainsKey(k)).ToList())
        {
            string path = Path.Combine(root, relative);
            if (Try(() => { if (File.Exists(path) && HashFile(path) == manifest.Files[relative]) File.Delete(path); })) manifest.Files.Remove(relative);
        }
        foreach (var (relative, source) in wanted)
        {
            string path = Path.Combine(root, relative);
            Try(() =>
            {
                string hash = HashFile(source);
                if (File.Exists(path))
                {
                    if (!manifest.Files.TryGetValue(relative, out string? ours)) return;             // 계정에 원래 있던 파일
                    string current = HashFile(path);
                    if (current != ours) { manifest.Files.Remove(relative); return; }                 // 사용자가 고쳤다 — 이제 사용자의 것
                    if (current == hash) return;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.Copy(source, path, overwrite: true);
                manifest.Files[relative] = hash;
            });
        }
    }

    private static void SyncMemory(string root, Manifest manifest, bool wanted)
    {
        string path = Path.Combine(root, MemoryFile), line = ImportLine;
        string text = File.Exists(path) ? File.ReadAllText(path) : "";
        bool present = text.Split('\n').Any(l => l.Trim() == line);
        if (wanted)
        {
            if (present) return; // 우리가 넣었거나 사용자가 직접 적었다
            File.WriteAllText(path, text.Length == 0 ? line + Environment.NewLine : line + Environment.NewLine + Environment.NewLine + text);
            manifest.Memory = true;
        }
        else if (manifest.Memory)
        {
            if (present)
            {
                // 우리가 넣은 줄(과 바로 뒤의 빈 줄)만 뗀다.
                int at = text.IndexOf(line, StringComparison.Ordinal);
                string rest = text[..at] + text[(at + line.Length)..].TrimStart('\r', '\n');
                if (rest.Trim().Length == 0) File.Delete(path);
                else File.WriteAllText(path, rest);
            }
            manifest.Memory = false;
        }
    }

    private static bool SyncMcp(string claudeJson, Manifest manifest, bool enabled)
    {
        var wanted = enabled ? ReadMcp(ClaudeConfig.HomeConfigPath) : [];
        if (wanted.Count == 0 && manifest.Mcp.Count == 0) return true;

        Dictionary<string, string> next = new(manifest.Mcp);
        bool ok = ClaudeConfig.Update(claudeJson, root =>
        {
            if (root["mcpServers"] is not null and not JsonObject) return false; // 모르는 꼴
            JsonObject servers = root["mcpServers"] as JsonObject ?? [];
            bool changed = false;
            foreach (string name in next.Keys.Where(k => !wanted.ContainsKey(k)).ToList())
            {
                if (servers[name] is { } current && Hash(current.ToJsonString()) == next[name]) { servers.Remove(name); changed = true; }
                next.Remove(name);
            }
            foreach (var (name, server) in wanted)
            {
                string json = server.ToJsonString(), hash = Hash(json);
                if (servers[name] is { } current)
                {
                    if (!next.TryGetValue(name, out string? ours)) continue;                             // 계정에 원래 있던 서버
                    string have = Hash(current.ToJsonString());
                    if (have != ours) { next.Remove(name); continue; }                                 // 사용자가 고쳤다
                    if (have == hash) continue;
                }
                servers[name] = JsonNode.Parse(json);
                next[name] = hash;
                changed = true;
            }
            if (!changed) return false;
            if (servers.Count == 0) root.Remove("mcpServers");
            else if (root["mcpServers"] is null) root["mcpServers"] = servers;
            return true;
        });
        if (ok) manifest.Mcp = next;
        return ok;
    }

    private static Dictionary<string, JsonNode> ReadMcp(string claudeJson)
    {
        if (!File.Exists(claudeJson)) return [];
        try
        {
            return JsonNode.Parse(File.ReadAllText(claudeJson)) is JsonObject root && root["mcpServers"] is JsonObject servers
                ? servers.Where(s => s.Value is JsonObject).ToDictionary(s => s.Key, s => s.Value!) : [];
        }
        catch (JsonException ex) { throw new IOException(ex.Message, ex); } // 쓰는 중 — "서버가 없다"로 읽으면 넣어 둔 것을 지우게 된다
    }

    private static Manifest? ReadManifest(string path)
    {
        if (!File.Exists(path)) return new Manifest();
        try { return JsonSerializer.Deserialize<Manifest>(File.ReadAllText(path)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    private static bool SamePath(string? a, string? b) => a is not null && b is not null
        && string.Equals(Path.TrimEndingDirectorySeparator(a), Path.TrimEndingDirectorySeparator(b), StringComparison.OrdinalIgnoreCase);

    private static string HashFile(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private static bool Try(Action action)
    {
        try { action(); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception) { return false; }
    }
}
