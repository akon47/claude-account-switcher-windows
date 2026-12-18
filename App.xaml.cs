using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ClaudeAccountSwitcher.Localization;
using ClaudeAccountSwitcher.Models;
using ClaudeAccountSwitcher.Services;
using ClaudeAccountSwitcher.ViewModels;
using ClaudeAccountSwitcher.Views;
using CommunityToolkit.Mvvm.Input;
using H.NotifyIcon;
using H.NotifyIcon.Core;
using Microsoft.Extensions.DependencyInjection;

namespace ClaudeAccountSwitcher;

/// <summary>
/// 합성 루트(Composition Root). DI 컨테이너 구성 + 단일 인스턴스 + 트레이 상주 + 관리 창/다이얼로그 호스팅.
/// </summary>
public partial class App : Application
{
    private const int TrayRecentSessions = 8;

    private IServiceProvider _services = null!;
    private ProfileStore _store = null!;
    private MainViewModel _mainVm = null!;
    private SingleInstance? _instance;
    private TaskbarIcon? _tray;
    private ContextMenu _menu = null!;
    private MainWindow? _window;
    private FileSystemWatcher? _watcher;
    private DispatcherTimer? _reloadDebounce;
    private Action? _balloonAction;

    private static LocalizationManager L => LocalizationManager.Instance;

    private IDialogService Dialogs => _services.GetRequiredService<IDialogService>();

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // 관리자 권한으로 다시 띄워진 경우(새 메뉴 옵션을 처음 켤 때 1회): 패키지 서명 인증서만 신뢰 등록하고 끝낸다.
        if (e.Args.Contains(ShellPackage.TrustCertificateArgument)) { Shutdown(ShellPackage.TrustCertificateElevated()); return; }

        FixToolTipBetweenShowDelay();
        _services = BuildServiceProvider();
        _store = _services.GetRequiredService<ProfileStore>();

        // 탐색기 우클릭 메뉴에서 호출된 경우: 트레이 없이 해당 계정으로 실행만 하고 종료(claude 설치 확인 등 대화가 끝난 뒤)
        if (TryStartCliLaunch(e.Args)) return;

        // UI 자동 검증용: 창을 그려 PNG 로 저장하고 종료(트레이·단일 인스턴스 검사 없음).
        if (TryHandleScreenshot(e.Args)) return;

        // 이미 떠 있으면 그 인스턴스의 관리 창을 열어 주고 끝낸다(트레이 아이콘이 둘 생기지 않게).
        _instance = new SingleInstance();
        if (!_instance.TryAcquire()) { Shutdown(); return; }

        InstallExceptionHandlers();

        _store.Load();
        _store.PruneOrphanDirs();   // 목록에 없고 데이터도 없는 빈 프로필 폴더 정리
        ProfileStore.PurgeDeleted(); // 30일 지난 삭제 보관 폴더 정리
        InitLanguage();             // 탐색기 메뉴 제목을 현재 언어로 쓰려면 레지스트리 복원보다 먼저 적용해야 한다
        ReconcileStartupSettings(); // 저장된 설정대로 자동실행/탐색기 레지스트리 복원(업데이트 후 초기화 방지)

