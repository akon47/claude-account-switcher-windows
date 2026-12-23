using System.IO;

namespace ClaudeAccountSwitcher.Services;

/// <summary>폴더가 git 저장소 안인지. <c>claude --worktree</c> 는 저장소 안에서만 된다.</summary>
public static class GitFolder
{
    /// <summary>이 폴더나 상위 폴더에 .git(폴더, 또는 worktree·서브모듈의 파일)이 있는지.</summary>
    public static bool IsRepository(string? folder)
    {
        try
        {
            for (DirectoryInfo? dir = folder is null ? null : new(folder); dir is not null; dir = dir.Parent)
            {
                string git = Path.Combine(dir.FullName, ".git");
                if (Directory.Exists(git) || File.Exists(git)) return true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { /* 볼 수 없으면 아닌 것으로 */ }
        return false;
    }
}
