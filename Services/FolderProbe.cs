using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;

namespace ClaudeAccountSwitcher.Services;

/// <summary>
/// 폴더가 있는지 화면을 멈추지 않고 묻는다. 꺼진 NAS·끊긴 VPN 의 네트워크 폴더(<c>\\서버\공유</c> · 연결한 드라이브)는 "없다"는 답이 오기까지
/// 20초 넘게 걸리고, Windows 는 그 답을 20초쯤밖에 기억하지 않는다 — 메뉴를 그릴 때마다 물으면 앱이 거듭 멈춘다.
/// 이 PC 의 폴더는 그 자리에서 묻는다.
/// </summary>
public static class FolderProbe
{
    private static readonly TimeSpan Fresh = TimeSpan.FromSeconds(20);

    /// <summary>열기 직전에 네트워크 폴더의 답을 기다리는 시간. 잠든 NAS 가 깨어날 만큼은 기다린다.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(8);

    private static readonly ConcurrentDictionary<string, (bool Exists, long At)> Known = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, Task<bool>> Asking = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>실제로 묻는 함수(시험에서 느린 서버를 흉내 낸다).</summary>
    public static Func<string, bool> Ask { get; set; } = Directory.Exists;

    /// <summary>목록에 보일 폴더인지. 네트워크 폴더는 뒤에서 물어 두고, 아직 답이 없으면 있는 것으로 친다(기다리지 않는다).</summary>
    public static bool MayExist(string path)
    {
        if (!IsRemote(path)) return Directory.Exists(path);
        if (Known.TryGetValue(path, out var known) && Stopwatch.GetElapsedTime(known.At) < Fresh) return known.Exists;
        _ = AskInBackground(path);
        return true;
    }

    /// <summary>그 폴더를 열기 직전에. 네트워크 폴더는 뒤에서 묻고, 오래 답이 없으면 없는 것으로 친다.</summary>
    public static async Task<bool> ExistsAsync(string path)
    {
        if (!IsRemote(path)) return Directory.Exists(path);
        var answer = AskInBackground(path);
        return await Task.WhenAny(answer, Task.Delay(Patience)) == answer && await answer;
    }

    // 같은 폴더를 겹쳐 묻지 않는다: 답이 늦는 서버에 스레드가 쌓인다.
    private static Task<bool> AskInBackground(string path) => Asking.GetOrAdd(path, static p => Task.Run(() =>
    {
        try
        {
            bool exists = Ask(p);
            Known[p] = (exists, Stopwatch.GetTimestamp());
            return exists;
        }
        finally { Asking.TryRemove(p, out _); }
    }));

    private static bool IsRemote(string path)
    {
        if (path.StartsWith(@"\\", StringComparison.Ordinal)) return true;
        try { return Path.GetPathRoot(path) is { Length: > 0 } root && new DriveInfo(root).DriveType == DriveType.Network; }
        catch (Exception ex) when (ex is ArgumentException or IOException) { return false; }
    }
}
