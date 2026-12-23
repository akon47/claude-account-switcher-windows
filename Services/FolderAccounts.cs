using System.IO;
using ClaudeAccountSwitcher.Models;

namespace ClaudeAccountSwitcher.Services;

/// <summary>폴더마다 정해 둔 계정을 찾고 바꾼다. 하위 폴더는 가장 가까운 상위 폴더의 것을 따른다.</summary>
public static class FolderAccounts
{
    /// <summary>이 폴더에 정해 둔 계정. 없거나 그 계정이 지워졌으면 null.</summary>
    public static Profile? Find(AppData data, string folder)
    {
        string target = Normalize(folder);
        foreach (var rule in data.FolderAccounts.Where(r => Contains(Normalize(r.Path), target)).OrderByDescending(r => Normalize(r.Path).Length))
        {
            if (data.Profiles.FirstOrDefault(p => p.Id == rule.ProfileId) is { } profile) return profile;
        }
        return null;
    }

    /// <summary>바로 이 폴더에 정해 둔 것(상위 폴더의 것은 치지 않는다).</summary>
    public static FolderAccount? Exact(AppData data, string folder) =>
        data.FolderAccounts.FirstOrDefault(r => string.Equals(Normalize(r.Path), Normalize(folder), StringComparison.OrdinalIgnoreCase));

    public static void Set(AppData data, string folder, string profileId)
    {
        if (Exact(data, folder) is { } rule) rule.ProfileId = profileId;
        else data.FolderAccounts.Add(new FolderAccount { Path = Normalize(folder), ProfileId = profileId });
    }

    public static void Remove(AppData data, string folder) =>
        data.FolderAccounts.RemoveAll(r => string.Equals(Normalize(r.Path), Normalize(folder), StringComparison.OrdinalIgnoreCase));

    private static bool Contains(string parent, string folder) =>
        folder.StartsWith(parent, StringComparison.OrdinalIgnoreCase)
        && (folder.Length == parent.Length || parent.EndsWith('\\') || folder[parent.Length] == '\\');

    // 드라이브 루트(C:\)의 역슬래시는 남기고, 그 밖에는 끝의 역슬래시를 뗀다.
    private static string Normalize(string path)
    {
        try { return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException) { return path; }
    }
}
