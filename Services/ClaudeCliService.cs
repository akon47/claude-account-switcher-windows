using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using ClaudeAccountSwitcher.Localization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace ClaudeAccountSwitcher.Services;

/// <summary>
/// Claude Code CLI 의 설치 상태와, 없을 때의 사용자 흐름(설치할지 묻기 → 진행률 설치 → 결과 알림)을 한곳에 둔다.
/// 관리 창의 안내 띠·설정 창의 Claude Code 카드·트레이 메뉴가 같은 상태를 보고, 계정 추가·실행 흐름은
/// <see cref="EnsureInstalledAsync"/> 로 시작 전에 확인한다(없으면 터미널이 "claude 를 찾을 수 없음"으로 멈추던 문제).
/// </summary>
public sealed partial class ClaudeCliService : ObservableObject
{
    private const string GitDownloadUrl = "https://git-scm.com/downloads/win";

    // 실행 직전 업데이트 확인의 간격: 최신임을 확인했으면 이 시간 동안은 다시 묻지 않는다(창을 연달아 열 때 지연 방지).
    private static readonly TimeSpan UpdateCheckInterval = TimeSpan.FromMinutes(10);
    // 실행 직전 확인은 실행을 오래 붙잡지 않도록 짧게, 사용자가 누른 확인은 넉넉하게 기다린다.
    private static readonly TimeSpan AutoCheckTimeout = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan ManualCheckTimeout = TimeSpan.FromSeconds(20);
    // 버전을 못 읽었으면(업데이트가 파일을 바꾸는 순간 · 너무 느린 PC) 이만큼 지난 뒤의 화면 갱신에서 다시 읽는다.
    private static readonly TimeSpan VersionRetryInterval = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan UpdateTimeout = TimeSpan.FromMinutes(5);

    private readonly IDialogService _dialogs;
    private readonly ProfileStore _store;
    private DateTime _upToDateAt = DateTime.MinValue;
    private (string Path, DateTime WrittenAt, string? Version, DateTime ReadAt)? _versionStamp;
    private (string Path, DateTime WrittenAt, Task<string?> Task)? _versionRead;
    private Task<bool>? _refreshTask;
    private Task<bool>? _installTask;

    private static LocalizationManager L => LocalizationManager.Instance;

    public ClaudeCliService(IDialogService dialogs, ProfileStore store)
    {
        _dialogs = dialogs;
        _store = store;
        L.LanguageChanged += () => OnPropertyChanged(nameof(StatusText));
    }

    /// <summary>claude 실행 파일 경로. null 이면 설치돼 있지 않다.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsInstalled), nameof(IsMissing), nameof(StatusText))]
    private string? _path;

    /// <summary>설치된 버전(예: "2.1.340"). 읽는 중이거나 못 읽었으면 null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    private string? _version;

    /// <summary>설치가 진행 중(버튼 잠금용).</summary>
    [ObservableProperty]
    private bool _isInstalling;

    /// <summary>업데이트 확인·업데이트가 진행 중(버튼 잠금용).</summary>
    [ObservableProperty]
    private bool _isUpdating;

    /// <summary>Git for Windows(bash.exe) 경로. 없으면 null — claude 는 PowerShell 도구로 동작한다(선택 사항).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasGitBash))]
    private string? _gitBashPath;

    /// <summary>한 번이라도 설치 여부를 확인했는지. 확인 전에는 "없음"으로 보지 않는다(시작 직후 안내 띠가 깜빡이지 않게).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMissing), nameof(StatusText))]
    private bool _isChecked;

    public bool IsInstalled => Path is not null;

    public bool IsMissing => IsChecked && Path is null;

    public bool HasGitBash => GitBashPath is not null;

    /// <summary>설정 창 한 줄 요약: "설치됨 · 버전 2.1.340" / "설치됨" / "설치되어 있지 않음".</summary>
    public string StatusText => (Path, Version) switch
    {
        (null, _) when !IsChecked => "",
        (null, _) => L["SetCliMissing"],
        (_, { } v) => L.Tr("SetCliInstalled", v),
        _ => L["SetCliInstalledNoVersion"],
    };

    /// <summary>claude 가 있는 폴더를 탐색기로 연다(설정 창).</summary>
    public void OpenFolder()
    {
        if (Path is null) return;
        try { Process.Start(new ProcessStartInfo(SystemTools.Explorer, $"/select,\"{Path}\"") { UseShellExecute = true }); }
        catch (Exception ex) { _dialogs.ShowError(ex.Message); }
    }

