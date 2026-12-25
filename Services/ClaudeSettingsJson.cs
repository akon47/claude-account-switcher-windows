using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ClaudeAccountSwitcher.Services;

/// <summary>
/// Claude Code 사용자 설정 파일(<c>&lt;configdir&gt;\settings.json</c>)을 안전하게 고친다. 상태줄·대화 보관 기간이 함께 쓴다.
/// - 사실상 JSONC 로 다뤄지는 경우가 많아 주석·후행 콤마를 허용해 읽는다(파싱 실패로 영구 무동작이 되지 않게).
/// - 읽을 수 없는 파일은 절대 덮어쓰지 않는다(사용자 파일 보존).
/// - 원래 들여쓰기 여부를 따르고, 바뀐 게 없으면 쓰지 않는다(claude 가 설정 파일 변경을 감시하므로 불필요한 쓰기를 피한다).
/// </summary>
internal static class ClaudeSettingsJson
{
    public const string FileName = "settings.json";

    private static readonly JsonDocumentOptions ParseOpts = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
    private static readonly JsonSerializerOptions IndentedRelaxed = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly JsonSerializerOptions CompactRelaxed = new() { WriteIndented = false, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static string PathIn(string configDir) => Path.Combine(configDir, FileName);

    /// <summary>JSON 객체로 파싱한다(주석·후행 콤마 허용). 객체가 아니거나 깨졌으면 null.</summary>
    public static JsonObject? TryParseObject(string text)
    {
        try { return JsonNode.Parse(text, documentOptions: ParseOpts)?.AsObject(); }
        catch { return null; }
    }

    /// <summary>파일을 읽어 객체로. 없으면 빈 객체, 읽을 수 없으면 null.</summary>
    public static JsonObject? Read(string path)
    {
        if (!File.Exists(path)) return [];
        try { return TryParseObject(File.ReadAllText(path)); }
        catch { return null; }
    }

    /// <summary>
    /// 설정 파일을 읽어 <paramref name="mutate"/> 로 고치고, 바뀌었다고 하면(true) 저장한다. 파일이 없으면 빈 객체에서 시작하고,
    /// 고친 뒤 비면 파일을 지운다(<paramref name="deleteWhenEmpty"/>). 읽을 수 없는 파일은 건드리지 않고 false.
    /// </summary>
    public static bool Update(string path, Func<JsonObject, bool> mutate, bool deleteWhenEmpty = false)
    {
        try
        {
            bool exists = File.Exists(path);
            string text = exists ? File.ReadAllText(path) : "";
            JsonObject? root = exists ? TryParseObject(text) : [];
            if (root is null) return false;
            if (!mutate(root)) return false;

            if (root.Count == 0 && deleteWhenEmpty)
            {
                if (exists) File.Delete(path);
                return true;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            bool indented = !exists || text.Contains('\n');
            SafeFile.WriteAllText(path, root.ToJsonString(indented ? IndentedRelaxed : CompactRelaxed));
            return true;
        }
        catch { return false; } // best effort — 설정을 못 써도 앱 동작은 계속
    }

    /// <summary>정수 값 하나를 읽는다(없거나 정수가 아니면 null).</summary>
    public static int? ReadInt(string path, string key)
    {
        if (Read(path)?[key] is JsonValue v)
        {
            if (v.TryGetValue(out int i)) return i;
            if (v.TryGetValue(out double d) && d == Math.Floor(d) && d is >= int.MinValue and <= int.MaxValue) return (int)d;
        }
        return null;
    }
}
