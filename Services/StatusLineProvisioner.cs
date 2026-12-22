using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using ClaudeAccountSwitcher.Localization;
using ClaudeAccountSwitcher.Models;

namespace ClaudeAccountSwitcher.Services;

/// <summary>
/// 프로필 폴더(CLAUDE_CONFIG_DIR)에 Claude Code statusLine 을 설치한다.
/// 그 계정으로 띄운 터미널의 claude 하단에 "👤 이메일 · 플랜 · 이름 · 잔량%" 한 줄이 항상 보이게 한다.
///
/// 설계 요지(견고성):
/// - statusLine 명령은 Windows 에서 Git Bash 또는 PowerShell 로 실행될 수 있다(불확정).
///   둘 다 'powershell' 을 선두 토큰으로 실행하므로 <c>powershell -File &lt;ps1&gt;</c> 로 통일한다.
/// - 인코딩 함정을 원천 차단하려고, ps1 은 고정 앞부분(👤 이메일·플랜·이름)과 "주간" 라벨을 UTF-8 '바이트 배열'로
///   박아 표준출력에 쓴다(이모지/한글이 셸 코드페이지·Console 인코딩에 영향받지 않음). 스크립트는 순수 ASCII.
/// - 잔량은 claude 가 stdin 으로 주는 JSON 의 <c>rate_limits.five_hour.used_percentage</c> 를 ps1 이 읽어
///   "· 잔량%" 꼬리로 매 호출마다 붙인다(메시지마다 갱신 → 실시간, 우리 쪽 네트워크 호출 없음).
///   5시간 창이 없는 플랜(인증된 Ultra)은 <c>seven_day</c> 를 대신 읽어 "· 주간 85%" 로 보여준다.
///   고정 앞부분은 설치 시점에 굳으므로 이름 변경/재로그인은 다음 실행에 반영된다.
/// - 앱 안 탭(상태 다리): 탭은 claude 의 상태를 창 아래 막대에 직접 그린다. 그 탭의 셸에는 환경 변수 <c>CAS_STATUS_FILE</c> 이
///   걸려 있고, ps1 은 그 변수가 있으면 claude 가 준 JSON 을 그 파일에 그대로 적고 아무것도 출력하지 않는다(글자 상태줄 대신
///   앱의 막대가 보인다). 변수가 없는 새 창에서는 예전처럼 한 줄을 출력한다 — 같은 계정을 탭과 새 창으로 함께 써도 된다.
/// - 사용자 보존: settings.json/settings.local.json 에 사용자 statusLine 이 있으면 손대지 않는다.
///   설정 우선순위가 더 높은 settings.local.json 에 사용자 것이 있으면 우리 것은 가려지므로 아예 빠진다.
///   우리가 깐 것(cas-statusline.ps1 참조)만 매 실행마다 현재 경로/내용으로 갱신한다.
/// </summary>
public static class StatusLineProvisioner
{
    private const string ScriptName = "cas-statusline.ps1";

    /// <summary>앱 안 탭의 셸에 거는 환경 변수: claude 의 상태 JSON 을 받아 적을 파일.</summary>
    public const string StatusFileVariable = "CAS_STATUS_FILE";

    /// <param name="showLine">새 창의 claude 하단에 글자 상태줄을 보일지(설정).</param>
    /// <param name="bridge">앱 안 탭이 상태를 받아 볼 수 있게 스크립트를 깔아 둘지. 글자 상태줄을 꺼 두었어도 스크립트는 남는다(출력만 없다).</param>
    public static void Ensure(Profile p, bool showLine, bool bridge = false)
    {
        if (!showLine && !bridge) { Remove(p); return; }

        try
        {
            Directory.CreateDirectory(p.ConfigDir);

            // settings.local.json 이 settings.json 보다 우선한다 — 거기에 사용자 statusLine 이 있으면 존중하고 빠진다.
            if (HasForeignStatusLine(Path.Combine(p.ConfigDir, "settings.local.json"))) return;

            string settingsPath = ClaudeSettingsJson.PathIn(p.ConfigDir);
            // 파싱 불가 → 사용자 파일 보존(절대 덮어쓰지 않음). 어떤 형태든(오브젝트/문자열…) 우리 것이 아니면 사용자 것 → 보존.
            if (ClaudeSettingsJson.Read(settingsPath) is not { } current) return;
            if (current["statusLine"] is { } existing && !IsOurs(existing)) return;

            string ps1 = Path.Combine(p.ConfigDir, ScriptName);
            WriteScript(ps1, BuildPrefix(p), LocalizationManager.Instance["SessionWeeklyLabel"], showLine);

            string command = "powershell -NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"" + ps1.Replace('\\', '/') + "\"";
            ClaudeSettingsJson.Update(settingsPath, root =>
            {
                if (root["statusLine"] is { } sl && !IsOurs(sl)) return false;
                if (root["statusLine"] is JsonObject o && Str(o["type"]) == "command" && Str(o["command"]) == command) return false; // 이미 최신
                root["statusLine"] = new JsonObject { ["type"] = "command", ["command"] = command };
                return true;
            });
        }
        catch { /* best effort — 상태줄 설치 실패해도 실행은 정상 동작 */ }
    }

