using System.IO;
using System.Text.Json.Nodes;
using ClaudeAccountSwitcher.Models;
using ClaudeAccountSwitcher.Services.Terminal;

namespace ClaudeAccountSwitcher.Services;

/// <summary>
/// 앱 안 탭이 "Claude 가 답을 기다린다"를 알 수 있게 계정 폴더에 Claude Code 훅을 깔아 둔다.
/// <para>
/// 창 제목의 글리프로는 "일하는 중 / 쉬는 중"만 알 수 있어서, 권한을 물으며 멈춘 것과 일을 마친 것을 가리지 못한다. Claude Code 는
/// 그 순간에 훅을 부른다: 권한 확인 창을 띄울 때(<c>PermissionRequest</c>), 사용자에게 질문할 때(<c>PreToolUse</c> 의 AskUserQuestion,
/// MCP 서버의 <c>Elicitation</c>). 훅은 그 이름을 탭의 사건 파일에 한 줄 적을 뿐이고 아무것도 출력하지 않는다 — Claude 의 동작
/// (확인 창을 띄우는 일)은 그대로다.
/// </para>
/// <para>
/// 상태줄 다리(<see cref="StatusLineProvisioner"/>)와 같은 약속을 쓴다: 탭의 셸에 걸린 <c>CAS_STATUS_FILE</c> 이 없으면(따로 띄운 창,
/// 다른 터미널) 훅은 곧바로 끝난다. 사용자가 걸어 둔 훅은 건드리지 않는다 — 우리 스크립트 이름이 든 항목만 넣고 뺀다.
/// "일하는 중"에 부르는 훅(도구를 쓸 때마다)은 걸지 않는다: 훅 하나가 PowerShell 을 한 번 띄우므로 일이 그만큼 느려진다.
/// </para>
/// </summary>
public static class AttentionHooks
{
    private const string ScriptName = "cas-hook.ps1";
    private const string QuestionTool = "AskUserQuestion";

    /// <summary>아래 훅 이름을 모두 아는 가장 낮은 Claude Code 버전(Elicitation 이 2.1.63 에 생겼다). 모르는 이름을 설정에 적지 않는다.</summary>
    private static readonly Version MinimumVersion = new(2, 1, 63);

    // 훅 이름 → matcher(없으면 null). PreToolUse 는 질문 도구에만 건다.
    private static readonly (string Event, string? Matcher)[] Events =
    [
        ("PermissionRequest", "*"),
        ("PreToolUse", QuestionTool), // 권한 확인을 건너뛰는 실행에서는 PermissionRequest 가 오지 않는다
        ("Elicitation", "*"),
    ];

    /// <summary>이 버전의 Claude Code 에 훅을 걸어도 되는지(버전을 모르면 걸지 않는다).</summary>
    public static bool Supports(string? cliVersion) => ClaudeCli.ParseVersion(cliVersion) is { } version && version >= MinimumVersion;

    /// <summary>탭의 사건 파일: 상태 파일 옆에 둔다(함께 치워진다).</summary>
    public static string EventsFile(string statusFile) => statusFile + ".events";

    /// <summary>이 계정 폴더에 우리 훅이 걸려 있는지.</summary>
    public static bool IsInstalled(Profile p) =>
        File.Exists(Path.Combine(p.ConfigDir, ScriptName))
        && ClaudeSettingsJson.Read(ClaudeSettingsJson.PathIn(p.ConfigDir))?["hooks"] is JsonObject hooks
        && hooks["PermissionRequest"] is JsonArray groups && groups.Any(IsOurs);

    /// <summary>훅을 깔거나(<paramref name="enabled"/>) 우리 것을 걷어 낸다. 바뀐 것이 없으면 파일을 쓰지 않는다.</summary>
    public static void Ensure(Profile p, bool enabled)
    {
        try
        {
            string script = Path.Combine(p.ConfigDir, ScriptName);
            string settings = ClaudeSettingsJson.PathIn(p.ConfigDir);
            if (!enabled && !File.Exists(script) && !File.Exists(settings)) return;

            if (enabled)
            {
                Directory.CreateDirectory(p.ConfigDir);
                string text = Script.Replace("\r\n", "\n").Replace("\n", "\r\n");
                if (!File.Exists(script) || File.ReadAllText(script) != text) File.WriteAllText(script, text);
            }

            // 상태줄과 같은 꼴의 명령(Git Bash 와 PowerShell 어느 쪽으로 불려도 돈다).
            string command = "powershell -NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"" + script.Replace('\\', '/') + "\"";
            ClaudeSettingsJson.Update(settings, root => Apply(root, enabled ? command : null), deleteWhenEmpty: true);
            if (!enabled && File.Exists(script)) File.Delete(script);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 훅이 없으면 창 제목으로 읽는 예전 방식으로 돈다.
        }
    }

