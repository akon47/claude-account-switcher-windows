using System.IO;
using ClaudeAccountSwitcher.Localization;
using ClaudeAccountSwitcher.Models;
using ClaudeAccountSwitcher.Services.Terminal;

namespace ClaudeAccountSwitcher.Services;

/// <summary>
/// "이 계정으로 claude 를 띄운다"는 사용자 흐름(스킵권한 결정 → 폴더 결정 → 세션 복사 → 실행)을 한곳에 모은다.
/// 관리 창의 [새 창 실행]·행 메뉴의 최근 세션 이어하기·세션 브라우저·트레이 메뉴·탐색기 메뉴, 그리고 로그인(계정 추가·다시 로그인)이
/// 모두 이 흐름을 공유한다. 어느 흐름이든 맨 먼저 claude 가 설치돼 있는지 확인하고, 없으면 설치를 제안한다.
/// 저수준 프로세스 실행은 <see cref="Launcher"/>, 여기서는 사용자와의 대화(확인/선택)와 순서를 담당한다.
/// <para>
/// 띄우는 곳은 둘이다: 따로 뜨는 셸 창, 또는 앱의 대화 창 탭(<see cref="TerminalService"/>). 설정(<c>AppData.OpenInApp</c>)을 따르되
/// 관리자 권한 실행은 늘 따로 창이다 — 일반 권한인 앱은 승격된 프로그램의 화면을 품을 수 없다.
/// </para>
/// </summary>
public sealed class LaunchService(ProfileStore store, SessionStore sessions, IDialogService dialogs, ClaudeCliService cli, TerminalService terminals)
{
    private static LocalizationManager L => LocalizationManager.Instance;

    /// <summary>
    /// 이 프로세스가 탭을 품을 수 있는지. 트레이에 상주하는 앱만 true 로 둔다 — 탐색기 메뉴가 잠깐 띄우는 실행(--launch)은
    /// 띄우고 곧 끝나므로 탭을 품지 못한다.
    /// </summary>
    public bool CanHostTabs { get; set; }

    /// <summary>지금 설정대로면 탭으로 열리는지. 탭은 대화 창이 앞으로 나오므로 "새 창을 열었어요" 안내가 필요 없다.</summary>
    public bool OpensTabs => OpensInApp(null);

    /// <summary>앱 안 탭으로 열지. <paramref name="inApp"/> 을 주면 설정 대신 그 값을 따른다(대화 창의 [+] 는 늘 탭).</summary>
    private bool OpensInApp(bool? inApp) => CanHostTabs && (inApp ?? (store.Data.OpenInApp == true && !store.Data.RunAsAdmin));

    /// <summary>탭으로 열지 못해 새 창으로 대신 열었다(어느 계정인지).</summary>
    public event Action<Profile>? FellBackToWindow;

    /// <summary>
    /// "앱 안의 탭으로 열기"를 켜거나 끈다(설정 창 · 관리 창의 안내 띠). 켜면 탭이 claude 의 상태(모델·한도)를 받아 볼 수 있게
    /// 모든 계정에 상태줄 스크립트를 깔아 둔다(글자 상태줄 설정과는 따로 — 스크립트는 탭 안에서는 아무것도 출력하지 않는다).
    /// </summary>
    public void SetOpensTabs(bool value)
    {
        store.Data.OpenInApp = value;
        store.Save();
        foreach (var p in store.Data.Profiles) EnsureAttentionHooks(p);
        EnsureStatusLines();
    }

    /// <summary>모든 계정의 상태줄 스크립트를 지금 설정에 맞춘다(글자 상태줄을 켜거나 껐을 때도).</summary>
    public void EnsureStatusLines()
    {
        foreach (var p in store.Data.Profiles) StatusLineProvisioner.Ensure(p, store.Data.StatusLine, FeedsTabs(p));
    }

    /// <summary>
    /// 이 계정 폴더에 탭이 듣는 것(상태줄 다리 · 훅)을 깔아 둘지. 설정을 껐어도 열려 있는 탭이 있으면 둔다 — 도는 claude 는 설정이 바뀌면
    /// 다시 읽으므로, 걷어 내면 그 탭의 상태 막대가 멈추고 권한을 물으며 멈춘 것을 "끝났어요"로 알리게 된다.
    /// </summary>
    private bool FeedsTabs(Profile p) => store.Data.OpenInApp == true || terminals.HasLiveChat(p);

