using System.Text.Json;
using System.Text.Json.Nodes;

namespace ClaudeAccountSwitcher.Services;

/// <summary>
/// claude 의 설정 파일을 고칠 수 있는 나무로 읽는다. <c>JsonNode.Parse</c> 를 그대로 쓰지 않는 까닭: 같은 키가 두 번 든 파일을 읽을 때는
/// 넘어가고, 나중에 그 객체를 처음 만지는 자리에서 <see cref="ArgumentException"/> 을 낸다 — 손으로 고치다 키를 두 번 적은 설정 파일
/// 하나로 탭이 안 열리고 앱의 시작이 끊겼다. claude(JavaScript)처럼 <b>뒤에 적힌 것이 이긴다</b>.
/// </summary>
public static class JsonTree
{
    /// <summary>JSON 객체로 읽는다. 객체가 아니면 null, 깨진 글이면 <see cref="JsonException"/>.</summary>
    public static JsonObject? ParseObject(string text, JsonDocumentOptions options = default)
    {
        using var doc = JsonDocument.Parse(text, options);
        return Build(doc.RootElement) as JsonObject;
    }

    private static JsonNode? Build(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                JsonObject obj = [];
                foreach (var member in element.EnumerateObject()) obj[member.Name] = Build(member.Value);
                return obj;
            case JsonValueKind.Array:
                JsonArray array = [];
                foreach (var item in element.EnumerateArray()) array.Add(Build(item));
                return array;
            case JsonValueKind.Null or JsonValueKind.Undefined:
                return null;
            default:
                return JsonValue.Create(element.Clone());
        }
    }
}
