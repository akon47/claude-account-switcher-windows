using System.IO;
using System.Text;
using ClaudeAccountSwitcher.Controls;

namespace ClaudeAccountSwitcher.Services;

/// <summary>
/// 설정 파일을 통째로 바꿔 쓴다: 옆의 임시 파일에 다 적은 뒤 바꿔 끼운다. 제자리에서 덮어쓰면 쓰는 도중에 앱이 꺼지거나 PC 가 꺼질 때
/// 반쯤 적힌 파일이 남는데, claude 는 읽을 수 없는 설정 파일을 만나면 로그인·온보딩부터 다시 시작한다.
/// </summary>
internal static class SafeFile
{
    public static void WriteAllText(string path, string text) => WriteAllBytes(path, Encoding.UTF8.GetBytes(text));

    public static void WriteAllBytes(string path, byte[] content)
    {
        // 링크로 걸어 둔 파일(설정을 다른 곳에 두고 가리키게 한 경우)은 바꿔 끼우면 링크가 보통 파일로 바뀐다 — 그대로 덮어쓴다.
        if (File.Exists(path) && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
        {
            File.WriteAllBytes(path, content);
            return;
        }

        string temp = path + ".cas-tmp";
        File.WriteAllBytes(temp, content);
        try
        {
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 다른 프로그램이 그 파일을 "지우기는 안 됨"으로 열어 두었다 — 바꿔 끼울 수 없으니 예전처럼 덮어쓴다.
            try { File.Delete(temp); } catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { /* 남아도 다음에 덮인다 */ }
            File.WriteAllBytes(path, content);
        }
    }

    /// <summary>
    /// <paramref name="source"/> 의 사본으로 <paramref name="destination"/> 을 바꾼다. 읽는 쪽(claude)이 반쯤 적힌 파일을 보지 않게 옆에 적은 뒤
    /// 바꿔 끼우고, 바꿔 끼울 수 없으면(누가 지우기를 막고 열어 두었다) 덮어쓴다. 실패하면 임시 사본을 남기지 않는다(로그인이 들어 있다).
    /// </summary>
    public static void CopyOver(string source, string destination)
    {
        string temp = destination + ".cas-tmp";
        try
        {
            File.Copy(source, temp, overwrite: true);
            ClearReadOnly(temp); // 읽기 전용까지 베끼면 다음에 바꾸지도 지우지도 못한다
            try { File.Move(temp, destination, overwrite: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { File.Copy(source, destination, overwrite: true); }
        }
        finally
        {
            try { File.Delete(temp); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* 남아도 다음에 덮인다 */ }
        }
    }

    public static void ClearReadOnly(string path)
    {
        var attributes = File.GetAttributes(path);
        if (attributes.HasFlag(FileAttributes.ReadOnly)) File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
    }

    /// <summary>두 경로가 한 파일인지(하드 링크 · 심볼릭 링크 · 연결한 폴더를 거친 것). 둘 중 하나라도 없으면 false, 알아낼 수 없으면 예외.</summary>
    public static bool IsSame(string a, string b) => File.Exists(a) && File.Exists(b) && Identity(a) == Identity(b);

    private static (uint Volume, uint High, uint Low) Identity(string path)
    {
        using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return NativeMethods.GetFileInformationByHandle(handle, out var info)
            ? (info.VolumeSerialNumber, info.FileIndexHigh, info.FileIndexLow) : throw new IOException($"Cannot identify {path}");
    }

    /// <summary>백업 폴더에서 그 꼴의 파일을 새것부터 <paramref name="keep"/>개만 남긴다.</summary>
    public static void Prune(string directory, string pattern, int keep)
    {
        try
        {
            foreach (var old in new DirectoryInfo(directory).GetFiles(pattern).OrderByDescending(f => f.LastWriteTimeUtc).Skip(keep))
            {
                try { old.Delete(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* 다음에 */ }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* best effort */ }
    }
}
