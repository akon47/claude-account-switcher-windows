using System.Text.Json;

namespace ClaudeAccountSwitcher.Services.Terminal;

/// <summary>
/// claude 가 상태줄 명령에 넘겨 주는 상태에서 앱의 상태 막대가 쓰는 부분. 대화가 시작될 때와 답이 올 때마다 새로 온다
/// (우리 쪽 네트워크 조회 없이 실시간). 한도(<see cref="Session"/>/<see cref="Weekly"/>)는 구독 계정에서 첫 답이 온 뒤에만 있고,
/// 창마다 따로 빠질 수 있다(5시간 한도가 없는 플랜, 초기화 시각이 지난 창).
/// </summary>
/// <param name="Model">모델 표시 이름(예: "Opus").</param>
/// <param name="ContextUsedPercent">대화가 차지한 컨텍스트 비율(0~100). 첫 답이 오기 전에는 null.</param>
/// <param name="Effort">생각 깊이(low/medium/high …). 없으면 null.</param>
/// <param name="SessionId">지금 대화의 ID. 이 대화를 다른 계정으로 이어하거나, 앱을 다시 켰을 때 되살리는 데 쓴다.</param>
/// <param name="TranscriptPath">지금 대화의 기록 파일. 마지막 답에 적힌 명령을 꺼내는 데 쓴다(<see cref="CommandBlocks"/>).</param>
/// <param name="Folder">claude 가 지금 있는 폴더(worktree 에 들어가면 탭을 연 폴더와 다르다).</param>
public sealed record TerminalStatus(string? Model, double? ContextUsedPercent, string? Effort, UsageWindow? Session, UsageWindow? Weekly, string? SessionId, string? TranscriptPath = null, string? Folder = null)
{
    /// <summary>상태 JSON(UTF-8)을 읽는다. 읽을 수 없으면 null.</summary>
    public static TerminalStatus? Parse(ReadOnlySpan<byte> utf8)
    {
        try
        {
            using var doc = JsonDocument.Parse(utf8.ToArray());
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;

            var limits = Get(root, "rate_limits");
            return new TerminalStatus(
                Str(Get(Get(root, "model"), "display_name")),
                Num(Get(Get(root, "context_window"), "used_percentage")),
                Str(Get(Get(root, "effort"), "level")),
                Window(Get(limits, "five_hour")),
                Window(Get(limits, "seven_day")),
                Str(Get(root, "session_id")),
                Str(Get(root, "transcript_path")),
                Str(Get(Get(root, "workspace"), "current_dir")));
        }
        catch (JsonException) { return null; }
    }

    private static JsonElement? Get(JsonElement? parent, string name) =>
        parent is { ValueKind: JsonValueKind.Object } p && p.TryGetProperty(name, out var value) ? value : null;

    private static string? Str(JsonElement? e) => e is { ValueKind: JsonValueKind.String } s ? s.GetString() : null;

    private static double? Num(JsonElement? e) => e is { ValueKind: JsonValueKind.Number } n && n.TryGetDouble(out double d) ? d : null;

    /// <summary>한도 창 하나: 쓴 비율을 남은 비율로 바꾸고, 초기화 시각(유닉스 초)을 붙인다.</summary>
    private static UsageWindow? Window(JsonElement? e)
    {
        if (Num(Get(e, "used_percentage")) is not { } used) return null;
        DateTimeOffset? resets = Num(Get(e, "resets_at")) is { } at and > 0 ? DateTimeOffset.FromUnixTimeSeconds((long)at) : null;
        return new UsageWindow(Math.Clamp(100 - used, 0, 100), resets);
    }
}