        _mainVm = _services.GetRequiredService<MainViewModel>();
        _mainVm.Changed += OnDataChanged;
        _mainVm.UsageUpdated += RebuildMenu; // 사용량 조회 완료 시 트레이 라벨만 갱신
        _mainVm.LoginCompleted += text => { if (_window is not { IsVisible: true }) Notify("Claude Account Switcher", text); };
        var cli = _services.GetRequiredService<ClaudeCliService>();
        cli.Refresh();
        cli.Installed += OnCliInstalled;
        LocalizationManager.Instance.LanguageChanged += OnLanguageChanged;
        SetupProfileWatcher();
        SetupTray();
        // 설치 여부·설치 중 상태가 바뀌면 트레이 맨 위 "Claude Code 설치…" 항목을 다시 맞춘다(실패·취소 후 잠긴 채 남지 않게).
        cli.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(ClaudeCliService.IsMissing) or nameof(ClaudeCliService.IsInstalling)) RebuildMenu();
        };
        _instance.ListenForActivation(Dispatcher, ShowWindow);

        // 수동 실행(자동 실행 인자 없음)이면 트레이에 들어갔음을 토스트로 알린다(첫 사용자 "안 켜졌나?" 혼란 방지).
        // --show 로 띄우거나 아직 계정이 하나도 없으면(처음 설치 직후) 토스트 대신 관리 창을 곧바로 연다 —
        // 빈 목록의 안내와 (claude 가 없으면) 설치 안내 띠가 첫 화면에서 바로 보이게.
        bool firstRun = _store.Data.Profiles.Count == 0 && !e.Args.Contains("--autostart");
        if (e.Args.Contains("--show") || firstRun) ShowWindow();
        // 자동 업데이트의 인스톨러가 설치를 마치고 다시 띄웠다(--updated) → "트레이에서 실행 중" 대신 무엇이 바뀌었는지 알린다.
        string updated = L.Tr("ToastAppUpdated", UpdateService.CurrentVersion.ToString(3));
        if (e.Args.Contains("--updated"))
        {
            if (_window is { IsVisible: true }) _mainVm.ShowToast(updated);
            else Notify(L["UpdTitle"], updated);
        }
        else if (!e.Args.Contains("--show") && !firstRun && !e.Args.Contains("--autostart")) Notify("Claude Account Switcher", L["TrayRunningBody"]);
        _ = ShowModernMenuHintOnceAsync();

        // 세션 자동 유지 감시 시작(KeepSessionAlive 켜진 프로필의 5시간 창을 리셋 즉시 재시작).
        _services.GetRequiredService<SessionKeepAliveService>().Start();

        // 업데이트: 켜자마자 1회 + 6시간마다 조용히 확인. 새 버전이 있을 때만 안내.
        var updates = _services.GetRequiredService<UpdateCoordinator>();
        updates.RestartRequested += Shutdown;
        updates.IsWindowVisible = () => _window is { IsVisible: true };
        // 새 버전: 창이 보이면 안내 띠로 충분하고, 트레이에만 있으면 알림(누르면 업데이트 창).
        updates.Found += version =>
        {
            if (_window is not { IsVisible: true, WindowState: not WindowState.Minimized })
                Notify(L["UpdNewTitle"], L.Tr("UpdNotifyBody", version), updates.Open);
        };
        updates.PropertyChanged += (_, args) => { if (args.PropertyName == nameof(UpdateCoordinator.HasUpdate)) RebuildMenu(); };
        updates.StartPeriodic();
    }

    private static IServiceProvider BuildServiceProvider() => new ServiceCollection()
        .AddSingleton<ProfileStore>()
        .AddSingleton<ClaudeCliService>()
        .AddSingleton<SessionStore>()
        .AddSingleton<UsageService>()
        .AddSingleton<SessionKeepAliveService>()
        .AddSingleton<LaunchService>()
        .AddSingleton<UpdateCoordinator>()
        .AddSingleton<IDialogService, DialogService>()
        .AddSingleton<MainViewModel>()
        .AddTransient<MainWindow>()
        .AddTransient<SettingsViewModel>()
        .AddTransient<UpdateWindowViewModel>()
        .AddTransient<SessionBrowserViewModel>()
        .BuildServiceProvider();

    /// <summary>
    /// .NET 6 이후 WPF 에서 한 컨트롤의 툴팁에서 다른 컨트롤로 바로 옮겨 가면 두 번째 툴팁이 안 뜨는 문제(dotnet/wpf#5703, #7764)를
    /// 피한다 — 툴팁 사이 전환 지연을 0 으로.
    /// </summary>
    private static void FixToolTipBetweenShowDelay()
    {
        ToolTipService.BetweenShowDelayProperty.OverrideMetadata(typeof(FrameworkElement), new FrameworkPropertyMetadata(0));
        ToolTipService.BetweenShowDelayProperty.OverrideMetadata(typeof(FrameworkContentElement), new FrameworkPropertyMetadata(0));
    }

    /// <summary>claude 설치가 끝났다: 관리 창이 보이면 그 안의 토스트로 충분하고, 숨어 있으면 트레이 알림으로 알린다.</summary>
    private void OnCliInstalled(string? version)
    {
        RebuildMenu();
        if (_window is not { IsVisible: true }) Notify(L["CliInstallTitle"], L.Tr("ToastCliInstalled", version ?? ""));
    }

    /// <summary>
    /// 처리되지 않은 예외로 트레이 앱이 소리 없이 사라지지 않게 한다: UI 스레드 예외는 테마 오류 창으로 보여주고
    /// 계속 실행하고, 관찰되지 않은 Task 예외는 프로세스를 죽이지 않도록 관찰 처리한다.
    /// </summary>
    private void InstallExceptionHandlers()
    {
        DispatcherUnhandledException += (_, args) =>
        {
            args.Handled = true;
            try { Dialogs.ShowError(L.Tr("ErrUnexpected", args.Exception.Message)); }
            catch { /* 오류 창마저 실패하면 조용히 넘어간다 */ }
        };
        TaskScheduler.UnobservedTaskException += (_, args) => args.SetObserved();
    }

    /// <summary>
    /// 저장된 사용자 설정(AppData)대로 자동실행/탐색기메뉴 레지스트리를 맞춘다.
    /// 업데이트가 구버전 언인스톨러를 돌려 HKCU 설정을 지워도 이 메서드가 복원한다.
    /// 미설정(null)이면 현재 레지스트리 상태로 시드한다(기존 사용자 설정 유지).
    /// </summary>
    private void ReconcileStartupSettings()
    {
        try
        {
            var data = _store.Data;

            // 자동 실행: 미설정이면 현재 상태로 시드한 뒤, 저장값을 레지스트리에 강제(+ --autostart 정규화).
            data.RunAtStartup ??= AutoStart.IsEnabled();
            AutoStart.Set(data.RunAtStartup.Value);

            // 탐색기 메뉴: 미설정이면 시드. ON 이면 항상 다시 맞추고(지워졌으면 복원 + 설치 경로·새 메뉴용 제목 값 갱신,
            // 바뀐 게 없으면 레지스트리에 쓰지 않는다), OFF 인데 남아있으면 제거.
            data.ExplorerMenu ??= ExplorerMenu.IsInstalled();
            if (data.ExplorerMenu.Value) ExplorerMenu.Install(data.Profiles);
            else if (ExplorerMenu.IsInstalled()) ExplorerMenu.Uninstall();

            ReconcileShellPackage();

            // 대화 기록 보관 기간: 앱이 관리 중이면 모든 설정 폴더에 다시 맞춘다(새 프로필·claude 가 설정을 다시 쓴 경우 대비).
            if (data.SessionRetentionDays is { } days)
            {
                var profiles = data.Profiles.ToList();
                _ = Task.Run(() => SessionRetention.Apply(profiles, days));
            }

            _store.Save();
        }
        catch { /* best effort — 복원 실패해도 앱은 동작 */ }
    }

    /// <summary>
    /// Windows 11 새 메뉴 패키지를 설정과 맞춘다(백그라운드). 켜져 있는데 업데이트·재설치로 버전이나 설치 위치가 달라졌으면
    /// 다시 등록하고, 꺼져 있거나 이 빌드에 패키지가 없는데(셸 확장 DLL 이 사라져 등록만 남은 상태) 남아 있으면 해제한다.
    /// 시작할 때는 UAC 를 띄우지 않는다 — 인증서가 신뢰돼 있지 않으면 그대로 두고 클래식 메뉴로 동작한다.
    /// 끝나면 클래식 동사를 등록 상태에 맞게 다시 쓴다(중복/누락 방지).
    /// </summary>
    private void ReconcileShellPackage()
    {
        bool wanted = _store.Data.ModernExplorerMenu && ShellPackage.IsSupported;
        bool register = wanted && !ShellPackage.IsUpToDate;
        bool unregister = !wanted && ShellPackage.IsRegistered;
        if (!register && !unregister) return;

        _ = Task.Run(() =>
        {
            if (unregister) ShellPackage.Unregister();
            else if (ShellPackage.IsCertificateTrusted) ShellPackage.Register();
        }).ContinueWith(_ => Dispatcher.BeginInvoke(() =>
        {
            if (ExplorerMenu.IsInstalled()) ExplorerMenu.Install(_store.Data.Profiles);
        }), TaskScheduler.Default);
    }

    /// <summary>첫 실행이면 윈도우 언어로 기본값을 정하고, 저장된 언어를 적용한다.</summary>
    private void InitLanguage()
    {
        string? lang = _store.Data.Language;
        if (string.IsNullOrEmpty(lang))
        {
            lang = LocalizationManager.ResolveDefaultCulture();
            _store.Data.Language = lang;
            _store.Save();
        }
        LocalizationManager.Instance.Culture = lang;
    }

    /// <summary>언어 변경 시 코드로 만든 문자열(트레이 메뉴 + 목록 상태)을 다시 그린다.</summary>
    private void OnLanguageChanged()
    {
        RebuildMenu();
        _mainVm.ReloadFromStore();

        // 탐색기 우클릭 메뉴 최상위 라벨도 현재 언어로 다시 쓴다(설치돼 있을 때만).
        if (ExplorerMenu.IsInstalled()) ExplorerMenu.Install(_store.Data.Profiles);
    }

    // ---------------------------------------------------------------- 트레이

    private void SetupTray()
    {
        _tray = new TaskbarIcon { ToolTipText = "Claude Account Switcher", Visibility = Visibility.Visible };
        try
        {
            _tray.IconSource = BitmapFrame.Create(new Uri("pack://application:,,,/Resources/app.ico"), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        }
        catch { /* 아이콘 로드 실패해도 기능은 동작 */ }

        _menu = new ContextMenu();
        _menu.Opened += (_, _) =>
        {
            RebuildMenu();
            _services.GetRequiredService<ClaudeCliService>().Refresh(); // 바뀌었으면 PropertyChanged 가 다시 그린다
        };
        _tray.ContextMenu = _menu;
        _tray.TrayLeftMouseUp += (_, _) => ShowWindow();
        _tray.TrayBalloonTipClicked += (_, _) =>
        {
            // 토스트 클릭 → 그 알림이 정해 둔 동작(없으면 관리 창 열기).
            var action = _balloonAction ?? ShowWindow;
            _balloonAction = null;
            action();
        };

        RebuildMenu();
        _tray.ForceCreate();
    }

    /// <summary>
    /// 트레이 메뉴를 현재 계정 목록으로 다시 만든다. 순서는 자주 쓰는 것부터: 관리 창 → 계정 전환(기본 계정은 ✓) →
    /// 새 창 ▸ 계정 ▸ 최근 폴더 → 최근 대화 → 설정·업데이트 → 종료. 켜고 끄는 설정은 설정 창에만 둔다(메뉴를 짧게).
    /// 툴팁도 기본 계정/잔량으로 갱신.
    /// </summary>
    private void RebuildMenu()
    {
        _store.RefreshAll();
        _menu.Items.Clear();

        var active = _store.Active;

        // claude 가 없으면 무엇을 해도 실행되지 않는다 → 맨 위에 설치 항목을 둔다.
        var cli = _services.GetRequiredService<ClaudeCliService>();
        if (cli.IsMissing)
        {
            MenuItem install = new() { Header = L["TrayInstallCli"], FontWeight = FontWeights.SemiBold, IsEnabled = !cli.IsInstalling };
            install.Click += (_, _) => _ = cli.InstallAsync();
            _menu.Items.Add(install);
            _menu.Items.Add(new Separator());
        }

        _menu.Items.Add(Item(L["TrayOpen"], ShowWindow, bold: true));
        _menu.Items.Add(new Separator());

        // 계정 전환: 작은 머리글 + 계정들. 기본 계정은 ✓ 로 표시(눌러도 그대로), 로그인이 안 된 계정은 흐리게.
        _menu.Items.Add(new MenuItem { Header = L["TraySwitchCaption"], IsEnabled = false, FontSize = 11 });
        if (_store.Data.Profiles.Count == 0)
            _menu.Items.Add(new MenuItem { Header = L["TrayNoProfiles"], IsEnabled = false });

        var signedIn = _store.Data.Profiles.Where(_store.HasCredentials).ToList();
        foreach (var p in _store.Data.Profiles)
        {
            bool isActive = p.Id == _store.Data.ActiveProfileId;
            bool hasCreds = _store.HasCredentials(p);
            MenuItem item = new()
            {
                Header = Label(p) + (hasCreds ? UsageSuffix(p) : L[p.IsApiKey ? "TrayNeedKey" : "TrayNeedLogin"]),
                IsChecked = isActive,
                IsEnabled = hasCreds,
                FontWeight = isActive ? FontWeights.SemiBold : FontWeights.Normal,
            };
            if (!isActive) item.Click += (_, _) => QuickSwitch(p);
            _menu.Items.Add(item);
        }

        _menu.Items.Add(new Separator());

        // 새 창 ▸ 계정 ▸ (최근 폴더 / 다른 폴더 선택…) — 폴더 선택 창 없이 자주 쓰는 폴더에서 바로 띄운다.
        MenuItem launch = new() { Header = L["TrayLaunch"], IsEnabled = signedIn.Count > 0 };
        foreach (var p in signedIn)
        {
            MenuItem li = new() { Header = Label(p) };
            li.Items.Add(new MenuItem { Header = L["CtxLoading"], IsEnabled = false });
            li.SubmenuOpened += (_, args) =>
            {
                if (ReferenceEquals(args.OriginalSource, li)) FillLaunchFolders(li, p);
            };
            launch.Items.Add(li);
        }
        _menu.Items.Add(launch);

        // 최근 대화 이어하기 ▸ (전 계정 통합, 열 때 비동기로 채움)
        MenuItem recent = new() { Header = L["TrayRecentSessions"], IsEnabled = signedIn.Count > 0 };
        recent.Items.Add(new MenuItem { Header = L["CtxLoading"], IsEnabled = false });
        recent.SubmenuOpened += async (_, args) =>
        {
            if (ReferenceEquals(args.OriginalSource, recent)) await FillRecentSessionsAsync(recent, signedIn);
        };
        _menu.Items.Add(recent);

        _menu.Items.Add(new Separator());
        _menu.Items.Add(Item(L["TraySettings"], () => Dialogs.ShowSettings()));
        var updates = _services.GetRequiredService<UpdateCoordinator>();
        _menu.Items.Add(Item(updates.MenuText, updates.Open, bold: updates.HasUpdate)); // 평소 "업데이트 확인…", 새 버전이 있으면 굵게
        _menu.Items.Add(new Separator());
        _menu.Items.Add(Item(L["TrayExit"], Shutdown));

        if (_tray is not null) _tray.ToolTipText = BuildTrayTooltip(active);

        static MenuItem Item(string header, Action onClick, bool bold = false)
        {
            MenuItem mi = new() { Header = header, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal };
            mi.Click += (_, _) => onClick();
            return mi;
        }
    }

    /// <summary>트레이 "새 창 ▸ 계정" 서브메뉴: 최근 작업 폴더 + "다른 폴더 선택…".</summary>
    private void FillLaunchFolders(MenuItem menu, Profile p)
    {
        menu.Items.Clear();
        foreach (string dir in _services.GetRequiredService<LaunchService>().RecentFolders())
        {
            var row = SessionMenuEntry.ForFolder(dir, new RelayCommand(() => { }));
            MenuItem mi = new() { Header = row.Header, InputGestureText = row.Gesture, ToolTip = row.Tip };
            mi.Click += (_, _) => _ = _mainVm.LaunchInFolderAsync(p, dir);
            menu.Items.Add(mi);
        }
        if (menu.Items.Count > 0) menu.Items.Add(new Separator());
        MenuItem pick = new() { Header = L["CtxLaunchPick"] };
        pick.Click += (_, _) => _ = _mainVm.DoLaunchAsync(p);
        menu.Items.Add(pick);
    }

    /// <summary>트레이 "최근 세션 이어하기" 서브메뉴를 전 계정의 최근 세션으로 채운다(열릴 때마다 새로).</summary>
    private async Task FillRecentSessionsAsync(MenuItem menu, IReadOnlyList<Profile> profiles)
    {
        var sessions = _services.GetRequiredService<SessionStore>();
        string? activeId = _store.Data.ActiveProfileId;
        List<(SessionEntry Entry, Profile Profile)> all = [];
        try
        {
            all = await Task.Run(() => profiles
                .SelectMany(p => sessions.ListRecentForProfile(p, p.Id == activeId, TrayRecentSessions).Select(e => (e, p)))
                .OrderByDescending(x => x.e.LastModified)
                .Take(TrayRecentSessions)
                .ToList());
        }
        catch { /* 목록을 못 읽어도 메뉴는 유지 */ }

        if (!menu.IsSubmenuOpen) return; // 기다리는 동안 닫혔으면 다음에 다시
        menu.Items.Clear();
        if (all.Count == 0) menu.Items.Add(new MenuItem { Header = L["CtxNoSessions"], IsEnabled = false });
        foreach (var (entry, profile) in all)
        {
            var row = SessionMenuEntry.For(entry, new RelayCommand(() => { }), includeAccount: true);
            MenuItem mi = new() { Header = row.Header, InputGestureText = row.Gesture, ToolTip = row.Tip };
            mi.Click += (_, _) => _ = _mainVm.ResumeAsync(entry, profile);
            menu.Items.Add(mi);
        }
        menu.Items.Add(new Separator());
        MenuItem browse = new() { Header = L["CtxBrowseSessions"] };
        browse.Click += (_, _) => Dialogs.ShowSessionBrowser();
        menu.Items.Add(browse);
    }

    private string BuildTrayTooltip(Profile? active)
    {
        if (active is null) return $"Claude Account Switcher\n{L["TrayNoActive"]}";
        string usage = active.LastUsage is { } u ? $"  ·  {UsageFormatter.Inline(u)}" : "";
        string tip = $"Claude Account Switcher\n{L["TrayActivePrefix"]}{active.Name}{usage}";
        return tip.Length > 127 ? tip[..127] : tip; // Shell_NotifyIcon 툴팁 상한
    }

    private void QuickSwitch(Profile p)
    {
        if (_mainVm.DoSwitch(p))
        {
            Notify(L["TraySwitchedTitle"], L.Tr("TraySwitchedBody", p.Name));
            OnDataChanged();
        }
    }

    /// <param name="onClick">이 알림을 눌렀을 때 할 일. null 이면 관리 창을 연다.</param>
    private void Notify(string title, string body, Action? onClick = null)
    {
        _balloonAction = onClick;
        try { _tray?.ShowNotification(title, body, NotificationIcon.Info); }
        catch { /* 알림 실패는 무시 */ }
    }

    /// <summary>
    /// 탐색기 메뉴를 쓰는데 Windows 11 새 메뉴 옵션은 꺼져 있는 사용자에게, 그 옵션이 있음을 한 번만 알린다 — 최신 Windows 11 은
    /// 클래식 메뉴를 기본으로 숨겨서 "메뉴가 사라졌다"로 보이기 쉽다. 알림을 누르면 설정 창이 열린다.
    /// </summary>
    private async Task ShowModernMenuHintOnceAsync()
    {
        var data = _store.Data;
        if (data.ModernMenuHintShown || data.ModernExplorerMenu || data.ExplorerMenu != true || !ShellPackage.IsSupported) return;
        data.ModernMenuHintShown = true;
        _store.Save();

        await Task.Delay(TimeSpan.FromSeconds(5)); // 시작 알림("트레이에서 실행 중")과 겹치지 않게
        Notify(L["TrayModernMenuHintTitle"], L["TrayModernMenuHintBody"], () => Dialogs.ShowSettings());
    }

    // ---------------------------------------------------------------- 관리 창

    private void ShowWindow()
    {
        if (_window is null)
        {
            _window = _services.GetRequiredService<MainWindow>();
            _window.Closing += (_, args) =>
            {
                args.Cancel = true; // 닫지 말고 트레이로 숨김
                _window!.Hide();
                ShowCloseToTrayHintOnce();
            };
        }

        _window.Show();
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Activate();
        // 다른 앱이 포그라운드일 때 Activate 만으로는 앞으로 안 올 수 있어 Topmost 를 잠깐 토글한다.
        _window.Topmost = true;
        _window.Topmost = false;
        _window.Focus();
    }

    /// <summary>X 로 닫았을 때 앱이 사라진 게 아니라 트레이에 남아 있음을 처음 한 번만 알려준다.</summary>
    private void ShowCloseToTrayHintOnce()
    {
        if (_store.Data.CloseToTrayHintShown) return;
        _store.Data.CloseToTrayHintShown = true;
        _store.Save();
        Notify(L["TrayCloseHintTitle"], L["TrayCloseHintBody"]);
    }

    /// <summary>프로필 목록이 바뀌면 트레이 메뉴 + 탐색기 서브메뉴를 갱신.</summary>
    private void OnDataChanged()
    {
        RebuildMenu();
        if (ExplorerMenu.IsInstalled()) ExplorerMenu.Sync(_store.Data.Profiles);
    }

    /// <summary>
    /// --launch &lt;id&gt; --dir &lt;path&gt; 인자 처리(탐색기 메뉴). 처리를 시작했으면 true — 대화(claude 설치 확인·스킵권한)가
    /// 끝나면 스스로 종료한다.
    /// </summary>
    private bool TryStartCliLaunch(string[] args)
    {
        int li = Array.IndexOf(args, "--launch");
        if (li < 0 || li + 1 >= args.Length) return false;
        string id = args[li + 1];

        int di = Array.IndexOf(args, "--dir");
        string dir = di >= 0 && di + 1 < args.Length ? args[di + 1] : AppPaths.UserHome;
        // 탐색기는 드라이브 루트를 "C:\" 로 넘기는데, \" 가 따옴표 이스케이프로 읽혀 인자가 C:" 로 들어온다(끝에 역슬래시가
        // 붙는 경로는 루트뿐) → 따옴표를 떼고 역슬래시를 되돌린다. 경로에는 따옴표가 올 수 없으니 다른 경우와 겹치지 않는다.
        if (dir.EndsWith('"')) dir = dir.TrimEnd('"') + "\\";

        _store.Load();
        if (_store.Data.Profiles.FirstOrDefault(x => x.Id == id) is not { } p) { Shutdown(); return true; }

        InitLanguage(); // 독립 실행이라 다이얼로그를 현재 언어로 띄우려면 먼저 언어를 적용
        _ = Dispatcher.InvokeAsync(async () =>
        {
            try { await _services.GetRequiredService<LaunchService>().LaunchNewWindowAsync(p, dir); }
            catch (Exception ex)
            {
                try { Dialogs.ShowError(ex.Message); } catch { /* 오류 창마저 실패하면 조용히 끝낸다 */ }
            }
            finally { Shutdown(); }
        });
        return true;
    }

    /// <summary>
    /// <c>--screenshot &lt;png&gt; [--page main|settings|sessions|rowmenu|tray|keepalive|skip|confirm|input|update|apikey] [--height &lt;DIP&gt;] [--no-cli] [--lang &lt;culture&gt;]
    /// [--update notice|badge] [--stage available|downloading|applying|uptodate|error] [--row &lt;n&gt;] [--edit] [--demo] [--home &lt;dir&gt;] [--data &lt;dir&gt;]</c>: 해당 창을 띄워 렌더링한 뒤
    /// PNG 로 저장하고 종료한다. --no-cli 는 claude 가 설치돼 있지 않은 것처럼 그린다. --demo 는 꾸민 예시 계정으로 그린다
    /// (README 스크린샷용 — 실제 계정·이메일이 들어가지 않는다, <see cref="DemoData"/>). --home / --data 는 사용자 홈·앱 데이터 폴더를
    /// 직접 꾸며 놓은 폴더로 돌린다. --row 는 rowmenu 가 열 행, --edit 는 apikey 를 수정 화면으로. tray 는 트레이 메뉴를 그린다.
    /// 사람이 보지 않고도(에이전트·CI) UI 변경을 확인하기 위한 개발용 모드. 처리했으면 true.
    /// </summary>
    private bool TryHandleScreenshot(string[] args)
    {
        int si = Array.IndexOf(args, "--screenshot");
        if (si < 0 || si + 1 >= args.Length) return false;
        string output = args[si + 1];
        int pi = Array.IndexOf(args, "--page");
        string page = pi >= 0 && pi + 1 < args.Length ? args[pi + 1] : "main";

        AppPaths.IsReadOnly = true;
        AppPaths.HomeOverride = Option("--home");
        AppPaths.DataOverride = Option("--data");
        string? demoDir = args.Contains("--demo") ? DemoData.Redirect() : null;
        _store.Load();
        if (demoDir is not null) DemoData.Fill(_store, _services.GetRequiredService<UsageService>());
        InitLanguage();
        // --lang <culture>: 저장된 언어와 상관없이 그 언어로 그린다(다국어 문구 넘침 확인용, 설정은 바꾸지 않는다).
        int li = Array.IndexOf(args, "--lang");
        if (li >= 0 && li + 1 < args.Length) LocalizationManager.Instance.Culture = args[li + 1];
        ClaudeCli.SimulateMissing = args.Contains("--no-cli"); // claude 가 없는 PC 의 화면(설치 안내 띠·설정 카드)을 보기 위해
        _mainVm = _services.GetRequiredService<MainViewModel>();

        // --update / --stage: 새 버전이 나온 것처럼 그린다(실제로 확인하거나 받지 않는다).
        string? Option(string name) => Array.IndexOf(args, name) is >= 0 and var i && i + 1 < args.Length ? args[i + 1] : null;
        string? updateState = Option("--update");
        string stage = Option("--stage") ?? "available";
        if (updateState is not null || page == "update")
        {
            var updates = _services.GetRequiredService<UpdateCoordinator>();
            updates.Available = SampleUpdate();
            if (updateState == "badge") updates.DismissNotice();
        }

        // 바인딩 오류(화면엔 안 보이고 디버거 출력에만 남는다)를 <png>.binding.log 로 남겨 검증에 쓴다.
        System.Diagnostics.PresentationTraceSources.Refresh();
        System.Diagnostics.PresentationTraceSources.DataBindingSource.Listeners.Add(new System.Diagnostics.TextWriterTraceListener(output + ".binding.log"));
        System.Diagnostics.PresentationTraceSources.DataBindingSource.Switch.Level = System.Diagnostics.SourceLevels.Warning;

        Window window = page switch
        {
            "settings" => new SettingsWindow { DataContext = _services.GetRequiredService<SettingsViewModel>() },
            "sessions" => new SessionBrowserWindow { DataContext = _services.GetRequiredService<SessionBrowserViewModel>() },
            "keepalive" => new KeepAliveDialog { DataContext = SampleKeepAlive() },
            "skip" => new SkipPermissionsDialog { DataContext = new SkipPermissionsDialogViewModel { ProfileName = _store.Data.Profiles.FirstOrDefault()?.Name ?? "Claude" } },
            "confirm" => new MessageDialog
            {
                DataContext = new MessageDialogViewModel
                {
                    Title = L["SessResumeTitle"], Kind = MessageDialogKind.Question, OkTextOverride = L["SessReplaceUseSelected"],
                    CancelTextOverride = L.Tr("SessReplaceKeep", "회사"),
                    Message = L.Tr("SessReplaceAsk", "회사", DateTime.Now.AddHours(-2).ToString("g"), DateTime.Now.AddDays(-1).ToString("g")),
                },
            },
            "update" => new UpdateWindow(_services.GetRequiredService<UpdateWindowViewModel>()),
            "input" => new InputDialog { DataContext = new InputDialogViewModel { Title = L["CtxRename"], Message = L["ColName"], Hint = L["TipRename"] } },
            "apikey" => new ApiKeyDialog { DataContext = SampleApiKey(args.Contains("--edit")) },
            _ => _services.GetRequiredService<MainWindow>(),
        };
        window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        // --height <DIP>: 스크롤해야 보이는 아래쪽까지 한 장에 담고 싶을 때 창을 길게 띄운다.
        int hi = Array.IndexOf(args, "--height");
        if (hi >= 0 && hi + 1 < args.Length && double.TryParse(args[hi + 1], out double height)) window.Height = height;
        window.Show();

        _ = Dispatcher.InvokeAsync(async () =>
        {
            await Task.Delay(3000); // 사용량 조회·애니메이션이 안정될 때까지
            try
            {
                if (window.DataContext is UpdateWindowViewModel update)
                {
                    ShowSampleStage(update, stage);
                    await Task.Delay(600);
                }
                if (page == "rowmenu") await RenderRowMenuAsync(window, output, int.TryParse(Option("--row"), out int row) ? row : 0);
                else if (page == "tray") await RenderTrayMenuAsync(window, output);
                else RenderToPng(window, output);
            }
            finally
            {
                System.Diagnostics.Trace.Flush();
                if (demoDir is not null) { try { Directory.Delete(demoDir, recursive: true); } catch { /* 임시 폴더 — 남아도 무해 */ } }
                Shutdown();
            }
        });
        return true;
    }

    /// <summary>트레이 메뉴를 지금 목록으로 만들어 렌더한다(트레이 아이콘 없이, 창을 기준 삼아 연다).</summary>
    private async Task RenderTrayMenuAsync(Window window, string output)
    {
        _menu = new ContextMenu { PlacementTarget = window };
        RebuildMenu();
        _menu.IsOpen = true;
        await Task.Delay(600);
        RenderToPng(_menu, output);
        _menu.IsOpen = false;
    }

    private static UpdateInfo SampleUpdate() => new(new Version(9, 9, 0), "v9.9.0", "", 58_419_555,
        "- feat: 최신 Claude Code(2.1.348) 대응 + 대화 기록 보관 기간 설정 (7e31edc)\n- feat: 곧 지워질 대화 표시 + 백업에서 되살리기 (4402bcd)\n- docs: 문서 갱신 (b4eb05e)\n- fix: 업데이트가 열어 둔 claude 창을 모두 끄던 문제 (f73756d)\n\n**Full Changelog**: https://github.com");

    private static void ShowSampleStage(UpdateWindowViewModel vm, string stage)
    {
        switch (stage)
        {
            case "downloading":
                vm.Stage = UpdateStage.Downloading;
                (vm.Headline, vm.IsIndeterminate, vm.Progress, vm.PercentText) = (L["UpdDownloadingTitle"], false, 0.56, "56%");
                vm.ProgressDetail = $"31.2 MB / 55.7 MB  ·  {ByteFormatter.FormatSpeed(13_000_000)}  ·  {ByteFormatter.FormatRemainingTime(TimeSpan.FromSeconds(8))}";
                break;
            case "applying":
                vm.Stage = UpdateStage.Applying;
                (vm.Headline, vm.Detail, vm.IsIndeterminate) = (L["UpdApplying"], L["UpdApplyingBody"], true);
                break;
            case "uptodate":
                vm.Stage = UpdateStage.UpToDate;
                (vm.Headline, vm.Detail) = (L["UpdNone"], $"{vm.CurrentVersionText}  ·  {L["UpdLatestBody"]}");
                break;
            case "error":
                vm.Stage = UpdateStage.Error;
                (vm.Headline, vm.Detail) = (L["UpdCheckFailed"], L["UpdErrNetwork"]);
                break;
        }
    }

    private static KeepAliveDialogViewModel SampleKeepAlive()
    {
        KeepAliveDialogViewModel vm = new() { ProfileName = "Claude" };
        vm.LoadFrom(true, new KeepAliveSchedule { FirstResetAt = new TimeSpan(11, 0, 0), WindowsPerDay = 3 });
        return vm;
    }

    /// <summary>수정 화면이면 저장된 키가 있는 게이트웨이 계정을 흉내 낸다(키 칸은 비어 있고 끝자리 안내만 보인다).</summary>
    private static ApiKeyDialogViewModel SampleApiKey(bool edit)
    {
        ApiKeyDialogViewModel vm = new();
        if (edit)
        {
            vm.LoadFrom(new Profile { Name = "Gateway", Kind = AccountKind.ApiKey },
                new ApiKeySettings("sk-sample-0000000000000000ab12", UseBearer: true, "https://gateway.example.com", "claude-sonnet-5-5"));
        }
        return vm;
    }

    /// <summary>지정한 행의 우클릭 메뉴를 열어 렌더하고, "최근 세션" 서브메뉴를 열어 로딩 결과를 함께 저장한다(검증용).</summary>
    private static async Task RenderRowMenuAsync(Window window, string output, int index)
    {
        var list = FindDescendant<ListView>(window);
        if (list is null || list.Items.Count <= index) return;
        if (list.ItemContainerGenerator.ContainerFromIndex(index) is not ListViewItem { ContextMenu: { } menu } row) return;

        menu.PlacementTarget = row;
        menu.IsOpen = true;
        await Task.Delay(600);
        RenderToPng(menu, output);

        if (menu.Items.OfType<MenuItem>().FirstOrDefault(m => m.ItemsSource is not null) is { } recent)
        {
            recent.IsSubmenuOpen = true;
            await Task.Delay(2500); // 세션 목록 비동기 로딩
            var headers = recent.Items.Cast<object>().Select(i => i switch
            {
                ViewModels.SessionMenuEntry e => $"[{e.Kind}] {e.Header}  ({e.Gesture})",
                _ => i.ToString() ?? "",
            });
            await File.WriteAllLinesAsync(output + ".submenu.txt", headers);
            if (recent.Template.FindName("Popup", recent) is System.Windows.Controls.Primitives.Popup { Child: FrameworkElement sub })
                RenderToPng(sub, Path.ChangeExtension(output, ".submenu.png"));
        }
        menu.IsOpen = false;
    }

    private static void RenderToPng(FrameworkElement element, string output)
    {
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(element);
        RenderTargetBitmap bitmap = new((int)Math.Ceiling(element.ActualWidth * dpi.DpiScaleX), (int)Math.Ceiling(element.ActualHeight * dpi.DpiScaleY),
            dpi.PixelsPerInchX, dpi.PixelsPerInchY, System.Windows.Media.PixelFormats.Pbgra32);
        bitmap.Render(element);
        PngBitmapEncoder encoder = new();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var fs = File.Create(output);
        encoder.Save(fs);
    }

    private static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (child is T hit) return hit;
            if (FindDescendant<T>(child) is { } deeper) return deeper;
        }
        return null;
    }

    /// <summary>메뉴 표시용 라벨: 이름 + (이메일, API 키 계정은 연결 서버).</summary>
    private static string Label(Profile p) =>
        p.Identity is { } identity ? $"{p.Name}  ({identity})" : p.Name;

    /// <summary>
    /// 잔량을 메뉴 라벨 뒤에 붙인다(조회 전/실패면 빈 문자열). 토큰이 만료된 계정은 "다시 로그인 필요".
    /// 5시간 창이 없는 플랜은 "세션" 접두 없이 주간 값("주간 85%")만.
    /// </summary>
    private static string UsageSuffix(Profile p) => p switch
    {
        { NeedsRelogin: true } => L["TrayNeedRelogin"],
        { LastUsage: { HasSessionWindow: false } u } => $"   · {UsageFormatter.Inline(u)}",
        { LastUsage: { } u } => $"   · {L["TraySessionPrefix"]}{UsageFormatter.Inline(u)}",
        _ => "",
    };

    // ---------------------------------------------------------------- 파일 감시

    /// <summary>
    /// 프로필 폴더의 .claude.json 변경(격리 로그인 완료/계정 갱신)을 감시해 자동으로 목록·메뉴를 새로고침한다.
    /// .credentials.json 은 우리 토큰 갱신이 건드리므로 감시 대상에서 제외(되먹임 방지).
    /// </summary>
    private void SetupProfileWatcher()
    {
        try
        {
            AppPaths.EnsureDirs();

            _reloadDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
            _reloadDebounce.Tick += (_, _) =>
            {
                _reloadDebounce.Stop();
                _mainVm.ReloadFromStore();
                OnDataChanged();
            };

            _watcher = new FileSystemWatcher(AppPaths.ProfilesDir)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
                Filter = "*.json",
                EnableRaisingEvents = true,
            };
            _watcher.Created += OnProfileFileChanged;
            _watcher.Changed += OnProfileFileChanged;
            _watcher.Renamed += OnProfileFileChanged;
        }
        catch { /* 감시 실패해도 수동 새로고침으로 동작 */ }
    }

    private void OnProfileFileChanged(object sender, FileSystemEventArgs e)
    {
        if (!string.Equals(Path.GetFileName(e.FullPath), ".claude.json", StringComparison.OrdinalIgnoreCase)) return;
        // 워처 스레드 → UI 스레드로 옮겨 디바운스(연속 쓰기 합치기)
        Dispatcher.BeginInvoke(() =>
        {
            _reloadDebounce!.Stop();
            _reloadDebounce.Start();
        });
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _watcher?.Dispose();
        _tray?.Dispose();
        _instance?.Dispose();
        (_services as IDisposable)?.Dispose();
        base.OnExit(e);
    }
}
