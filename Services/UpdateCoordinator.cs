using System.Windows.Threading;
using ClaudeAccountSwitcher.Localization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace ClaudeAccountSwitcher.Services;

/// <summary>
/// 업데이트 사용자 흐름: 확인 → 안내 → 진행률 다운로드 → 인스톨러 실행 → 앱 종료 요청.
/// 시작 직후 한 번(네트워크가 올라오기까지 잠깐 기다림)과 이후 6시간마다 조용히 확인한다(설정으로 끌 수 있음).
/// <para>
/// 자동 확인에서 새 버전을 찾으면 하던 일을 막는 확인 창 대신 <see cref="Available"/> 를 채운다 — 관리 창 위쪽 안내 띠
/// ("새 버전이 나왔어요 [업데이트] [이 버전 건너뛰기]")와 트레이 알림이 이 값을 보고 알린다. 건너뛴 버전은 다시 알리지 않는다.
/// 트레이 메뉴·설정 창의 "업데이트 확인"(수동)은 결과를 바로 알려 준다(최신이면 그렇다고, 새 버전이면 곧장 업데이트할지).
/// </para>
/// </summary>
public sealed partial class UpdateCoordinator(ProfileStore store, IDialogService dialogs) : ObservableObject
{
    private static readonly TimeSpan FirstCheckDelay = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan PeriodicInterval = TimeSpan.FromHours(6);

    private static LocalizationManager L => LocalizationManager.Instance;

    private DispatcherTimer? _timer;
    private bool _busy;

    /// <summary>찾아 둔 새 버전(없으면 null). 관리 창 안내 띠가 바인딩한다.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUpdate), nameof(AvailableText))]
    private UpdateInfo? _available;

    public bool HasUpdate => Available is not null;

    /// <summary>안내 띠 제목: "새 버전 0.15.0이 나왔어요".</summary>
    public string AvailableText => Available is { } info ? L.Tr("UpdBannerTitle", Version(info)) : "";

    /// <summary>인스톨러를 띄웠으니 앱을 종료해 달라는 요청(App 이 Shutdown).</summary>
    public event Action? RestartRequested;

    /// <summary>자동 확인에서 새 버전을 처음 찾았을 때(버전). App 이 트레이 알림을 띄운다.</summary>
    public event Action<string>? Found;

    /// <summary>지금 관리 창이 보이는지(App 이 정한다). 보이면 업데이트 뒤 다시 띄운 앱이 관리 창을 연다.</summary>
    public Func<bool>? IsWindowVisible { get; set; }

    /// <summary>자동 확인 시작(앱 시작 시 1회 호출). 설정이 꺼져 있어도 타이머는 돌되 틱마다 설정을 다시 본다.</summary>
    public void StartPeriodic()
    {
        _timer = new DispatcherTimer { Interval = FirstCheckDelay };
        _timer.Tick += async (_, _) =>
        {
            _timer.Interval = PeriodicInterval;
            if (store.Data.AutoUpdateCheck) await CheckAsync(manual: false);
        };
        _timer.Start();
    }

    /// <summary>GitHub Releases 에서 새 버전을 확인한다.</summary>
    /// <param name="manual">사용자가 직접 호출했는지. true 면 "최신 버전" 안내/오류도 표시하고, 새 버전이면 바로 업데이트할지 묻는다.</param>
    public async Task CheckAsync(bool manual)
    {
        if (_busy) return; // 자동 확인과 수동 확인이 겹치지 않게
        _busy = true;
        try
        {
            var info = await UpdateService.CheckAsync();
            if (info is null)
            {
                Available = null;
                if (manual) dialogs.ShowInfo(L["UpdTitle"], L["UpdNone"]);
                return;
            }

            string ver = Version(info);
            if (manual)
            {
                Available = info;
                _busy = false;
                if (dialogs.Confirm(L["UpdTitle"], L.Tr("UpdAvailable", ver), L["UpdNow"], L["UpdLater"])) await InstallAsync();
                return;
            }

            // 자동 확인: 건너뛰기로 한 버전이면 조용히 넘어간다.
            if (string.Equals(store.Data.SkippedUpdateVersion, ver, StringComparison.OrdinalIgnoreCase)) return;
            bool isNew = Available?.Tag != info.Tag;
            Available = info;
            if (isNew) Found?.Invoke(ver);
        }
        catch (Exception ex)
        {
            if (manual) dialogs.ShowError(ex.Message); // 자동 확인은 실패해도 조용히 넘어간다(오프라인 등)
        }
        finally
        {
            _busy = false;
        }
    }

    /// <summary>찾아 둔 새 버전을 내려받아 설치한다(안내 띠의 [업데이트]·트레이 알림).</summary>
    public async Task InstallAsync()
    {
        if (Available is not { } info || _busy) return;
        _busy = true;
        try
        {
            string? path = null;
            bool ok = await dialogs.RunWithProgress(L["UpdTitle"], L.Tr("UpdDownloading", Version(info)),
                async (progress, ct) => path = await UpdateService.DownloadAsync(info, progress, ct));
            if (!ok || path is null) return; // 사용자가 취소

            UpdateService.RunInstaller(path, IsWindowVisible?.Invoke() == true);
            RestartRequested?.Invoke(); // 인스톨러가 교체할 수 있도록 종료
        }
        catch (Exception ex) { dialogs.ShowError(ex.Message); }
        finally { _busy = false; }
    }

    /// <summary>이 버전은 다시 알리지 않는다(안내 띠의 [이 버전 건너뛰기]). 수동 확인에서는 여전히 보인다.</summary>
    public void SkipAvailable()
    {
        if (Available is not { } info) return;
        store.Data.SkippedUpdateVersion = Version(info);
        store.Save();
        Available = null;
    }

    private static string Version(UpdateInfo info) => info.Tag.TrimStart('v', 'V');
}