    /// <summary>설치를 마쳤을 때 발생(설치된 버전). 관리 창 토스트·트레이 알림에 쓴다.</summary>
    public event Action<string?>? Installed;

    /// <summary>업데이트를 마쳤을 때 발생(새 버전). 관리 창 토스트에 쓴다.</summary>
    public event Action<string>? Updated;

    /// <summary>실행하기 전에 새 버전이 있으면 먼저 업데이트할지(설정 카드 토글).</summary>
    public bool AutoUpdateBeforeLaunch
    {
        get => _store.Data.AutoUpdateCli;
        set { _store.Data.AutoUpdateCli = value; _store.Save(); OnPropertyChanged(); }
    }

    /// <summary>
    /// claude 를 띄우기 직전에 부른다(새 창·세션 이어하기·탐색기 메뉴). 네이티브 설치이고 채널에 새 버전이 있으면 진행률 창과 함께
    /// <c>claude update</c> 를 먼저 돌린다 — 그래야 새 창이 최신 버전으로 열리고, 열자마자 백그라운드 업데이트가 받아 놓고
    /// "다시 시작하면 적용된다"고 안내하는 일이 없다. 확인·업데이트가 실패해도 실행은 막지 않는다.
    /// </summary>
    public async Task UpdateBeforeLaunchAsync()
    {
        if (!_store.Data.AutoUpdateCli || IsUpdating) return;
        if (ClaudeCli.IsAutoUpdateDisabled()) return; // 사용자가 claude 자동 업데이트를 껐다
        if (DateTime.UtcNow - _upToDateAt is var age && age >= TimeSpan.Zero && age < UpdateCheckInterval) return; // 음수 = 시계를 되돌렸다
        try { await UpdateCoreAsync(manual: false); }
        catch { /* 업데이트를 못 해도 지금 버전으로 실행한다 */ }
    }

    /// <summary>설정 카드의 [업데이트 확인]: 결과(최신·업데이트함·실패)를 항상 알려 준다.</summary>
    public async Task UpdateAsync()
    {
        if (IsUpdating) return;
        try { await UpdateCoreAsync(manual: true); }
        catch (Exception ex) when (ex is ClaudeInstallException or TimeoutException or IOException or Win32Exception or InvalidOperationException)
        {
            _dialogs.ShowError(L.Tr("CliUpdateFailed", ex is TimeoutException ? L["CliErrTimeout"] : ex.Message));
        }
    }

    private async Task UpdateCoreAsync(bool manual)
    {
        if (await Task.Run(ClaudeCli.Locate) is not { } path) return;
        if (!ClaudeCli.IsNativeInstall(path))
        {
            if (manual) _dialogs.ShowInfo(L["CliUpdateTitle"], L["CliUpdatePackageManager"]);
            return;
        }

        IsUpdating = true;
        try
        {
            var installedTask = InstalledVersionAsync(path, retry: true);
            var remoteTask = ClaudeInstaller.GetChannelVersionAsync(ClaudeCli.UpdateChannel(), manual ? ManualCheckTimeout : AutoCheckTimeout);
            string? installed = await installedTask, remote = await remoteTask;
            if (installed is null || remote is null)
            {
                if (manual) _dialogs.ShowError(L.Tr("CliUpdateFailed", L["CliErrStalled"]));
                return;
            }
            if (ClaudeCli.ParseVersion(remote) is not { } newer || ClaudeCli.ParseVersion(installed) is not { } current || newer <= current)
            {
                _upToDateAt = DateTime.UtcNow;
                if (manual) _dialogs.ShowInfo(L["CliUpdateTitle"], L.Tr("CliUpToDate", installed));
                return;
            }

            // 설치 단계와 마찬가지로 중간에 끊으면 반쯤 바뀐 상태가 남을 수 있어 취소를 받지 않는다(보통 수 초~수십 초).
            (int Exit, string Output) result = default;
            await _dialogs.RunWithReport(L["CliUpdateTitle"], L.Tr("CliUpdating", installed, remote), async (report, _) =>
            {
                report.Report(new(L.Tr("CliUpdating", installed, remote), null, L["CliStageNoCancel"], CanCancel: false));
                result = await ClaudeCli.RunAsync(path, "update", UpdateTimeout);
            }, canCancel: false);
            if (result.Exit != 0) throw new ClaudeInstallException(L.Tr("CliErrInstall", result.Exit));

            _upToDateAt = DateTime.UtcNow;
            string updated = await InstalledVersionAsync(path, retry: true) ?? remote;
            // 0 으로 끝났어도 바뀐 것이 없을 수 있다(조직 설정이 버전을 묶어 두었다 등) — 업데이트했다고 말하지 않는다.
            if (updated != installed) Updated?.Invoke(updated);
            else if (manual) _dialogs.ShowError(L.Tr("CliUpdateFailed", "").TrimEnd());
        }
        finally
        {
            IsUpdating = false;
        }
    }

