using System.IO;

namespace ClaudeAccountSwitcher.Services;

/// <summary>
/// 다른 프로그램이 쓰고 있는 파일을 서로 막지 않고 읽는다. .NET 이 평소에 여는 방식(File.Copy · StreamReader · zip 에 넣기)은 읽는 동안 남의
/// 쓰기를 막고, 남이 쓰려고 열어 둔 파일은 아예 열지 못한다 — 대화 파일은 claude 가 이어 적는 중일 수 있으니 언제나 이 길로 연다.
/// </summary>
internal static class SharedFile
{
    private const int DiskFull = unchecked((int)0x80070070), HandleDiskFull = unchecked((int)0x80070027);

    public static FileStream Open(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    /// <summary>
    /// 사본을 만든다(수정 시각은 원본 그대로). 옆에 다 적은 뒤 바꿔 끼우므로 도중에 멈춰도 반쪽 파일이 남지 않는다. 그 자리의 파일은 덮어쓴다.
    /// </summary>
    public static void Copy(string source, string destination, CancellationToken cancel = default)
    {
        string temp = destination + ".cas-tmp";
        try
        {
            using (FileStream from = Open(source))
            using (FileStream to = new(temp, FileMode.Create, FileAccess.Write))
            {
                if (!CopyTo(from, to, cancel)) throw new IOException($"Could not read: {source}");
            }
            File.SetLastWriteTimeUtc(temp, File.GetLastWriteTimeUtc(source));
            try { File.Move(temp, destination, overwrite: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 누가 "지우기는 안 됨"으로 열어 두어 바꿔 끼울 수 없다 — 그 자리에 덮어쓴다.
                File.Copy(temp, destination, overwrite: true);
            }
        }
        finally
        {
            try { File.Delete(temp); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* 남아도 다음에 덮인다 */ }
        }
    }

    /// <summary>
    /// 연 순간의 길이까지만 옮긴다(계속 자라는 파일을 끝없이 쫓아가지 않는다). 도중에 <b>읽지</b> 못하면 false — 쓰기 실패(디스크가 참)는
    /// 그대로 예외로 올라간다.
    /// </summary>
    public static bool CopyTo(FileStream from, Stream to, CancellationToken cancel = default)
    {
        byte[] buffer = new byte[128 * 1024];
        for (long left = from.Length; left > 0;)
        {
            cancel.ThrowIfCancellationRequested();
            int read;
            try { read = from.Read(buffer, 0, (int)Math.Min(buffer.Length, left)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
            if (read == 0) break;
            to.Write(buffer, 0, read);
            left -= read;
        }
        return true;
    }

    /// <summary>파일 하나만의 문제인지(잠김 · 권한). 디스크가 찬 것은 나머지도 다 실패하므로 아니다.</summary>
    public static bool IsOneFileProblem(Exception ex) =>
        ex is UnauthorizedAccessException || (ex is IOException && ex.HResult is not (DiskFull or HandleDiskFull));
}