    /// <summary>
    /// 탭의 프로그램을 띄우지 못했다(가상 콘솔·터미널 컨트롤이 이 PC 에서 안 된다 등) — 탭을 닫고 같은 명령을 예전처럼 새 창으로 연다.
    /// 탭이 기본인 사용자가 "아무것도 안 열린다"에 갇히지 않게 하는 안전장치다.
    /// </summary>
    public void FallBackToWindow(TerminalSession session)
    {
        var command = session.Command;
        terminals.Close(session);
        Launcher.Start(command, runAsAdmin: false);
        FellBackToWindow?.Invoke(session.Profile);
    }

    /// <summary>명령을 탭(<paramref name="session"/>) 또는 새 창으로 띄운다. 관리자 권한을 묻는 창에서 취소했으면 false.</summary>
    private bool Run(Profile p, ShellCommand command, TerminalKind kind, bool inApp, bool runAsAdmin, out TerminalSession? session)
    {
        session = inApp ? terminals.Open(p, command, kind, AttentionHooks.IsInstalled(p)) : null;
        return inApp || Launcher.Start(command, runAsAdmin);
    }

    /// <summary>
    /// ~/.claude 의 지침·스킬·에이전트·MCP 를 모든 계정에서 쓸지 정한다(<see cref="SharedConfig"/>). 곧바로 모든 계정 폴더에 넣거나 걷어 낸다.
    /// 다 하지 못한 계정들을 돌려준다(그 계정으로 Claude 를 열 때 다시 맞춘다).
    /// </summary>
    public Task<List<Profile>> SetShareConfigAsync(bool value)
    {
        store.Data.ShareConfig = value;
        store.Save();
        var profiles = store.Data.Profiles.ToList();
        return Task.Run(() => SharedConfig.ApplyAll(profiles, () => store.Data.ShareConfig == true));
    }

    /// <summary>
    /// 이 폴더를 열 계정을 고른다: 폴더에 정해 둔 계정이 있으면 그 계정, 없으면 지금 한도가 가장 여유 있는 계정, 그것도 모르면 기본 계정.
    /// 쓸 수 있는 계정이 없으면 null.
    /// </summary>
    public Profile? Suggest(string folder)
    {
        if (FolderAccounts.Find(store.Data, folder) is { } bound && store.HasCredentials(bound)) return bound;
        return AccountAdvisor.Best(store.Data.Profiles.Where(store.HasCredentials), DateTimeOffset.Now, modelOf: ClaudeModel.Of)
            ?? (store.Active is { } active && store.HasCredentials(active) ? active : store.Data.Profiles.FirstOrDefault(store.HasCredentials));
    }

    /// <summary>이 폴더에 다른 계정을 정해 뒀으면 어느 계정으로 열지 묻는다.</summary>
    public Profile ConfirmFolderAccount(Profile chosen, string folder)
    {
        if (FolderAccounts.Find(store.Data, folder) is not { } bound || bound.Id == chosen.Id || !store.HasCredentials(bound)) return chosen;
        return dialogs.Confirm(L["FolderAccountTitle"], L.Tr("FolderAccountAsk", bound.Name, folder), L.Tr("FolderAccountUse", bound.Name), L.Tr("FolderAccountKeep", chosen.Name))
            ? bound : chosen;
    }

    /// <summary>
    /// Claude 가 적어 준 명령을 이 탭의 계정·폴더로 돌린다. 앞서 쓰던 명령 탭이 쉬고 있으면 거기서 이어 돌리고(변수와 cd 가 남아 있다),
    /// 아니면 새로 연다. 이어 돌렸으면 그 탭, 새로 열었으면 null.
    /// </summary>
    public TerminalSession? RunCommand(TerminalSession source, CommandBlock block)
    {
        var (shell, line) = CommandBlocks.Prepare(block);
        if (shell == ShellKind.PowerShell && FindIdleShell(source) is { } idle)
        {
            idle.Connection.SendInput(Launcher.ClearTypedKeys + line + "\r");
            return idle;
        }
        terminals.Open(source.Profile, Launcher.PrepareShell(source.Profile, source.WorkingDirectory, shell, line), TerminalKind.Shell);
        return null;
    }

