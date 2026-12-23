using System.IO;
using System.Text.Json;
using ClaudeAccountSwitcher.Models;

namespace ClaudeAccountSwitcher.Services.Terminal;

/// <summary>
/// 열어 둔 대화 탭 하나를 적은 것(<c>terminal\tabs\&lt;id&gt;.json</c>): 어느 계정으로 어느 폴더에서 어떤 대화를 하고 있었는지.
/// PC 를 끄면 탭의 프로그램은(호스트까지) 모두 끝난다 — 다음에 앱이 켜질 때 이 기록을 보고 같은 자리에 다시 열어 하던 대화를 잇는다
/// (<see cref="TerminalService.RestoreSessions"/>). 탭 Id 가 그대로라 적어 둔 배치(어느 칸의 몇째 탭)도 그대로 맞는다.
/// <para>
/// 탭이 열릴 때 적고, 대화가 바뀌면(claude 가 알려 주는 대화 ID) 고쳐 적고, <b>사용자가 탭을 닫았거나 프로그램이 스스로 끝났을 때만</b> 지운다.
/// PC 가 꺼지는 중에 끝난 것은 지우지 않는다(<see cref="TerminalService.SystemShuttingDown"/>).
/// </para>
/// </summary>
public sealed record RememberedTab
{
    public string Id { get; init; } = "";
    public string ProfileId { get; init; } = "";
    public string WorkingDirectory { get; init; } = "";

    /// <summary>하고 있던 대화(claude 가 상태로 알려 준 것). 아직 한 번도 알려 오지 않았으면 null.</summary>
    public string? SessionId { get; init; }

    /// <summary>사용자가 붙인 탭 이름(없으면 null).</summary>
    public string? Name { get; init; }

    /// <summary>권한 확인 없이 실행하던 탭인지 — 다시 열 때 같은 방식으로 연다(묻지 않는다).</summary>
    public bool SkipPermissions { get; init; }

    /// <summary>다른 계정에서 가져온 대화를 잇던 탭인지(<c>--allow-account-switch</c>) — 다시 열 때도 붙여야 claude 가 되묻지 않는다.</summary>
    public bool AllowAccountSwitch { get; init; }

    private static string PathOf(string id) => Path.Combine(AppPaths.TerminalTabsDir, id + ".json");

    /// <summary>탭의 지금 모습. 대화 ID 를 아직 듣지 못했으면 앞서 적어 둔 것(<paramref name="known"/>)을 그대로 둔다.</summary>
    public static RememberedTab From(TerminalSession session, RememberedTab? known) => new()
    {
        Id = session.Id,
        ProfileId = session.Profile.Id,
        WorkingDirectory = session.WorkingDirectory,
        SessionId = session.Status?.SessionId is { Length: > 0 } id ? id : known?.SessionId,
        Name = session.CustomName,
        SkipPermissions = session.Command.Arguments.Contains("--dangerously-skip-permissions", StringComparison.Ordinal),
        AllowAccountSwitch = session.Command.Arguments.Contains("--allow-account-switch", StringComparison.Ordinal),
    };

    /// <summary>
    /// 다시 열 때 이을 대화. 그 계정 폴더에 대화 기록이 남아 있을 때만 돌려준다 — 한 마디도 주고받지 않았거나 보관 기간이 지나
    /// 지워졌으면 null(그때는 같은 폴더에서 새 대화로 연다). 대화 ID 는 명령줄에 들어가므로 생긴 꼴도 확인한다.
    /// </summary>
    public string? ResumableSession(Profile profile) =>
        Guid.TryParse(SessionId, out _)
        && File.Exists(Path.Combine(profile.ConfigDir, "projects", ProjectFolderEncoder.Encode(WorkingDirectory), SessionId + ".jsonl"))
            ? SessionId
            : null;

    public void Save()
    {
        if (AppPaths.IsReadOnly) return; // 화면 확인용 실행이 연 탭은 적지 않는다(쓰는 앱이 다음에 켜질 때 그 탭을 열어 버린다)
        try
        {
            Directory.CreateDirectory(AppPaths.TerminalTabsDir);
            string path = PathOf(Id), staging = path + ".tmp";
            File.WriteAllText(staging, JsonSerializer.Serialize(this));
            File.Move(staging, path, overwrite: true); // 적는 도중 전원이 나가도 반쯤 적힌 기록이 남지 않게
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* 이 탭은 다시 열리지 않을 뿐이다 */ }
    }

    public static void Forget(string id)
    {
        if (AppPaths.IsReadOnly) return;
        try { File.Delete(PathOf(id)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* 남으면 다음에 켜질 때 한 번 더 열린다 */ }
    }

    /// <summary>적혀 있는 탭들. 읽을 수 없는 기록은 지운다.</summary>
    public static IReadOnlyList<RememberedTab> LoadAll()
    {
        List<RememberedTab> tabs = [];
        if (!Directory.Exists(AppPaths.TerminalTabsDir)) return tabs;
        foreach (string file in Directory.EnumerateFiles(AppPaths.TerminalTabsDir, "*.json"))
        {
            try
            {
                if (JsonSerializer.Deserialize<RememberedTab>(File.ReadAllText(file)) is { Id.Length: > 0, ProfileId.Length: > 0 } tab) tabs.Add(tab);
                else File.Delete(file);
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                try { File.Delete(file); } catch { /* 다음에 다시 */ }
            }
        }
        return tabs;
    }
}
