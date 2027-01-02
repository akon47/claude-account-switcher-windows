using System.Text.Json.Nodes;
using ClaudeAccountSwitcher.Models;

namespace ClaudeAccountSwitcher.Services;

/// <summary>
/// 어떤 설정 폴더의 claude 가 쓰는 모델(<c>settings.json</c> 의 <c>model</c> — <c>/model</c> 로 고르면 여기에 적힌다).
/// 모델마다 따로 있는 주간 한도를 그 모델을 쓰는 사람에게만 셈하려고 본다.
/// </summary>
public static class ClaudeModel
{
    /// <summary>고른 모델. 고르지 않았거나 읽을 수 없으면 null.</summary>
    public static string? In(string configDir)
    {
        var settings = ClaudeSettingsJson.Read(ClaudeSettingsJson.PathIn(configDir));
        return Text((settings?["env"] as JsonObject)?["ANTHROPIC_MODEL"]) ?? Text(settings?["model"]);

        static string? Text(JsonNode? node) => node is JsonValue v && v.TryGetValue(out string? s) && !string.IsNullOrWhiteSpace(s) ? s : null;
    }

    /// <summary>이 계정으로 열면 쓰게 될 모델(계정 폴더의 설정).</summary>
    public static string? Of(Profile p) => In(p.ConfigDir);

    /// <summary>어느 모델인지 알 수 있는 값인지. "default" · "best" 는 플랜과 때에 따라 가리키는 모델이 달라진다.</summary>
    public static bool IsKnown(string? model) => model?.Trim().ToLowerInvariant() is not (null or "" or "default" or "best");

    /// <summary><paramref name="model"/>("fable" · "claude-fable-5-2[1m]" · "opusplan")이 <paramref name="label"/>("Fable")의 한도를 쓰는지.</summary>
    public static bool Uses(string? model, string label) =>
        IsKnown(model) && label.Split(' ', '-', '.').Any(word =>
            word.Length > 2 && char.IsLetter(word[0]) && !word.Equals("Claude", StringComparison.OrdinalIgnoreCase) && model!.Contains(word, StringComparison.OrdinalIgnoreCase));
}