    /// <summary>
    /// 설치된 버전을 읽어 <see cref="Version"/> 에 둔다. 실행 파일이 바뀌지 않았으면(마지막 수정 시각이 같으면) 지난번 값을 그대로 쓴다 —
    /// claude 가 스스로 업데이트하면 파일이 바뀌므로 그때만 <c>claude --version</c> 을 다시 띄운다. 못 읽었으면 null.
    /// </summary>
    /// <param name="retry">방금 못 읽은 파일이어도 곧바로 다시 읽을지.</param>
    private async Task<string?> InstalledVersionAsync(string path, bool retry = false)
    {
        DateTime written = await Task.Run(() => WrittenAt(path));
        string? version;
        if (_versionStamp is { } stamp && IsSame(stamp.Path, stamp.WrittenAt)
            && (stamp.Version is not null || (!retry && DateTime.UtcNow - stamp.ReadAt < VersionRetryInterval)))
        {
            version = stamp.Version;
        }
        else
        {
            // 창이 활성화될 때마다 불린다 — 같은 파일을 읽는 중이면 그 결과를 함께 기다린다.
            if (_versionRead is not { Task.IsCompleted: false } running || !IsSame(running.Path, running.WrittenAt))
                _versionRead = running = (path, written, ClaudeCli.GetVersionAsync(path));
            version = await running.Task;
            _versionStamp = (path, written, version, DateTime.UtcNow);
        }

        // 그사이 위치가 바뀌었으면 버린다. 못 읽었으면 알던 값을 지우지 않는다.
        if (version is not null && string.Equals(path, Path, StringComparison.OrdinalIgnoreCase)) Version = version;
        return version;

        bool IsSame(string p, DateTime at) => at == written && string.Equals(p, path, StringComparison.OrdinalIgnoreCase);
    }

