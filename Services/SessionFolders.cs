using System.IO;
using ClaudeAccountSwitcher.Models;
using ClaudeAccountSwitcher.Services.Terminal;

namespace ClaudeAccountSwitcher.Services;

/// <summary>대화에 적힌 작업 폴더가 이 PC 에 있는지 안전하게 확인한다.</summary>
internal static class SessionFolders
{
    /// <summary>
    /// 이 대화의 작업 폴더가 있는지 물어봐도 되는지. 번들·백업에서 왔거나 다른 폴더에서 옮겨 온 대화는 적힌 경로를 남이 썼을 수 있다 — 네트워크 경로
    /// (<c>\\서버\공유</c>)는 있는지 묻는 것만으로 그 서버에 Windows 로그인 정보를 내밀므로, 사용자가 이미 쓰는 공유
    /// (<paramref name="knownFolders"/>)가 아니면 묻지 않고 없는 것으로 친다.
    /// </summary>
    public static bool MayAsk(SessionEntry entry, IReadOnlyList<string> knownFolders)
    {
        if (string.IsNullOrEmpty(entry.Cwd)) return false;
        bool ours = !entry.IsFromBundle && !entry.IsBackup && ProjectFolderEncoder.Matches(entry.Cwd, entry.ProjectFolder);
        if (!ours)
        {
            string full;
            try { full = Path.GetFullPath(entry.Cwd); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException) { return false; }
            if (!Path.IsPathFullyQualified(entry.Cwd)) return false;
            if (!TerminalPaths.MayProbe(full, "") && !knownFolders.Any(known => TerminalPaths.MayProbe(full, known))) return false;
        }
        return true;
    }

    /// <summary>이 대화의 작업 폴더가 있는지(<see cref="MayAsk"/> 면 물어본다). 네트워크 폴더는 오래 걸릴 수 있어 화면 스레드에서는 부르지 않는다.</summary>
    public static bool Exists(SessionEntry entry, IReadOnlyList<string> knownFolders) => MayAsk(entry, knownFolders) && Directory.Exists(entry.Cwd);
}
