using System.IO;
using ClaudeAccountSwitcher.Models;
using ClaudeAccountSwitcher.Services;
using ClaudeAccountSwitcher.Services.Terminal;
using Xunit;

namespace ClaudeAccountSwitcher.Tests;

/// <summary>
/// PC 를 껐다 켜도 열어 둔 탭이 돌아오게 하는 기억: 언제 적고, 언제 지우고, 다음에 켜질 때 무엇을 다시 여는지.
/// 탭은 만들기만 하고 프로그램은 띄우지 않는다(메시지 루프가 없어 띄우는 타이머가 돌지 않는다).
/// </summary>
[Collection("AppPaths")]
public class TabRestoreTests : IDisposable
{
    private const string SessionId = "0b6f3c1e-58a4-4f0e-9a51-6d2f0c7a9e11";

    private readonly FakeHome _home = new();
    private readonly TerminalService _terminals = new();
    private readonly Profile _profile = new() { Id = "acct", Name = "계정" };
    private readonly string _folder;

    public TabRestoreTests()
    {
        _folder = Path.Combine(_home.Root, "work", "shop-web");
        Directory.CreateDirectory(_folder);
        Directory.CreateDirectory(AppPaths.TerminalStatusDir);
    }

    public void Dispose()
    {
        _terminals.Dispose();
        _home.Dispose();
    }

    private TerminalSession Open(string arguments = "-NoExit -Command claude", TerminalKind kind = TerminalKind.Chat) =>
        _terminals.Open(_profile, new ShellCommand("powershell.exe", arguments, _folder, null), kind);

    // claude 가 상태로 대화 ID 를 알려 온 것처럼.
    private void Report(TerminalSession session, string sessionId)
    {
        File.WriteAllText(session.StatusFile, $$"""{"session_id":"{{sessionId}}"}""");
        File.SetLastWriteTimeUtc(session.StatusFile, DateTime.UtcNow.AddSeconds(Random.Shared.Next(1, 100000)));
        _terminals.ReadNow();
    }

    [Fact]
    public void An_open_chat_tab_is_remembered_with_its_conversation_and_name()
    {
        var tab = Open("-NoExit -Command claude --dangerously-skip-permissions");
        Report(tab, SessionId);
        tab.CustomName = "결제 버그";

        var remembered = Assert.Single(RememberedTab.LoadAll());
        Assert.Equal((tab.Id, "acct", _folder, SessionId, "결제 버그", true),
            (remembered.Id, remembered.ProfileId, remembered.WorkingDirectory, remembered.SessionId, remembered.Name, remembered.SkipPermissions));
    }

    [Fact]
    public void A_tab_the_user_closed_is_not_remembered()
    {
        var tab = Open();
        _terminals.Close(tab);
        Assert.Empty(RememberedTab.LoadAll());
    }

    [Fact]
    public void Login_and_command_tabs_are_not_remembered()
    {
        Open(kind: TerminalKind.Login);
        Open(kind: TerminalKind.Shell);
        Assert.Empty(RememberedTab.LoadAll());
    }

    [Fact]
    public void Tabs_that_end_while_Windows_is_shutting_down_stay_remembered()
    {
        var tab = Open();
        Report(tab, SessionId);

        _terminals.SystemShuttingDown = true;
        _terminals.Close(tab);      // 프로그램이 끝나 탭이 닫힌다(사용자가 닫은 것이 아니다)
        _terminals.Dispose();       // 앱도 끝난다

        Assert.Equal(SessionId, Assert.Single(RememberedTab.LoadAll()).SessionId);
    }

    [Fact]
    public void A_newer_conversation_replaces_the_remembered_one_but_silence_does_not_erase_it()
    {
        var tab = Open();
        Report(tab, SessionId);
        const string next = "7a1d2b3c-0000-4000-8000-123456789abc";
        Report(tab, next); // /clear · /resume
        Assert.Equal(next, Assert.Single(RememberedTab.LoadAll()).SessionId);

        // 다시 켜져 그 탭이 돌아왔는데 claude 가 아직 아무것도 알려 오지 않았다 — 적어 둔 대화를 잃지 않는다.
        using TerminalService restarted = new();
        restarted.RestoreSessions([_profile], (_, remembered) => new ShellCommand("powershell.exe", "-NoExit -Command claude --resume " + remembered.SessionId, _folder, null));
        Assert.Equal(next, Assert.Single(RememberedTab.LoadAll()).SessionId);
    }

