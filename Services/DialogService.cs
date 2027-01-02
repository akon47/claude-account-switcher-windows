using System.Windows;
using System.Windows.Interop;
using ClaudeAccountSwitcher.Controls;
using ClaudeAccountSwitcher.Localization;
using ClaudeAccountSwitcher.Models;
using ClaudeAccountSwitcher.ViewModels;
using ClaudeAccountSwitcher.Views;
using Microsoft.Extensions.DependencyInjection;

namespace ClaudeAccountSwitcher.Services;

/// <summary>
/// 테마 다이얼로그 구현. 활성 창을 owner 로 잡아 중앙 정렬한다(관리 창이 트레이로 숨어 있으면 화면 중앙).
/// 창 VM 은 DI 컨테이너에서 꺼내므로(SettingsViewModel / SessionBrowserViewModel) 서비스 간 순환 참조가 생기지 않는다.
/// </summary>
public sealed class DialogService(IServiceProvider services) : IDialogService
{
    public string? ShowInput(string title, string message, string defaultValue = "", string hint = "")
    {
        InputDialogViewModel vm = new() { Title = title, Message = message, Input = defaultValue, Hint = hint };
        return Show(new InputDialog { DataContext = vm }) ? vm.Input.Trim() : null;
    }

    public bool Confirm(string title, string message, string? okText = null, string? cancelText = null, bool danger = false) =>
        Show(new MessageDialog
        {
            DataContext = new MessageDialogViewModel
            {
                Title = title, Message = message, Kind = MessageDialogKind.Question,
                OkTextOverride = okText, CancelTextOverride = cancelText, IsDanger = danger,
            },
        });

    public DialogChoice Choose(string title, string message, string okText, string? otherText)
    {
        MessageDialogViewModel vm = new() { Title = title, Message = message, Kind = MessageDialogKind.Question, OkTextOverride = okText, OtherText = otherText };
        return !Show(new MessageDialog { DataContext = vm }) ? DialogChoice.Cancel : vm.OtherChosen ? DialogChoice.Other : DialogChoice.Ok;
    }

    public void ShowInfo(string title, string message) => ShowMessage(title, message, MessageDialogKind.Info);

    public void ShowError(string message) => ShowMessage(LocalizationManager.Instance["DlgError"], message, MessageDialogKind.Error);

    public SkipPermissionsResult? AskSkipPermissions(string profileName)
    {
        SkipPermissionsDialogViewModel vm = new() { ProfileName = profileName };
        return Show(new SkipPermissionsDialog { DataContext = vm }) ? new SkipPermissionsResult(vm.SkipChosen, vm.DontAskAgain) : null;
    }

    public void ShowSettings()
    {
        // 트레이 메뉴는 설정 창이 열려 있어도 눌린다 — 한 벌 더 띄우지 않고 있던 창을 앞으로.
        if (Application.Current?.Windows.OfType<SettingsWindow>().FirstOrDefault() is { } existing) BringToFront(existing);
        else Show(new SettingsWindow { DataContext = services.GetRequiredService<SettingsViewModel>() });
    }

    public void ShowUpdate()
    {
        if (Application.Current?.Windows.OfType<UpdateWindow>().FirstOrDefault() is { } existing)
        {
            BringToFront(existing);
            return;
        }

        // 받는 동안에도 관리 창을 쓸 수 있게 모달로 띄우지 않는다. 설정 창(모달)에서 열면 그 위에 띄워야 누를 수 있다.
        UpdateWindow window = new(services.GetRequiredService<UpdateWindowViewModel>());
        if (Application.Current?.Windows.OfType<SettingsWindow>().FirstOrDefault(w => w.IsVisible) is { } settings)
        {
            window.Owner = settings;
            window.ShowDialog();
            return;
        }
        SetProgressOwner(window);
        window.Show();
        window.Activate();
    }

    public KeepAliveSettingsResult? ShowKeepAliveSettings(Profile profile)
    {
        KeepAliveDialogViewModel vm = new() { ProfileName = profile.Name };
        vm.LoadFrom(profile.KeepSessionAlive, profile.KeepAliveSchedule);
        return Show(new KeepAliveDialog { DataContext = vm }) ? new KeepAliveSettingsResult(vm.Result.Enabled, vm.Result.Schedule) : null;
    }