    /// <summary>상태줄 끄기: 우리가 설치한 statusLine 만 settings.json 에서 빼고 ps1 을 지운다(사용자 것은 보존).</summary>
    private static void Remove(Profile p)
    {
        try
        {
            ClaudeSettingsJson.Update(ClaudeSettingsJson.PathIn(p.ConfigDir),
                root => root["statusLine"] is { } sl && IsOurs(sl) && root.Remove("statusLine"),
                deleteWhenEmpty: true);

            string ps1 = Path.Combine(p.ConfigDir, ScriptName);
            if (File.Exists(ps1)) File.Delete(ps1);
        }
        catch { /* best effort */ }
    }

    /// <summary>해당 파일이 '우리 것이 아닌' statusLine 을 정의하면 true(주석/후행 콤마 허용).</summary>
    private static bool HasForeignStatusLine(string path) =>
        File.Exists(path) && ClaudeSettingsJson.Read(path)?["statusLine"] is { } sl && !IsOurs(sl);

    /// <summary>statusLine 노드가 우리가 설치한 것(cas-statusline.ps1 참조)인지.</summary>
    private static bool IsOurs(JsonNode? statusLine) =>
        Str((statusLine as JsonObject)?["command"]) is { } cmd && cmd.Contains(ScriptName);

    private static string? Str(JsonNode? node) => node is JsonValue v && v.TryGetValue(out string? s) ? s : null;

    /// <summary>고정 앞부분 "👤 이메일 · 플랜 · 이름"(잔량은 ps1 이 동적으로 덧붙인다). 이메일 없으면 가진 것만.
    /// API 키 계정은 "👤 서버 · API · 이름" — claude 가 한도 정보를 주지 않으므로 잔량 꼬리는 붙지 않는다.</summary>
    private static string BuildPrefix(Profile p)
    {
        List<string> parts = [];
        if (p.Identity is { } identity && !string.IsNullOrWhiteSpace(identity)) parts.Add(identity); // 이메일(API 키 계정은 연결 서버)
        if (p.PlanLabel is var plan && plan != "—") parts.Add(plan);
        if (!string.IsNullOrWhiteSpace(p.Name)) parts.Add(p.Name);
        if (parts.Count == 0) parts.Add("Claude");

        // U+1F464 BUST IN SILHOUETTE + U+00B7 MIDDLE DOT (소스 인코딩 무관하도록 코드포인트로 구성)
        return char.ConvertFromUtf32(0x1F464) + " " + string.Join(" " + (char)0x00B7 + " ", parts);
    }

    /// <summary>
    /// statusLine 스크립트를 만든다. 고정 앞부분과 "주간" 라벨은 UTF-8 바이트 배열로 박고,
    /// claude 가 stdin 으로 주는 JSON 의 rate_limits 에서 five_hour(없으면 seven_day).used_percentage 를 읽어
    /// "· 잔량%" / "· 주간 잔량%" 꼬리를 매 호출마다 덧붙인다(없으면 생략). 0(=사용 0%)을 부재로 오인하지 않게 $null 비교.
    /// 스크립트는 순수 ASCII(바이트 배열 + 코드포인트)라 파일 인코딩/BOM·셸 코드페이지에 의존하지 않는다.
    /// stdin 은 글자가 아니라 바이트로 읽는다 — 콘솔 코드페이지로 읽으면 한글 경로·대화 이름이 깨진 채 상태 파일에 들어간다.
    /// 상태 파일은 임시 이름으로 쓴 뒤 바꿔치기한다(앱이 반쯤 쓰인 파일을 읽지 않게).
    /// </summary>
    private static void WriteScript(string path, string prefix, string weeklyLabel, bool showLine)
    {
        string prefixBytes = string.Join(",", Encoding.UTF8.GetBytes(prefix));
        string weeklyBytes = string.Join(",", Encoding.UTF8.GetBytes(weeklyLabel.Trim() + " "));
        string script = $$"""
            $ErrorActionPreference='SilentlyContinue'
            $b=[byte[]]@()
            try {
              $m=New-Object System.IO.MemoryStream
              [System.Console]::OpenStandardInput().CopyTo($m)
              $b=$m.ToArray()
            } catch { }
            if ($env:{{StatusFileVariable}}) {
              try {
                [System.IO.File]::WriteAllBytes($env:{{StatusFileVariable}}+'.tmp',$b)
                Move-Item -LiteralPath ($env:{{StatusFileVariable}}+'.tmp') -Destination $env:{{StatusFileVariable}} -Force
              } catch { }
              exit 0
            }
            if (-not ${{(showLine ? "true" : "false")}}) { exit 0 }
            $p=[byte[]]({{prefixBytes}})
            $w=[byte[]]({{weeklyBytes}})
            $s=''
            $weekly=$false
            try {
              $in=[System.Text.Encoding]::UTF8.GetString($b)
              if ($in) {
                $rl=($in | ConvertFrom-Json).rate_limits
                $u=$rl.five_hour.used_percentage
                if ($u -eq $null) { $u=$rl.seven_day.used_percentage; $weekly=$true }
                if ($u -ne $null) { $s=[math]::Round([math]::Max(0,100-[double]$u)).ToString()+'%' }
              }
            } catch { }
            $o=[System.Console]::OpenStandardOutput()
            $o.Write($p,0,$p.Length)
            if ($s) {
              $sep=[System.Text.Encoding]::UTF8.GetBytes(' '+[char]0x00B7+' '); $o.Write($sep,0,$sep.Length)
              if ($weekly) { $o.Write($w,0,$w.Length) }
              $sb=[System.Text.Encoding]::UTF8.GetBytes($s); $o.Write($sb,0,$sb.Length)
            }
            $o.Flush()

            """;
        File.WriteAllText(path, script.Replace("\r\n", "\n").Replace("\n", "\r\n"), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }
}
