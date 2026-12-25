using System.IO;

namespace ClaudeAccountSwitcher.Services;

/// <summary>
/// 설정 파일을 통째로 바꿔 쓴다: 옆의 임시 파일에 다 적은 뒤 바꿔 끼운다. 제자리에서 덮어쓰면 쓰는 도중에 앱이 꺼지거나 PC 가 꺼질 때
/// 반쯤 적힌 파일이 남는데, claude 는 읽을 수 없는 설정 파일을 만나면 로그인·온보딩부터 다시 시작한다.
/// </summary>
internal static class SafeFile
{
    public static void WriteAllText(string path, string text)
    {
        // 링크로 걸어 둔 파일(설정을 다른 곳에 두고 가리키게 한 경우)은 바꿔 끼우면 링크가 보통 파일로 바뀐다 — 그대로 덮어쓴다.
        if (File.Exists(path) && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
        {
            File.WriteAllText(path, text);
            return;
        }

        string temp = path + ".cas-tmp";
        File.WriteAllText(temp, text);
        try
        {
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 다른 프로그램이 그 파일을 "지우기는 안 됨"으로 열어 두었다 — 바꿔 끼울 수 없으니 예전처럼 덮어쓴다.
            try { File.Delete(temp); } catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { /* 남아도 다음에 덮인다 */ }
            File.WriteAllText(path, text);
        }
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
