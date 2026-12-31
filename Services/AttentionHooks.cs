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
/// 권한 확인만은 앱이 대신 답할 수도 있다(<see cref="ApprovalService"/>): 앱이 켜 두었으면 훅은 요청 내용을 파일로 넘기고 답 파일을 기다린다.
/// claude 는 그동안에도 터미널에 확인 창을 띄워 두므로(2.1.356 에서 확인) 어느 쪽에서 답해도 된다. 앱이 "답하지 않음"을 적거나 꺼지면
/// 훅은 아무것도 출력하지 않고 끝나고, 터미널의 확인 창만 남는다.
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

    /// <summary>훅이 앱의 답을 기다리는 가장 긴 시간(초). claude 가 훅을 끊는 시간(기본 600초)보다 짧게.</summary>
    public const int AnswerWaitSeconds = 560;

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

    /// <summary>앱이 권한 확인에 대신 답할 준비가 됐다는 표시: 앱의 프로세스 번호가 적혀 있고, 그 프로세스가 살아 있는 동안만 훅이 기다린다.</summary>
    public static string OwnerFile(string statusFile) => statusFile + ".owner";

    public static string AskFile(string statusFile, string requestId) => statusFile + ".ask-" + requestId;

    public static string AnswerFile(string statusFile, string requestId) => statusFile + ".answer-" + requestId;

    /// <summary>사건 한 줄이 앱의 답을 기다리는 권한 확인이면 그 요청의 번호. 아니면 null.</summary>
    public static string? ParseRequestId(string line) =>
        line.TrimEnd('\r').Split('\t') is ["PermissionRequest", _, { Length: 32 } id] && id.All(char.IsAsciiHexDigit) ? id : null;

    /// <summary>이 계정 폴더에 우리 훅이 걸려 있는지.</summary>
    public static bool IsInstalled(Profile p) =>
        File.Exists(Path.Combine(p.ConfigDir, ScriptName))
        && ClaudeSettingsJson.Read(ClaudeSettingsJson.PathIn(p.ConfigDir))?["hooks"] is JsonObject hooks
        && hooks["PermissionRequest"] is JsonArray groups && groups.Any(g => Entries(g).Any(IsOurs));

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
                // 사용자가 우리 묶음에 자기 훅을 더해 두었을 수 있다 — 우리 항목만 빼고, 그래서 비게 된 묶음만 지운다.
                var list = Entries(groups[i]);
                if (list.Where(IsOurs).ToList() is not { Count: > 0 } ours) continue;
                foreach (var entry in ours) list.Remove(entry);
                if (list.Count == 0) groups.RemoveAt(i);
            }
            if (command is not null)
            {
                JsonObject group = new() { ["hooks"] = new JsonArray(new JsonObject { ["type"] = "command", ["command"] = command, ["timeout"] = name == "PermissionRequest" ? 600 : 10 }) };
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

    private static JsonArray Entries(JsonNode? group) => (group as JsonObject)?["hooks"] as JsonArray ?? [];

    private static bool IsOurs(JsonNode? entry) =>
        entry is JsonObject o && o["command"] is JsonValue v && v.TryGetValue(out string? c) && c.Contains(ScriptName);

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
    // 권한 확인이고 앱이 답할 준비가 돼 있으면(.owner) 요청 내용을 .ask-<번호> 로 넘기고 .answer-<번호> 를 기다린다:
    // (함께 도는 서브에이전트의 훅이 같은 때 적으면 덧붙이기가 실패한다 — 잠깐 쉬고 다시 적는다.)
    // allow · deny 면 그 결정을 출력하고, 그 밖의 글이면 아무것도 출력하지 않는다. 질문과 계획 승인은 내용을 읽고 골라야 해서 넘기지 않는다.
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
          $id = ''
          $app = $null
          if ($e -eq 'PermissionRequest' -and $tool -ne 'AskUserQuestion' -and $tool -ne 'ExitPlanMode' -and (Test-Path -LiteralPath "$f.owner")) {
            $app = Get-Process -Id ([int][System.IO.File]::ReadAllText("$f.owner")) -ErrorAction SilentlyContinue
            if ($app) {
              $id = [Guid]::NewGuid().ToString('N')
              [System.IO.File]::WriteAllBytes("$f.ask-$id", $ms.ToArray())
            }
          }
          for ($i = 0; $e -and $i -lt 80; $i++) {
            try { [System.IO.File]::AppendAllText("$f.events", "$e`t$tool`t$id`n"); break } catch { Start-Sleep -Milliseconds 25 }
          }
          if ($id) {
            $until = [DateTime]::UtcNow.AddSeconds(560)
            $answer = "$f.answer-$id"
            while ([DateTime]::UtcNow -lt $until -and -not $app.HasExited -and -not (Test-Path -LiteralPath $answer)) { Start-Sleep -Milliseconds 150 }
            $say = ''
            if (Test-Path -LiteralPath $answer) { $say = [System.IO.File]::ReadAllText($answer).Trim() }
            Remove-Item -LiteralPath "$f.ask-$id", $answer -ErrorAction SilentlyContinue
            if ($say -eq 'allow') { '{"hookSpecificOutput":{"hookEventName":"PermissionRequest","decision":{"behavior":"allow"}}}' }
            if ($say -eq 'deny') { '{"hookSpecificOutput":{"hookEventName":"PermissionRequest","decision":{"behavior":"deny","message":"The user denied this request.","interrupt":true}}}' }
          }
        } catch { }
        exit 0
        """;
}
