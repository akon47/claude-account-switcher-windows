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

        /// <summary>넣고 빼는 도중이다. 끝나면 지운다 — 남아 있으면 지난번에 중간에 꺼진 것이라, 적지 못한 것을 찾아 다시 우리 것으로 삼는다.</summary>
        public bool Working { get; set; }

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

    /// <summary>
    /// 모든 계정에 맞춘다. 켤지 끌지는 계정마다 그때그때 <paramref name="enabled"/> 에 묻는다 — 켠 직후 끄면 두 일이 겹치는데, 늦게 끝나는
    /// 쪽이 옛 뜻대로 되돌려 놓지 않게. 다 하지 못한 계정들을 돌려준다.
    /// </summary>
    public static List<Profile> ApplyAll(IEnumerable<Profile> profiles, Func<bool> enabled) => [.. profiles.Where(p => !Apply(p, enabled))];

    /// <summary>이 계정 폴더를 ~/.claude 에 맞춘다(<paramref name="enabled"/> 가 false 면 우리가 넣은 것을 걷어 낸다). 일부가 실패해도 나머지는 한다(그때 false).</summary>
    public static bool Apply(Profile p, bool enabled) => Apply(p, () => enabled);

    private static bool Apply(Profile p, Func<bool> enabled)
    {
        if (AppPaths.IsReadOnly) return true;
        lock (Gate) return ApplyCore(p, enabled());
    }

    /// <summary>이 계정 폴더에 우리가 넣은 것이 남아 있는지(껐는데 그때 걷지 못한 것 — <see cref="McpWatchService"/> 가 다시 걷는다).</summary>
    public static bool HasLeftovers(Profile p) => File.Exists(ManifestPath(p));

    /// <summary>MCP 서버만 ~/.claude.json 에 맞춘다(켜 둔 채 서버가 바뀌었을 때). 못 했으면(쓰는 중이라 읽지 못함 · 잠금을 못 쥠) false.</summary>
    public static bool ApplyMcp(Profile p)
    {
        if (AppPaths.IsReadOnly) return true;
        lock (Gate)
        {
            string path = ManifestPath(p);
            if (ReadManifest(path) is not { } manifest) return false;
            if (manifest.Working) return ApplyCore(p, enabled: true); // 지난번에 중간에 꺼졌다 — 나머지도 함께 맞춘다
            string before = JsonSerializer.Serialize(manifest);
            bool ok = false;
            return Try(() => ok = SyncMcp(p.ClaudeJsonPath, manifest, enabled: true, () => Begin(path, manifest))) && ok & Finish(path, manifest, before);
        }
    }

    // 실행 직전에 맞추는 일과 켜 둔 채 맞추는 일이 겹쳐 기록을 서로 덮지 않게.
    private static readonly Lock Gate = new();

    private static string ManifestPath(Profile p) => Path.Combine(p.ConfigDir, ManifestName);

    // 무엇이든 바꾸기 전에 "하는 중"을 먼저 적는다. 적지 못하면 바꾸지도 않는다(예외) — 기록 없이 넣은 것은 따라 바뀌지도 걷히지도 않는다.
    private static void Begin(string path, Manifest manifest)
    {
        if (manifest.Working) return;
        manifest.Working = true;
        try { SafeFile.WriteAllText(path, JsonSerializer.Serialize(manifest)); }
        catch { manifest.Working = false; throw; }
    }

    private static bool Finish(string path, Manifest manifest, string before)
    {
        bool began = manifest.Working;
        manifest.Working = false;
        if (manifest.IsEmpty) return !File.Exists(path) || Try(() => File.Delete(path));
        string after = JsonSerializer.Serialize(manifest);
        return (after == before && !began) || Try(() => SafeFile.WriteAllText(path, after));
    }

    private static bool ApplyCore(Profile p, bool enabled)
    {
        string manifestPath = ManifestPath(p);
        if (!enabled && !File.Exists(manifestPath)) return true;
        if (ReadManifest(manifestPath) is not { } manifest) return false; // 잠겨 있다 — 무엇이 우리 것인지 모르는 채로는 손대지 않는다
        string before = JsonSerializer.Serialize(manifest);

        if (!Try(() => Directory.CreateDirectory(p.ConfigDir))) return false;

        Dictionary<string, string> links = new(StringComparer.OrdinalIgnoreCase), files = new(StringComparer.OrdinalIgnoreCase);
        // 원본을 다 읽지 못했으면 "없어졌다"고 오해해 지우지 않게 그만둔다
        if ((enabled || manifest.Working) && !Try(() => Collect(links, files))) return false;
        if (manifest.Working && !Try(() => Adopt(p, manifest, files))) return false;
        if (!enabled) { links.Clear(); files.Clear(); }

        void Changing() => Begin(manifestPath, manifest);
        bool mcp = false;
        bool ok = SyncLinks(p.ConfigDir, manifest, links, Changing);
        ok &= SyncFiles(p.ConfigDir, manifest, files, Changing);
        ok &= Try(() => SyncMemory(p.ConfigDir, manifest, enabled && File.Exists(Path.Combine(AppPaths.ClaudeHome, MemoryFile)), Changing));
        ok &= Try(() => mcp = SyncMcp(p.ClaudeJsonPath, manifest, enabled, Changing)) && mcp; // claude 와 같은 잠금을 쥐고 고치므로 돌고 있어도 된다

        return Finish(manifestPath, manifest, before) && ok;
    }

    // 지난번에 넣고 빼다가 꺼졌거나 기록이 깨졌다: 원본과 똑같은 것은 우리가 넣은 것으로 본다. 안 그러면 "계정에 원래 있던 것"이 되어
    // 원본이 바뀌어도 따라가지 않고 기능을 꺼도 남는다.
    private static void Adopt(Profile p, Manifest manifest, Dictionary<string, string> files)
    {
        foreach (string folder in Folders)
        {
            DirectoryInfo dir = new(Path.Combine(p.ConfigDir, folder));
            if (!dir.Exists || Junction.IsLink(dir.FullName)) continue;
            foreach (var entry in dir.EnumerateDirectories())
            {
                string relative = Path.Combine(folder, entry.Name);
                if (SamePath(Junction.TargetOf(entry.FullName), Path.Combine(AppPaths.ClaudeHome, relative)) && !manifest.Links.Contains(relative, StringComparer.OrdinalIgnoreCase))
                    manifest.Links.Add(relative);
            }
        }
        foreach (var (relative, source) in files)
        {
            string path = Path.Combine(p.ConfigDir, relative);
            if (InOwnFolder(p.ConfigDir, relative) && File.Exists(path) && !SafeFile.IsSame(path, source) && HashFile(path) is var hash && hash == HashFile(source))
                manifest.Files[relative] = hash;
        }
        string memory = Path.Combine(p.ConfigDir, MemoryFile);
        if (File.Exists(memory) && new MemoryText(File.ReadAllBytes(memory)).StartsWithImport) manifest.Memory = true;
        if (!File.Exists(p.ClaudeJsonPath)) return;
        var own = ReadMcp(p.ClaudeJsonPath);
        foreach (var (name, server) in ReadMcp(ClaudeConfig.HomeConfigPath))
        {
            if (own.TryGetValue(name, out var here) && Hash(here.ToJsonString()) is var hash && hash == Hash(server.ToJsonString())) manifest.Mcp[name] = hash;
        }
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

    // 사용자가 그 폴더(skills 등)를 통째로 연결로 바꿔 두었으면 그 안은 계정 폴더가 아니다 — 거기서 지우면 원본이 지워진다.
    private static bool InOwnFolder(string root, string relative) =>
        Path.GetDirectoryName(relative) is not { Length: > 0 } folder || !Junction.IsLink(Path.Combine(root, folder));

    private static bool SyncLinks(string root, Manifest manifest, Dictionary<string, string> wanted, Action changing)
    {
        bool ok = true;
        foreach (string relative in manifest.Links.ToList())
        {
            string path = Path.Combine(root, relative);
            if (!InOwnFolder(root, relative)) { manifest.Links.Remove(relative); continue; }
            bool keep = wanted.TryGetValue(relative, out string? target) && SamePath(Junction.TargetOf(path), target);
            if (keep) continue;
            // 사용자가 연결을 지우고 자기 폴더를 두었으면 Remove 는 아무것도 하지 않는다.
            if (Try(() => { changing(); Junction.Remove(path); })) manifest.Links.Remove(relative);
            else ok = false;
        }
        foreach (var (relative, target) in wanted)
        {
            string path = Path.Combine(root, relative);
            if (!InOwnFolder(root, relative) || Junction.IsLink(path) || File.Exists(path)) continue; // 우리 것이거나 계정에 원래 있던 것
            if (Directory.Exists(path) && !Try(() => RemoveIfEmpty(path))) { ok = false; continue; }
            if (Directory.Exists(path)) continue; // 계정에 원래 있던 폴더
            if (Try(() => { changing(); Directory.CreateDirectory(Path.GetDirectoryName(path)!); Junction.Create(path, target); })) manifest.Links.Add(relative);
            else ok = false;
        }
        return ok;
    }

    // 빈 폴더는 연결을 만들다 끊긴 자리다(폴더를 만든 뒤 연결로 바꾼다). 그대로 두면 그 스킬이 영영 비어 보인다.
    private static void RemoveIfEmpty(string path)
    {
        if (!Directory.EnumerateFileSystemEntries(path).Any()) Directory.Delete(path);
    }

    private static bool SyncFiles(string root, Manifest manifest, Dictionary<string, string> wanted, Action changing)
    {
        bool ok = true;
        foreach (string relative in manifest.Files.Keys.Where(k => !wanted.ContainsKey(k) || !InOwnFolder(root, k)).ToList())
        {
            string path = Path.Combine(root, relative);
            if (Try(() =>
                {
                    // 사용자가 연결로 바꿔 둔 폴더 · 원본과 한 파일(하드 링크)이면 지우지 않는다 — 원본이 지워진다.
                    if (!InOwnFolder(root, relative) || !File.Exists(path) || SafeFile.IsSame(path, Path.Combine(AppPaths.ClaudeHome, relative))
                        || HashFile(path) != manifest.Files[relative]) return;
                    changing();
                    SafeFile.ClearReadOnly(path);
                    File.Delete(path);
                })) manifest.Files.Remove(relative);
            else ok = false;
        }
        foreach (var (relative, source) in wanted.Where(w => InOwnFolder(root, w.Key)))
        {
            string path = Path.Combine(root, relative);
            ok &= Try(() =>
            {
                string hash = HashFile(source);
                if (File.Exists(path))
                {
                    if (!manifest.Files.TryGetValue(relative, out string? ours)) return;             // 계정에 원래 있던 파일
                    string current = HashFile(path);
                    if (current != ours) { manifest.Files.Remove(relative); return; }                 // 사용자가 고쳤다 — 이제 사용자의 것
                    if (current == hash) return;
                    changing();
                    SafeFile.ClearReadOnly(path);
                }
                changing();
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                SafeFile.CopyOver(source, path);
                manifest.Files[relative] = hash;
            });
        }
        return ok;
    }

    private static void SyncMemory(string root, Manifest manifest, bool wanted, Action changing)
    {
        string path = Path.Combine(root, MemoryFile), source = Path.Combine(AppPaths.ClaudeHome, MemoryFile);
        // 계정의 CLAUDE.md 를 ~/.claude 것에 링크해 두었다: 이미 함께 쓰고 있다. 넣으면 원본이 자기를 불러오게 된다(예전에 넣은 것은 뗀다).
        bool linked = SafeFile.IsSame(path, source);
        if (linked) wanted = false;
        if (!wanted && !manifest.Memory) return;

        MemoryText text = new(File.Exists(path) ? File.ReadAllBytes(path) : []);
        if (wanted)
        {
            if (text.HasImport) return; // 우리가 넣었거나 사용자가 직접 적었다
            changing();
            SafeFile.WriteAllBytes(path, text.WithImport());
            manifest.Memory = true;
            return;
        }
        if (text.HasImport)
        {
            changing();
            // 우리가 만든 파일이면 지우고, 사용자의 글이 있으면 우리 줄만 뗀다. 링크된 파일은 바꿔 끼우면 링크가 끊겨 원본이 그대로 남는다.
            if (text.WithoutImport() is not { } rest) File.Delete(path);
            else if (linked) File.WriteAllBytes(path, rest);
            else SafeFile.WriteAllBytes(path, rest);
        }
        manifest.Memory = false;
    }

    /// <summary>
    /// CLAUDE.md 의 글. 어떤 인코딩으로 적혔든 우리 줄 말고는 한 바이트도 바꾸지 않는다 — UTF-8 로 읽어 다시 쓰면 다른 인코딩(CP949 등)의
    /// 글자가 물음표로 바뀌어 되돌릴 수 없다. UTF-16 이 아니면 한 바이트를 한 글자로 다룬다.
    /// </summary>
    private readonly struct MemoryText
    {
        private readonly Encoding _encoding;
        private readonly string _bom, _text, _line;

        public MemoryText(byte[] bytes)
        {
            _encoding = bytes is [0xFF, 0xFE, ..] ? Encoding.Unicode : bytes is [0xFE, 0xFF, ..] ? Encoding.BigEndianUnicode : Encoding.Latin1;
            bool wide = _encoding != Encoding.Latin1;
            string text = _encoding.GetString(bytes);
            int bom = wide ? 1 : bytes is [0xEF, 0xBB, 0xBF, ..] ? 3 : 0;
            (_bom, _text) = (text[..bom], text[bom..]);
            _line = wide ? ImportLine : Encoding.Latin1.GetString(Encoding.UTF8.GetBytes(ImportLine));
        }

        public bool HasImport => ImportAt() >= 0;

        public bool StartsWithImport => ImportAt() == 0;

        public byte[] WithImport() => _encoding.GetBytes(_bom + _line + Environment.NewLine + (_text.Length == 0 ? "" : Environment.NewLine + _text));

        /// <summary>우리가 넣은 줄(과 바로 뒤의 빈 줄)만 뗀 글. 남는 글이 없으면 null.</summary>
        public byte[]? WithoutImport()
        {
            int at = ImportAt();
            string rest = _text[..at] + _text[(at + _line.Length)..].TrimStart(' ', '\t', '\r', '\n');
            return string.IsNullOrWhiteSpace(rest) ? null : _encoding.GetBytes(_bom + rest);
        }

        // 그 줄 하나로만 된 줄의 자리(문장 안에 같은 글이 들어 있는 것은 우리 줄이 아니다).
        private int ImportAt()
        {
            for (int at = 0; at <= _text.Length;)
            {
                int end = _text.IndexOf('\n', at);
                if (end < 0) end = _text.Length;
                var line = _text.AsSpan(at, end - at);
                if (line.Trim().SequenceEqual(_line)) return at + line.IndexOf(_line.AsSpan());
                at = end + 1;
            }
            return -1;
        }
    }

    private static bool SyncMcp(string claudeJson, Manifest manifest, bool enabled, Action changing)
    {
        var wanted = enabled ? ReadMcp(ClaudeConfig.HomeConfigPath) : [];
        if (wanted.Count == 0 && manifest.Mcp.Count == 0) return true;

        if (!enabled && !File.Exists(claudeJson)) { manifest.Mcp = []; return true; }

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
            changing();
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
            return JsonTree.ParseObject(File.ReadAllText(claudeJson)) is { } root && root["mcpServers"] is JsonObject servers
                ? servers.Where(s => s.Value is JsonObject).ToDictionary(s => s.Key, s => s.Value!) : [];
        }
        catch (JsonException ex) { throw new IOException(ex.Message, ex); } // 쓰는 중 — "서버가 없다"로 읽으면 넣어 둔 것을 지우게 된다
    }

    private static Manifest? ReadManifest(string path)
    {
        if (!File.Exists(path)) return new Manifest();
        // 깨진 기록(적다가 꺼짐)은 "하다 만 것"으로 본다 — 손대지 않고 두면 그 계정은 영영 따라오지도 걷히지도 않는다.
        try { return JsonSerializer.Deserialize<Manifest>(File.ReadAllText(path)) ?? new Manifest { Working = true }; }
        catch (JsonException) { return new Manifest { Working = true }; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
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
