using System.Windows.Threading;
using ClaudeAccountSwitcher.Localization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ClaudeAccountSwitcher.Services;

/// <summary>
/// 앱 업데이트의 상태와 알림. 켜자마자 한 번, 이후 6시간마다 조용히 확인한다(설정으로 끌 수 있음). 실패하면 간격을 늘려 가며
/// 다시 해 보고, 사용자가 관리 창을 다시 열 때 마지막 확인이 오래됐으면 그때도 확인한다.
/// <para>
/// 새 버전을 찾아도 하던 일을 막는 창은 띄우지 않는다. 한 번에 한 군데에서만 알린다:
/// 관리 창이 보이면 목록 위 안내 띠(<see cref="IsNoticeVisible"/>) → "나중에"를 누르면 제목 표시줄 배지(<see cref="IsBadgeVisible"/>),
/// 창이 숨어 있으면 트레이 알림(<see cref="Found"/>). 어디를 누르든 업데이트 창 하나가 안내 → 받기 → 적용을 이어 간다.
/// Simple Remote Desktop·SimpleVPN 과 같은 흐름이다.
/// </para>
/// </summary>
public sealed partial class UpdateCoordinator : ObservableObject
{
    private static readonly TimeSpan FirstCheckDelay = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan PeriodicInterval = TimeSpan.FromHours(6);
    private static readonly TimeSpan StaleAge = TimeSpan.FromMinutes(30);

    /// <summary>켜진 뒤 이 시간 안에 찾은 새 버전만 "켜질 때 알아서 업데이트"의 대상이다 — 그 뒤에는 사용자가 쓰고 있을 수 있다.</summary>
    private static readonly TimeSpan StartupWindow = TimeSpan.FromMinutes(3);

    /// <summary>확인하지 못했을 때(로그온 직후 인터넷이 아직 안 붙은 경우 등) 다시 해 보는 간격. 마지막 값을 계속 쓴다.</summary>
    private static readonly TimeSpan[] RetryIntervals =
        [TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(30)];

    private readonly ProfileStore _store;
    private readonly IDialogService _dialogs;
    private readonly Terminal.TerminalService _terminals;
    private DispatcherTimer? _timer;
    private DateTime _checkedAt;
    private readonly DateTime _startedAt = DateTime.UtcNow;
    private int _failures;
    private bool _busy;
    private bool _checkedOnce;
    private string? _dismissedTag;

    public UpdateCoordinator(ProfileStore store, IDialogService dialogs, Terminal.TerminalService terminals)
    {
        _store = store;
        _dialogs = dialogs;
        _terminals = terminals;
        LocalizationManager.Instance.LanguageChanged += () => OnPropertyChanged(string.Empty);
    }

    private static LocalizationManager L => LocalizationManager.Instance;

    /// <summary>찾아 둔, 건너뛰지 않은 새 버전(없으면 null).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUpdate), nameof(IsNoticeVisible), nameof(IsBadgeVisible), nameof(NoticeDetail), nameof(BadgeText), nameof(MenuText))]
    private UpdateInfo? _available;

    public bool HasUpdate => Available is not null;

    /// <summary>목록 위 안내 띠를 보일지. "나중에"를 누르거나 업데이트 창을 닫으면 이번 실행 동안 그 버전은 배지로만 남는다.</summary>
    public bool IsNoticeVisible => Available is { } info && info.Tag != _dismissedTag;

    /// <summary>제목 표시줄 배지를 보일지. 안내 띠가 보이는 동안은 겹치지 않게 감춘다.</summary>
    public bool IsBadgeVisible => HasUpdate && !IsNoticeVisible;

    /// <summary>지금 버전 "v0.15.1".</summary>
    public string CurrentVersionText { get; } = "v" + UpdateService.CurrentVersion.ToString(3);

