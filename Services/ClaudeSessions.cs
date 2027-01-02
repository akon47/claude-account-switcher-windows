using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace ClaudeAccountSwitcher.Services;

/// <summary>돌고 있는 대화 하나.</summary>
/// <param name="Version">돌고 있는 claude 의 버전 — 설치된 것은 그 사이 더 새것으로 바뀌었을 수 있다.</param>
/// <param name="RunsShell">대화는 쉬고 있지만 뒤에서 명령(개발 서버 등)이 돌고 있다. claude 를 끄면 함께 꺼진다.</param>
/// <param name="Pid">그 claude 의 프로세스 번호.</param>
/// <param name="AsksUser">사용자에게 무엇을 물으며(권한 확인 등) 멈춰 있다. 훅보다 먼저 적힌다.</param>
public sealed record LiveSession(string SessionId, string Folder, string? Version, bool RunsShell, bool AsksUser = false, int Pid = 0);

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

    /// <summary>이 설정 폴더에서 지금 돌고 있는 대화들.</summary>
    public static IReadOnlyList<LiveSession> LiveSessions(string configDir)
    {
        string dir = Path.Combine(configDir, "sessions");
        List<LiveSession> found = [];
        if (!Directory.Exists(dir)) return found;
        foreach (string file in Directory.EnumerateFiles(dir, "*.json"))
        {
            try
            {
                if (!IsLive(file)) continue;
                using var doc = Read(file);
                if (doc is null) continue;
                if (doc.RootElement.TryGetProperty("sessionId", out var id) && id.GetString() is { Length: > 0 } session)
                    found.Add(new(session, Text(doc.RootElement, "cwd") ?? "", Text(doc.RootElement, "version"), Text(doc.RootElement, "status") == "shell",
                        Text(doc.RootElement, "status") == "waiting", doc.RootElement.TryGetProperty("pid", out var pid) && pid.TryGetInt32(out int number) ? number : 0));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { /* 방금 끝났거나 쓰는 중 */ }
        }
        return found;

        static string? Text(JsonElement root, string name) => root.TryGetProperty(name, out var value) ? value.GetString() : null;
    }

    /// <summary>
    /// 탭이 띄운 대화를 찾는다: 대화 ID 를 알면 그것, 모르면(상태줄을 직접 꾸민 계정은 알려 주지 않는다) 그 폴더에서 도는 대화가 하나뿐일 때 그것.
    /// </summary>
    public static LiveSession? Find(IReadOnlyList<LiveSession> live, string? sessionId, string folder)
    {
        if (sessionId is not null) return live.FirstOrDefault(s => s.SessionId == sessionId);
        var here = live.Where(s => string.Equals(Path.TrimEndingDirectorySeparator(s.Folder), Path.TrimEndingDirectorySeparator(folder), StringComparison.OrdinalIgnoreCase)).ToList();
        return here.Count == 1 ? here[0] : null;
    }

    // claude 는 상태가 바뀔 때마다 이 파일을 제자리에서 다시 쓴다 — 그 순간에 걸리면 잠겨 있거나 반만 적혀 있다. 잠깐 뒤에 다시 읽는다.
    private static JsonDocument? Read(string file)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                using FileStream stream = new(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                return JsonDocument.Parse(stream);
            }
            catch (FileNotFoundException) { return null; }
            catch (Exception ex) when (ex is IOException or JsonException && attempt < 2) { Thread.Sleep(20); }
            catch (Exception ex) when (ex is IOException or JsonException) { return null; }
        }
    }

    private static bool IsLive(string file)
    {
        try
        {
            using var doc = Read(file);
            if (doc is null) return IsLiveByName(file);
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

    // 끝내 읽지 못한 파일: 이름의 pid 가 살아 있고 이 파일이 적히기 전부터 돌고 있었으면(pid 를 물려받은 딴 프로그램이 아니다) 도는 것으로 본다.
    // "끝났다"로 읽으면 쓰고 있는 로그인을 바꾸면서도 알리지 않는다.
    private static bool IsLiveByName(string file)
    {
        if (!File.Exists(file) || !int.TryParse(Path.GetFileNameWithoutExtension(file), out int pid)) return false;
        using var proc = Process.GetProcessById(pid);
        return !proc.HasExited && proc.StartTime.ToUniversalTime() <= File.GetLastWriteTimeUtc(file);
    }
}