    /// <summary>
    /// 이 명령을 관리자 권한으로 돌릴 준비(<see cref="Launcher.PrepareAdmin"/>). 너무 길어 그렇게 돌릴 수 없으면 null.
    /// 일반 권한인 앱은 관리자 프로그램의 화면을 탭에 담을 수 없어 늘 새 창이다. 앱이 그 창에 다음 명령을 이어 넣는 일은 없다.
    /// </summary>
    public static ShellCommand? PrepareAdminCommand(TerminalSession source, CommandBlock block) =>
        Launcher.PrepareAdmin(source.Profile, source.WorkingDirectory, block);

    /// <summary>이 계정·폴더로 셸만 있는 명령 탭을 연다.</summary>
    public async Task OpenShellAsync(Profile p, string workingDir)
    {
        if (!await FolderProbe.ExistsAsync(workingDir)) dialogs.ShowError(L.Tr("ErrFolderUnreachable", workingDir));
        else terminals.Open(p, Launcher.PrepareShell(p, workingDir, store.Data.Shell), TerminalKind.Shell);
    }

    /// <summary>이 명령을 돌리면 이어 쓸 명령 탭. 새로 열 것이면 null.</summary>
    public TerminalSession? FindReusableShell(TerminalSession source, CommandBlock block) =>
        block.Shell == CommandShell.Cmd ? null : FindIdleShell(source);

    private TerminalSession? FindIdleShell(TerminalSession source) => terminals.Sessions.FirstOrDefault(s =>
        s is { Kind: TerminalKind.Shell, IsExited: false } && s.Profile.Id == source.Profile.Id && s.WorkingDirectory == source.WorkingDirectory
        && SystemTools.IsPowerShell(s.Command.FileName) && s.IsAtPrompt);

    /// <summary>스킵 권한 값을 결정한다. 기억값이 있으면 그대로, 없으면 다이얼로그로 묻는다. 취소 시 null.</summary>
    public bool? ResolveSkipPermissions(string profileName)
    {
        if (store.Data.SkipPermissions is bool remembered) return remembered;

        var res = dialogs.AskSkipPermissions(profileName);
        if (res is null) return null;

        if (res.Remember)
        {
            store.Data.SkipPermissions = res.SkipPermissions;
            store.Save();
        }
        return res.SkipPermissions;
    }

    /// <summary>
    /// 이 프로필로 로그인 창(`claude auth login`)을 띄운다(새 계정 추가·다시 로그인). claude 가 없으면 설치부터 제안한다.
    /// 설치를 거절·취소하면 false.
    /// </summary>
    public async Task<bool> LaunchLoginAsync(Profile p, string? configDir = null)
    {
        if (!await cli.EnsureInstalledAsync()) return false;
        Run(p, Launcher.PrepareLogin(p, store.Data.Shell, configDir), TerminalKind.Login, OpensInApp(null), runAsAdmin: false, out _);
        return true;
    }

    /// <summary>
    /// PC 가 꺼지면서 사라진 탭을 다시 열 명령: 같은 계정·같은 폴더에서, 하던 대화가 기록에 남아 있으면 그 대화를 잇는다(없으면 새 대화).
    /// 앱이 켜질 때 사람 없이 도는 길이라 아무것도 묻지 않는다 — 권한 확인을 건너뛰는지는 그 탭이 쓰던 그대로 따른다.
    /// 폴더가 없어졌거나 계정이 로그인돼 있지 않으면 null(그 탭은 잊는다).
    /// </summary>
    public ShellCommand? PrepareReopen(Profile p, RememberedTab tab)
    {
        tab = tab.InConversationFolder(p);
        if (!Directory.Exists(tab.WorkingDirectory) || !store.HasCredentials(p)) return null;
        PrepareConfig(p);
        return Launcher.PrepareInProfile(p, tab.WorkingDirectory, store.Data.Shell, tab.SkipPermissions, store.Data.StatusLine,
            resumeSessionId: tab.ResumableSession(p), allowAccountSwitch: tab.AllowAccountSwitch, statusBridge: true, closeOnExit: true);
    }

