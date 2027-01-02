using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ClaudeAccountSwitcher.Localization;
using ClaudeAccountSwitcher.Models;
using ClaudeAccountSwitcher.Services;
using ClaudeAccountSwitcher.Services.Terminal;
using ClaudeAccountSwitcher.ViewModels;
using ClaudeAccountSwitcher.Views;
using CommunityToolkit.Mvvm.Input;
using H.NotifyIcon;
using H.NotifyIcon.Core;
using Microsoft.Extensions.DependencyInjection;
using SystemEvents = Microsoft.Win32.SystemEvents;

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
    private readonly Dictionary<TerminalWindowViewModel, TerminalWindow> _terminalWindows = [];
    private TerminalWorkspace _workspace = null!;
    private TerminalService _terminals = null!;
    private LaunchRelay? _relay;
    private bool _sandboxed;
    private FileSystemWatcher? _watcher;
    private DispatcherTimer? _reloadDebounce;
    private Action? _balloonAction;

    private static LocalizationManager L => LocalizationManager.Instance;

    private IDialogService Dialogs => _services.GetRequiredService<IDialogService>();

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // 탐색기 메뉴로 뜨면 작업 폴더가 사용자가 우클릭한 폴더다(내려받은 저장소일 수 있다). Windows 는 이름만으로 띄우는 프로그램과 DLL 을
        // 작업 폴더에서도 찾으므로, 거기 놓인 파일이 대신 실행되지 않게 곧바로 시스템 폴더로 옮긴다. 폴더는 늘 인자(--dir)의 전체 경로로 받는다.
        // 화면 확인·시험 실행(--screenshot · --sandbox)은 상대 경로 인자를 받으므로 그대로 둔다.
        if (!e.Args.Contains("--screenshot") && !e.Args.Contains("--sandbox"))
        {
            try { Environment.CurrentDirectory = Environment.SystemDirectory; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { /* 그대로 간다 */ }
        }

        // 관리자 권한으로 다시 띄워진 경우(새 메뉴 옵션을 처음 켤 때 1회): 패키지 서명 인증서만 신뢰 등록하고 끝낸다.
        if (e.Args.Contains(ShellPackage.TrustCertificateArgument)) { Shutdown(ShellPackage.TrustCertificateElevated()); return; }

        // --sandbox <폴더>: 사용자 홈과 앱 데이터를 그 폴더(home\ · data\)로 돌리고 평소처럼 트레이에 뜬다(끝까지 가는 시험용).
        // 쓰고 있는 앱·계정을 건드리지 않게 레지스트리(자동 실행·탐색기 메뉴)·업데이트 확인·세션 유지는 하지 않고,
        // 이미 떠 있는 앱과도 서로 다른 앱으로 친다.
        if (Array.IndexOf(e.Args, "--sandbox") is >= 0 and var si && si + 1 < e.Args.Length)
        {
            string sandbox = Path.GetFullPath(e.Args[si + 1]);
            AppPaths.HomeOverride = Path.Combine(sandbox, "home");
            AppPaths.DataOverride = Path.Combine(sandbox, "data");
            string scope = "." + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(sandbox.ToLowerInvariant())))[..12];
            SingleInstance.Scope = scope;
            LaunchRelay.Scope = scope;
            _sandboxed = true;

            // --update-feed <주소>: 최신 릴리스를 그 주소에 묻는다(자동 업데이트를 끝까지 시험할 때). 서명 확인은 그대로다 —
            // 주소를 바꿔도 앱에 든 공개키로 서명된 것만 설치된다. 쓰는 앱에는 이 길이 없다(--sandbox 에서만 읽는다).
            if (Array.IndexOf(e.Args, "--update-feed") is >= 0 and var fi && fi + 1 < e.Args.Length) UpdateService.FeedOverride = e.Args[fi + 1];
        }

        FixToolTipBetweenShowDelay();
        _services = BuildServiceProvider();
        _store = _services.GetRequiredService<ProfileStore>();
        _terminals = _services.GetRequiredService<TerminalService>();

        // 탐색기 우클릭 메뉴에서 호출된 경우: 트레이 없이 해당 계정으로 실행만 하고 종료(claude 설치 확인 등 대화가 끝난 뒤)
        if (TryStartCliLaunch(e.Args)) return;

        // UI 자동 검증용: 창을 그려 PNG 로 저장하고 종료(트레이·단일 인스턴스 검사 없음).
        if (TryHandleScreenshot(e.Args)) return;

        // 이미 떠 있으면 그 인스턴스의 관리 창을 열어 주고 끝낸다(트레이 아이콘이 둘 생기지 않게).
        _instance = new SingleInstance();
        if (!_instance.TryAcquire()) { Shutdown(); return; }

        InstallExceptionHandlers();

        _store.Load();
        // 자동으로 업데이트: 지난번에 받아 둔 새 버전이 있으면 창을 띄우기 전에 바꾼다 — 설치 프로그램이 이 앱이 끝나기를 기다렸다가
        // 바꾸고 새 버전으로 다시 켠다. 탭의 대화는 호스트가 쥐고 있어 그대로 이어진다.
        if (!_sandboxed)
        {
            var staged = _services.GetRequiredService<UpdateCoordinator>();
            staged.RestartRequested += RestartForUpdate;
            staged.IsWindowVisible = () => e.Args.Contains("--show");
            if (staged.InstallStaged(startup: true)) return;
            staged.RestartRequested -= RestartForUpdate;
        }
        _store.FinishInterruptedSwitch(); // 기본 계정을 바꾸다 꺼졌으면 마저
        Launcher.PrunePrompts();
        _store.PruneOrphanDirs();   // 목록에 없고 데이터도 없는 빈 프로필 폴더 정리
        ProfileStore.PurgeDeleted(); // 30일 지난 삭제 보관 폴더 정리
        Theming.ThemeManager.Apply(_store.Data.Theme); // 창을 만들기 전에(밝게·어둡게·Windows 설정 따라가기)
        Theming.ThemeManager.Glass = _store.Data.WindowGlass;
        InitLanguage();             // 탐색기 메뉴 제목을 현재 언어로 쓰려면 레지스트리 복원보다 먼저 적용해야 한다
        if (!_sandboxed) ReconcileStartupSettings(); // 저장된 설정대로 자동실행/탐색기 레지스트리 복원(업데이트 후 초기화 방지)

        // 앱 안 탭: 트레이에 상주하는 이 프로세스만 탭을 품는다. 탭이 열리면 대화 창을 앞으로, 수가 바뀌면 트레이 메뉴를 다시.
        _terminals.Changed += RebuildMenu;
        _terminals.AttentionRequested += OnTerminalAttention;
        _terminals.LimitReached += OnTerminalLimitReached;
        _terminals.LimitReset += session =>
        {
            if (_store.Data.TerminalNotifications) Notify($"{session.Profile.Name} · {session.TabDetail}", L["TermNotifyLimitReset"], () => OpenTab(session));
        };
        // 권한 확인을 화면 구석의 창에서 답하기. 탭에 다시 붙기 전에 켜 둬야 그 탭들도 받는다.
        var approvals = _services.GetRequiredService<ApprovalService>();
        approvals.ShouldShow = session => !IsWatching(session) && CanShowPopup(); // 알림을 꺼도 답하는 창은 뜬다 — 따로 켜고 끄는 설정이다
        approvals.Requests.CollectionChanged += (_, _) => ShowApprovals(approvals);
        _services.GetRequiredService<ApprovalViewModel>().OpenTabRequested += OpenTab;
        approvals.Enabled = _store.Data.ApproveFromPopup;
        // 남은 한도 살피기: 조회와 탭이 알려 준 값을 함께 본다.
        var monitor = _services.GetRequiredService<UsageMonitor>();
        monitor.RunningLow += OnRunningLow;
        monitor.Updated += p => _mainVm.ShowUsage(p);
        // 기본 계정의 한도가 바닥났다(설정에서 켰을 때만 온다): 바꾸고, 관리 창이 안 보이면 트레이로도 알린다(누르면 관리 창 — 거기 되돌리기가 있다).
        monitor.AutoSwitchDue += (from, to) =>
        {
            if (_mainVm.AutoSwitch(from, to) is { } text && _window is not { IsVisible: true }) Notify(L["AutoSwitchedTitle"], text, ShowWindow);
        };
        // 탭으로 열지 못하면(가상 콘솔·터미널 컨트롤이 이 PC 에서 안 될 때) 예전처럼 새 창으로 연다.
        _terminals.StartFailed += (session, _) => _services.GetRequiredService<LaunchService>().FallBackToWindow(session);
        TerminalAppearance.FontSize = _store.Data.TerminalFontSize ?? TerminalAppearance.DefaultFontSize;
        TerminalAppearance.FontFamily = _store.Data.TerminalFontFamily;
        _terminals.KeepAwakeWhileWorking = _store.Data.KeepAwakeWhileWorking;
        TerminalAppearance.Changed += () =>
        {
            _store.Data.TerminalFontSize = TerminalAppearance.FontSize;
            _store.Save();
        };
        _workspace = _services.GetRequiredService<TerminalWorkspace>();
        _workspace.ShowRequested += ShowTerminalWindow;
        _workspace.WindowAdded += (window, position) => ShowTerminalWindow(window, position);
        _terminals.Watching = IsWatching;
        _workspace.WindowRemoved += CloseTerminalWindow;
        _services.GetRequiredService<LaunchService>().CanHostTabs = true;

        _mainVm = _services.GetRequiredService<MainViewModel>();
        _mainVm.Changed += OnDataChanged;
        _mainVm.UsageUpdated += UpdateTrayTooltip; // 메뉴의 글자는 열릴 때마다 새로 만든다
        _workspace.UsageReported += _mainVm.ShowUsage; // 탭의 claude 가 알려 준 한도를 목록 · 트레이도 따라 보인다
        _mainVm.ShowTerminalsRequested += ShowTerminalWindows;
        _mainVm.LoginCompleted += text => { if (_window is not { IsVisible: true }) Notify("Claude Account Switcher", text); };
        var cli = _services.GetRequiredService<ClaudeCliService>();
        cli.Refresh();
        cli.Installed += OnCliInstalled;
        LocalizationManager.Instance.LanguageChanged += OnLanguageChanged;
        SystemEvents.TimeChanged += OnTimeChanged;
        SetupProfileWatcher();
        SetupTray();
        // 지난 실행(또는 업데이트 전)에 열어 둔 탭이 호스트에서 계속 돌고 있으면 다시 붙는다.
        // 트레이 메뉴를 만든 뒤에 한다 — 탭이 돌아오면 메뉴를 다시 그리기 때문이다.
        // PC 가 꺼지면서 사라진 탭은 같은 자리에 다시 열어 하던 대화를 잇는다(설정을 껐으면 잊는다).
        // Windows 가 끝날 때 탭의 프로그램보다 이 앱이 먼저 듣게 해 둔다 — 그래야 그때 끝나는 탭을 "사용자가 닫았다"로 읽지 않는다.
        Controls.NativeMethods.SetProcessShutdownParameters(0x3FF, 0);
        int restoredTabs = _terminals.RestoreSessions(_store.Data.Profiles,
            _store.Data.RestoreTabs ? _services.GetRequiredService<LaunchService>().PrepareReopen : null);
        if (restoredTabs > 0) _workspace.ApplyLayout(_store.Data.TerminalLayout); // 탭을 예전 칸에 되돌려 놓는다
        _workspace.LayoutChanged += ScheduleLayoutSave;
        _services.GetRequiredService<McpWatchService>().Start(); // 탭이 돌아온 뒤에: 지금의 MCP 설정을 그 탭들의 기준으로 삼는다
        _services.GetRequiredService<ClaudeUpdateWatchService>().Start();
        SetupStatusPill(approvals); // 대화 창을 열지 않은 채 탭이 돌아왔으면 작은 창이 "돌고 있다"를 보여 준다
        // 다시 연 탭이 있으면 알린다(작은 창이 뜨면 그것으로 충분하다 — 알림은 한 군데만).
        if (_terminals.ReopenedCount > 0 && !_store.Data.StatusPill)
            Notify(L["TermReopenedTitle"], L.Tr("TermReopenedBody", _terminals.ReopenedCount), ShowTerminalWindows);
        // 설치 여부·설치 중 상태가 바뀌면 트레이 맨 위 "Claude Code 설치…" 항목을 다시 맞춘다(실패·취소 후 잠긴 채 남지 않게).
        cli.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(ClaudeCliService.IsMissing) or nameof(ClaudeCliService.IsInstalling)) RebuildMenu();
        };
        _instance.ListenForActivation(Dispatcher, ShowWindow);
        // 탐색기 메뉴가 띄운 실행이 "탭으로 열어 달라"고 넘겨 오는 부탁을 받는다.
        _relay = new LaunchRelay();
        _relay.Listen(Dispatcher, OnRelayedLaunch);

        // 수동 실행(자동 실행 인자 없음)이면 트레이에 들어갔음을 토스트로 알린다(첫 사용자 "안 켜졌나?" 혼란 방지).
        // --show 로 띄우거나 아직 계정이 하나도 없으면(처음 설치 직후) 토스트 대신 관리 창을 곧바로 연다 —
        // 빈 목록의 안내와 (claude 가 없으면) 설치 안내 띠가 첫 화면에서 바로 보이게.
        bool firstRun = _store.Data.Profiles.Count == 0 && !e.Args.Contains("--autostart");
        if (e.Args.Contains("--show") || firstRun) ShowWindow();
        // 업데이트로 다시 켜졌고 대화 창을 쓰고 있었으면(탭이 돌아왔으면) 그 창도 다시 보인다.
        if (e.Args.Contains("--updated"))
        {
            bool reopen = _store.Data.ReopenTerminals ?? true;
            _store.Data.ReopenTerminals = null;
            _store.Save();
            if (reopen && restoredTabs > 0) ShowTerminalWindows();
        }
        // 자동 업데이트의 인스톨러가 설치를 마치고 다시 띄웠다(--updated) → "트레이에서 실행 중" 대신 무엇이 바뀌었는지 알린다.
        string updated = L.Tr("ToastAppUpdated", UpdateService.CurrentVersion.ToString(3));
        if (e.Args.Contains("--updated"))
        {
            if (_window is { IsVisible: true }) _mainVm.ShowToast(updated);
            else Notify(L["UpdTitle"], updated);
        }
        else if (!e.Args.Contains("--show") && !firstRun && !e.Args.Contains("--autostart") && !_sandboxed) Notify("Claude Account Switcher", L["TrayRunningBody"]);
        if (_sandboxed)
        {
            // --apply-update <결과 파일>: 화면을 거치지 않고 확인 → 받기 → 서명 확인 → 설치까지 돌리고 결과를 적는다(시험용).
            if (Array.IndexOf(e.Args, "--apply-update") is >= 0 and var ai && ai + 1 < e.Args.Length) _ = ApplyUpdateForTestAsync(e.Args[ai + 1]);
            return;
        }
        _ = ShowModernMenuHintOnceAsync();

        // 세션 자동 유지 감시 시작(KeepSessionAlive 켜진 프로필의 5시간 창을 리셋 즉시 재시작).
        _services.GetRequiredService<SessionKeepAliveService>().Start();

        // 모든 계정의 남은 한도: 추이를 적고, 바닥나기 전에 알린다.
        monitor.Start();

        // 업데이트: 켜자마자 1회 + 6시간마다 조용히 확인. 새 버전이 있을 때만 안내.
        var updates = _services.GetRequiredService<UpdateCoordinator>();
        updates.RestartRequested += RestartForUpdate;
        updates.IsWindowVisible = () => _window is { IsVisible: true };
        // 켜질 때 알아서 업데이트: 창을 하나라도 쓰고 있으면 하지 않는다(늘 떠 있는 작은 창은 쓰는 것으로 치지 않는다).
        updates.IsInUse = () => DialogService.IsPicking || Windows.OfType<Window>().Any(w => w.IsVisible && w is not StatusPillWindow);
        // 새 버전: 창이 보이면 안내 띠로 충분하고, 트레이에만 있으면 알림(누르면 업데이트 창).
        updates.Found += version =>
        {
            if (_window is not { IsVisible: true, WindowState: not WindowState.Minimized })
                Notify(L["UpdNewTitle"], L.Tr("UpdNotifyBody", version), updates.Open);
        };
        updates.PropertyChanged += (_, args) => { if (args.PropertyName == nameof(UpdateCoordinator.HasUpdate)) RebuildMenu(); };
        updates.StartPeriodic();
    }

    // 설치 프로그램이 이 앱을 바꾸고 다시 켠다: 대화 창을 보고 있었는지 적어 두고 끝낸다.
    private void RestartForUpdate()
    {
        _store.Data.ReopenTerminals = _terminalWindows.Values.Any(w => w.IsVisible);
        _store.Save();
        BeginExit();
        Shutdown();
    }

    private bool _exiting;

    /// <summary>
    /// 앱이 스스로 끝난다: 지금의 배치를 적고, 이 뒤에 창이 닫히는 것은 사용자가 닫은 것으로 치지 않는다 — 떼어 낸 창의 탭을 대화 창으로 돌려보낸
    /// 배치가 적히면 다음에 켜질 때 그 창이 사라져 있고, "트레이에 남아 있어요" 같은 안내도 틀린 말이 된다.
    /// </summary>
    private void BeginExit()
    {
        _layoutSave?.Stop();
        if (_workspace is not null) SaveTerminalLayout(); // 받아 둔 업데이트를 켜자마자 적용할 때는 아직 없다
        _exiting = true;
    }

    /// <summary>앱이나 Windows 가 끝나는 중인지.</summary>
    private bool IsEnding => _exiting || _sessionEnding;

    private static IServiceProvider BuildServiceProvider() => new ServiceCollection()
        .AddSingleton<ProfileStore>()
        .AddSingleton<ClaudeCliService>()
        .AddSingleton<SessionStore>()
        .AddSingleton<UsageService>()
        .AddSingleton<UsageHistory>()
        .AddSingleton<UsageMonitor>()
        .AddSingleton<ApprovalService>()
        .AddSingleton<ApprovalViewModel>()
        .AddSingleton<StatusPillViewModel>()
        .AddTransient<UsageHistoryViewModel>()
        .AddSingleton<SessionKeepAliveService>()
        .AddSingleton<TerminalService>()
        .AddSingleton<McpWatchService>()
        .AddSingleton<ClaudeUpdateWatchService>()
        .AddSingleton<LaunchService>()
        .AddSingleton<UpdateCoordinator>()
        .AddSingleton<IDialogService, DialogService>()
        .AddSingleton<MainViewModel>()
        .AddTransient<MainWindow>()
        .AddSingleton<TerminalWorkspace>()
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

            // 대화 기록 보관 기간: 앱이 관리 중이면 모든 설정 폴더에 다시 맞춘다(새 프로필·claude 가 설정을 다시 쓴 경우·지난번에 못 쓴 폴더 대비).
            var profiles = data.Profiles.ToList();
            _ = Task.Run(() => SessionRetention.Apply(profiles, data));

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
        foreach (var window in _workspace.Windows) window.RefreshFooter();

        // 탐색기 우클릭 메뉴 최상위 라벨도 현재 언어로 다시 쓴다(설치돼 있을 때만).
        if (!_sandboxed && ExplorerMenu.IsInstalled()) ExplorerMenu.Install(_store.Data.Profiles);
    }

    /// <summary>시계나 시간대가 바뀌었다: .NET 은 시간대를 한 번만 읽어 둔다 — 버리고 다시 읽혀 "몇 시에 초기화"가 맞게 한다.</summary>
    private void OnTimeChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(() =>
    {
        TimeZoneInfo.ClearCachedData();
        _mainVm.ReloadFromStore();
        RebuildMenu();
        foreach (var window in _workspace.Windows) window.RefreshFooter();
    });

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
            _store.RefreshAll();
            FillMenu();
            _services.GetRequiredService<ClaudeCliService>().Refresh(); // 그 사이 설치·제거했으면 다음에 열 때 맞는다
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
    /// 툴팁도 기본 계정/잔량으로 갱신. 메뉴가 열려 있으면 손대지 않는다 — 펼친 하위 메뉴가 닫히고, 누르려던 항목이 사라진다(열릴 때마다 새로 만든다).
    /// </summary>
    private void RebuildMenu()
    {
        _store.RefreshAll();
        if (!_menu.IsOpen) FillMenu();
        UpdateTrayTooltip();
    }

    private void UpdateTrayTooltip()
    {
        if (_tray is not null) _tray.ToolTipText = BuildTrayTooltip(_store.Active, _terminals.Sessions.Count(s => s.NeedsAttention));
    }

    private void FillMenu()
    {
        _menu.Items.Clear();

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
        // 앱 안 탭으로 열어 둔 대화가 있으면 그 창으로 가는 길을 바로 아래에 둔다(창을 닫아도 대화는 돌고 있다).
        if (_terminals.Sessions.Count > 0) _menu.Items.Add(Item(L.Tr("TrayTerminals", _terminals.Sessions.Count), ShowTerminalWindows));
        // 답을 기다리는 탭(권한 확인·질문)은 하나씩 따로 보여 곧바로 그 탭으로 가게 한다.
        foreach (var waiting in _terminals.Sessions.Where(s => s.NeedsAttention).ToList())
        {
            MenuItem item = Item(L.Tr("TrayWaitingTab", waiting.Profile.Name, waiting.TabDetail), () => OpenTab(waiting));
            item.SetResourceReference(Control.ForegroundProperty, "AmberBrush");
            _menu.Items.Add(item);
        }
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
        bool tabs = _services.GetRequiredService<LaunchService>().OpensTabs;
        MenuItem launch = new() { Header = L[tabs ? "TrayLaunchTab" : "TrayLaunch"], IsEnabled = signedIn.Count > 0 };
        if (signedIn.Count > 1 && _services.GetRequiredService<LaunchService>().RecentFolders() is { Count: > 0 } folders)
        {
            // 폴더만 고르면 계정은 앱이 고른다(정해 둔 계정 → 가장 여유 있는 계정). 오른쪽에 어느 계정인지 미리 보인다.
            MenuItem suggested = new() { Header = L["LaunchSuggested"], ToolTip = L["LaunchSuggestedTip"] };
            foreach (string dir in folders)
            {
                if (_services.GetRequiredService<LaunchService>().Suggest(dir) is not { } best) continue;
                var row = SessionMenuEntry.ForFolder(dir, new RelayCommand(() => { }));
                MenuItem mi = new() { Header = row.Header, InputGestureText = "→ " + best.Name, ToolTip = row.Tip };
                mi.Click += (_, _) => _ = _mainVm.LaunchInFolderAsync(best, dir);
                suggested.Items.Add(mi);
            }
            launch.Items.Add(suggested);
            launch.Items.Add(new Separator());
        }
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
        _menu.Items.Add(Item(L["TrayExit"], ExitApp));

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

    private string BuildTrayTooltip(Profile? active, int waitingTabs)
    {
        string waiting = waitingTabs > 0 ? "\n" + L.Tr("TrayWaitingCount", waitingTabs) : "";
        if (active is null) return $"Claude Account Switcher\n{L["TrayNoActive"]}{waiting}";
        string usage = active.LastUsage is { } u ? $"  ·  {UsageFormatter.InlineWithAge(u)}" : "";
        string tip = $"Claude Account Switcher\n{L["TrayActivePrefix"]}{active.Name}{usage}{waiting}";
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
                if (IsEnding) return;
                args.Cancel = true; // 닫지 말고 트레이로 숨김
                _window!.Hide();
                ShowCloseToTrayHintOnce();
            };
        }

        _window.Show();
        if (_window.WindowState == WindowState.Minimized) SystemCommands.RestoreWindow(_window); // 최대화였으면 최대화로 돌아온다
        _window.Activate();
        // 다른 앱이 포그라운드일 때 Activate 만으로는 앞으로 안 올 수 있어 Topmost 를 잠깐 토글한다.
        _window.Topmost = true;
        _window.Topmost = false;
        _window.Focus();
    }

    // ---------------------------------------------------------------- 대화 창(앱 안 탭)

    /// <summary>대화 창과 떼어 낸 창을 모두 앞으로 가져온다(트레이 메뉴 · 관리 창의 [대화 창]).</summary>
    private void ShowTerminalWindows()
    {
        ShowTerminalWindow(_workspace.Main);
        foreach (var window in _workspace.Windows.Where(w => !w.IsMain).ToList()) ShowTerminalWindow(window);
    }

    private void ShowTerminalWindow(TerminalWindowViewModel vm) => ShowTerminalWindow(vm, null);

    /// <summary>
    /// 창을 앞으로 가져온다(없으면 만든다). 대화 창은 X 로 닫으면 숨기기만 한다 — 탭의 claude 는 계속 돌고, 트레이 메뉴에서 다시 연다.
    /// 탭이 하나도 남지 않으면 저절로 숨는다. 떼어 낸 창은 X 로 닫으면 그 탭들이 대화 창으로 돌아간다(대화는 계속된다).
    /// </summary>
    /// <param name="position">새로 떼어 낸 창을 놓을 화면 좌표(픽셀) — 탭을 끌어다 놓은 자리에 제목 표시줄이 오게 한다.</param>
    private void ShowTerminalWindow(TerminalWindowViewModel vm, Point? position)
    {
        if (!_terminalWindows.TryGetValue(vm, out var window))
        {
            window = new TerminalWindow(vm);
            _terminalWindows[vm] = window;
            // 대화 창이 하나라도 보이면 작은 창은 내려가고, 다 닫히면(숨으면) 올라온다. 창을 다시 열었으면 "숨기기"도 푼다.
            var shown = window;
            // 창을 앞으로 가져왔다 = 보이는 탭을 봤다. 자리는 바뀔 때 적어 둔다 — 업데이트로 앱이 끝나면 닫기 처리를 거치지 않는다.
            shown.Activated += (_, _) => vm.Selected?.MarkSeen();
            shown.LocationChanged += (_, _) => RememberPlacement(shown);
            shown.SizeChanged += (_, _) => RememberPlacement(shown);
            shown.IsVisibleChanged += (_, _) =>
            {
                if (shown.IsVisible) _pillDismissed = false;
                UpdateStatusPill();
            };
            if (vm.IsMain)
            {
                window.Closing += (_, args) =>
                {
                    if (IsEnding) return;
                    args.Cancel = true;
                    window.Hide();
                    ShowTerminalHideHintOnce();
                };
                vm.Emptied += () =>
                {
                    shown.Hide();
                    shown.ExitFullScreen(); // 다 끝낸 전체 화면이다 — 다음에 여는 탭은 보통 창에서 시작한다
                };
            }
            else
            {
                ReturnTabsOnClose(window, vm);
                // 앱을 다시 켜고 되살린 창이면 적어 둔 자리에 뜬다(WindowPlacementBehavior). 새로 떼어 낸 창만 여기서 놓는다.
                if (vm.WindowPlacement.Width <= 0) PlaceDetachedWindow(window, position);
            }
        }

        window.Show();
        if (window.WindowState == WindowState.Minimized) SystemCommands.RestoreWindow(window); // 최대화였으면 최대화로 돌아온다
        window.Activate();
        // 다른 앱이 포그라운드일 때 Activate 만으로는 앞으로 안 올 수 있어 Topmost 를 잠깐 토글한다.
        window.Topmost = true;
        window.Topmost = false;
    }

    /// <summary>떼어 낸 창의 자리: 끌어다 놓은 곳에 제목 표시줄이 오게(없으면 대화 창에서 조금 비켜서).</summary>
    private void PlaceDetachedWindow(TerminalWindow window, Point? position)
    {
        var main = _terminalWindows.GetValueOrDefault(_workspace.Main);
        (window.Width, window.Height) = (900, 600);
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        if (position is { } at)
        {
            var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(main ?? (System.Windows.Media.Visual)window);
            window.Left = at.X / dpi.DpiScaleX - 120;
            window.Top = at.Y / dpi.DpiScaleY - 16;
        }
        else if (main is { IsVisible: true })
        {
            window.Left = main.Left + 48;
            window.Top = main.Top + 48;
        }
        else window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
    }

    private void RememberPlacement(TerminalWindow window)
    {
        if (window.IsLoaded && window.IsVisible && Behaviors.WindowPlacementBehavior.Remember(window)) ScheduleLayoutSave();
    }

    private DispatcherTimer? _layoutSave;

    /// <summary>
    /// 배치가 바뀌면 잠깐 뒤에 적어 둔다(끄는 동안 여러 번 바뀌는 것을 모아서). 앱이 업데이트로 강제 종료돼도 마지막 배치가
    /// 남아 있게, 끝날 때가 아니라 바뀔 때 적는다.
    /// </summary>
    private void ScheduleLayoutSave()
    {
        _layoutSave ??= new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) =>
        {
            _layoutSave!.Stop();
            SaveTerminalLayout();
        }, Dispatcher);
        _layoutSave.Stop();
        _layoutSave.Start();
    }

    private bool _sessionEnding;

    /// <summary>
    /// Windows 가 끝난다(로그오프·종료·다시 시작). 곧 탭의 프로그램이 모두 끝나는데, 사용자가 닫은 것이 아니므로 열어 둔 탭의 기억과
    /// 배치를 지금 모습 그대로 남겨 둔다 — 다음에 켜질 때 같은 자리에 다시 연다.
    /// </summary>
    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        if (_workspace is not null && _layoutSave is { IsEnabled: true })
        {
            _layoutSave.Stop();
            SaveTerminalLayout(); // 아직 적지 못한 배치(탭이 사라지기 전의 모습)
        }
        _sessionEnding = true;
        _terminals.SystemShuttingDown = true;
        // 서버에 보내 둔 토큰 갱신의 답을 받아 적는다. 오래 붙들면 Windows 가 앱을 끊으므로 잠깐만.
        _services.GetRequiredService<UsageService>().FinishRefreshes(TimeSpan.FromSeconds(4), closing: false);
        _store.FlushSave();
        base.OnSessionEnding(e);
    }

    private void SaveTerminalLayout()
    {
        if (IsEnding) return; // 끝나는 중에 탭이 사라져 바뀐 배치는 적지 않는다
        _store.Data.TerminalLayout = _workspace.CaptureLayout();
        _store.Save();
    }

    private readonly Dictionary<string, (DateTime At, bool Blocked)> _attentionNotified = [];

    /// <summary>
    /// 탭의 Claude 가 일을 마쳤거나 확인을 기다린다. 그 탭을 지금 보고 있으면(그 창이 앞에 있고 쓰는 탭이면) 알릴 것이 없고,
    /// 아니면 트레이 알림을 띄운다 — 누르면 그 탭이 열린다. 같은 탭은 5초 안에 다시 알리지 않는다.
    /// </summary>
    private void OnTerminalAttention(TerminalSession session, ProgramStatus? status)
    {
        // 권한 확인은 답할 수 있는 창(ShowApprovals)이 곧 뜬다 — 뜨지 않았을 때만 여기서 알린다.
        if (status is { State: ProgramState.Blocked, Kind: ProgramStatus.Permission } && _store.Data.ApproveFromPopup && !_approvalChecked.Remove(session.Id))
        {
            _ = Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
            {
                if (_services.GetRequiredService<ApprovalService>().Requests.Any(r => r.Session == session))
                {
                    if (_store.Data.TerminalNotifications) FlashTaskbar(session);
                    return;
                }
                _approvalChecked.Add(session.Id);
                OnTerminalAttention(session, status);
            });
            return;
        }

        if (!_store.Data.TerminalNotifications || IsWatching(session)) return;
        // 같은 탭의 알림이 잇달아 뜨지 않게 한다. 다만 "답을 기다려요"는 방금 뜬 "끝났어요" 때문에 묻히면 안 된다.
        bool blocked = status is { State: ProgramState.Blocked };
        if (_attentionNotified.TryGetValue(session.Id, out var last) && DateTime.Now - last.At < TimeSpan.FromSeconds(5) && (last.Blocked || !blocked)) return;
        _attentionNotified[session.Id] = (DateTime.Now, blocked);

        string body = status switch
        {
            { State: ProgramState.Blocked, Message: { } message } => message,
            { State: ProgramState.Blocked, Kind: ProgramStatus.Permission } => L["TermNotifyPermission"],
            { State: ProgramState.Blocked, Kind: ProgramStatus.Question } => L["TermNotifyQuestion"],
            { State: ProgramState.Blocked } => L["TermNotifyBlocked"],
            { State: ProgramState.Error } => L["TermNotifyError"],
            { State: ProgramState.Done } => L["TermNotifyDone"],
            _ => L["TermNotifyWaiting"], // 창 제목으로 읽은 상태: 끝났는지 확인이 필요한지는 모른다
        };
        FlashTaskbar(session);
        Notify($"{session.Profile.Name} · {session.TabDetail}", body, () => OpenTab(session));
    }

    private readonly HashSet<string> _approvalChecked = [];
    private ApprovalWindow? _approvalWindow;

    /// <summary>기다리는 권한 확인이 있으면 화면 구석의 창을 띄우고, 다 없어지면 닫는다. 쓰던 창의 포커스는 가져가지 않는다.</summary>
    private void ShowApprovals(ApprovalService approvals)
    {
        if (approvals.Requests.Count == 0)
        {
            _approvalWindow?.Close();
            _approvalWindow = null;
        }
        else if (_approvalWindow is null)
        {
            _approvalWindow = new ApprovalWindow { DataContext = _services.GetRequiredService<ApprovalViewModel>() };
            _approvalWindow.Show();
        }
    }

    // 전체 화면·발표·방해 금지 중에는 창을 띄우지 않는다(트레이 알림은 Windows 가 알아서 미룬다).
    // 다만 전체 화면인 것이 이 앱의 대화 창이면 띄운다 — 다른 탭의 권한 확인은 거기서 답해야 한다.
    private static bool CanShowPopup()
    {
        if (Controls.NativeMethods.SHQueryUserNotificationState(out int state) != 0 || state == Controls.NativeMethods.QunsAcceptsNotifications) return true;
        if (state != Controls.NativeMethods.QunsBusy) return false;
        _ = Controls.NativeMethods.GetWindowThreadProcessId(Controls.NativeMethods.GetForegroundWindow(), out int owner);
        return owner == Environment.ProcessId;
    }

    /// <summary>한도가 10% 아래로 떨어졌다: 언제 다시 차는지, 대신 쓸 만한 계정이 무엇인지까지 알린다.</summary>
    private void OnRunningLow(LowUsageAlert alert)
    {
        if (!_store.Data.LowUsageAlerts) return;
        List<string> body = [L.Tr("LowUsageLeft", alert.Window.RemainingPercent.ToString("0"))];
        if (alert.Window.ResetsAt is { } at && at > DateTimeOffset.Now) body.Add(L.Tr("LowUsageReset", UsageFormatter.Remaining(at - DateTimeOffset.Now)));
        if (alert.Better is { LastUsage: { } usage } better)
            body.Add(L.Tr("LowUsageBetter", better.Name, AccountAdvisor.Headroom(usage, DateTimeOffset.Now).ToString("0")));
        Notify($"{alert.Profile.Name} · {L[alert.Weekly ? "UsageHistoryWeekly" : "UsageHistorySession"]}", string.Join(' ', body));
    }

    /// <summary>사용자가 지금 그 탭을 보고 있는지(그 탭이 보이는 칸에 있고 그 창이 앞에 있다) — 보고 있으면 알리지 않는다.</summary>
    private bool IsWatching(TerminalSession session) =>
        session.IsActive && _workspace.Find(session)?.Window is { } vm && _terminalWindows.TryGetValue(vm, out var window) && window.IsActive;

    /// <summary>그 탭이 있는 창을 앞으로 가져오고 그 탭을 고른다(알림·트레이 메뉴에서).</summary>
    private void OpenTab(TerminalSession session)
    {
        if (_workspace.Find(session)?.Window is not { } target) return;
        target.SelectCommand.Execute(session); // 먼저 고른다 — 창이 앞으로 오면 그때 보이는 탭을 "봤다"고 친다
        ShowTerminalWindow(target);
    }

    // 창이 떠 있는데 뒤에 있으면 작업 표시줄 단추를 깜빡인다(앞으로 가져올 때까지). 알림 풍선을 놓쳐도 어느 창인지 보인다.
    private void FlashTaskbar(TerminalSession session)
    {
        if (_workspace.Find(session)?.Window is not { } vm || !_terminalWindows.TryGetValue(vm, out var window) || !window.IsVisible) return;
        Controls.NativeMethods.FlashInfo info = new()
        {
            Size = (uint)System.Runtime.InteropServices.Marshal.SizeOf<Controls.NativeMethods.FlashInfo>(),
            Window = new System.Windows.Interop.WindowInteropHelper(window).Handle,
            Flags = Controls.NativeMethods.FlashTray | Controls.NativeMethods.FlashUntilForeground,
            Count = 3,
        };
        Controls.NativeMethods.FlashWindowEx(ref info);
    }

    // 탭의 계정이 한도를 다 썼다: 보고 있지 않으면 알린다 — 누르면 그 탭이 열리고, 상태 막대에 [다른 계정으로 이어하기]가 있다.
    private void OnTerminalLimitReached(TerminalSession session)
    {
        if (!_store.Data.TerminalNotifications || IsWatching(session)) return;
        string text = UsageFormatter.ResetsLeft(session.Profile.LastUsage, DateTimeOffset.Now) is { } resets ? L.Tr("TermNotifyLimitResets", resets.Left) : L["TermNotifyLimit"];
        Notify($"{session.Profile.Name} · {session.TabDetail}", text, () => OpenTab(session));
    }

    /// <summary>
    /// 떼어 낸 창을 X 로 닫으면 그 탭들을 대화 창으로 돌려보낸다(대화는 끝나지 않는다). 창은 그대로 닫히게 둔다.
    /// <para>
    /// 여기서 창을 또 닫으려 하면 안 된다: 탭을 돌려보내면 창이 없어졌다는 소식(WindowRemoved → <see cref="CloseTerminalWindow"/>)이
    /// 오는데, 닫히는 중인 창에 Close 를 부르면 WPF 가 예외를 던진다 — 0.21.0 까지 X 를 누르면 "예상하지 못한 오류" 창이 뜨고 빈 창이
    /// 남았다(사용자가 겪음). 그래서 목록에서 먼저 빼 둔다: 그 소식이 왔을 때 닫을 창이 없다.
    /// 탭이 다 빠져서 닫히는 경우(앱이 Close 를 부른다)는 이미 목록에 없어 아무것도 하지 않는다.
    /// </para>
    /// </summary>
    private void ReturnTabsOnClose(TerminalWindow window, TerminalWindowViewModel vm) => window.Closing += (_, _) =>
    {
        if (!IsEnding && _terminalWindows.Remove(vm)) _workspace.CloseWindow(vm);
    };

    private void CloseTerminalWindow(TerminalWindowViewModel vm)
    {
        if (_terminalWindows.Remove(vm, out var window)) DialogService.CloseWhenFree(window);
    }

    // ---------------------------------------------------------------- 작은 창(대화 창을 닫아 둔 동안)

    private StatusPillWindow? _pill;
    private StatusPillViewModel _pillVm = null!;
    private DispatcherTimer? _pillTimer;
    private bool _pillDismissed;

    /// <summary>
    /// 대화가 열려 있는데 대화 창은 닫아 둔 동안, 화면 구석에 작은 창을 띄워 둔다 — 탭마다 점 하나와 지금 가장 알아야 할 한 줄.
    /// 예전에는 트레이 아이콘 → 관리 창 → [대화 창]을 거쳐야 다시 열 수 있었다. 누르면 대화 창(볼 일이 있는 탭)이 바로 열린다.
    /// </summary>
    private void SetupStatusPill(ApprovalService approvals)
    {
        _pillVm = _services.GetRequiredService<StatusPillViewModel>();
        _pillVm.OpenRequested += ShowTerminalWindows;
        _pillVm.OpenTabRequested += OpenTab;
        _pillVm.DismissRequested += DismissStatusPill;
        // 권한 확인 창은 같은 구석에 뜬다: 작은 창을 가리지 않게 그 위에 놓고, 그동안 작은 창은 목록을 펼치지 않는다.
        Behaviors.CornerPopupBehavior.Occupied = () =>
            _pill is { IsVisible: true } pill ? new Rect(pill.Left, pill.Top, pill.ActualWidth, pill.ActualHeight) : null;
        approvals.Requests.CollectionChanged += (_, _) => _pillVm.KeepCollapsed = approvals.Requests.Count > 0;
        // 1초마다: 전체 화면 프로그램이 떴는지·설정이 바뀌었는지 보고, 보이는 동안은 흐른 시간("3분")을 고친다. 탭이 없으면 멈춘다.
        _pillTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromSeconds(1) };
        _pillTimer.Tick += (_, _) =>
        {
            UpdateStatusPill();
            if (_pill is { IsVisible: true }) _pillVm.Refresh();
        };
        _terminals.Changed += UpdateStatusPill;
        UpdateStatusPill();
    }

    /// <summary>작은 창을 지금 보여야 하는지 따져 띄우거나 내린다.</summary>
    private void UpdateStatusPill()
    {
        if (_pillTimer is null || IsEnding) return; // 화면 확인(--screenshot)에서는 쓰지 않는다
        bool any = _terminals.Sessions.Count > 0;
        _pillTimer.IsEnabled = any;
        if (!any) _pillDismissed = false;
        // 전체 화면(영상·게임·발표) 위에는 띄우지 않는다.
        bool show = any && _store.Data.StatusPill && !_pillDismissed && !_terminalWindows.Values.Any(w => w.IsVisible) && CanShowPopup();
        if (show == (_pill is { IsVisible: true })) return;
        if (!show)
        {
            _pill?.Hide();
            _pillVm.IsHovered = false; // 숨는 창은 "마우스가 떠났다"를 알려 주지 않는다
            return;
        }

        if (_pill is null)
        {
            _pill = new StatusPillWindow { DataContext = _pillVm, Placement = _store.Data.StatusPillPlacement ?? new FloatingPlacement() };
            _pill.PlacementChanged += placement =>
            {
                _store.Data.StatusPillPlacement = placement;
                _store.Save();
            };
        }
        // 자리를 옮긴 적이 없으면 대화 창이 있던 모니터의 오른쪽 아래에 띄운다(방금 닫은 창과 다른 모니터에서 찾지 않게).
        if (_store.Data.StatusPillPlacement is null && _terminalWindows.GetValueOrDefault(_workspace.Main) is { } closed)
            _pill.Placement = new FloatingPlacement { Monitor = Controls.FloatingWindow.MonitorOf(closed) };
        _pillVm.Refresh();
        _pill.Show();
        _pill.Reanchor(); // 숨어 있는 사이 해상도·작업 표시줄이 바뀌었을 수 있다
    }

    /// <summary>작은 창의 [×]: 지금은 숨긴다(대화 창을 다시 닫으면 또 나타난다). 아예 끄는 곳은 처음 한 번 알려 준다.</summary>
    private void DismissStatusPill()
    {
        _pillDismissed = true;
        UpdateStatusPill();
        if (_store.Data.StatusPillDismissHintShown) return;
        _store.Data.StatusPillDismissHintShown = true;
        _store.Save();
        Notify(L["PillDismissedTitle"], L["PillDismissedBody"], () => Dialogs.ShowSettings());
    }

    /// <summary>대화가 돌고 있는 창을 닫았을 때, 꺼진 게 아니라 계속 진행 중임을 처음 한 번만 알린다(누르면 다시 연다).</summary>
    private void ShowTerminalHideHintOnce()
    {
        // 작은 창이 뜨면 그것이 곧 "계속 돌고 있다"는 표시다 — 알림을 겹쳐 띄우지 않는다.
        if (_store.Data.TerminalHideHintShown || _terminals.LiveCount == 0 || _store.Data.StatusPill) return;
        _store.Data.TerminalHideHintShown = true;
        _store.Save();
        Notify(L["TermHideHintTitle"], L["TermHideHintBody"], ShowTerminalWindows);
    }

    /// <summary>탐색기 메뉴에서 넘어온 실행: 그 계정으로 그 폴더를 연다(설정대로 탭 또는 새 창).</summary>
    private void OnRelayedLaunch(string profileId, string directory)
    {
        if (_store.Data.Profiles.FirstOrDefault(x => x.Id == profileId) is { } p) _ = _mainVm.LaunchInFolderAsync(p, directory);
    }

    /// <summary>
    /// 트레이의 [종료]. 앱이 직접 쥔 탭의 대화는 앱과 함께 닫히므로 먼저 묻는다. 호스트가 쥔 탭은 앱이 꺼져도 계속 돈다 —
    /// 모르고 있으면 "껐는데 왜 돌고 있지"가 되므로 처음 한 번 알려 준다(다시 켜면 탭이 돌아온다는 것, 끝내려면 탭을 닫으라는 것).
    /// </summary>
    /// <summary>
    /// 시험용(<c>--sandbox … --apply-update</c>): 업데이트 창이 하는 일을 화면 없이 그대로 한다 — 최신 릴리스 확인, 서명된 설명서 확인,
    /// 설치 파일 받기·대조, 설치 프로그램 실행. 무슨 일이 있었는지 한 줄을 결과 파일에 적는다
    /// (<c>verified 버전</c> · <c>none</c> · <c>refused 까닭</c> · <c>error …</c>).
    /// </summary>
    private async Task ApplyUpdateForTestAsync(string resultFile)
    {
        string result;
        try
        {
            if (await UpdateService.CheckAsync() is not { } info) result = "none";
            else
            {
                var installer = await UpdateService.DownloadAsync(info);
                await File.WriteAllTextAsync(resultFile, $"verified {info.Version.ToString(3)}");
                UpdateService.RunInstaller(installer, reopenWindow: false);
                Shutdown();
                return;
            }
        }
        catch (UpdateVerificationException ex) { result = $"refused {ex.Reason}: {ex.Message}"; }
        catch (Exception ex) { result = $"error {ex.GetType().Name}: {ex.Message}"; }
        await File.WriteAllTextAsync(resultFile, result);
    }

    private void ExitApp()
    {
        if (_terminals.LiveLocalCount is > 0 and var closing
            && !Dialogs.Confirm(L["TermExitTitle"], L.Tr("TermExitAsk", closing), L["TermExitOk"], danger: true))
            return;

        if (_terminals.SurvivingCount is > 0 and var surviving && !_store.Data.TerminalKeepRunningHintShown)
        {
            if (!Dialogs.Confirm(L["TermExitTitle"], L.Tr("TermExitKeepRunning", surviving), L["TermExitOk"])) return;
            _store.Data.TerminalKeepRunningHintShown = true;
            _store.Save();
        }
        BeginExit();
        Shutdown();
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
        _workspace?.RefreshAccounts();
        if (!_sandboxed && ExplorerMenu.IsInstalled()) ExplorerMenu.Sync(_store.Data.Profiles);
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

        // 트레이에 앱이 떠 있으면 그 앱에 넘긴다(확인·폴더 준비도 거기서 한다). 탭은 그 앱만 품을 수 있고, 새 창으로 열 때도 최근 폴더·"이 선택
        // 기억하기"를 두 프로세스가 따로 저장하면 서로 덮어쓴다. 떠 있지 않으면 넘기기가 실패하고, 아래에서 스스로 새 창을 연다.
        Controls.NativeMethods.AllowSetForegroundWindow(Controls.NativeMethods.AsfwAny); // 받는 앱이 창을 앞으로 가져올 수 있게
        if (LaunchRelay.TrySend(id, dir)) { Shutdown(); return true; }

        Theming.ThemeManager.Apply(_store.Data.Theme);
        Theming.ThemeManager.Glass = _store.Data.WindowGlass;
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
    /// <c>--screenshot &lt;png&gt; [--page main|settings|sessions|rowmenu|tray|keepalive|skip|confirm|input|update|apikey|terminal] [--height &lt;DIP&gt;] [--dpi &lt;96|120|144…&gt;] [--no-cli] [--lang &lt;culture&gt;]
    /// [--update notice|badge] [--stage available|downloading|applying|uptodate|error] [--row &lt;n&gt;] [--edit] [--demo] [--home &lt;dir&gt;] [--data &lt;dir&gt;]
    /// [--run &lt;cmd&gt;] [--dir &lt;folder&gt;] [--tabs &lt;n&gt;] [--split right|down|grid|detach] [--drop &lt;tab:x,y;…&gt;] [--wait &lt;ms&gt;] [--type &lt;text&gt;]</c>: 해당 창을 띄워 렌더링한 뒤
    /// PNG 로 저장하고 종료한다. terminal 은 대화 창에 탭을 하나 열어 찍는다: --row 의 계정으로 claude 를 띄우거나(--dir 폴더에서),
    /// --run &lt;명령&gt; 을 주면 그 명령을 cmd 로 돌린다. --tabs &lt;n&gt; 은 다음 계정들로 탭을 더 연다. --wait &lt;ms&gt; 만큼 기다린 뒤 --type &lt;글&gt;(\r = Enter, \e = Esc, \p = 잠깐 쉼)을 입력하고 찍는다. --no-cli 는 claude 가 설치돼 있지 않은 것처럼 그린다. --demo 는 꾸민 예시 계정으로 그린다
    /// (README 스크린샷용 — 실제 계정·이메일이 들어가지 않는다, <see cref="DemoData"/>). --home / --data 는 사용자 홈·앱 데이터 폴더를
    /// 직접 꾸며 놓은 폴더로 돌린다. --row 는 rowmenu 가 열 행, --edit 는 apikey 를 수정 화면으로. tray 는 트레이 메뉴를 그린다.
    /// pill 은 대화 창을 닫아 둔 동안 떠 있는 작은 창을 꾸민 탭으로 띄워 화면에서 그대로 찍는다(--state · --tabs · --expand · --hover · --corner).
    /// 사람이 보지 않고도(에이전트·CI) UI 변경을 확인하기 위한 개발용 모드. 처리했으면 true.
    /// </summary>
    private bool TryHandleScreenshot(string[] args)
    {
        int si = Array.IndexOf(args, "--screenshot");
        if (si < 0 || si + 1 >= args.Length) return false;
        string output = args[si + 1];
        int pi = Array.IndexOf(args, "--page");
        string page = pi >= 0 && pi + 1 < args.Length ? args[pi + 1] : "main";

        // 게임처럼 그래픽 카드를 쥔 프로그램이 돌면 새 WPF 창이 비어 나오는 PC 가 있다 — 찍을 때는 늘 소프트웨어로 그린다.
        System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
        AppPaths.IsReadOnly = true;
        TerminalHostLocator.Disabled = true; // 찍고 곧 끝나는 실행이라 호스트를 남기지 않는다(탭의 프로그램은 앱과 함께 끝난다)
        AppPaths.HomeOverride = Option("--home");
        AppPaths.DataOverride = Option("--data");
        string? demoDir = args.Contains("--demo") ? DemoData.Redirect() : null;
        _store.Load();
        if (demoDir is not null)
        {
            string? Arg(string name) => Array.IndexOf(args, name) is >= 0 and var at && at + 1 < args.Length ? args[at + 1] : null;
            DemoData.Fill(_store, _services.GetRequiredService<UsageService>(), Arg("--demo-api"), Arg("--dir"));
        }
        // --theme light|dark|system: 저장된 설정과 상관없이 그 테마로 그린다.
        Theming.ThemeManager.Apply(Array.IndexOf(args, "--theme") is >= 0 and var ti && ti + 1 < args.Length && Enum.TryParse(args[ti + 1], ignoreCase: true, out Theming.AppTheme asked)
            ? asked : _store.Data.Theme);
        // --glass mica|acrylic: 창 뒤에 유리 배경을 깐 모습(화면을 그대로 떠서 찍는다 — 아래).
        Theming.ThemeManager.Glass = Enum.TryParse(Array.IndexOf(args, "--glass") is >= 0 and var gi && gi + 1 < args.Length ? args[gi + 1] : null, ignoreCase: true, out Theming.WindowGlass glass)
            ? glass : Theming.WindowGlass.None;
        InitLanguage();
        // --lang <culture>: 저장된 언어와 상관없이 그 언어로 그린다(다국어 문구 넘침 확인용, 설정은 바꾸지 않는다).
        int li = Array.IndexOf(args, "--lang");
        if (li >= 0 && li + 1 < args.Length) LocalizationManager.Instance.Culture = args[li + 1];
        ClaudeCli.PathOverride = Option("--claude"); // 옛 버전으로 탭을 띄워 두고 그 파일을 새 버전으로 바꿔 보기 위해(--mcp update)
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
            "sessions" => new SessionBrowserWindow { DataContext = SampleSessionBrowser(Option("--search"), args.Contains("--all")) },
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
            "runadmin" => new MessageDialog
            {
                DataContext = new MessageDialogViewModel
                {
                    Title = L["TermRunTitle"], Kind = MessageDialogKind.Question, OkTextOverride = L["TermRunOk"], OtherText = L["TermRunAdmin"],
                    Message = L.Tr("TermRunAskReuse", L.Tr("TermRunAdminNote", @"C:\work\shop") + "\n\nnetsh advfirewall firewall add rule name=shop dir=in action=allow protocol=TCP localport=8080", L["TermShellTab"] + " · shop"),
                },
            },
            "update" => new UpdateWindow(_services.GetRequiredService<UpdateWindowViewModel>()),
            "input" => new InputDialog { DataContext = new InputDialogViewModel { Title = L["CtxRename"], Message = L["ColName"], Hint = L["TipRename"] } },
            "find" => new FindWindow { DataContext = new FindViewModel("Work · shop", () => SessionSearch.ReadAll(Option("--transcript")!)) { SearchText = Option("--search") ?? "" } },
            "shortcuts" => new ShortcutsWindow { DataContext = new ShortcutsViewModel() },
            "usage" => new UsageHistoryWindow { DataContext = SampleUsageHistory(args.Contains("--month")) },
            "approval" => new ApprovalWindow { DataContext = SampleApproval() },
            "pill" => SamplePill(Option("--state") ?? "mixed", int.TryParse(Option("--tabs"), out int pillTabs) ? pillTabs : 4, args.Contains("--expand"), Option("--corner")),
            "apikey" => new ApiKeyDialog { DataContext = SampleApiKey(args.Contains("--edit")) },
            "terminal" => OpenSampleTerminal(Option("--run"), Option("--task"), Option("--dir"), int.TryParse(Option("--row"), out int tabRow) ? tabRow : 0,
                int.TryParse(Option("--tabs"), out int tabs) ? tabs : 1, Option("--split")),
            _ => _services.GetRequiredService<MainWindow>(),
        };
        // 창을 그려 달라고 해서 찍는 화면은 쓰고 있는 화면을 가리지 않게 화면 밖에 띄운다(화면을 그대로 뜨는 것 · 메뉴는 화면 안에 있어야 한다).
        bool onScreen = Theming.ThemeManager.Glass != Theming.WindowGlass.None || page is "terminal" or "pill" or "rowmenu" or "tray" or "approval";
        window.WindowStartupLocation = onScreen ? WindowStartupLocation.CenterScreen : WindowStartupLocation.Manual;
        if (!onScreen) (window.Left, window.Top) = (-20000, 0);
        // --height <DIP>: 스크롤해야 보이는 아래쪽까지 한 장에 담고 싶을 때 창을 길게 띄운다.
        int hi = Array.IndexOf(args, "--height");
        if (hi >= 0 && hi + 1 < args.Length && double.TryParse(args[hi + 1], out double height))
        {
            window.Height = height;
            if (window.SizeToContent != SizeToContent.Manual) window.MaxHeight = height; // 내용에 맞추는 창은 그만큼 낮은 화면에 놓인 것처럼
        }
        // 찍으려고 띄우는 창이 쓰던 창의 포커스를 가져가지 않게 한다(치던 글자가 이 창으로 들어온다 — 실제로 그랬다).
        // 행 메뉴만은 창이 앞에 있어야 열린다.
        window.ShowActivated = page == "rowmenu";
        // 유리 배경은 뒤에 무엇이 있느냐에 따라 달라 보인다 — 그림을 깐 창을 뒤에 먼저 띄우고, 화면을 그대로 떠서 찍는다.
        bool glassShot = Theming.ThemeManager.Glass != Theming.WindowGlass.None && page is not ("terminal" or "pill" or "rowmenu" or "tray");
        if (glassShot)
        {
            var area = SystemParameters.WorkArea;
            new Window
            {
                WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, ShowActivated = false, Topmost = true,
                Width = 1400, Height = 900, WindowStartupLocation = WindowStartupLocation.Manual,
                Left = area.Left + (area.Width - 1400) / 2, Top = area.Top + (area.Height - 900) / 2,
                Content = new Image { Stretch = System.Windows.Media.Stretch.UniformToFill, Source = SampleWallpaper(520, 320) },
            }.Show();
            window.Topmost = true;
        }
        window.Show();
        // --offscreen: 쓰고 있는 화면을 가리지 않게 화면 밖에 띄운다.
        if (args.Contains("--offscreen")) (window.WindowStartupLocation, window.Left, window.Top) = (WindowStartupLocation.Manual, -4000, -4000);
        // --dpi 120|144|…: 그 배율의 모니터에 있는 것처럼 그린다(시스템이 창을 다른 모니터로 옮겼을 때 보내는 것과 같은 신호를 준다).
        if (int.TryParse(Option("--dpi"), out int askedDpi)) SimulateDpi(window, askedDpi);

        _ = Dispatcher.InvokeAsync(async () =>
        {
            _mainVm.ReloadFromStore(); // 목록은 창이 앞으로 올 때 채워지는데, 이 창은 포커스를 가져가지 않는다
            await Task.Delay(3000); // 사용량 조회·애니메이션이 안정될 때까지
            try
            {
                // --then-theme light|dark: 창이 뜬 뒤에 테마를 바꾼다(열려 있는 창이 그 자리에서 다 따라오는지 본다).
                if (Enum.TryParse(Option("--then-theme"), ignoreCase: true, out Theming.AppTheme then))
                {
                    Theming.ThemeManager.Apply(then);
                    await Task.Delay(700);
                }
                if (window.DataContext is UpdateWindowViewModel update)
                {
                    ShowSampleStage(update, stage);
                    await Task.Delay(600);
                }
                // --panel changes|tasks|new: 작업 패널을 편다.
                if (Option("--panel") is { } panel && window.DataContext is TerminalWindowViewModel { Panel: { } work })
                {
                    if (panel == "new") work.Tasks.ComposeCommand.Execute(null);
                    else (work.Page, work.IsOpen) = (panel == "tasks" ? WorkPage.Tasks : WorkPage.Changes, true);
                }
                if (page == "terminal") await RenderTerminalAsync(window, output, int.TryParse(Option("--wait"), out int wait) ? wait : 3000, Option("--type"), Option("--drop"), Option("--dropfiles"), Option("--answer"), args.Contains("--runcommand"), args.Contains("--tabmenu"), Option("--clickpath"), Option("--compose"), Option("--mcp"), Option("--then"), Option("--tabstate"));
                else if (page == "rowmenu") await RenderRowMenuAsync(window, output, int.TryParse(Option("--row"), out int row) ? row : 0);
                else if (page == "tray") await RenderTrayMenuAsync(window, output);
                else if (page == "pill") RenderFromScreen(window, output);
                else if (glassShot)
                {
                    // 시스템은 쓰고 있는 창에만 유리를 깐다 — 포커스를 가져오지 않고 "쓰는 창"처럼 그리게 한 뒤 찍는다.
                    Controls.NativeMethods.SendMessage(new System.Windows.Interop.WindowInteropHelper(window).Handle, Controls.NativeMethods.WmNcActivate, 1, 0);
                    await Task.Delay(700);
                    RenderFromScreen(window, output);
                }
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

    /// <summary>대화 창에 탭 하나를 연다(화면 확인용): 계정의 claude, 또는 <paramref name="run"/> 명령.</summary>
    // --search <글>: 대화 기록 창을 그 검색어로 연다(이름·미리보기에 없으면 대화 내용에서 찾는 것까지 본다). --all: "모든 계정"으로 연다.
    private SessionBrowserViewModel SampleSessionBrowser(string? search, bool all)
    {
        var vm = _services.GetRequiredService<SessionBrowserViewModel>();
        if (all) vm.SelectedSource = vm.SourceAccounts[0];
        if (search is not null) vm.SearchText = search;
        return vm;
    }

    private UsageHistoryViewModel SampleUsageHistory(bool month)
    {
        var vm = _services.GetRequiredService<UsageHistoryViewModel>();
        if (month) vm.Days = 30;
        return vm;
    }

    private ApprovalViewModel SampleApproval()
    {
        var p = _store.Data.Profiles.FirstOrDefault() ?? new Profile { Name = "Claude" };
        TerminalSession session = new(p, new ShellCommand("cmd.exe", "", AppPaths.UserHome, null), TerminalKind.Chat);
        _services.GetRequiredService<ApprovalService>().Requests.Add(new ApprovalRequest(session, "0", "Bash", "Run the unit tests",
            "dotnet test tests/App.Tests --configuration Release --logger \"console;verbosity=minimal\"", DateTime.Now) { CanAnswer = true });
        return _services.GetRequiredService<ApprovalViewModel>();
    }

    /// <summary>
    /// 작은 창을 꾸민 탭들로 띄운다(화면 확인용 — 프로그램은 띄우지 않는다). <paramref name="state"/>: mixed(일하는 중·권한 확인·끝남·쉬는 중) ·
    /// working · waiting · question · done · idle · ended · limit(한도를 다 씀) · low(한도가 얼마 안 남음). <paramref name="corner"/>: 붙일 구석(tl · tr · bl · br, 기본 br).
    /// 유리 배경은 뒤에 무엇이 있느냐에 따라 달라 보이므로, 그림을 깐 창을 그 구석에 먼저 띄워 그 위에서 찍는다.
    /// </summary>
    private Window SamplePill(string state, int tabs, bool expand, string? corner)
    {
        _store.RefreshAll();
        string[] folders = ["shop-web", "billing-api", "design-system", "infra", "docs", "mobile-app", "data-pipeline"];
        string?[] topics = ["Fix login redirect", null, "Refactor button tokens across every window", null, null, null, null];
        for (int i = 0; i < Math.Max(1, tabs); i++)
        {
            var p = _store.Data.Profiles.ElementAtOrDefault(i % Math.Max(1, _store.Data.Profiles.Count)) ?? new Profile { Name = "Claude" };
            TerminalSession session = new(p, new ShellCommand("cmd.exe", "", Path.Combine(AppPaths.UserHome, folders[i % folders.Length]), null), TerminalKind.Chat);
            if (topics[i % topics.Length] is { } topic) session.ProgramTitle = "\u2733 " + topic;
            string kind = state == "mixed" ? (i % 4) switch { 0 => "working", 1 => "waiting", 2 => "done", _ => "idle" } : i == 0 ? state : "idle";
            switch (kind)
            {
                case "working":
                    session.IsBusy = true;
                    session.WorkingSince = DateTime.Now.AddMinutes(-3);
                    break;
                case "waiting":
                    session.Program = new ProgramStatus(ProgramState.Blocked, ProgramStatus.Permission, null);
                    break;
                case "question":
                    session.Program = new ProgramStatus(ProgramState.Blocked, ProgramStatus.Question, null);
                    break;
                case "done":
                    session.HasUnread = true;
                    break;
                case "ended":
                    session.IsExited = true;
                    break;
                case "limit": // 한도를 다 쓴 계정(그 계정의 다른 탭도 함께 그렇게 보인다)
                    p.LastUsage = new SessionUsage(new UsageWindow(0, DateTimeOffset.Now.AddMinutes(80)), new UsageWindow(46, DateTimeOffset.Now.AddDays(3)), []);
                    session.HasUnread = true; // claude 에게는 그냥 끝난 일이다 — "끝났어요"가 아니라 한도로 보여야 한다
                    break;
                case "low": // 한도가 얼마 안 남은 계정에서 일하는 중
                    p.LastUsage = new SessionUsage(new UsageWindow(7, DateTimeOffset.Now.AddMinutes(50)), new UsageWindow(46, DateTimeOffset.Now.AddDays(3)), []);
                    session.IsBusy = true;
                    session.WorkingSince = DateTime.Now.AddMinutes(-12);
                    break;
            }
            _terminals.Sessions.Add(session);
        }

        FloatingPlacement placement = new() { Right = corner is not ("tl" or "bl"), Bottom = corner is not ("tl" or "tr") };
        var area = SystemParameters.WorkArea;
        Window behind = new()
        {
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, ShowActivated = false, Topmost = true,
            Width = 520, Height = 320, WindowStartupLocation = WindowStartupLocation.Manual,
            Left = placement.Right ? area.Right - 520 : area.Left, Top = placement.Bottom ? area.Bottom - 320 : area.Top,
            Content = new Image { Stretch = System.Windows.Media.Stretch.UniformToFill, Source = SampleWallpaper(520, 320) },
        };
        behind.Show();

        var vm = _services.GetRequiredService<StatusPillViewModel>();
        vm.Refresh();
        vm.IsExpanded = expand;
        vm.IsHovered = Environment.GetCommandLineArgs().Contains("--hover"); // 마우스를 올렸을 때의 모습(숨기기 단추)
        return new StatusPillWindow { DataContext = vm, Placement = placement };
    }

    // 유리 너머로 비칠 그림: 색 띠와 글자 줄(흐려지는 정도와 그 위 글자의 읽기 쉬움을 함께 본다).
    private static System.Windows.Media.ImageSource SampleWallpaper(int width, int height)
    {
        System.Windows.Media.DrawingVisual visual = new();
        using (var dc = visual.RenderOpen())
        {
            System.Windows.Media.LinearGradientBrush sky = new(System.Windows.Media.Color.FromRgb(0x1B, 0x3A, 0x8F), System.Windows.Media.Color.FromRgb(0xE8, 0x6A, 0x4C), 35);
            dc.DrawRectangle(sky, null, new Rect(0, 0, width, height));
            // 보여 주려고 찍는 그림(--area)에는 색 띠만 둔다 — 아래는 유리 위 글자의 읽기 쉬움을 보는 무늬다.
            bool plain = Environment.GetCommandLineArgs().Contains("--area");
            if (!plain) dc.DrawEllipse(new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xFF, 0xD3, 0x5C)), null, new Point(width - 110, height - 90), 70, 70);
            if (!plain) dc.DrawRectangle(System.Windows.Media.Brushes.White, null, new Rect(40, height - 150, 200, 110));
            for (int i = 0; i < 6 && !plain; i++)
                dc.DrawRectangle(System.Windows.Media.Brushes.Black, null, new Rect(52, height - 138 + i * 16, 120 + (i * 37 % 60), 6));
        }
        RenderTargetBitmap bitmap = new(width, height, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        bitmap.Render(visual);
        return bitmap;
    }

    /// <summary>
    /// 창을 화면에 보이는 그대로 찍는다(둘레 조금까지). 유리 배경·시스템이 그린 선과 그림자는 화면에만 있어서 —
    /// 창더러 그려 달라는 방식(RenderTargetBitmap · PrintWindow)으로는 나오지 않는다.
    /// </summary>
    private static void RenderFromScreen(Window window, string output)
    {
        nint hwnd = new System.Windows.Interop.WindowInteropHelper(window).Handle;
        if (!Controls.NativeMethods.GetWindowRect(hwnd, out var rect)) return;
        const int around = 28;
        int x = rect.Left - around, y = rect.Top - around, width = rect.Right - rect.Left + around * 2, height = rect.Bottom - rect.Top + around * 2;
        // --area <너비>x<높이>: 창의 크기와 상관없이 그 크기만큼 찍는다(상태마다 크기가 다른 창을 같은 틀로 찍어 움직이는 그림으로 이을 때 — ci\demo).
        string[] cli = Environment.GetCommandLineArgs();
        if (Array.IndexOf(cli, "--area") is >= 0 and var ai && ai + 1 < cli.Length && cli[ai + 1].Split('x') is [var aw, var ah] && int.TryParse(aw, out int areaWidth) && int.TryParse(ah, out int areaHeight))
            (x, y, width, height) = (x + 14, y + 14, areaWidth, areaHeight); // 깔아 둔 그림의 안쪽에서 시작한다

        nint screen = Controls.NativeMethods.GetDC(0);
        nint memory = Controls.NativeMethods.CreateCompatibleDC(screen);
        nint bitmap = Controls.NativeMethods.CreateCompatibleBitmap(screen, width, height);
        nint previous = Controls.NativeMethods.SelectObject(memory, bitmap);
        try
        {
            Controls.NativeMethods.BitBlt(memory, 0, 0, width, height, screen, x, y, Controls.NativeMethods.SrcCopy);
            Controls.NativeMethods.SelectObject(memory, previous);
            var source = System.Windows.Interop.Imaging.CreateBitmapSourceFromHBitmap(bitmap, 0, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            PngBitmapEncoder encoder = new();
            encoder.Frames.Add(BitmapFrame.Create(source));
            using var fs = File.Create(output);
            encoder.Save(fs);
        }
        finally
        {
            Controls.NativeMethods.DeleteObject(bitmap);
            Controls.NativeMethods.DeleteDC(memory);
            Controls.NativeMethods.ReleaseDC(0, screen);
        }
    }

    private Window OpenSampleTerminal(string? run, string? task, string? dir, int row, int tabs, string? split)
    {
        _store.RefreshAll(); // 이메일·플랜을 파일에서 읽어 온다(평소에는 트레이 메뉴를 만들 때 한다)
        string cwd = dir is not null && Directory.Exists(dir) ? dir : AppPaths.UserHome;
        _workspace = _services.GetRequiredService<TerminalWorkspace>();
        _terminals.KeepAwakeWhileWorking = _store.Data.KeepAwakeWhileWorking; // 평소 시작과 같게(<png>.state.txt 의 awake)
        TerminalAppearance.FontFamily = _store.Data.TerminalFontFamily;
        var approvals = _services.GetRequiredService<ApprovalService>();
        approvals.ShouldShow = _ => true;
        approvals.Enabled = true;
        TerminalWindow window = new(_workspace.Main);

        // --tabs n: 다음 계정들로 탭을 더 연다(--same 이면 모두 같은 계정으로 — 같은 계정의 탭끼리 한도가 맞는지 볼 때).
        bool same = Environment.GetCommandLineArgs().Contains("--same");
        // (이어서) --split right|down|grid 는 그 탭들을 칸으로 나눠 놓는다(배치 확인용).
        List<TerminalSession> opened = [];
        for (int i = 0; i < Math.Max(1, tabs); i++)
        {
            var p = _store.Data.Profiles.ElementAtOrDefault(same ? row : row + i) ?? new Profile { Name = "Claude" };
            ShellCommand command = run is null
                ? Launcher.PrepareInProfile(p, cwd, _store.Data.Shell, skipPermissions: false, _store.Data.StatusLine, statusBridge: true, closeOnExit: true, prompt: task)
                : new ShellCommand("cmd.exe", "/D /K " + run, cwd, null);
            // 진짜 claude 를 띄울 때는 평소의 탭처럼 "답을 기다린다" 훅도 건다(상태는 <png>.state.txt 로 남는다).
            if (run is null) AttentionHooks.Ensure(p, enabled: true);
            opened.Add(_terminals.Open(p, command, TerminalKind.Chat, attentionHooks: run is null));
        }

        var main = _workspace.Main;
        // "grid+zoom" · "grid+equal": 나눈 뒤 마지막 탭의 칸만 크게 보기 / 칸 크기 같게 맞추기.
        string? after = split?.Split('+').ElementAtOrDefault(1);
        split = split?.Split('+')[0];
        switch (split)
        {
            case "right" when opened.Count > 1:
                _workspace.Split(opened[1], main.ActiveGroup, SplitSide.Right);
                break;
            case "down" when opened.Count > 1:
                _workspace.Split(opened[1], main.ActiveGroup, SplitSide.Bottom);
                break;
            case "detach" when opened.Count > 1:
                // 둘째 탭을 새 창으로 떼어 내고 그 창을 찍는다(다른 창으로 옮겨 간 터미널이 화면을 그대로 갖고 가는지 본다).
                TerminalWindow? detached = null;
                _workspace.WindowAdded += (vm, _) => detached = new TerminalWindow(vm) { Width = 760, Height = 420 };
                _workspace.Detach(opened[1]);
                if (detached is not null && after == "close")
                {
                    // "detach+close": 떼어 낸 창을 X 로 닫은 것처럼 — 평소와 같은 닫기 처리를 달아 닫는다(탭이 대화 창으로 돌아와야 한다).
                    var detachedVm = (TerminalWindowViewModel)detached.DataContext;
                    _terminalWindows[detachedVm] = detached;
                    _workspace.WindowRemoved += CloseTerminalWindow;
                    ReturnTabsOnClose(detached, detachedVm);
                    detached.Show();
                    detached.Close();
                    break;
                }
                if (detached is not null)
                {
                    window.Show();
                    return detached;
                }
                break;
            case "grid" when opened.Count > 2:
                // 왼쪽 큰 칸 | 오른쪽 위·아래 두 칸
                _workspace.Split(opened[1], main.ActiveGroup, SplitSide.Right);
                _workspace.Split(opened[2], _workspace.Find(opened[1])!, SplitSide.Bottom);
                break;
        }
        if (after == "zoom") main.ToggleZoomCommand.Execute(opened[^1]);
        else if (after == "equal") main.EqualizePanesCommand.Execute(null);
        if (after is null && _workspace.Find(opened[0]) is { } first)
        {
            first.Selected = opened[0];
            _workspace.Activate(first);
        }
        return window;
    }

    /// <summary>
    /// 대화 창을 찍는다. 터미널은 DirectX 로 그리는 자식 창이라 WPF 렌더(RenderTargetBitmap)에는 비어 나온다 —
    /// 창을 통째로 그려 주는 PrintWindow 로 찍는다. 찍기 전에 <paramref name="type"/> 을 입력해 볼 수 있고, <paramref name="compose"/> 로 조합 중인 글자를 띄워 볼 수 있다.
    /// </summary>

    /// <param name="drop">
    /// 탭을 끌어다 놓은 것처럼 해 본다: <c>탭번호:x,y</c>(창 안의 자리, DIP)를 <c>;</c> 로 이어 적는다. <c>탭번호:out</c> 은 창 밖(떼어 내기).
    /// 마우스를 움직이지 않고, 놓았을 때 일어나는 일(어느 칸의 어디인지 찾기 → 옮기기·나누기·떼기)만 실제 창을 상대로 돌린다.
    /// </param>
    private async Task RenderTerminalAsync(Window window, string output, int waitMs, string? type, string? drop, string? dropFiles, string? answer, bool runCommand, bool tabMenu, string? clickPath, string? compose, string? mcp, string? then, string? tabState)
    {
        if (mcp is not null) await _services.GetRequiredService<McpWatchService>().CheckAsync(); // 처음의 서버 설정
        await Task.Delay(waitMs);
        if (clickPath is not null) await ClickPathsAsync(window, output, clickPath);
        if (dropFiles is not null && FindDescendant<System.Windows.Interop.HwndHost>(window) is { Handle: not 0 } dropTarget)
        {
            // --dropfiles "a;b": 탐색기에서 파일을 끌어다 놓았을 때 창이 받는 것(WM_DROPFILES)을 그대로 만들어 보낸다.
            // DROPFILES { 목록의 자리 20, 좌표 0·0, 비클라이언트 아님, 유니코드 } + 널로 끝나는 경로들 + 널. 받는 쪽이 놓아 준다(DragFinish).
            char[] list = (string.Join('\0', dropFiles.Split(';', StringSplitOptions.RemoveEmptyEntries)) + "\0\0").ToCharArray();
            nint dropped = System.Runtime.InteropServices.Marshal.AllocHGlobal(20 + list.Length * 2);
            foreach (int offset in new[] { 4, 8, 12 }) System.Runtime.InteropServices.Marshal.WriteInt32(dropped, offset, 0);
            System.Runtime.InteropServices.Marshal.WriteInt32(dropped, 0, 20);
            System.Runtime.InteropServices.Marshal.WriteInt32(dropped, 16, 1);
            System.Runtime.InteropServices.Marshal.Copy(list, 0, dropped + 20, list.Length);
            Controls.NativeMethods.SendMessage(dropTarget.Handle, Controls.NativeMethods.WmDropFiles, dropped, 0);
            await Task.Delay(700);
        }
        if (drop is not null)
        {
            var sessions = _terminals.Sessions.ToList();
            List<string> results = [];
            foreach (string step in drop.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                if (step.Split(':') is not [var tab, var where] || !int.TryParse(tab, out int index) || index >= sessions.Count) continue;
                Point target = where == "out"
                    ? window.PointToScreen(new Point(window.ActualWidth + 80, 120))
                    : where.Split(',') is [var x, var y] ? window.PointToScreen(new Point(double.Parse(x), double.Parse(y))) : default;
                // 실제로는 그 자리에서 맨 위에 있는 창을 찾지만(가려진 칸에는 놓이지 않는다), 화면 확인은 다른 프로그램 창이 위에 있어도
                // 되게 이 창이라고 알려 준다. "out" 은 어느 창도 아닌 자리다.
                bool done = Controls.TabDrag.DropAt(sessions[index], (int)target.X, (int)target.Y, where == "out" ? null : window, pretendTop: true);
                results.Add($"{step} -> {(done ? "moved" : "nothing")}");
                await Task.Delay(700);
            }
            results.Add("windows=" + _workspace.Windows.Count + " panes=" + string.Join(" | ", _workspace.Windows.Select(w =>
                string.Join(" / ", w.Root.Groups.Select(g => string.Join(",", g.Tabs.Select(t => sessions.IndexOf(t))))))));
            await File.WriteAllLinesAsync(output + ".drop.txt", results);
        }
        if (type is not null) await TypeAsync(type);
        // --mcp update|update-show: 탭이 켜진 뒤 설치된 claude 가 새 버전으로 바뀌기를(밖에서 바꾼다) 기다렸다가 [다시 시작]을 누른 것처럼 한다. 결과는 <png>.mcp.txt.
        // --mcp show|reload|draft|restart: 탭이 켜진 뒤 바뀐 MCP 서버(밖에서 바꾼다)를 알아채기를 기다렸다가 상태 막대의 버튼(또는 탭 메뉴의 다시 시작)을
        // 누른 것처럼 한다. draft 는 쓰던 글이 있을 때 물러나는지. 그다음 --then 의 글을 친다. 결과는 <png>.mcp.txt.
        if (mcp is "update" or "update-show" && _terminals.Sessions.FirstOrDefault() is { } old)
        {
            var watch = _services.GetRequiredService<ClaudeUpdateWatchService>();
            for (int i = 0; i < 60 && old.Update is null; i++)
            {
                await watch.CheckAsync();
                await Task.Delay(250);
            }
            string result = $"update={old.Update} button={_workspace.Main.UpdateText}";
            if (mcp == "update")
            {
                await _workspace.Main.RestartCommand.ExecuteAsync(null);
                await Task.Delay(6000);
                await watch.CheckAsync();
                var fresh = _terminals.Sessions[0];
                result += $" sameTab={ReferenceEquals(fresh, old)} after={fresh.Update} button={_workspace.Main.UpdateText} running={string.Join(',', ClaudeSessions.LiveSessions(fresh.Profile.ConfigDir).Select(s => s.Version))}";
            }
            await File.WriteAllTextAsync(output + ".mcp.txt", result);
        }
        else if (mcp is not null && _terminals.Sessions.FirstOrDefault() is { } watched)
        {
            var watch = _services.GetRequiredService<McpWatchService>();
            for (int i = 0; i < 60 && !watched.McpChanged; i++)
            {
                await watch.CheckAsync();
                await Task.Delay(250);
            }
            string result = $"noticed={watched.McpChanged}";
            if (mcp == "reload") await _workspace.Main.ReloadMcpCommand.ExecuteAsync(null);
            else if (mcp == "restart") await _workspace.Main.RestartCommand.ExecuteAsync(watched);
            else if (mcp == "draft") result += $" ran={await watched.RunClaudeCommandAsync("/reload-plugins")}";
            var now = _terminals.Sessions[0];
            result += $" sameTab={ReferenceEquals(now, watched)} changed={now.McpChanged} tabs={_terminals.Sessions.Count}";
            await File.WriteAllTextAsync(output + ".mcp.txt", result);
            await Task.Delay(mcp == "restart" ? 6000 : 2000);
        }
        if (then is not null) await TypeAsync(then);

        async Task TypeAsync(string type)
        {
            if (_terminals.Sessions.Count == 0) return;
            // \p 로 나눈 토막마다 잠깐 쉬었다 보낸다(화면이 바뀌기를 기다려야 하는 입력). 토막 앞에 차례로: "+" 는 보낸 뒤 쉬지 않고,
            // "@2:" 는 둘째 탭에 보내고, "~" 는 사람이 치듯 한 글자씩 보낸다(움직이는 그림을 찍을 때 — ci\demo).
            foreach (string raw in type.Split("\\p"))
            {
                string step = raw;
                var session = _terminals.Sessions[0];
                bool noRest = step.StartsWith('+');
                if (noRest) step = step[1..];
                if (step.Length > 2 && step[0] == '@' && char.IsAsciiDigit(step[1]) && step[2] == ':')
                {
                    session = _terminals.Sessions.ElementAtOrDefault(step[1] - '1') ?? session;
                    step = step[3..];
                }
                bool typed = step.StartsWith('~');
                step = (typed ? step[1..] : step).Replace("\\r", "\r").Replace("\\e", "\u001b");
                if (typed)
                {
                    foreach (char c in step)
                    {
                        session.Connection.SendInput(c.ToString());
                        await Task.Delay(c == '\r' ? 300 : 50);
                    }
                }
                else session.Connection.SendInput(step);
                if (!noRest) await Task.Delay(1500);
            }
        }

        // --answer allow|deny: 화면 구석의 창에서 답한 것처럼(훅 → 요청 → 답 → claude 까지 진짜로 돈다). --runcommand: 답에 적힌 첫 명령 돌리기.
        if (answer is not null)
        {
            var approvals = _services.GetRequiredService<ApprovalService>();
            for (int i = 0; i < 100 && !approvals.Requests.Any(r => r.CanAnswer); i++) await Task.Delay(200);
            await File.WriteAllLinesAsync(output + ".approval.txt", approvals.Requests.Select(r => $"{r.Tool} | {r.Summary} | {r.Detail}"));
            if (approvals.Requests.FirstOrDefault() is { } request) approvals.Answer(request, allow: answer == "allow");
            await Task.Delay(4000);
        }
        if (runCommand && _terminals.Sessions.FirstOrDefault() is { } chat)
        {
            string? text = _workspace.Main.CommandsText;
            var blocks = chat.Status?.TranscriptPath is { } transcript ? CommandBlocks.FromTranscript(transcript) : [];
            var launch = _services.GetRequiredService<LaunchService>();
            foreach (var block in blocks)
            {
                _workspace.PlaceNextIn(() => _workspace.AddGroupBeside(_workspace.Find(chat)!, SplitSide.Bottom));
                bool reused = launch.RunCommand(chat, block) is not null;
                _workspace.ClearNextPlacement();
                await Task.Delay(5000);
                await File.AppendAllTextAsync(output + ".commands.txt", $"button={text} shell={block.Shell} reused={reused} text={block.Text.ReplaceLineEndings("⏎")}\n");
            }
        }

        // --tabstate "2:waiting;3:done": 그 탭이 답을 기다리거나 안 보는 사이 끝난 모습. 깜빡이는 순간은 <png>.flash.png, 그 뒤 칠해진 채 남은 모습이 본 그림이다.
        if (tabState is not null)
        {
            foreach (string item in tabState.Split(';'))
            {
                var session = _terminals.Sessions[int.Parse(item[..item.IndexOf(':')]) - 1];
                if (item.EndsWith("waiting", StringComparison.Ordinal)) session.ReportWaiting(new ProgramStatus(ProgramState.Blocked, ProgramStatus.Permission, null));
                else session.HasUnread = true;
            }
            await Task.Delay(400);
            CaptureWindow(window, output + ".flash.png");
            await Task.Delay(4500);
        }

        // --tabmenu: 첫 탭의 우클릭 메뉴를 열어 <png>.menu.png 로 찍는다.
        if (tabMenu && FindTab(window) is { ContextMenu: { } menu } tabHeader)
        {
            menu.PlacementTarget = tabHeader;
            menu.IsOpen = true;
            await Task.Delay(700);
            RenderToPng(menu, output + ".menu.png");
            menu.IsOpen = false;
        }

        // --compose "<글>": 입력기 없이 조합 중인 글자를 띄워 본다(입력기가 그 글자를 알려 온 것과 같은 길). 그려진 네모는 아래에서 남긴다.
        var composingView = compose is null ? null : FindDescendant<Controls.TerminalView>(window);
        if (composingView is not null)
        {
            composingView.SimulateComposition(compose!);
            await Task.Delay(900); // 커서를 읽고(백그라운드) 그릴 때까지
        }

        // 탭의 상태(일하는 중 · 확인 필요 · 무엇을 기다리는지)도 남긴다. 첫 줄은 탭 줄에 놓인 순서(끌어서 바꾼 순서를 확인할 때 본다).
        await File.WriteAllLinesAsync(output + ".state.txt", _terminals.Sessions.Select(s =>
            "order=" + string.Join(",", _workspace.Main.Root.Groups.SelectMany(g => g.Tabs).Select(t => t.Profile.Name))).Take(1).Concat(_terminals.Sessions.Select(s =>
            $"windows={_workspace.Windows.Count} open={Windows.OfType<TerminalWindow>().Count()} tabsInMain={_workspace.Main.Root.Groups.Sum(g => g.Tabs.Count)} " +
            $"awake={_terminals.IsKeepingAwake} " +
            $"{s.Profile.Name}: busy={s.IsBusy} attention={s.NeedsAttention} waiting={s.Program?.Kind ?? "-"} hooks={s.HasAttentionHooks} title={(s.ProgramTitle is { Length: > 0 } t ? $"U+{(int)t[0]:X4}" : "-")}")));

        // 화면의 글자도 <png>.screen.txt 로 남긴다(픽셀을 보지 않고도 무엇이 그려졌는지 확인할 수 있다).
        if (FindDescendant<System.Windows.Interop.HwndHost>(window) is { Handle: not 0 } host)
        {
            nint terminal = host.Handle;
            if (await Task.Run(() => TerminalScreenReader.VisibleText(terminal)) is { } text) await File.WriteAllTextAsync(output + ".screen.txt", text);
            // --find "<글>": 첫 탭에서 그 글을 찾는다(Ctrl+Shift+F 와 같은 길). 몇 곳인지와 가장 오래된 자리를 남긴다.
            if (Environment.GetCommandLineArgs() is var all && Array.IndexOf(all, "--find") is > 0 and var at0 && all.ElementAtOrDefault(at0 + 1) is { } word)
            {
                FindViewModel find = new(_terminals.Sessions[0]);
                await find.Loaded;
                find.SearchText = word;
                await File.AppendAllTextAsync(output + ".state.txt", $"find={find.Position} oldest={find.Places.LastOrDefault()?.Excerpt}{Environment.NewLine}");
            }
            // 커서 자리(조합 중인 글자를 그릴 곳)를 읽는 길도 확인한다 — 화면 픽셀: 왼쪽,위,너비,높이.
            // cell = 조합 글자를 그릴 때 쓰는 한 칸의 너비(커서가 넓은 글자 위에 있어도 한 칸이어야 한다).
            if (await Task.Run(() => TerminalScreenReader.CursorRect(terminal)) is { } cursor)
            {
                double cell = Controls.TerminalInputMethod.SingleCell(cursor, terminal, FindDescendant<Controls.TerminalView>(window)?.Columns ?? 0).Width;
                await File.AppendAllTextAsync(output + ".state.txt", FormattableString.Invariant($"cursor={cursor.X},{cursor.Y},{cursor.Width},{cursor.Height} cell={cell}") + Environment.NewLine);
            }
            // 조합 글자의 네모(화면 픽셀)와 그것이 몇 칸인지 — 한글 한 글자면 두 칸이어야 한다.
            if (composingView?.ShownComposition is { } shown && await Task.Run(() => TerminalScreenReader.CursorRect(terminal)) is { } at)
            {
                double cell = Controls.TerminalInputMethod.SingleCell(at, terminal, composingView.Columns).Width;
                await File.AppendAllTextAsync(output + ".state.txt", FormattableString.Invariant(
                    $"composing={shown.Box.X},{shown.Box.Y},{shown.Box.Width},{shown.Box.Height} cells={shown.Box.Width / cell} cursorCells={at.Width / cell}") + Environment.NewLine);
            }
        }

        // --fullscreen: 전체 화면으로 바꿔 화면을 그대로 뜬다 — 제목 표시줄이 내려온 모습은 <png>, 올라간 뒤는 <png>.hidden.png.
        if (Environment.GetCommandLineArgs().Contains("--fullscreen") && window is Controls.ThemedWindow full)
        {
            full.Topmost = true;
            full.ToggleFullScreen();
            await Task.Delay(1200);
            RenderFromScreen(full, output);
            await Task.Delay(2500);
            RenderFromScreen(full, output + ".hidden.png");
            full.ToggleFullScreen();
            await Task.Delay(500);
            RenderFromScreen(full, output + ".after.png");
            return;
        }

        CaptureWindow(window, output, composingView);
    }

    // 창을 통째로(터미널까지) 그려 달라고 해서 적는다. 조합 표시가 떠 있으면 제자리에 얹는다.
    private static void CaptureWindow(Window window, string output, Controls.TerminalView? composingView = null)
    {
        nint hwnd = new System.Windows.Interop.WindowInteropHelper(window).Handle;
        if (!Controls.NativeMethods.GetWindowRect(hwnd, out var rect)) return;
        int width = rect.Right - rect.Left, height = rect.Bottom - rect.Top;

        nint screen = Controls.NativeMethods.GetDC(0);
        nint memory = Controls.NativeMethods.CreateCompatibleDC(screen);
        nint bitmap = Controls.NativeMethods.CreateCompatibleBitmap(screen, width, height);
        nint previous = Controls.NativeMethods.SelectObject(memory, bitmap);
        try
        {
            Controls.NativeMethods.PrintWindow(hwnd, memory, Controls.NativeMethods.PwRenderFullContent);
            Controls.NativeMethods.SelectObject(memory, previous);
            BitmapSource source = System.Windows.Interop.Imaging.CreateBitmapSourceFromHBitmap(bitmap, 0, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            if (composingView?.ShownComposition is { } overlay)
            {
                // 조합 표시는 따로 뜬 창이라 위에서 찍히지 않는다 — 그 내용을 제자리(화면 픽셀 기준)에 얹어 한 장으로 만든다.
                var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(overlay.Content);
                RenderTargetBitmap content = new((int)Math.Ceiling(overlay.Content.ActualWidth * dpi.DpiScaleX), (int)Math.Ceiling(overlay.Content.ActualHeight * dpi.DpiScaleY),
                    dpi.PixelsPerInchX, dpi.PixelsPerInchY, System.Windows.Media.PixelFormats.Pbgra32);
                content.Render(overlay.Content);
                Point corner = overlay.Content.PointToScreen(default);
                System.Windows.Media.DrawingVisual merged = new();
                using (var drawing = merged.RenderOpen())
                {
                    drawing.DrawImage(source, new Rect(0, 0, width, height));
                    drawing.DrawImage(content, new Rect(corner.X - rect.Left, corner.Y - rect.Top, content.PixelWidth, content.PixelHeight));
                }
                RenderTargetBitmap all = new(width, height, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                all.Render(merged);
                source = all;
            }
            PngBitmapEncoder encoder = new();
            encoder.Frames.Add(BitmapFrame.Create(source));
            using var fs = File.Create(output);
            encoder.Save(fs);
        }
        finally
        {
            Controls.NativeMethods.DeleteObject(bitmap);
            Controls.NativeMethods.DeleteDC(memory);
            Controls.NativeMethods.ReleaseDC(0, screen);
        }
    }

    /// <summary>
    /// <c>--clickpath "글1;글2"</c>: 화면에서 그 글자가 있는 자리를 찾아, 마우스를 올리고(손 모양이 되는지) · 누르고(무엇을 열려 하는지) ·
    /// 우클릭한다(메뉴). 진짜 마우스는 움직이지 않고 터미널의 창에 마우스 메시지를 보낸다 — 화면이 받는 길은 같다. 실제로 열지는 않고
    /// 무엇을 열려 했는지만 <c>&lt;png&gt;.paths.txt</c> 에 적는다. 마지막 우클릭 메뉴는 <c>&lt;png&gt;.pathmenu.png</c>.
    /// </summary>
    private async Task ClickPathsAsync(Window window, string output, string clickPath)
    {
        if (FindDescendant<System.Windows.Interop.HwndHost>(window) is not { Handle: not 0 } host) return;
        nint hwnd = host.Handle;
        List<string> log = [];
        TerminalPaths.Intercept = (path, reveal) => log.Add($"   {(reveal ? "reveal" : "open")} {path.FullPath}{(path.IsDirectory ? " (folder)" : "")}");
        foreach (string text in clickPath.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            // 화면에서 그 글자의 자리(화면 픽셀)를 찾는다 — 화면을 읽는 일은 백그라운드에서.
            Rect? found = await Task.Run(() => TerminalScreenReader.Find(hwnd, text));
            if (found is not { } at) { log.Add($"{text}: not on screen"); continue; }

            Controls.NativeMethods.NativePoint point = new() { X = (int)(at.X + Math.Min(at.Width, 12) / 2), Y = (int)(at.Y + at.Height / 2) };
            Controls.NativeMethods.ScreenToClient(hwnd, ref point);
            nint where = (point.Y << 16) | (point.X & 0xFFFF);

            Controls.NativeMethods.PostMessage(hwnd, Controls.NativeMethods.WmMouseMove, 0, where);
            await Task.Delay(500);
            bool hand = Controls.NativeMethods.SendMessage(hwnd, Controls.NativeMethods.WmSetCursor, hwnd, Controls.NativeMethods.HtClient | (Controls.NativeMethods.WmMouseMove << 16)) == 1;
            log.Add($"{text}: hand cursor={hand}");

            Controls.NativeMethods.PostMessage(hwnd, Controls.NativeMethods.WmLButtonDown, 1, where);
            Controls.NativeMethods.PostMessage(hwnd, Controls.NativeMethods.WmLButtonUp, 0, where);
            await Task.Delay((int)Controls.NativeMethods.GetDoubleClickTime() + 500);

            if (!hand) continue; // 누를 수 있는 것이 아닌 자리의 우클릭은 붙여넣기다 — 클립보드의 글을 시험 탭에 넣지 않는다
            Controls.NativeMethods.PostMessage(hwnd, Controls.NativeMethods.WmRButtonDown, 2, where);
            await Task.Delay(700);
            if (FindDescendant<Controls.TerminalView>(window)?.PathMenu is { IsOpen: true } menu)
            {
                log.Add("   menu: " + string.Join(" | ", menu.Items.OfType<MenuItem>().Select(item => item.Header)));
                RenderToPng(menu, output + ".pathmenu.png");
                menu.IsOpen = false;
            }
            else log.Add("   menu: none (pasted instead)");
        }
        TerminalPaths.Intercept = null;
        await File.WriteAllLinesAsync(output + ".paths.txt", log);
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

    private static UpdateInfo SampleUpdate() => new(new Version(9, 9, 0), "v9.9.0", 58_419_555,
        "- feat: 최신 Claude Code(2.1.348) 대응 + 대화 기록 보관 기간 설정 (7e31edc)\n- feat: 곧 지워질 대화 표시 + 백업에서 되살리기 (4402bcd)\n- docs: 문서 갱신 (b4eb05e)\n- fix: 업데이트가 열어 둔 claude 창을 모두 끄던 문제 (f73756d)\n\n**Full Changelog**: https://github.com", new Dictionary<string, string>());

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

    private static FrameworkElement? FindTab(DependencyObject root)
    {
        if (root is FrameworkElement { DataContext: TerminalSession, ContextMenu: not null } found) return found;
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            if (FindTab(System.Windows.Media.VisualTreeHelper.GetChild(root, i)) is { } inner) return inner;
        }
        return null;
    }

    /// <summary>창이 다른 배율의 모니터로 옮겨진 것처럼 알린다(모니터의 배율을 바꾸지 않고 125%·150% 화면을 찍으려고).</summary>
    private static void SimulateDpi(Window window, int dpi)
    {
        nint hwnd = new System.Windows.Interop.WindowInteropHelper(window).Handle;
        double scale = dpi / System.Windows.Media.VisualTreeHelper.GetDpi(window).PixelsPerInchX;
        if (scale == 1 || !Controls.NativeMethods.GetWindowRect(hwnd, out var rect)) return;
        rect.Right = rect.Left + (int)((rect.Right - rect.Left) * scale);
        rect.Bottom = rect.Top + (int)((rect.Bottom - rect.Top) * scale);
        nint suggested = System.Runtime.InteropServices.Marshal.AllocHGlobal(System.Runtime.InteropServices.Marshal.SizeOf(rect));
        try
        {
            System.Runtime.InteropServices.Marshal.StructureToPtr(rect, suggested, fDeleteOld: false);
            Controls.NativeMethods.SendMessage(hwnd, Controls.NativeMethods.WmDpiChanged, dpi | (dpi << 16), suggested);
        }
        finally { System.Runtime.InteropServices.Marshal.FreeHGlobal(suggested); }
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
        { LastUsage: { HasSessionWindow: false } u } => $"   · {UsageFormatter.InlineWithAge(u)}",
        { LastUsage: { } u } => $"   · {L["TraySessionPrefix"]}{UsageFormatter.InlineWithAge(u)}",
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
        // 계정 정보(.claude.json)가 바뀌면 목록을 다시 그린다. 다시 로그인의 임시 폴더는 자격증명이 나중에 적힐 수 있어 그것도 본다.
        string name = Path.GetFileName(e.FullPath);
        bool staged = string.Equals(name, ".credentials.json", StringComparison.OrdinalIgnoreCase)
                      && Path.GetDirectoryName(e.FullPath)?.EndsWith(".relogin", StringComparison.OrdinalIgnoreCase) == true;
        if (!staged && !string.Equals(name, ".claude.json", StringComparison.OrdinalIgnoreCase)) return;
        // 워처 스레드 → UI 스레드로 옮겨 디바운스(연속 쓰기 합치기)
        Dispatcher.BeginInvoke(() =>
        {
            _reloadDebounce!.Stop();
            _reloadDebounce.Start();
        });
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_layoutSave is { IsEnabled: true }) SaveTerminalLayout(); // 아직 적지 못한 배치
        _watcher?.Dispose();
        _relay?.Dispose();
        SystemEvents.TimeChanged -= OnTimeChanged;
        _tray?.Dispose();
        if (_mainVm is not null) _services.GetRequiredService<UsageService>().FinishRefreshes(TimeSpan.FromSeconds(8));
        _store?.FlushSave();
        _instance?.Dispose();
        (_services as IDisposable)?.Dispose();
        base.OnExit(e);
    }
}
