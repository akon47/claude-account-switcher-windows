using System.IO;
using System.Text.Json;
using ClaudeAccountSwitcher.Models;

namespace ClaudeAccountSwitcher.Services.Terminal;

/// <summary>
/// 호스트가 쥐고 있는 탭 하나를 적은 기록(<c>terminal\hosts\&lt;id&gt;.json</c>). 앱이 꺼졌다 켜져도 어떤 계정의 어떤 탭이 돌고 있는지
/// 알 수 있게 한다. 탭을 띄울 때 앱이 쓰고, 프로그램이 끝나면 호스트가(또는 탭을 닫을 때 앱이) 지운다.
/// </summary>
public sealed class TerminalRecord
{
    public string Id { get; set; } = "";
    public string ProfileId { get; set; } = "";
    public TerminalKind Kind { get; set; }
    public string FileName { get; set; } = "";
    public string Arguments { get; set; } = "";
    public string WorkingDirectory { get; set; } = "";
    public DateTime StartedAt { get; set; }

    /// <summary>사용자가 붙인 탭 이름(없으면 null).</summary>
    public string? Name { get; set; }

    public static string PathOf(string id) => Path.Combine(AppPaths.TerminalRecordsDir, id + ".json");

    public static void Save(TerminalSession session, ShellCommand command)
    {
        Directory.CreateDirectory(AppPaths.TerminalRecordsDir);
        TerminalRecord record = new()
        {
            Id = session.Id,
            ProfileId = session.Profile.Id,
            Kind = session.Kind,
            FileName = command.FileName,
            Arguments = command.Arguments,
            WorkingDirectory = command.WorkingDirectory,
            StartedAt = DateTime.Now,
            Name = session.CustomName,
        };
        SafeFile.WriteAllText(PathOf(session.Id), JsonSerializer.Serialize(record));
    }

    /// <summary>적혀 있는 탭의 이름을 바꾼다. 기록이 없는 탭(앱이 직접 쥔 탭 · 이미 끝난 탭)이면 아무것도 하지 않는다.</summary>
    public static void Rename(string id, string? name)
    {
        try
        {
            string path = PathOf(id);
            if (!File.Exists(path) || JsonSerializer.Deserialize<TerminalRecord>(File.ReadAllText(path)) is not { } record || record.Name == name) return;
            record.Name = name;
            SafeFile.WriteAllText(path, JsonSerializer.Serialize(record));
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { /* 이름은 이번 실행 동안만 남는다 */ }
    }

    public static void Delete(string id)
    {
        try { File.Delete(PathOf(id)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* 남으면 다음에 켜질 때 치운다 */ }
    }

    /// <summary>적혀 있는 탭들.</summary>
    public static IReadOnlyList<TerminalRecord> LoadAll() => ReadFolder<TerminalRecord>(AppPaths.TerminalRecordsDir, record => record.Id.Length > 0);

    /// <summary>
    /// 폴더의 기록을 모두 읽는다. 깨진 기록은 지운다. 다른 프로그램(백신 · 색인)이 잠깐 잡고 있는 것은 조금 기다렸다 다시 읽고,
    /// 그래도 안 되면 건너뛰되 지우지 않는다 — 지우면 돌고 있는 탭을 잃는다.
    /// </summary>
    internal static List<T> ReadFolder<T>(string folder, Func<T, bool> valid) where T : class
    {
        List<T> records = [];
        if (!Directory.Exists(folder)) return records;
        foreach (string file in Directory.EnumerateFiles(folder, "*.json"))
        {
            for (int attempt = 0; attempt < 5; attempt++)
            {
                try
                {
                    if (JsonSerializer.Deserialize<T>(File.ReadAllText(file)) is { } record && valid(record)) records.Add(record);
                    else File.Delete(file);
                    break;
                }
                catch (JsonException)
                {
                    try { File.Delete(file); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* 다음에 다시 */ }
                    break;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Thread.Sleep(40); }
            }
        }
        return records;
    }

    /// <summary>이 기록의 탭을 다시 만들 명령(폴더·표시용). 프로그램은 이미 호스트가 돌리고 있다.</summary>
    public ShellCommand ToCommand() => new(FileName, Arguments, WorkingDirectory, null);
}

/// <summary>
/// 터미널 호스트 실행 파일을 찾는다. 앱과 함께 설치된 것(<c>&lt;앱 폴더&gt;\terminal-host\</c>)을 설치 폴더 밖
/// (<see cref="AppPaths.TerminalHostDir"/>)으로 복사해 거기서 띄운다 — 호스트는 앱이 업데이트되는 동안에도 돌고 있어야 하는데,
/// 설치 폴더의 파일을 물고 있으면 설치 프로그램이 그 폴더를 바꾸지 못한다. 빌드마다 다른 폴더에 두어, 도는 호스트의 파일을
/// 덮어쓰지 않는다. 호스트가 들어 있지 않은 빌드(개발 빌드)면 null — 그때는 앱이 가상 콘솔을 직접 쥔다.
/// </summary>
public static class TerminalHostLocator
{
    private static string? _resolved;

    /// <summary>호스트를 쓰지 않는다(화면 확인용 실행 — 띄우고 곧 끝나므로 호스트를 남기면 안 된다).</summary>
    public static bool Disabled { get; set; }

    public static string? Resolve()
    {
        if (Disabled) return null;
        if (_resolved is not null && File.Exists(_resolved)) return _resolved;

        string source = Path.Combine(AppContext.BaseDirectory, "terminal-host", HostProtocol.HostFileName);
        if (!File.Exists(source)) return null;
        try
        {
            FileInfo info = new(source);
            string folder = Path.Combine(AppPaths.TerminalHostDir, $"{info.Length:x}-{info.LastWriteTimeUtc.Ticks:x}");
            string target = Path.Combine(folder, HostProtocol.HostFileName);
            if (!File.Exists(target))
            {
                Directory.CreateDirectory(folder);
                string staging = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
                File.Copy(source, staging);
                try { File.Move(staging, target); }
                catch (IOException) when (File.Exists(target)) { File.Delete(staging); } // 다른 실행이 먼저 놓았다
            }
            PruneOthers(folder);
            return _resolved = target;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null; // 복사하지 못했다 — 앱이 직접 쥔다
        }
    }

    /// <summary>예전 빌드의 폴더를 치운다. 그 호스트가 아직 돌고 있으면 파일이 잠겨 지워지지 않는다 — 그대로 두고 다음에 다시 본다.</summary>
    private static void PruneOthers(string current)
    {
        foreach (string folder in Directory.EnumerateDirectories(AppPaths.TerminalHostDir))
        {
            if (string.Equals(folder, current, StringComparison.OrdinalIgnoreCase)) continue;
            try { Directory.Delete(folder, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* 도는 중 */ }
        }
    }
}
