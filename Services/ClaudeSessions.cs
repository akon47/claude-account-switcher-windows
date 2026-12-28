using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace ClaudeAccountSwitcher.Services;

/// <summary>
/// 설정 폴더에서 지금 돌고 있는 claude 를 센다. claude 는 실행 중인 프로세스마다 <c>&lt;configdir&gt;\sessions\&lt;pid&gt;.json</c>
/// (pid + 프로세스 시작 시각 procStart)을 남긴다. 프로세스 이름만 보면 격리 창·세션 유지 한마디까지 섞이지만, 이 파일은
/// "이 설정 폴더(= 이 로그인)를 쓰는" claude 만 가리킨다. 끝난 프로세스의 파일이 남아 있어도 pid·시작 시각으로 걸러낸다.
/// </summary>
public static class ClaudeSessions
{
    /// <summary>이 설정 폴더를 쓰는 살아 있는 claude 프로세스 수.</summary>
    public static int LiveCount(string configDir)
    {
        string dir = Path.Combine(configDir, "sessions");
        if (!Directory.Exists(dir)) return 0;
        int count = 0;
        try
        {
            foreach (string file in Directory.EnumerateFiles(dir, "*.json"))
            {
                if (IsLive(file)) count++;
            }
        }
        catch { /* 접근 실패 — 아는 만큼만 */ }
        return count;
    }

    /// <summary>이 설정 폴더에서 지금 돌고 있는 대화들의 ID · 작업 폴더 · claude 버전.</summary>
    public static IReadOnlyList<(string SessionId, string Folder, string? Version)> LiveSessions(string configDir)
    {
        string dir = Path.Combine(configDir, "sessions");
        List<(string, string, string?)> found = [];
        if (!Directory.Exists(dir)) return found;
        foreach (string file in Directory.EnumerateFiles(dir, "*.json"))
        {
            if (!IsLive(file)) continue;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(file));
                if (doc.RootElement.TryGetProperty("sessionId", out var id) && id.GetString() is { Length: > 0 } session)
                    found.Add((session, Text(doc.RootElement, "cwd") ?? "", Text(doc.RootElement, "version")));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { /* 방금 끝났거나 쓰는 중 */ }
        }
        return found;

        static string? Text(JsonElement root, string name) => root.TryGetProperty(name, out var value) ? value.GetString() : null;
    }

    private static bool IsLive(string file)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            var root = doc.RootElement;
            if (!root.TryGetProperty("pid", out var p) || !p.TryGetInt32(out int pid)) return false;

            using var proc = Process.GetProcessById(pid);
            if (proc.HasExited) return false;

            // pid 는 재사용된다 → 기록된 시작 시각(FILETIME)과 실제 시작 시각이 맞을 때만 같은 프로세스로 본다.
            if (root.TryGetProperty("procStart", out var ps) && long.TryParse(ps.ToString(), out long fileTime))
            {
                long actual = proc.StartTime.ToFileTimeUtc();
                return Math.Abs(actual - fileTime) < TimeSpan.TicksPerSecond * 2;
            }
            return proc.ProcessName.StartsWith("claude", StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; } // 끝난 pid(ArgumentException)·접근 거부·깨진 파일
    }
}