    /// <summary>
    /// 이 탭을 다시 시작할 명령을 만든다: 같은 계정 · 같은 실행 방식으로 하던 대화를 잇는다. 옛 탭을 닫기 전에 부른다 — 이을 대화를 찾지 못하면
    /// 까닭을 알리고 null(탭은 그대로 둔다. 말없이 새 대화로 바꾸면 하던 대화를 잃은 것처럼 보인다).
    /// </summary>
    public async Task<(ShellCommand Command, RememberedTab Tab)?> PrepareRestartAsync(TerminalSession session)
    {
        if (!await cli.EnsureInstalledAsync()) return null;
        await cli.UpdateBeforeLaunchAsync();

        var p = session.Profile;
        var tab = terminals.Describe(session);
        if (tab.SessionId is null)
        {
            // claude 가 상태를 알려 주지 않는 탭(상태줄을 직접 꾸민 계정): 이 폴더에서 도는 대화가 하나뿐이면 그것이다.
            if (await Task.Run(() => ClaudeSessions.Find(ClaudeSessions.LiveSessions(p.ConfigDir), null, tab.WorkingDirectory)) is not { } live) return CannotRestart();
            tab = tab with { SessionId = live.SessionId };
        }
        if (tab.ResumableSession(p) is null)
        {
            // 탭을 연 폴더에 기록이 없다: 다른 폴더(worktree)에서 도는 대화이거나, 아직 한 마디도 주고받지 않았다(그러면 새로 열어도 잃을 것이 없다).
            bool isActive = p.Id == store.Data.ActiveProfileId;
            var entry = await Task.Run(() => sessions.ListForProfile(p, isActive).FirstOrDefault(e => e.SessionId == tab.SessionId));
            if (entry is not null)
            {
                tab = tab with { WorkingDirectory = entry.Cwd };
                if (tab.ResumableSession(p) is null) return CannotRestart();
            }
        }
        return PrepareReopen(p, tab) is { } command ? (command, tab) : CannotRestart();

        (ShellCommand, RememberedTab)? CannotRestart()
        {
            dialogs.ShowInfo(L["TermRestart"], L["TermRestartFailed"]);
            return null;
        }
    }

    private const int MaxRecentFolders = 8;

    /// <summary><c>--allow-account-switch</c> 를 알아듣는 첫 버전.</summary>
    private static readonly Version AccountSwitchMinVersion = new(2, 1, 341);

    /// <summary>
    /// 최근 작업 폴더(최근 순, 지금 있는 폴더만). 예전 버전의 마지막 폴더(LastWorkingDir)도 포함한다. 메뉴를 그릴 때마다 부르므로 네트워크 폴더의
    /// 답은 기다리지 않는다(<see cref="FolderProbe"/>) — 열 때 다시 확인한다.
    /// </summary>
    public IReadOnlyList<string> RecentFolders()
    {
        IEnumerable<string> all = store.Data.RecentWorkingDirs;
        if (store.Data.LastWorkingDir is { } last) all = all.Append(last);
        return all.Distinct(StringComparer.OrdinalIgnoreCase).Where(FolderProbe.MayExist).Take(MaxRecentFolders).ToList();
    }

    private void RememberFolder(string dir)
    {
        var list = store.Data.RecentWorkingDirs;
        list.RemoveAll(d => string.Equals(d, dir, StringComparison.OrdinalIgnoreCase));
        list.Insert(0, dir);
        if (list.Count > MaxRecentFolders) list.RemoveRange(MaxRecentFolders, list.Count - MaxRecentFolders);
    }

    /// <summary>작업 폴더를 묻고 이 계정으로 새 창(또는 탭)을 띄운다. 어느 단계에서든 취소하면 false.</summary>
    public async Task<bool> LaunchNewWindowAsync(Profile p, bool? inApp = null)
    {
        if (!await cli.EnsureInstalledAsync()) return false;
        string start = store.Data.LastWorkingDir is { } last && await FolderProbe.ExistsAsync(last) ? last : AppPaths.UserHome;
        string? folder = dialogs.PickFolder(L.Tr("MsgLaunchFolderTitle", p.Name), start);
        return folder is not null && await LaunchNewWindowAsync(p, folder, inApp);
    }

