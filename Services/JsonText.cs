using System.Text.Json;
using System.Text.RegularExpressions;

namespace ClaudeAccountSwitcher.Services;

/// <summary>
/// 대화 파일의 글을 읽는다. JavaScript 는 이모지 가운데에서 자른 글을 짝 없는 반쪽(<c>\ud83c</c>)으로 적는데, .NET 은 그런 글을
/// 문자열로 바꾸다 예외를 낸다 — 글자 하나 때문에 대화가 통째로 안 보이지 않게, 반쪽만 "알 수 없는 글자"로 바꿔 읽는다.
/// </summary>
internal static partial class JsonText
{
    public static string? Of(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.String) return null;
        try { return value.GetString(); }
        catch (InvalidOperationException)
        {
            string repaired = Escapes().Replace(value.GetRawText(), m => m.Groups["lone"].Success ? @"\ufffd" : m.Value);
            return JsonSerializer.Deserialize<string>(repaired);
        }
    }

    // 짝이 맞는 두 반쪽 | 짝 없는 반쪽 | 그 밖의 이스케이프(\\ 뒤의 u 를 반쪽으로 잘못 보지 않게 함께 센다)
    [GeneratedRegex(@"\\u[dD][89abAB][0-9a-fA-F]{2}\\u[dD][c-fC-F][0-9a-fA-F]{2}|(?<lone>\\u[dD][89a-fA-F][0-9a-fA-F]{2})|\\.")]
    private static partial Regex Escapes();
}
