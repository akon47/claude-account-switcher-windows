using System.IO;

namespace ClaudeAccountSwitcher.Services;

/// <summary>
/// .claude.json 을 고치는 동안 쥐는 잠금. claude 가 쓰는 것과 같은 약속이다: 옆에 <c>.claude.json.lock</c> 폴더를 만든 쪽이 쥐고,
/// 10초 넘게 손대지 않은 폴더는 주인이 죽은 것으로 보고 치운다(2.1.35x 로 확인 — 우리가 쥐고 있으면 claude 가 기다렸다 쓴다).
/// claude 는 잠근 뒤 파일을 다시 읽고 고치므로, 이 잠금 안에서 읽고 쓰면 돌고 있는 claude 와 서로의 변경을 덮지 않는다.
/// </summary>
internal sealed class ClaudeConfigLock : IDisposable
{
    private static readonly TimeSpan Stale = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(1);
    private const int RetryMs = 25;

    private readonly string _path;

    private ClaudeConfigLock(string path) => _path = path;

    /// <summary>잠금을 쥔다. 1초 안에 못 쥐면(claude 가 쓰는 중) null — 부른 쪽이 다음에 다시 한다.</summary>
    public static ClaudeConfigLock? TryAcquire(string configPath)
    {
        string path = configPath + ".lock";
        long deadline = Environment.TickCount64 + (long)Wait.TotalMilliseconds;
        while (true)
        {
            // Directory.CreateDirectory 는 이미 있어도 성공한다 — "내가 만들었다"를 알려면 직접 부른다.
            if (Controls.NativeMethods.CreateDirectory(path, IntPtr.Zero)) return new ClaudeConfigLock(path);
            if (Directory.Exists(path) && DateTime.UtcNow - Directory.GetLastWriteTimeUtc(path) > Stale) Remove(path);
            if (Environment.TickCount64 >= deadline) return null;
            Thread.Sleep(RetryMs);
        }
    }

    public void Dispose() => Remove(_path);

    private static void Remove(string path)
    {
        try { Directory.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* 남아도 10초 뒤에는 누구나 치운다 */ }
    }
}
