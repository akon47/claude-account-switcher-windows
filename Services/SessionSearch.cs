using System.IO;
using System.Text.Json;

namespace ClaudeAccountSwitcher.Services;

/// <summary>대화에 적힌 글 하나: 사람이 썼는지(아니면 Claude) · 언제 · 글.</summary>
public sealed record ChatText(bool ByUser, DateTime? At, string Text);

/// <summary>
/// 대화 기록의 내용 검색. 목록의 이름·프로젝트·미리보기에 없는 낱말을 대화 파일(트랜스크립트)에서 찾는다 — "그때 그 오류 메시지가
/// 나왔던 대화"를 이름을 몰라도 찾을 수 있게. 사람과 Claude 가 주고받은 글만 본다(도구가 읽은 파일 내용·명령 출력은 보지 않는다 —
/// 거기까지 보면 거의 모든 대화가 걸린다).
/// </summary>
public static class SessionSearch
{
    private const int Before = 30;
    private const int After = 90;

    /// <summary>
    /// 낱말이 모두 이 대화의 글에 나오면 첫 낱말이 나온 자리의 앞뒤 글을, 하나라도 없으면 null 을 돌려준다(대소문자 무시).
    /// </summary>
    public static string? FindSnippet(string file, IReadOnlyCollection<string> words, CancellationToken cancel = default)
    {
        if (words.Count == 0) return null;
        List<string> missing = [.. words];
        string? snippet = null;
        try
        {
            using FileStream stream = SharedFile.Open(file);
            using StreamReader reader = new(stream);
            while (reader.ReadLine() is { } line)
            {
                cancel.ThrowIfCancellationRequested();
                // 줄 전체에서 먼저 본다(대부분의 줄이 여기서 걸러진다). 따옴표·역슬래시가 든 낱말은 줄에서는 다르게 적혀 있어 건너뛴다.
                if (!missing.Any(w => w.AsSpan().IndexOfAny('"', '\\') >= 0 || line.Contains(w, StringComparison.OrdinalIgnoreCase))) continue;

                foreach (var (_, _, text) in Messages(line))
                {
                    for (int i = missing.Count - 1; i >= 0; i--)
                    {
                        int at = text.IndexOf(missing[i], StringComparison.OrdinalIgnoreCase);
                        if (at < 0) continue;
                        snippet ??= Excerpt(text, at, missing[i].Length);
                        missing.RemoveAt(i);
                    }
                    if (missing.Count == 0) return snippet;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 읽을 수 없는 파일 — 찾지 못한 것으로 친다
        }
        return null;
    }

    /// <summary>이 대화에서 사람과 Claude 가 쓴 글을 순서대로 모두 읽는다. 읽지 못하면 null.</summary>
    public static IReadOnlyList<ChatText>? ReadAll(string file)
    {
        List<ChatText> all = [];
        try
        {
            using FileStream stream = SharedFile.Open(file);
            using StreamReader reader = new(stream);
            while (reader.ReadLine() is { } line)
            {
                // 글이 아닌 줄(도구가 읽은 파일 등)은 수백 KB 일 수 있다 — 풀어 보기 전에 거른다.
                if (line.Contains("\"user\"", StringComparison.Ordinal) || line.Contains("\"assistant\"", StringComparison.Ordinal)) all.AddRange(Messages(line));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        return all;
    }

    // 한 줄(JSON)에서 사람이나 Claude 가 쓴 글들. 서브에이전트·주입된 메시지(<태그>로 시작)는 뺀다.
    private static List<ChatText> Messages(string line)
    {
        List<ChatText> texts = [];
        bool byUser = false;
        DateTime? at = null;
        try
        {
            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("type", out var type) || type.GetString() is not ("user" or "assistant")) return texts;
            if (root.TryGetProperty("isSidechain", out var side) && side.ValueKind == JsonValueKind.True) return texts;
            if (root.TryGetProperty("isMeta", out var meta) && meta.ValueKind == JsonValueKind.True) return texts;
            if (!root.TryGetProperty("message", out var message) || !message.TryGetProperty("content", out var content)) return texts;
            byUser = type.GetString() == "user";
            if (root.TryGetProperty("timestamp", out var time) && time.ValueKind == JsonValueKind.String && time.TryGetDateTimeOffset(out var written)) at = written.LocalDateTime;

            if (content.ValueKind == JsonValueKind.String) Add(JsonText.Of(content));
            else if (content.ValueKind == JsonValueKind.Array)
            {
                foreach (var part in content.EnumerateArray())
                {
                    if (part.ValueKind == JsonValueKind.Object && part.TryGetProperty("type", out var kind) && kind.GetString() == "text"
                        && part.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String)
                        Add(JsonText.Of(text));
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            // 적는 중이던 마지막 줄 · 뜻밖의 꼴(글이 올 자리에 숫자) 등 — 건너뛴다
        }
        return texts;

        void Add(string? text)
        {
            if (!string.IsNullOrWhiteSpace(text) && !text.TrimStart().StartsWith('<')) texts.Add(new(byUser, at, text));
        }
    }

    // 찾은 자리의 앞뒤를 한 줄로: "…앞글 낱말 뒷글…"
    internal static string Excerpt(string text, int at, int length)
    {
        int start = Math.Max(0, at - Before), end = Math.Min(text.Length, at + length + After);
        if (start > 0 && char.IsLowSurrogate(text[start])) start--; // 이모지 가운데에서 자르지 않는다
        if (end < text.Length && char.IsLowSurrogate(text[end])) end++;
        string piece = string.Join(' ', text[start..end].Split(['\r', '\n', '\t', ' '], StringSplitOptions.RemoveEmptyEntries));
        return (start > 0 ? "…" : "") + piece + (end < text.Length ? "…" : "");
    }
}