    /// <summary>지정 폴더에서 이 계정으로 새 창(또는 탭)을 띄운다. claude 설치나 스킵권한을 묻는 단계에서 취소하면 false.</summary>
    /// <param name="askFolderAccount">폴더에 다른 계정을 정해 뒀으면 물을지. 이미 그 계정으로 쓰고 있는 탭을 하나 더 열 때는 묻지 않는다.</param>
    /// <param name="worktree">git worktree 에서 시작할지(<see cref="Launcher.PrepareInProfile"/>).</param>
    /// <param name="task">탭에 붙일 이름과 claude 에게 처음 시킬 말.</param>
    public async Task<bool> LaunchNewWindowAsync(Profile p, string workingDir, bool? inApp = null, bool askFolderAccount = true, bool worktree = false,
        TaskStart? task = null)
    {
        if (!await cli.EnsureInstalledAsync()) return false;
        if (!await FolderProbe.ExistsAsync(workingDir))
        {
            dialogs.ShowError(L.Tr("ErrFolderUnreachable", workingDir));
            return false;
        }
        if (askFolderAccount) p = ConfirmFolderAccount(p, workingDir);
        if (ResolveSkipPermissions(p.Name) is not { } skip) return false;

        await cli.UpdateBeforeLaunchAsync(); // 새 버전이 있으면 먼저(새 창이 최신으로 열리게)
        if (!store.Data.Profiles.Contains(p)) return false; // 준비하는 사이에 지운 계정
        PrepareConfig(p);
        bool tab = OpensInApp(inApp);
        bool admin = !tab && store.Data.RunAsAdmin;
        string? prompt = task?.Prompt;
        if (prompt is not null && !Launcher.CanPassPrompt)
        {
            // npm 으로 설치한 claude 는 배치 파일이라 여러 줄이나 따옴표가 든 말을 그대로 넘길 수 없다.
            if (!ClipboardHelper.TrySetText(prompt))
            {
                dialogs.ShowError(L["WorkCopyFailed"]);
                return false;
            }
            dialogs.ShowInfo(L["WorkNewTask"], L["WorkPromptCopied"]);
            prompt = null;
        }
        if (!Run(p, Launcher.PrepareInProfile(p, workingDir, store.Data.Shell, skip, store.Data.StatusLine, statusBridge: tab || FeedsTabs(p), runAsAdmin: admin, worktree: worktree, closeOnExit: tab, prompt: prompt),
                TerminalKind.Chat, tab, admin, out var session)) return false;
        if (task is not null && session is not null) session.CustomName = task.Name;
        else if (worktree && session is not null) session.CustomName = L.Tr("TermWorktreeName", session.FolderName);
        store.Data.LastWorkingDir = workingDir;
        RememberFolder(workingDir);
        p.LastUsed = DateTime.Now;
        store.Save();
        return true;
    }