    /// <summary>안내 띠 설명: "v0.15.1 → v0.15.2  ·  55.7 MB".</summary>
    public string NoticeDetail => Available is not { } info ? ""
        : $"{CurrentVersionText} → {VersionText(info)}" + (info.Size > 0 ? $"  ·  {ByteFormatter.FormatBytes(info.Size)}" : "");

    /// <summary>배지 문구: "새 버전 v0.15.2".</summary>
    public string BadgeText => Available is { } info ? L.Tr("UpdBadge", VersionText(info)) : "";

    /// <summary>트레이 메뉴 문구. 새 버전이 없으면 "업데이트 확인…".</summary>
    public string MenuText => Available is { } info ? L.Tr("UpdMenu", VersionText(info)) : L["TrayCheckUpdate"];

    /// <summary>인스톨러를 띄웠으니 앱을 종료해 달라는 요청(App 이 Shutdown).</summary>
    public event Action? RestartRequested;

    /// <summary>자동 확인에서 새 버전을 처음 찾았을 때("v0.15.2"). App 이 관리 창이 숨어 있으면 트레이 알림을 띄운다.</summary>
    public event Action<string>? Found;

    /// <summary>지금 관리 창이 보이는지(App 이 정한다). 보이면 업데이트 뒤 다시 띄운 앱이 관리 창을 연다.</summary>
    public Func<bool>? IsWindowVisible { get; set; }

    /// <summary>사용자가 지금 앱의 창을 쓰고 있는지(App 이 정한다: 보이는 창이 하나라도 있다). 쓰는 중에는 알아서 업데이트하지 않는다.</summary>
    public Func<bool>? IsInUse { get; set; }

    /// <summary>자동 확인 시작(앱 시작 시 1회 호출). 설정이 꺼져 있어도 타이머는 돌되 틱마다 설정을 다시 본다.</summary>
    public void StartPeriodic()
    {
        _timer = new DispatcherTimer { Interval = FirstCheckDelay };
        _timer.Tick += async (_, _) =>
        {
            _ = Task.Run(() => UpdateService.RemoveUsedInstallers()); // 지난번에 설치하고 남은 것
            await CheckQuietlyAsync();
        };
        _timer.Start();
    }

    /// <summary>사용자가 관리 창을 다시 열었다: 마지막 확인이 오래됐으면 다시 확인한다.</summary>
    public void CheckIfStale()
    {
        // 나이가 음수면 시계를 되돌린 것이다 — 언제 확인했는지 알 수 없으니 다시 확인한다.
        if (_timer is not null && _checkedAt != default && DateTime.UtcNow - _checkedAt is var age && (age > StaleAge || age < TimeSpan.Zero)) _ = CheckQuietlyAsync();
    }

    private async Task CheckQuietlyAsync()
    {
        if (_busy || !_store.Data.AutoUpdateCheck)
        {
            SetInterval(PeriodicInterval);
            return;
        }

        try
        {
            var before = Available?.Tag;
            var info = await CheckAsync();
            _failures = 0;
            SetInterval(PeriodicInterval);
            bool first = !_checkedOnce;
            _checkedOnce = true;
            // 자동으로 업데이트: 새 버전을 미리 받아 둔다. 켜진 직후이고 아무도 쓰고 있지 않으면 바로 바꾸고, 아니면 다음에 켜질 때 바꾼다.
            if (Available is { } found && await StageAsync(found) && first && InstallStaged(startup: false)) return; // 설치 프로그램을 띄웠다 — 앱이 곧 끝난다
            if (info is not null && Available is not null && info.Tag != before) Found?.Invoke(VersionText(info));
        }
        catch
        {
            // 오프라인 등 — 조용히 넘어가고 조금 뒤 다시 해 본다.
            SetInterval(RetryIntervals[Math.Min(_failures++, RetryIntervals.Length - 1)]);
        }
    }

    private void SetInterval(TimeSpan interval)
    {
        if (_timer is null) return;
        _timer.Stop();
        _timer.Interval = interval;
        _timer.Start();
    }