    [Fact]
    public void After_a_restart_a_lost_tab_comes_back_with_the_same_id_and_name()
    {
        var tab = Open();
        Report(tab, SessionId);
        tab.CustomName = "결제 버그";
        string id = tab.Id;
        _terminals.SystemShuttingDown = true;
        _terminals.Dispose();

        using TerminalService restarted = new();
        RememberedTab? asked = null;
        int restored = restarted.RestoreSessions([_profile], (_, remembered) =>
        {
            asked = remembered;
            return new ShellCommand("powershell.exe", "-NoExit -Command claude --resume " + remembered.SessionId, _folder, null);
        });

        Assert.Equal((1, 1), (restored, restarted.ReopenedCount));
        Assert.Equal(SessionId, asked!.SessionId);
        var back = Assert.Single(restarted.Sessions);
        Assert.Equal((id, "결제 버그", TerminalKind.Chat), (back.Id, back.CustomName, back.Kind)); // 같은 Id 라 적어 둔 배치의 자리로 돌아간다
        Assert.Contains("--resume " + SessionId, back.Command.Arguments);
    }

    [Fact]
    public void Lost_tabs_are_forgotten_when_reopening_is_off_or_cannot_be_done()
    {
        Open();
        _terminals.SystemShuttingDown = true;
        _terminals.Dispose();

        using (TerminalService cannot = new())
        {
            Assert.Equal(0, cannot.RestoreSessions([_profile], (_, _) => null)); // 폴더가 없어졌다 등
            Assert.Empty(cannot.Sessions);
        }
        Assert.Empty(RememberedTab.LoadAll());

        new RememberedTab { Id = "gone", ProfileId = "deleted-account", WorkingDirectory = _folder }.Save();
        new RememberedTab { Id = "off", ProfileId = "acct", WorkingDirectory = _folder }.Save();
        using TerminalService off = new();
        Assert.Equal(0, off.RestoreSessions([_profile])); // 설정을 껐다
        Assert.Empty(RememberedTab.LoadAll());
    }

    [Fact]
    public void A_conversation_is_resumed_only_when_its_record_is_still_there()
    {
        RememberedTab tab = new() { Id = "t", ProfileId = "acct", WorkingDirectory = _folder, SessionId = SessionId };
        Assert.Null(tab.ResumableSession(_profile)); // 한 마디도 주고받지 않았다(기록 없음) → 새 대화로 연다

        string projects = Path.Combine(_profile.ConfigDir, "projects", ProjectFolderEncoder.Encode(_folder));
        Directory.CreateDirectory(projects);
        File.WriteAllText(Path.Combine(projects, SessionId + ".jsonl"), "{}");
        Assert.Equal(SessionId, tab.ResumableSession(_profile));

        // 명령줄에 들어가는 값이다 — 대화 ID 꼴이 아니면 쓰지 않는다.
        File.WriteAllText(Path.Combine(projects, "x & calc.jsonl"), "{}");
        Assert.Null((tab with { SessionId = "x & calc" }).ResumableSession(_profile));
    }
}

/// <summary>"켜질 때 새 버전이 있으면 알아서 업데이트"를 해도 되는 때.</summary>
public class StartupUpdateTests
{
    private static bool Can(bool enabled = true, int minutes = 0, bool inUse = false, int closing = 0, string? tried = null) =>
        UpdateCoordinator.CanInstallAtStartup(enabled, TimeSpan.FromMinutes(minutes), inUse, closing, tried, "1.2.3");

    [Fact]
    public void A_new_version_found_right_after_start_installs_without_asking() => Assert.True(Can());

    [Fact]
    public void It_never_interrupts_or_repeats()
    {
        Assert.False(Can(enabled: false));   // 설정을 켜지 않았다
        Assert.False(Can(minutes: 10));      // 켜진 지 오래됐다(쓰고 있을 수 있다)
        Assert.False(Can(inUse: true));      // 앱의 창을 쓰고 있다
        Assert.False(Can(closing: 1));       // 앱과 함께 닫힐 대화가 있다
        Assert.False(Can(tried: "1.2.3"));   // 이 버전은 이미 해 봤는데 그대로다(설치 실패) — 켤 때마다 되풀이하지 않는다
        Assert.True(Can(tried: "1.2.2"));    // 지난 버전을 해 본 것은 상관없다
    }
}