    /// <summary>
    /// 세션을 <paramref name="dest"/> 계정으로 이어한다(같은 계정이면 그 자리에서 resume, 다른 계정이면 사본을 만든 뒤).
    /// 원본 작업 폴더가 없으면 번들 복원/폴더 선택을 안내한다. 실행까지 갔으면 true, 어느 단계에서든 취소하면 false.
    /// </summary>
    public async Task<bool> ResumeAsync(SessionEntry entry, Profile dest, bool? inApp = null)
    {
        if (!await cli.EnsureInstalledAsync()) return false;

        // resume 은 어떤 작업 폴더에서 실행되고, 세션 파일은 그 폴더의 enc 폴더에서 찾는다.
        // 원본 cwd 가 이 PC 에 있으면 그대로, 없으면(다른 PC 로 옮겨온 경우 등) 번들에 담긴 폴더를 복원하거나
        // 사용자가 폴더를 고르고, 그 폴더 기준으로 enc 를 다시 계산해 복사한다.
        if (await ResolveTargetFolderAsync(entry) is not var (cwd, projectFolder)) return false;

        // 다른 계정으로 이어하면 이후 대화는 대상 계정 사본에 쌓인다(원본 보존). 한 번 확인.
        bool crossAccount = dest.Id != entry.ProfileId;
        if (crossAccount && !dialogs.Confirm(L["SessResumeTitle"], L.Tr("SessResumeConfirm", entry.ProfileName, dest.Name), L["SessResume"]))
            return false;

        if (ResolveSkipPermissions(dest.Name) is not { } skip) return false;
        await cli.UpdateBeforeLaunchAsync(); // 새 버전이 있으면 먼저(이어한 세션이 최신으로 열리게)
        if (!store.Data.Profiles.Contains(dest)) return false; // 준비하는 사이에 지운 계정

        // 대상에 같은 세션의 사본이 이미 있고 양쪽이 갈라졌을 때만 물어본다(한쪽만 진행됐으면 자동으로 최신 쪽).
        string id = sessions.ImportInto(entry, dest, projectFolder,
            c => dialogs.Confirm(L["SessResumeTitle"],
                L.Tr("SessReplaceAsk", dest.Name, c.SourceModified.ToString("g"), c.DestModified.ToString("g")),
                L["SessReplaceUseSelected"], L.Tr("SessReplaceKeep", dest.Name)),
            destIsDefault: dest.Id == store.Data.ActiveProfileId);
        PrepareConfig(dest);
        // 대화는 시작한 계정을 기억한다(2.1.341+). 다른 계정에서 온 대화면 claude 가 다시 묻거나 멈추므로, 앱에서 이미 확인받은
        // 이어하기에는 "지금 계정으로 계속"을 붙인다. 예전에 복사해 온 대화일 수도 있어 같은 계정이어도 붙인다(해가 없다).
        bool allowSwitch = ClaudeCli.ParseVersion(cli.Version) is { } v && v >= AccountSwitchMinVersion;
        bool tab = OpensInApp(inApp);
        bool admin = !tab && store.Data.RunAsAdmin;
        if (!Run(dest, Launcher.PrepareInProfile(dest, cwd, store.Data.Shell, skip, store.Data.StatusLine, resumeSessionId: id, allowAccountSwitch: allowSwitch,
                statusBridge: tab || FeedsTabs(dest), runAsAdmin: admin, closeOnExit: tab),
                TerminalKind.Chat, tab, admin, out _)) return false;
        RememberFolder(cwd); // 다른 폴더로 옮겨 이어한 대화는 다음에 이 목록에서 폴더를 알아본다(ResolveTargetFolderAsync)
        dest.LastUsed = DateTime.Now;
        store.Save();
        return true;
    }

    /// <summary>
    /// 이어할 작업 폴더와 그에 맞는 enc 폴더명을 정한다. 원본 cwd 가 있으면 그대로;
    /// 없고 번들에 폴더가 담겼으면 사용자가 고른 위치로 복원해 그 폴더에서; 그 외엔 폴더를 직접 물어
    /// enc 를 다시 계산한다. 취소하면 null.
    /// </summary>
    private async Task<(string Cwd, string ProjectFolder)?> ResolveTargetFolderAsync(SessionEntry entry)
    {
        // 다른 폴더로 옮겨 온 뒤 아직 한 마디도 하지 않은 대화에는 옛 폴더만 적혀 있다 — 그때 고른 폴더를 최근 폴더에서 찾는다.
        if (!entry.IsFromBundle && !entry.IsBackup && !ProjectFolderEncoder.Matches(entry.Cwd, entry.ProjectFolder)
            && store.Data.RecentWorkingDirs.FirstOrDefault(d => ProjectFolderEncoder.Matches(d, entry.ProjectFolder)) is { } moved && await FolderProbe.ExistsAsync(moved))
            return (moved, entry.ProjectFolder);

        // 원본 폴더가 이 PC 에 있으면 그대로 사용(로컬 파일 재사용).
        if (SessionFolders.MayAsk(entry, store.Data.RecentWorkingDirs) && await FolderProbe.ExistsAsync(entry.Cwd!))
            return (entry.Cwd, entry.ProjectFolder);

        // (A) 번들에 작업 폴더가 함께 담김 → 복원할지 물어보고, 예면 위치를 골라 복원.
        if (entry.BundleWorkdirPath is { Length: > 0 } bundled && Directory.Exists(bundled))
        {
            string folderName = FolderNameOf(entry.Cwd);
            if (dialogs.Confirm(L["SessResumeTitle"], L.Tr("SessRestoreFolderAsk", folderName), L["SessRestoreOk"], L["SessRestoreOther"]))
            {
                string? parent = dialogs.PickFolder(L["SessRestoreParentTitle"], AppPaths.UserHome);
                if (string.IsNullOrEmpty(parent)) return null;

                string destFolder = Path.Combine(parent, folderName);
                int failed = 0;
                bool ok = await dialogs.RunWithProgress(L["SessResumeTitle"], L.Tr("SessRestoring", folderName),
                    (progress, ct) => Task.Run(() => failed = SessionBundle.RestoreWorkdir(bundled, destFolder, progress, ct), ct));
                if (!ok) return null;
                if (failed > 0) dialogs.ShowInfo(L["SessResumeTitle"], L.Tr("SessRestorePartial", failed));
                return (destFolder, ProjectFolderEncoder.Encode(destFolder));
            }
            // 아니오 → 아래 '폴더 직접 선택'으로 넘어간다.
        }

        // (B) 폴더가 안 담겼거나 복원을 원치 않음 → 이어할 폴더를 직접 고르게 안내.
        string shown = string.IsNullOrEmpty(entry.Cwd) ? "?" : entry.Cwd;
        if (!dialogs.Confirm(L["SessResumeTitle"], L.Tr("SessPickFolderAsk", shown), L["SessPickFolderOk"])) return null;

        string? folder = dialogs.PickFolder(L["SessPickFolderTitle"], AppPaths.UserHome);
        return string.IsNullOrEmpty(folder) ? null : (folder, ProjectFolderEncoder.Encode(folder));
    }