    /// <summary>설정의 hooks 에서 우리 항목을 빼고, <paramref name="command"/> 가 있으면 다시 넣는다. 바뀌었으면 true.</summary>
    public static bool Apply(JsonObject root, string? command)
    {
        string before = root["hooks"]?.ToJsonString() ?? "";
        if (root["hooks"] is not null and not JsonObject) return false; // 우리가 모르는 꼴 — 손대지 않는다
        JsonObject hooks = root["hooks"] as JsonObject ?? [];

        foreach (var (name, matcher) in Events)
        {
            if (hooks[name] is not null and not JsonArray) continue;
            JsonArray groups = hooks[name] as JsonArray ?? [];
            for (int i = groups.Count - 1; i >= 0; i--)
            {
                if (IsOurs(groups[i])) groups.RemoveAt(i);
            }
            if (command is not null)
            {
                JsonObject group = new() { ["hooks"] = new JsonArray(new JsonObject { ["type"] = "command", ["command"] = command, ["timeout"] = 10 }) };
                if (matcher is not null) group.Insert(0, "matcher", matcher);
                groups.Add(group);
            }

            if (groups.Count == 0) hooks.Remove(name);
            else if (hooks[name] is null) hooks[name] = groups;
        }

        if (hooks.Count == 0) root.Remove("hooks");
        else if (root["hooks"] is null) root["hooks"] = hooks;
        return (root["hooks"]?.ToJsonString() ?? "") != before;
    }

    private static bool IsOurs(JsonNode? group) =>
        group is JsonObject { } o && o["hooks"] is JsonArray list && list.Count > 0
        && list.All(h => h is JsonObject entry && entry["command"] is JsonValue v && v.TryGetValue(out string? c) && c.Contains(ScriptName));

    /// <summary>사건 파일의 한 줄(<c>훅 이름 탭 도구 이름</c>)을 탭의 상태로. 기다림을 뜻하지 않는 줄은 null.</summary>
    public static ProgramStatus? Parse(string line)
    {
        string[] parts = line.TrimEnd('\r').Split('\t');
        return parts[0] switch
        {
            // 질문 도구는 PreToolUse 뒤에 PermissionRequest 도 부른다(2.1.355 에서 확인) — 둘 다 "질문"이다.
            "PermissionRequest" or "PreToolUse" when parts.Length > 1 && parts[1] == QuestionTool => new ProgramStatus(ProgramState.Blocked, ProgramStatus.Question, null),
            "PermissionRequest" => new ProgramStatus(ProgramState.Blocked, ProgramStatus.Permission, null),
            "Elicitation" => new ProgramStatus(ProgramState.Blocked, ProgramStatus.Question, null),
            _ => null,
        };
    }

    // 순수 ASCII. 표준 입력의 JSON 에서 훅 이름과 도구 이름만 골라 사건 파일에 한 줄 덧붙인다. 아무것도 출력하지 않고 0 으로 끝난다
    // (출력이 없으면 claude 는 평소대로 한다). 이 앱의 탭이 아니면(CAS_STATUS_FILE 없음) 곧바로 끝난다.
    private const string Script = """
        $f = $env:CAS_STATUS_FILE
        if (-not $f) { exit 0 }
        try {
          $in = [Console]::OpenStandardInput()
          $ms = New-Object System.IO.MemoryStream
          $in.CopyTo($ms)
          $t = [System.Text.Encoding]::UTF8.GetString($ms.ToArray())
          $e = ''
          $tool = ''
          if ($t -match '"hook_event_name"\s*:\s*"([A-Za-z]+)"') { $e = $Matches[1] }
          if ($t -match '"tool_name"\s*:\s*"([A-Za-z0-9_.:-]+)"') { $tool = $Matches[1] }
          if ($e) { [System.IO.File]::AppendAllText("$f.events", "$e`t$tool`n") }
        } catch { }
        exit 0
        """;
}
