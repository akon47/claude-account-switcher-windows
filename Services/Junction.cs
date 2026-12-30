using System.ComponentModel;
using System.IO;
using System.Text;

namespace ClaudeAccountSwitcher.Services;

/// <summary>
/// 폴더 연결(정션). 심볼릭 링크와 달리 관리자 권한이나 개발자 모드가 필요 없다. .NET 에는 만드는 함수가 없어 직접 만든다.
/// </summary>
public static class Junction
{
    private const uint GenericWrite = 0x40000000, OpenExisting = 3, FileFlagBackupSemantics = 0x02000000, FileFlagOpenReparsePoint = 0x00200000;
    private const uint FsctlSetReparsePoint = 0x000900A4, MountPointTag = 0xA0000003;

    /// <summary><paramref name="link"/> 를 <paramref name="target"/> 폴더로 잇는다. 그 자리에 이미 무언가 있으면 예외.</summary>
    public static void Create(string link, string target)
    {
        target = Path.GetFullPath(target);
        if (target.StartsWith(@"\\", StringComparison.Ordinal)) throw new IOException("A junction cannot point to a network path.");
        if (Path.Exists(link)) throw new IOException($"Already exists: {link}");
        Directory.CreateDirectory(link);
        try
        {
            using var handle = Controls.NativeMethods.CreateFile(link, GenericWrite, 7, 0, OpenExisting, FileFlagBackupSemantics | FileFlagOpenReparsePoint, 0);
            if (handle.IsInvalid) throw new Win32Exception();
            byte[] data = BuildReparseData(target);
            if (!Controls.NativeMethods.DeviceIoControl(handle, FsctlSetReparsePoint, data, data.Length, 0, 0, out _, 0)) throw new Win32Exception();
        }
        catch
        {
            Directory.Delete(link); // 비어 있는 폴더다
            throw;
        }
    }

    /// <summary>연결(정션·심볼릭 링크)인지.</summary>
    public static bool IsLink(string path)
    {
        try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    /// <summary>연결이 가리키는 폴더(연결이 아니면 null).</summary>
    public static string? TargetOf(string path) => IsLink(path) ? new DirectoryInfo(path).LinkTarget : null;

    /// <summary>연결만 지운다(가리키는 폴더와 그 안의 파일은 그대로). 연결이 아니면 아무것도 하지 않는다.</summary>
    public static void Remove(string link)
    {
        if (IsLink(link)) Directory.Delete(link, recursive: false);
    }

    /// <summary>
    /// 폴더를 통째로 지운다. 안에 있는 연결은 먼저 떼어 낸다 — .NET 의 재귀 삭제는 연결을 따라가지는 않지만, 만나면 예외를 내고
    /// 폴더를 남긴다(2026-12 확인). 계정 폴더에는 공통 설정의 연결(<see cref="SharedConfig"/>)이 있을 수 있어 이 길로 지운다.
    /// </summary>
    public static void DeleteTree(string folder)
    {
        RemoveLinks(folder);
        try { Directory.Delete(folder, recursive: true); }
        catch (UnauthorizedAccessException)
        {
            // 읽기 전용 파일(git 저장소의 객체 등)은 그대로는 지워지지 않는다 — 표시를 떼고 한 번 더.
            foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.AllDirectories).Where(f => f.IsReadOnly)) file.IsReadOnly = false;
            Directory.Delete(folder, recursive: true);
        }
    }

    private static void RemoveLinks(string folder)
    {
        foreach (string child in Directory.GetDirectories(folder))
        {
            if (IsLink(child)) Remove(child);
            else RemoveLinks(child);
        }
    }

    // REPARSE_DATA_BUFFER(마운트 지점): 태그 · 길이 · 예약 · 실제 경로의 자리/길이 · 보이는 경로의 자리/길이 · 두 경로(각각 널로 끝난다).
    private static byte[] BuildReparseData(string target)
    {
        byte[] real = Encoding.Unicode.GetBytes(@"\??\" + target), shown = Encoding.Unicode.GetBytes(target);
        using MemoryStream stream = new();
        using BinaryWriter writer = new(stream);
        writer.Write(MountPointTag);
        writer.Write((ushort)(8 + real.Length + 2 + shown.Length + 2));
        writer.Write((ushort)0);
        writer.Write((ushort)0);
        writer.Write((ushort)real.Length);
        writer.Write((ushort)(real.Length + 2));
        writer.Write((ushort)shown.Length);
        writer.Write(real);
        writer.Write((ushort)0);
        writer.Write(shown);
        writer.Write((ushort)0);
        writer.Flush();
        return stream.ToArray();
    }
}