    /// <summary>
    /// 띄우기 직전에 이 계정 폴더를 손본다. 먼저 대화 보관 기간을 맞춘다. claude 는 세션을 시작하자마자 오래된 대화를 지우므로
    /// 시작 시 한 번 맞춘 뒤 새로 만든 프로필 폴더나 claude 가 다시 쓴 설정도 이 자리에서 바로잡힌다.
    /// </summary>
    // 탭을 쓰지 않고 열린 탭도 없으면 걷어 낸다. 쓰는데 claude 의 버전을 아직 모르면(켠 직후) 있는 그대로 둔다 — 깔았다 지웠다 하지 않게.
    private void EnsureAttentionHooks(Profile p)
    {
        if (!FeedsTabs(p)) AttentionHooks.Ensure(p, enabled: false);
        else if (cli.Version is { Length: > 0 } version) AttentionHooks.Ensure(p, AttentionHooks.Supports(version));
    }

    private void PrepareConfig(Profile p)
    {
        store.RefreshLoginFromHome(p);
        SessionRetention.Ensure(p.ConfigDir, store.Data);
        if (store.Data.ShareConfig is { } share) SharedConfig.Apply(p, share);

        // 앱 안 탭: claude 가 권한 확인·질문의 답을 기다릴 때 탭이 알 수 있게 훅을 걸어 둔다(탭이 아니면 훅은 아무 일도 하지 않는다).
        EnsureAttentionHooks(p);

        // API 키 계정: claude 가 "이 키를 쓸까요?"(기본 "아니요")를 되묻지 않게 승인 목록을 다시 확인한다.
        // 키를 저장할 때 이미 올려 두지만, 계정 폴더의 .claude.json 이 지워졌다 새로 생겼으면 빠져 있을 수 있다.
        if (p.IsApiKey && ApiKeyAccount.Read(p.ConfigDir) is { UseBearer: false } api)
            ClaudeConfig.ApproveApiKey(p.ClaudeJsonPath, api.Key);
    }

    /// <summary>작업 폴더 이름(cwd 의 마지막 구성요소). 복원 시 상위 폴더 아래 이 이름으로 만든다.</summary>
    private static string FolderNameOf(string cwd)
    {
        // 번들에 적힌 경로는 남이 쓴 글일 수 있다 — 폴더 이름으로 쓸 수 없는 것(".." · 금지 문자)이면 기본 이름을 쓴다.
        string n = Path.GetFileName(cwd.TrimEnd('\\', '/')).Trim().TrimEnd('.');
        return n.Length == 0 || n.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ? "project" : n;
    }
}