    public ApiKeyAccountResult? ShowApiKeyAccount(Profile? existing = null)
    {
        ApiKeyDialogViewModel vm = new();
        if (existing is not null) vm.LoadFrom(existing, ApiKeyAccount.Read(existing.ConfigDir));
        return Show(new ApiKeyDialog { DataContext = vm }) ? vm.Result : null;
    }

    public void ShowSessionBrowser() =>
        Show(new SessionBrowserWindow { DataContext = services.GetRequiredService<SessionBrowserViewModel>() });

    public void ShowUsageHistory(Profile? profile = null)
    {
        var vm = services.GetRequiredService<UsageHistoryViewModel>();
        if (profile is not null) vm.Select(profile);
        Show(new UsageHistoryWindow { DataContext = vm });
    }

    public void ShowFind(Terminal.TerminalSession session) => Show(new FindWindow { DataContext = new FindViewModel(session) });

    public void ShowShortcuts() => Show(new ShortcutsWindow { DataContext = new ShortcutsViewModel() });

    public string? ShowSaveFile(string title, string filter, string defaultFileName)
    {
        Microsoft.Win32.SaveFileDialog dlg = new()
        {
            Title = title,
            Filter = filter,
            FileName = defaultFileName,
            AddExtension = true,
            OverwritePrompt = true,
        };
        return Pick(dlg) ? dlg.FileName : null;
    }

    public string? ShowOpenFile(string title, string filter)
    {
        Microsoft.Win32.OpenFileDialog dlg = new() { Title = title, Filter = filter, CheckFileExists = true };
        return Pick(dlg) ? dlg.FileName : null;
    }

    public string? PickFolder(string title, string? initialDir)
    {
        Microsoft.Win32.OpenFolderDialog dlg = new() { Title = title };
        if (!string.IsNullOrEmpty(initialDir) && FolderProbe.MayExist(initialDir)) dlg.InitialDirectory = initialDir;
        return Pick(dlg) ? dlg.FolderName : null;
    }

    private static int _picking;

    /// <summary>파일·폴더 고르기 창이 떠 있는지. 이 창들은 WPF 의 창 목록에 없어서, 보지 않으면 고르는 도중에 "아무도 쓰지 않는다"로 보인다.</summary>
    public static bool IsPicking => _picking > 0;

    private static bool Pick(Microsoft.Win32.CommonDialog dialog)
    {
        _picking++;
        try { return dialog.ShowDialog() == true; }
        finally { _picking--; }
    }

    public Task<bool> RunWithProgress(string title, string status, Func<IProgress<double>, CancellationToken, Task> work) =>
        Run(title, new() { Status = status }, (vm, ct) => work(new Progress<double>(p => vm.Progress = p), ct));

    public Task<bool> RunWithReport(string title, string status, Func<IProgress<ProgressReport>, CancellationToken, Task> work, bool canCancel = true) =>
        Run(title, new() { Status = status, IsIndeterminate = true, CanCancel = canCancel }, (vm, ct) => work(new Progress<ProgressReport>(vm.Apply), ct));

