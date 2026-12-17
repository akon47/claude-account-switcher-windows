using System.IO;
using ClaudeAccountSwitcher.Localization;
using ClaudeAccountSwitcher.Models;

namespace ClaudeAccountSwitcher.Services;

/// <summary>
/// "이 계정으로 claude 를 띄운다"는 사용자 흐름(스킵권한 결정 → 폴더 결정 → 세션 복사 → 실행)을 한곳에 모은다.
/// 관리 창의 [새 창 실행]·행 메뉴의 최근 세션 이어하기·세션 브라우저·트레이 메뉴·탐색기 메뉴, 그리고 로그인(계정 추가·다시 로그인)이
/// 모두 이 흐름을 공유한다. 어느 흐름이든 맨 먼저 claude 가 설치돼 있는지 확인하고, 없으면 설치를 제안한다.
/// 저수준 프로세스 실행은 <see cref="Launcher"/>, 여기서는 사용자와의 대화(확인/선택)와 순서를 담당한다.
/// </summary>
public sealed class LaunchService(ProfileStore store, SessionStore sessions, IDialogService dialogs, ClaudeCliService cli)
{
    private static LocalizationManager L => LocalizationManager.Instance;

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
    public async Task<bool> LaunchLoginAsync(Profile p)
    {
        if (!await cli.EnsureInstalledAsync()) return false;
        Launcher.LaunchLogin(p, store.Data.Shell);
        return true;
    }

    private const int MaxRecentFolders = 8;

    /// <summary><c>--allow-account-switch</c> 를 알아듣는 첫 버전.</summary>
    private static readonly Version AccountSwitchMinVersion = new(2, 1, 341);

    /// <summary>최근 작업 폴더(최근 순, 지금 있는 폴더만). 예전 버전의 마지막 폴더(LastWorkingDir)도 포함한다.</summary>
    public IReadOnlyList<string> RecentFolders()
    {
        IEnumerable<string> all = store.Data.RecentWorkingDirs;
        if (store.Data.LastWorkingDir is { } last) all = all.Append(last);
        return all.Distinct(StringComparer.OrdinalIgnoreCase).Where(Directory.Exists).Take(MaxRecentFolders).ToList();
    }

    private void RememberFolder(string dir)
    {
        var list = store.Data.RecentWorkingDirs;
        list.RemoveAll(d => string.Equals(d, dir, StringComparison.OrdinalIgnoreCase));
        list.Insert(0, dir);
        if (list.Count > MaxRecentFolders) list.RemoveRange(MaxRecentFolders, list.Count - MaxRecentFolders);
    }

    /// <summary>작업 폴더를 묻고 이 계정으로 새 창을 띄운다. 어느 단계에서든 취소하면 false.</summary>
    public async Task<bool> LaunchNewWindowAsync(Profile p)
    {
        if (!await cli.EnsureInstalledAsync()) return false;
        string start = store.Data.LastWorkingDir is { } last && Directory.Exists(last) ? last : AppPaths.UserHome;
        string? folder = dialogs.PickFolder(L.Tr("MsgLaunchFolderTitle", p.Name), start);
        return folder is not null && await LaunchNewWindowAsync(p, folder);
    }

    /// <summary>지정 폴더에서 이 계정으로 새 창을 띄운다(탐색기 메뉴). claude 설치나 스킵권한을 묻는 단계에서 취소하면 false.</summary>
    public async Task<bool> LaunchNewWindowAsync(Profile p, string workingDir)
    {
        if (!await cli.EnsureInstalledAsync()) return false;
        if (ResolveSkipPermissions(p.Name) is not { } skip) return false;

        await cli.UpdateBeforeLaunchAsync(); // 새 버전이 있으면 먼저(새 창이 최신으로 열리게)
        PrepareConfig(p);
        Launcher.LaunchInProfile(p, workingDir, store.Data.Shell, skip, store.Data.StatusLine, runAsAdmin: store.Data.RunAsAdmin);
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
    public async Task<bool> ResumeAsync(SessionEntry entry, Profile dest)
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

        // 대상에 같은 세션의 사본이 이미 있고 양쪽이 갈라졌을 때만 물어본다(한쪽만 진행됐으면 자동으로 최신 쪽).
        string id = sessions.ImportInto(entry, dest, projectFolder,
            c => dialogs.Confirm(L["SessResumeTitle"],
                L.Tr("SessReplaceAsk", dest.Name, c.SourceModified.ToString("g"), c.DestModified.ToString("g")),
                L["SessReplaceUseSelected"], L.Tr("SessReplaceKeep", dest.Name)));
        PrepareConfig(dest);
        // 대화는 시작한 계정을 기억한다(2.1.341+). 다른 계정에서 온 대화면 claude 가 다시 묻거나 멈추므로, 앱에서 이미 확인받은
        // 이어하기에는 "지금 계정으로 계속"을 붙인다. 예전에 복사해 온 대화일 수도 있어 같은 계정이어도 붙인다(해가 없다).
        bool allowSwitch = ClaudeCli.ParseVersion(cli.Version) is { } v && v >= AccountSwitchMinVersion;
        Launcher.LaunchInProfile(dest, cwd, store.Data.Shell, skip, store.Data.StatusLine, resumeSessionId: id, runAsAdmin: store.Data.RunAsAdmin,
            allowAccountSwitch: allowSwitch);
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
        // 원본 폴더가 이 PC 에 있으면 그대로 사용(로컬 파일 재사용).
        if (!string.IsNullOrEmpty(entry.Cwd) && Directory.Exists(entry.Cwd))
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
                bool ok = await dialogs.RunWithProgress(L["SessResumeTitle"], L.Tr("SessRestoring", folderName),
                    (progress, ct) => Task.Run(() => SessionBundle.RestoreWorkdir(bundled, destFolder, progress, ct), ct));
                return ok ? (destFolder, ProjectFolderEncoder.Encode(destFolder)) : null;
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
    private void PrepareConfig(Profile p)
    {
        SessionRetention.Ensure(p.ConfigDir, store.Data.SessionRetentionDays);

        // API 키 계정: claude 가 "이 키를 쓸까요?"(기본 "아니요")를 되묻지 않게 승인 목록을 다시 확인한다.
        // 키를 저장할 때 이미 올려 두지만, 계정 폴더의 .claude.json 이 지워졌다 새로 생겼으면 빠져 있을 수 있다.
        if (p.IsApiKey && ApiKeyAccount.Read(p.ConfigDir) is { UseBearer: false } api)
            ClaudeConfig.ApproveApiKey(p.ClaudeJsonPath, api.Key);
    }

    /// <summary>작업 폴더 이름(cwd 의 마지막 구성요소). 복원 시 상위 폴더 아래 이 이름으로 만든다.</summary>
    private static string FolderNameOf(string cwd)
    {
        string n = Path.GetFileName(cwd.TrimEnd('\\', '/'));
        return string.IsNullOrEmpty(n) ? "project" : n;
    }
}