    // winget 은 바로 가기(심볼릭 링크)를 둔다 — 링크가 아니라 그것이 가리키는 파일의 시각을 본다.
    private static DateTime WrittenAt(string path)
    {
        try { return File.GetLastWriteTimeUtc(File.ResolveLinkTarget(path, returnFinalTarget: true)?.FullName ?? path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return default; }
    }

    /// <summary>
    /// 설치 위치를 백그라운드에서 다시 찾는다(창 활성화·트레이 메뉴·설정 창 등 화면 갱신용, 기다리지 않는다).
    /// PATH 의 모든 폴더를 확인하므로(끊긴 네트워크 드라이브가 있으면 오래 걸릴 수 있다) UI 스레드에서 돌리지 않는다.
    /// </summary>
    public void Refresh() => _ = RefreshAsync();

    /// <summary>설치 위치·Git Bash 를 백그라운드에서 다시 찾아 상태에 반영한다. 겹쳐 부르면 진행 중인 확인을 함께 기다린다. 설치돼 있으면 true.</summary>
    public Task<bool> RefreshAsync() =>
        _refreshTask is { IsCompleted: false } running ? running : _refreshTask = RefreshCoreAsync();

    private async Task<bool> RefreshCoreAsync()
    {
        var (found, gitBash) = await Task.Run(() => (ClaudeCli.Locate(), ClaudeCli.LocateGitBash()));
        if (!string.Equals(found, Path, StringComparison.OrdinalIgnoreCase))
        {
            Path = found;
            Version = null;
        }
        // 창이 활성화될 때마다 불리지만 파일이 바뀌었을 때만 claude 를 띄운다(claude 가 스스로 업데이트했으면 화면의 버전이 따라온다).
        if (found is not null) _ = InstalledVersionAsync(found);
        GitBashPath = gitBash;
        IsChecked = true;
        return found is not null;
    }

    /// <summary>
    /// claude 가 있으면 곧바로 true. 없으면 설치할지 묻고, 설치까지 마치면 true(취소·실패면 false — 실패는 이미 안내했다).
    /// 이미 다른 곳(안내 띠·트레이·설정)에서 설치 중이면 묻지 않고 그 설치를 기다린다.
    /// 계정 추가·다시 로그인·새 창 실행·세션 이어하기가 실행 직전에 부른다.
    /// </summary>
    public async Task<bool> EnsureInstalledAsync()
    {
        if (_installTask is { IsCompleted: false } running) return await running;
        if (await RefreshAsync()) return true;
        if (_installTask is { IsCompleted: false } started) return await started; // 확인하는 사이 설치가 시작됐다
        if (!_dialogs.Confirm(L["CliMissingTitle"], L["CliMissingAsk"], L["CliBannerInstall"], L["UpdLater"])) return false;
        return await InstallAsync();
    }

    /// <summary>
    /// 최신 Claude Code 를 진행률 창과 함께 설치한다. 성공하면 true, 취소·실패면 false(실패는 오류 창으로 알림).
    /// 이미 설치 중이면 새로 시작하지 않고 그 결과를 기다린다.
    /// </summary>
    public Task<bool> InstallAsync() =>
        _installTask is { IsCompleted: false } running ? running : _installTask = InstallCoreAsync();

    private async Task<bool> InstallCoreAsync()
    {
        IsInstalling = true;
        try
        {
            string? installed = null;
            bool completed = await _dialogs.RunWithReport(L["CliInstallTitle"], L["CliStageResolving"], async (report, ct) =>
            {
                Progress<CliInstallProgress> progress = new(p => report.Report(Describe(p)));
                installed = await Task.Run(() => ClaudeInstaller.InstallAsync(progress, ct), ct);
            });
            if (!completed || installed is null) return false;

            Path = installed;
            Version = null;
            // 버전 읽기(새 exe 는 백신 검사로 몇 초 걸릴 수 있다)를 기다리지 않고 바로 다음 단계(이름 입력·로그인)로 넘어간다.
            _ = AnnounceInstalledAsync(installed);
            return true;
        }
        catch (Exception ex) when (ex is ClaudeInstallException or HttpRequestException or IOException or UnauthorizedAccessException
                                       or TimeoutException or Win32Exception or InvalidOperationException)
        {
            string reason = ex switch
            {
                ClaudeInstallException => ex.Message,
                HttpRequestException => L.Tr("CliErrNetwork", ex.Message),
                TimeoutException => L["CliErrTimeout"],
                _ => ex.Message,
            };
            _dialogs.ShowError(L.Tr("CliInstallFailed", reason));
            return false;
        }
        finally
        {
            IsInstalling = false;
            Refresh();
        }
    }

    /// <summary>설치된 버전을 읽어 화면에 반영하고 설치 완료를 알린다(토스트·트레이 알림).</summary>
    private async Task AnnounceInstalledAsync(string path)
    {
        Installed?.Invoke(await InstalledVersionAsync(path));
    }

    /// <summary>
    /// Git for Windows 설치를 돕는다: winget 이 있으면 보이는 창에서 설치를 돌리고(진행·UAC 를 사용자가 보게), 없으면 내려받기 페이지를 연다.
    /// </summary>
    public void InstallGit()
    {
        try
        {
            if (ClaudeCli.LocateWinget() is { } winget)
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = SystemTools.PowerShell,
                    Arguments = $"-NoProfile -NoExit -Command \"& '{winget.Replace("'", "''")}' install --id Git.Git -e --source winget --accept-package-agreements --accept-source-agreements\"",
                    UseShellExecute = true,
                });
            }
            else
            {
                Process.Start(new ProcessStartInfo(GitDownloadUrl) { UseShellExecute = true });
            }
        }
        catch (Exception ex) { _dialogs.ShowError(ex.Message); }
    }

    /// <summary>설치 단계 → 진행률 창 문구. 내려받는 동안만 퍼센트와 크기를 보여 주고 취소할 수 있다.</summary>
    private static ProgressReport Describe(CliInstallProgress p) => p.Stage switch
    {
        CliInstallStage.Downloading when p.Total > 0 => new(
            L.Tr("CliStageDownloading", p.Version ?? ""),
            p.Received * 100.0 / p.Total,
            $"{p.Received / 1048576.0:0.0} MB / {p.Total / 1048576.0:0.0} MB"),
        CliInstallStage.Downloading => new(L.Tr("CliStageDownloading", p.Version ?? ""), null, $"{p.Received / 1048576.0:0.0} MB"),
        CliInstallStage.Installing => new(L["CliStageInstalling"], null, L["CliStageNoCancel"], CanCancel: false),
        CliInstallStage.Finishing => new(L["CliStageFinishing"], null, L["CliStageNoCancel"], CanCancel: false),
        _ => new(L["CliStageResolving"]),
    };
}