    /// <summary>
    /// 받아 둔 새 버전을 지금 묻지 않고 설치해도 되는지("자동으로 업데이트" 설정).
    /// 켜진 지 얼마 안 됐고 · 사용자가 앱의 창을 쓰고 있지 않고 · 앱과 함께 닫힐 대화가 없고 · 이 버전을 이미 한 번 해 본 것이 아닐 때만.
    /// 마지막 조건은 설치가 끝났는데도 버전이 그대로인 경우(설치 실패)에 켤 때마다 되풀이하지 않게 한다 — 그때는 알리기만 한다.
    /// </summary>
    public static bool CanInstallAtStartup(bool enabled, TimeSpan sinceStart, bool inUse, int tabsClosingWithApp, string? triedVersion, string version) =>
        enabled && sinceStart <= StartupWindow && !inUse && tabsClosingWithApp == 0 && !string.Equals(triedVersion, version, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 새 버전을 백그라운드에서 받아 서명까지 확인해 둔다(이미 받아 두었으면 그대로). 받아 둔 것이 있으면 true.
    /// 받지 못했거나 확인하지 못했으면 false — 평소처럼 새 버전이 있다고 알리기만 한다(까닭은 사용자가 업데이트 창을 열면 보인다).
    /// </summary>
    private async Task<bool> StageAsync(UpdateInfo info)
    {
        if (!_store.Data.AutoInstallUpdates) return false;
        if (UpdateService.StagedVersion() == info.Version) return true;
        _busy = true;
        try
        {
            await UpdateService.StageAsync(info);
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return false;
        }
        finally { _busy = false; }
    }

    /// <summary>
    /// 받아 둔 새 버전을 다시 확인하고 설치 프로그램을 띄운다(앱은 곧 끝나고, 새 버전으로 다시 켜진다). 그렇게 했으면 true.
    /// </summary>
    /// <param name="startup">
    /// 앱이 막 켜지는 중인지(창을 띄우기 전 — App 이 부른다). 그때는 쓰고 있는 사람이 있을 수 없으므로 그 조건은 보지 않는다.
    /// </param>
    public bool InstallStaged(bool startup)
    {
        if (UpdateService.StagedVersion() is not { } staged) return false;
        if (staged <= UpdateService.CurrentVersion) { UpdateService.DiscardStaged(); return false; } // 이미 그 버전이다(지난번에 설치됐다)
        string version = staged.ToString(3);
        bool skipped = string.Equals(_store.Data.SkippedUpdateVersion, version, StringComparison.OrdinalIgnoreCase);
        if (skipped || !_store.Data.AutoUpdateCheck || !CanInstallAtStartup(_store.Data.AutoInstallUpdates, startup ? TimeSpan.Zero : DateTime.UtcNow - _startedAt,
                !startup && IsInUse?.Invoke() == true, _terminals.LiveLocalCount, _store.Data.AutoInstallTriedVersion, version)) return false;
        if (UpdateService.TakeStaged() is not { } installer) return false; // 받아 둔 것이 바뀌었다 — 지웠다. 다음 확인 때 다시 받는다

        _store.Data.AutoInstallTriedVersion = version;
        _store.Save();
        // 백신·정책이 실행을 막을 수 있다. 여기서 예외가 나가면 켜지던 앱이 트레이도 없이 멈춘다 — 평소처럼 켜지고 새 버전이 있다고 알리기만 한다.
        try { Install(installer); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or System.IO.IOException or InvalidOperationException)
        {
            installer.Dispose();
            return false;
        }
        return true;
    }

    /// <summary>GitHub Releases 에서 새 버전을 확인한다. 건너뛰기로 한 버전이면 돌려주기만 하고 알리지는 않는다.</summary>
    /// <returns>새 버전. 지금이 최신이면 null</returns>
    public async Task<UpdateInfo?> CheckAsync(CancellationToken ct = default)
    {
        _busy = true;
        try
        {
            var info = await UpdateService.CheckAsync(ct);
            _checkedAt = DateTime.UtcNow;
            bool skipped = info is not null && string.Equals(_store.Data.SkippedUpdateVersion, info.Tag.TrimStart('v', 'V'), StringComparison.OrdinalIgnoreCase);
            Available = skipped ? null : info;
            return info;
        }
        finally { _busy = false; }
    }

    /// <summary>
    /// 찾아 둔 새 버전이 지금도 가장 새것인지 다시 확인한다. 찾아 둔 것은 길게는 여섯 시간 전의 소식이라, 그 사이에 더 새 버전이 나왔으면
    /// 한 단계 낮은 버전을 받게 되고 업데이트를 한 번 더 해야 한다(0.24.0 까지 그랬다 — 릴리스가 이어 나온 날 사용자가 겪었다).
    /// </summary>
    /// <returns>가장 새 버전. 확인하지 못했으면 <paramref name="known"/> 그대로, 이제는 새 버전이 없으면 null</returns>
    public async Task<UpdateInfo?> LatestAsync(UpdateInfo known, CancellationToken ct = default)
    {
        if (AppPaths.IsReadOnly) return known; // 화면 확인은 서버에 묻지 않는다
        try { return await CheckAsync(ct); }
        catch (Exception) when (!ct.IsCancellationRequested) { return known; }
    }

    /// <summary>서명을 확인하고 설치 파일을 내려받는다. 확인하지 못하면 <see cref="UpdateVerificationException"/>.</summary>
    /// <returns>확인을 마친 설치 파일(실행할 때까지 쥐고 있는다)</returns>
    public async Task<VerifiedInstaller> DownloadAsync(UpdateInfo info, IProgress<UpdateProgress> progress, CancellationToken ct)
    {
        _busy = true;
        try { return await UpdateService.DownloadAsync(info, progress, ct); }
        finally { _busy = false; }
    }

    /// <summary>
    /// 업데이트를 시작해도 되는지. 앱이 가상 콘솔을 직접 쥔 탭은 앱과 함께 닫히므로, 그런 탭이 돌고 있으면 받기 전에 묻는다.
    /// 호스트가 쥔 탭(보통의 경우)과 따로 뜬 창의 대화는 앱이 꺼져도 살아 있어 묻지 않는다 — 업데이트가 끝나면 탭이 그대로 돌아온다.
    /// </summary>
    public bool ConfirmStart() => _terminals.LiveLocalCount is not (> 0 and var count)
        || _dialogs.Confirm(L["UpdTitle"], L.Tr("TermUpdateAsk", count), L["TermUpdateOk"], danger: true);

    /// <summary>받아 둔 인스톨러를 띄우고 앱을 끝낸다(인스톨러가 교체한 뒤 다시 켠다).</summary>
    public void Install(VerifiedInstaller installer)
    {
        UpdateService.RunInstaller(installer, IsWindowVisible?.Invoke() == true);
        RestartRequested?.Invoke();
    }

    /// <summary>업데이트 창을 연다. 찾아 둔 새 버전이 있으면 그 안내에서, 없으면 확인부터 시작한다.</summary>
    [RelayCommand]
    public void Open() => _dialogs.ShowUpdate();

    /// <summary>"나중에": 안내 띠를 배지로 접는다.</summary>
    [RelayCommand]
    public void DismissNotice()
    {
        if (!IsNoticeVisible) return;
        _dismissedTag = Available!.Tag;
        OnPropertyChanged(nameof(IsNoticeVisible));
        OnPropertyChanged(nameof(IsBadgeVisible));
    }

    /// <summary>이 버전은 다시 알리지 않는다. 직접 확인하면 여전히 보인다.</summary>
    public void Skip(UpdateInfo info)
    {
        _store.Data.SkippedUpdateVersion = info.Tag.TrimStart('v', 'V');
        _store.Save();
        Available = null;
    }

    public static string VersionText(UpdateInfo info) => "v" + info.Version.ToString(3);
}