    /// <summary>
    /// 진행률 창을 띄우고 작업을 돌린다. 진행 보고는 UI 스레드에서 만든 Progress 로 넘기므로 작업이 백그라운드에서 보내도 안전하다.
    /// </summary>
    private static async Task<bool> Run(string title, ProgressDialogViewModel vm, Func<ProgressDialogViewModel, CancellationToken, Task> work)
    {
        using CancellationTokenSource cts = new();
        ProgressDialog dlg = new() { DataContext = vm, Title = title };
        SetProgressOwner(dlg);
        vm.CancelRequested += cts.Cancel;
        dlg.Show();

        try
        {
            await work(vm, cts.Token);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        finally
        {
            vm.CancelRequested -= cts.Cancel;
            vm.CanCancel = true; // 끝났으니 닫기를 막지 않는다(닫기 동작이 Cancel 을 부르지만 구독을 끊어 두어 무해)
            if (dlg.IsVisible) CloseWhenFree(dlg); // 사용자가 X 로 이미 닫았으면 중복 닫기 방지
        }
    }

    private static bool ShowMessage(string title, string message, MessageDialogKind kind) =>
        Show(new MessageDialog { DataContext = new MessageDialogViewModel { Title = title, Message = message, Kind = kind } });

    /// <summary>owner 를 잡고 모달로 띄운다. 확인/예로 닫혔으면 true.</summary>
    private static bool Show(Window dlg)
    {
        SetOwner(dlg);
        // 긴 글은 창 안에서 굴린다 — 화면보다 커지면 버튼에 닿을 수 없다.
        if (dlg is MessageDialog) dlg.MaxHeight = (dlg.Owner is { } owner ? FloatingWindow.WorkAreaOf(owner) : null)?.Height ?? SystemParameters.WorkArea.Height;
        return dlg.ShowDialog() == true;
    }

    /// <summary>
    /// 창을 닫는다. 그 창 위에 다이얼로그가 떠 있으면 숨기기만 했다가 다이얼로그가 끝난 뒤에 닫는다 — 주인 창이 닫히면 딸린 다이얼로그도
    /// 함께 사라져, 사용자가 답하지도 않은 물음이 "취소"가 된다(그 안에 치던 글도 잃는다).
    /// </summary>
    public static void CloseWhenFree(Window window)
    {
        nint hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == 0 || NativeMethods.IsWindowEnabled(hwnd)) // 다이얼로그(폴더 선택 창 포함)가 떠 있는 동안 주인 창은 꺼져 있다
        {
            window.Close();
            return;
        }
        window.Hide();
        HwndSource.FromHwnd(hwnd)?.AddHook((nint _, int message, nint wParam, nint _, ref bool _) =>
        {
            if (message == NativeMethods.WmEnable && wParam != 0) window.Dispatcher.BeginInvoke(() => CloseWhenFree(window));
            return 0;
        });
    }

    /// <summary>
    /// 진행률 창은 모달이 아니라서 owner 가 닫히면 함께 닫히고(= 작업 취소) 만다. 설정 창 같은 다이얼로그에서 시작한 설치를
    /// 그 다이얼로그를 닫았다고 조용히 취소하지 않도록, 보이는 관리 창에만 붙이고 아니면 화면 가운데에 따로 띄운다.
    /// </summary>
    private static void SetProgressOwner(Window dlg)
    {
        if (VisibleMainWindow() is { } main) dlg.Owner = main;
        else dlg.WindowStartupLocation = WindowStartupLocation.CenterScreen;
    }

    // 최소화한 창은 치지 않는다 — 거기 붙인 창은 함께 숨어 보이지 않는다.
    private static MainWindow? VisibleMainWindow() =>
        Application.Current?.Windows.OfType<MainWindow>().FirstOrDefault(w => w.IsVisible && w.WindowState != WindowState.Minimized);

    // 최소화한 창은 Activate 로 앞에 오지 않는다. 붙어 있는 창이 최소화돼 함께 숨었으면 그 창부터 되돌린다.
    private static void BringToFront(Window window)
    {
        if (window.Owner is { WindowState: WindowState.Minimized } owner) SystemCommands.RestoreWindow(owner);
        if (window.WindowState == WindowState.Minimized) SystemCommands.RestoreWindow(window);
        window.Activate();
    }

    private static void SetOwner(Window dlg)
    {
        var active = Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive && w != dlg);
        // Application.MainWindow 는 처음 만든 창(작은 창 · 대화 창)일 수 있어 쓰지 않는다
        var owner = new[] { active, active?.Owner, VisibleMainWindow() }.FirstOrDefault(CanOwn);
        if (owner is not null && owner != dlg) dlg.Owner = owner;
        else dlg.WindowStartupLocation = WindowStartupLocation.CenterScreen;

        // 일이 끝나면 스스로 닫히거나 숨는 창은 주인으로 삼지 않는다 — 그때 다이얼로그까지 함께 닫힌다.
        static bool CanOwn(Window? w) => w is { IsVisible: true, WindowState: not WindowState.Minimized } and not (ProgressDialog or ApprovalWindow or StatusPillWindow);
    }
}
