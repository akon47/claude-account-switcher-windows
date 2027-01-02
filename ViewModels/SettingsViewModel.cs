using System.Diagnostics;
using System.IO;
using ClaudeAccountSwitcher.Localization;
using ClaudeAccountSwitcher.Models;
using ClaudeAccountSwitcher.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ClaudeAccountSwitcher.ViewModels;

/// <summary>설정 창 VM. 언어·실행 셸·권한·일반·업데이트·정보. 변경 즉시 저장한다.</summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    private const string RepoUrl = "https://github.com/akon47/claude-account-switcher-windows";

    private readonly ProfileStore _store;
    private readonly UpdateCoordinator _updates;
    private readonly IDialogService _dialogs;
    private readonly LaunchService _launch;

    private static LocalizationManager L => LocalizationManager.Instance;

    /// <summary>셸 선택지(값 + 보이는 이름 — 열거형 이름 "Cmd" 대신 "명령 프롬프트 (cmd)").</summary>
    public sealed record ShellOption(ShellKind Kind, string Display);

    [ObservableProperty] private ShellOption[] _shells = ShellOptions();

    private static ShellOption[] ShellOptions() =>
    [
        new(ShellKind.PowerShell, "PowerShell"),
        new(ShellKind.Cmd, L["SetShellCmd"]),
    ];

    [ObservableProperty] private ShellOption _selectedShell;

    /// <summary>설정 창에 표시할 언어 선택지.</summary>
    public sealed record LanguageOption(string Culture, string Display);

    public LanguageOption[] Languages { get; }

    [ObservableProperty] private LanguageOption _selectedLanguage;

    /// <summary>대화 기록 보관 기간 선택지(null = Claude 기본값).</summary>
    public sealed record RetentionOption(int? Days, string Display);

    [ObservableProperty] private RetentionOption[] _retentionOptions = [];

    [ObservableProperty] private RetentionOption? _selectedRetention;

    /// <summary>"모든 계정의 대화 118개 · 1.3 GB" — 지금 보관 중인 양(백그라운드로 계산, 계산 전엔 빈 문자열).</summary>
    [ObservableProperty] private string _historyUsageText = "";

    /// <summary>보관 기간을 바꾼 결과 한 줄("모든 계정에 적용했어요"). 비어 있으면 화면에 나오지 않는다.</summary>
    [ObservableProperty] private string _retentionStatus = "";

    private readonly Services.Terminal.TerminalService _terminals;
    private readonly ApprovalService _approvals;

    public SettingsViewModel(ProfileStore store, UpdateCoordinator updates, IDialogService dialogs, ClaudeCliService cli, LaunchService launch,
        Services.Terminal.TerminalService terminals, ApprovalService approvals)
    {
        _store = store;
        _approvals = approvals;
        _terminals = terminals;
        _launch = launch;
        _updates = updates;
        _dialogs = dialogs;
        Cli = cli;
        _selectedShell = Shells.FirstOrDefault(o => o.Kind == _store.Data.Shell) ?? Shells[0];
        _ = LoadTerminalFontsAsync();
        cli.Refresh();

        Languages = LocalizationManager.Available.Select(a => new LanguageOption(a.Culture, a.Display)).ToArray();
        _selectedLanguage = Languages.FirstOrDefault(l => l.Culture == L.Culture) ?? Languages[0];

        BuildRetentionOptions();
        LoadFolderRows();
        _ = MeasureHistoryAsync();
    }

    /// <summary>보관 기간 선택지를 현재 언어로 만든다(언어를 바꾸면 다시).</summary>
    private void BuildRetentionOptions()
    {
        _suppressRetention = true;
        // 선택지에 없는 값(profiles.json 을 직접 고친 경우)도 목록에 넣는다 — 목록에 없는 값은 칸이 비어 보인다.
        int? current = _store.Data.SessionRetentionDays;
        RetentionOptions = SessionRetention.Choices.Union([current]).Select(d => new RetentionOption(d, RetentionLabel(d))).ToArray();
        SelectedRetention = RetentionOptions.First(o => o.Days == current);
        _suppressRetention = false;
    }

    private bool _suppressRetention;

    private static string RetentionLabel(int? days) => days switch
    {
        null => L.Tr("RetentionDefault", SessionRetention.ClaudeDefaultDays),
        SessionRetention.KeepDays => L["RetentionKeep"],
        365 => L["RetentionYear"],
        { } d => L.Tr("RetentionDays", d),
    };

    partial void OnSelectedRetentionChanged(RetentionOption? value)
    {
        if (_suppressRetention || value is null || value.Days == _store.Data.SessionRetentionDays) return;
        SessionRetention.Change(_store.Data, value.Days);
        _store.Save();
        _ = ApplyRetentionAsync();
    }

    private int _retentionRuns;

    /// <summary>고른 보관 기간을 모든 설정 폴더에 맞추고 결과를 한 줄로 알린다. 맞추지 못한 계정이 있으면 그 이름을 말한다.</summary>
    private async Task ApplyRetentionAsync()
    {
        int run = ++_retentionRuns;
        var profiles = _store.Data.Profiles.ToList();
        RetentionStatus = L["SetApplying"];
        var failed = await Task.Run(() => SessionRetention.Apply(profiles, _store.Data));
        if (run != _retentionRuns) return; // 그 사이에 다시 바꿨다
        _store.Save(); // 옛 값을 걷어 낸 폴더 기록
        RetentionStatus = failed.Count > 0
            ? L.Tr("RetentionFailed", string.Join(", ", failed.Select(dir => profiles.Find(p => p.ConfigDir == dir)?.Name ?? @"~\.claude")))
            : L[_store.Data.SessionRetentionDays is null ? "RetentionAppliedDefault" : "RetentionApplied"];
    }

    // ---------------- 모든 계정에 같은 설정 · 폴더별 계정 ----------------

    /// <summary>~/.claude 의 지침·스킬·에이전트·MCP 를 모든 계정에서 쓸지(<see cref="SharedConfig"/>).</summary>
    public bool ShareConfig
    {
        get => _store.Data.ShareConfig == true;
        set => _ = ApplyShareAsync(value);
    }

    /// <summary>바꾼 결과 한 줄. 비어 있으면 화면에 나오지 않는다.</summary>
    [ObservableProperty] private string _shareStatus = "";

    private async Task ApplyShareAsync(bool value)
    {
        ShareStatus = L["SetApplying"];
        var missed = await _launch.SetShareConfigAsync(value);
        ShareStatus = missed.Count > 0
            ? L.Tr("SharePartial", string.Join(", ", missed.Select(p => p.Name)))
            : L[value ? "RetentionApplied" : "SetShareRemoved"];
        OnPropertyChanged(nameof(ShareConfig));
    }

    /// <summary>폴더별 계정 한 줄. 계정을 바꾸면 바로 저장한다.</summary>
    public sealed partial class FolderAccountRow(ProfileStore store, FolderAccount rule) : ObservableObject
    {
        public FolderAccount Rule { get; } = rule;
        public string Folder { get; } = rule.Path;
        public IReadOnlyList<Profile> Accounts => store.Data.Profiles;

        public Profile? Account
        {
            get => store.Data.Profiles.FirstOrDefault(p => p.Id == Rule.ProfileId);
            set
            {
                if (value is null) return;
                Rule.ProfileId = value.Id;
                store.Save();
                OnPropertyChanged();
            }
        }
    }

    public System.Collections.ObjectModel.ObservableCollection<FolderAccountRow> FolderRows { get; } = [];

    // 지워진 계정의 것은 보이지 않되 남겨 둔다(삭제를 되돌리면 다시 쓰인다).
    private void LoadFolderRows()
    {
        FolderRows.Clear();
        foreach (var rule in _store.Data.FolderAccounts.Where(r => _store.Data.Profiles.Any(p => p.Id == r.ProfileId)))
            FolderRows.Add(new FolderAccountRow(_store, rule));
    }

    /// <summary>폴더를 골라 더한다. 계정은 일단 기본 계정으로 두고 줄에서 바꾸게 한다.</summary>
    [RelayCommand]
    private async Task AddFolderAccount()
    {
        if ((_store.Active ?? _store.Data.Profiles.FirstOrDefault()) is not { } account) return;
        string? start = _store.Data.LastWorkingDir is { } last && await FolderProbe.ExistsAsync(last) ? last : null;
        if (_dialogs.PickFolder(L["SetFoldersPick"], start) is not { } folder) return;
        // 지운 계정에 정해 둔 폴더는 목록에 보이지 않는다 — 다시 더하면 지금 있는 계정으로 바꿔 보이게 한다.
        if (FolderAccounts.Exact(_store.Data, folder) is not { } rule || _store.Data.Profiles.All(p => p.Id != rule.ProfileId)) FolderAccounts.Set(_store.Data, folder, account.Id);
        _store.Save();
        LoadFolderRows();
    }

    [RelayCommand]
    private void RemoveFolderAccount(FolderAccountRow row)
    {
        _store.Data.FolderAccounts.Remove(row.Rule);
        _store.Save();
        FolderRows.Remove(row);
    }

    /// <summary>기본 계정의 한도가 바닥나면 가장 여유 있는 계정을 기본 계정으로 바꿀지.</summary>
    public bool AutoSwitchDefault
    {
        get => _store.Data.AutoSwitchDefault;
        set { _store.Data.AutoSwitchDefault = value; _store.Save(); OnPropertyChanged(); }
    }

    public bool LowUsageAlerts
    {
        get => _store.Data.LowUsageAlerts;
        set { _store.Data.LowUsageAlerts = value; _store.Save(); OnPropertyChanged(); }
    }

    public bool ApproveFromPopup
    {
        get => _store.Data.ApproveFromPopup;
        set { _store.Data.ApproveFromPopup = value; _store.Save(); _approvals.Enabled = value; OnPropertyChanged(); }
    }

    /// <summary>모든 계정의 대화 기록 양을 백그라운드에서 센다.</summary>
    private async Task MeasureHistoryAsync()
    {
        var profiles = _store.Data.Profiles.ToList();
        try
        {
            var (sessions, bytes) = await Task.Run(() => SessionRetention.Measure(profiles));
            HistoryUsageText = L.Tr("RetentionUsage", sessions, SizeFormatter.Format(bytes));
        }
        catch { HistoryUsageText = ""; }
    }

    /// <summary>Claude Code(CLI) 설치 상태(설정 카드: 버전·위치·설치/폴더 열기·Git 안내).</summary>
    public ClaudeCliService Cli { get; }

    /// <summary>claude 를 설치한다(없을 때). 진행 중엔 버튼이 잠긴다.</summary>
    [RelayCommand]
    private Task InstallCli() => Cli.InstallAsync();

    /// <summary>새 버전이 있는지 확인하고 있으면 업데이트한다(결과를 항상 알려 준다). 진행 중엔 버튼이 잠긴다.</summary>
    [RelayCommand]
    private Task UpdateCli() => Cli.UpdateAsync();

    [RelayCommand]
    private void OpenCliFolder() => Cli.OpenFolder();

    /// <summary>Git for Windows 설치를 돕는다(winget 창 또는 내려받기 페이지).</summary>
    [RelayCommand]
    private void InstallGit() => Cli.InstallGit();

    /// <summary>
    /// 새 창을 관리자 권한으로 띄울지. 앱 자신은 일반 권한이라 켜면 실행할 때마다 UAC 창이 뜬다.
    /// 로그인 실행(새 계정 추가/다시 로그인)은 브라우저 인증 때문에 승격하지 않는다.
    /// </summary>
    public bool RunAsAdmin
    {
        get => _store.Data.RunAsAdmin;
        set { _store.Data.RunAsAdmin = value; _store.Save(); OnPropertyChanged(); OnPropertyChanged(nameof(OpensInWindowAnyway)); }
    }

    /// <summary>
    /// claude 를 따로 뜨는 셸 창 대신 앱의 대화 창 탭으로 열지(<see cref="LaunchService.SetOpensTabs"/>).
    /// </summary>
    public bool OpenInApp
    {
        get => _store.Data.OpenInApp == true;
        set
        {
            _launch.SetOpensTabs(value);
            OnPropertyChanged();
            OnPropertyChanged(nameof(OpensInWindowAnyway));
            OnPropertyChanged(nameof(CanSetTabs));
        }
    }

    /// <summary>탭에 관한 설정을 바꿀 수 있는지. 탭으로 열기를 껐어도 이미 열린 탭에는 그 설정들이 그대로 듣는다.</summary>
    public bool CanSetTabs => OpenInApp || _terminals.Sessions.Count > 0;

    /// <summary>앱 안 탭에서 Claude 가 일을 마치거나 확인을 기다릴 때 알릴지.</summary>
    /// <summary>터미널 글꼴 선택지(Name 이 null 이면 자동).</summary>
    public sealed record FontOption(string? Name, string Display);

    /// <summary>자동 + 이 PC 의 고정폭 글꼴들. 글꼴을 훑는 데 시간이 걸려 창이 뜬 뒤 백그라운드에서 채운다.</summary>
    [ObservableProperty] private FontOption[] _terminalFonts = [];

    [ObservableProperty] private FontOption? _selectedTerminalFont;

    private bool _loadingFonts;

    private async Task LoadTerminalFontsAsync()
    {
        ListFonts([]);
        ListFonts(await Task.Run(Services.Terminal.TerminalAppearance.MonospaceFonts));
    }

    private void ListFonts(IEnumerable<string> names)
    {
        FontOption auto = new(null, L.Tr("SetTermFontAuto", Services.Terminal.TerminalAppearance.DefaultFontFamily));
        _loadingFonts = true;
        TerminalFonts = [auto, .. names.Select(name => new FontOption(name, name))];
        SelectedTerminalFont = TerminalFonts.FirstOrDefault(f => string.Equals(f.Name, _store.Data.TerminalFontFamily, StringComparison.OrdinalIgnoreCase)) ?? auto;
        _loadingFonts = false;
    }

    partial void OnSelectedTerminalFontChanged(FontOption? value)
    {
        if (_loadingFonts || value is null) return;
        _store.Data.TerminalFontFamily = value.Name;
        _store.Save();
        Services.Terminal.TerminalAppearance.FontFamily = value.Name; // 열려 있는 탭이 바로 따라온다
    }

    public IReadOnlyList<int> TerminalFontSizes { get; } =
        [.. Enumerable.Range(Services.Terminal.TerminalAppearance.MinFontSize, Services.Terminal.TerminalAppearance.MaxFontSize - Services.Terminal.TerminalAppearance.MinFontSize + 1)];

    /// <summary>탭의 글자 크기. 열려 있는 탭이 바로 따라오고, 값은 앱이 적는다(Ctrl + 휠과 같은 길).</summary>
    public int TerminalFontSize
    {
        get => Services.Terminal.TerminalAppearance.FontSize;
        set => Services.Terminal.TerminalAppearance.FontSize = (short)value;
    }

    public bool KeepAwakeWhileWorking
    {
        get => _store.Data.KeepAwakeWhileWorking;
        set
        {
            _store.Data.KeepAwakeWhileWorking = value;
            _store.Save();
            _terminals.KeepAwakeWhileWorking = value;
            OnPropertyChanged();
        }
    }

    // 테마: 세 칸 세그먼트(시스템 설정 · 밝게 · 어둡게). 고르면 열려 있는 창까지 그 자리에서 바뀐다.
    public bool ThemeSystem { get => _store.Data.Theme == Theming.AppTheme.System; set { if (value) SetTheme(Theming.AppTheme.System); } }

    public bool ThemeLight { get => _store.Data.Theme == Theming.AppTheme.Light; set { if (value) SetTheme(Theming.AppTheme.Light); } }

    public bool ThemeDark { get => _store.Data.Theme == Theming.AppTheme.Dark; set { if (value) SetTheme(Theming.AppTheme.Dark); } }

    private void SetTheme(Theming.AppTheme theme)
    {
        if (_store.Data.Theme == theme) return;
        _store.Data.Theme = theme;
        _store.Save();
        Theming.ThemeManager.Apply(theme);
        OnPropertyChanged(nameof(ThemeSystem));
        OnPropertyChanged(nameof(ThemeLight));
        OnPropertyChanged(nameof(ThemeDark));
    }

    // 창 배경: 세 칸 세그먼트(기본 · 은은하게 · 유리). Windows 11 22H2 이상에서만 보인다.
    public bool GlassSupported => Theming.ThemeManager.SupportsGlass;

    public bool GlassNone { get => _store.Data.WindowGlass == Theming.WindowGlass.None; set { if (value) SetGlass(Theming.WindowGlass.None); } }

    public bool GlassMica { get => _store.Data.WindowGlass == Theming.WindowGlass.Mica; set { if (value) SetGlass(Theming.WindowGlass.Mica); } }

    public bool GlassAcrylic { get => _store.Data.WindowGlass == Theming.WindowGlass.Acrylic; set { if (value) SetGlass(Theming.WindowGlass.Acrylic); } }

    private void SetGlass(Theming.WindowGlass glass)
    {
        if (_store.Data.WindowGlass == glass) return;
        _store.Data.WindowGlass = glass;
        _store.Save();
        Theming.ThemeManager.Glass = glass;
        OnPropertyChanged(nameof(GlassNone));
        OnPropertyChanged(nameof(GlassMica));
        OnPropertyChanged(nameof(GlassAcrylic));
    }

    /// <summary>PC 를 껐다 켜도 열어 둔 탭을 다시 열지. 앱이 켜질 때 이 값을 본다.</summary>
    public bool RestoreTabs
    {
        get => _store.Data.RestoreTabs;
        set { _store.Data.RestoreTabs = value; _store.Save(); OnPropertyChanged(); }
    }

    /// <summary>대화 창을 닫아 둔 동안 화면에 작은 창을 띄워 둘지. App 이 이 값을 보고 띄우고 내린다.</summary>
    public bool StatusPill
    {
        get => _store.Data.StatusPill;
        set { _store.Data.StatusPill = value; _store.Save(); OnPropertyChanged(); }
    }

    public bool TerminalNotifications
    {
        get => _store.Data.TerminalNotifications;
        set { _store.Data.TerminalNotifications = value; _store.Save(); OnPropertyChanged(); }
    }

    /// <summary>탭으로 열기를 켰지만 관리자 권한 실행 때문에 새 창으로 열리는 상태 — 그 사실을 한 줄로 알린다.</summary>
    public bool OpensInWindowAnyway => OpenInApp && RunAsAdmin;

    /// <summary>Windows 로그인 시 자동 실행(HKCU Run). 트레이 메뉴 토글과 같은 레지스트리를 가리킨다.</summary>
    public bool RunAtStartup
    {
        get => _store.Data.RunAtStartup ?? AutoStart.IsEnabled();
        set
        {
            _store.Data.RunAtStartup = value; // AppData 가 진짜 값(업데이트로 레지스트리가 지워져도 복원됨)
            AutoStart.Set(value);
            _store.Save();
            OnPropertyChanged(); // 실패 시 실제 상태로 되돌아가도록 다시 읽게 한다
        }
    }

    /// <summary>탐색기 폴더 우클릭 "Claude로 실행" 메뉴 등록 여부. 트레이 메뉴 토글과 동일.</summary>
    public bool ExplorerMenuEnabled
    {
        get => _store.Data.ExplorerMenu ?? ExplorerMenu.IsInstalled();
        set
        {
            _store.Data.ExplorerMenu = value;
            if (value) ExplorerMenu.Install(_store.Data.Profiles);
            else ExplorerMenu.Uninstall();
            _store.Save();
            OnPropertyChanged();
        }
    }

    /// <summary>Windows 11 새 메뉴 옵션을 보여 줄지(Windows 11 + 서명된 패키지가 든 빌드).</summary>
    public bool ModernMenuSupported => ShellPackage.IsSupported;

    /// <summary>탐색기 메뉴가 Windows 11 새 우클릭 메뉴에도 등록돼 있는지. 바꾸는 건 <see cref="ToggleModernMenuCommand"/>.</summary>
    public bool ModernMenuEnabled => _store.Data.ModernExplorerMenu && ShellPackage.IsRegistered;

    /// <summary>새 메뉴 등록의 진행·결과 문구("적용 중…" → "등록했습니다"). 비어 있으면 화면에 나오지 않는다.</summary>
    [ObservableProperty] private string _modernMenuStatus = "";

    /// <summary>
    /// 새 메뉴 등록을 켜고 끈다. 패키지 등록은 수 초가 걸리고 처음엔 UAC 가 뜨므로 백그라운드에서 돌리며,
    /// 그동안 체크박스는 명령이 잠근다. UAC 를 거절하면 조용히 원래 상태로 돌아간다.
    /// </summary>
    [RelayCommand]
    private async Task ToggleModernMenu()
    {
        bool enable = !ModernMenuEnabled;
        ModernMenuStatus = L["SetModernMenuBusy"];
        var (outcome, detail) = await Task.Run(() => enable ? ShellPackage.Enable() : ShellPackage.Unregister());

        ModernMenuStatus = outcome == ShellPackageOutcome.Done ? L[enable ? "SetModernMenuOn" : "SetModernMenuOff"] : "";
        if (outcome == ShellPackageOutcome.Done)
        {
            _store.Data.ModernExplorerMenu = enable;
            _store.Data.ModernMenuHintShown = true; // 직접 다뤄 본 사용자에게는 안내 알림을 띄우지 않는다
        }
        else if (outcome == ShellPackageOutcome.Failed) _dialogs.ShowError(L.Tr("ErrModernMenu", detail).TrimEnd());

        // 클래식 동사를 패키지 등록 상태에 맞춘다(등록됐으면 내리고, 풀렸으면 되살린다).
        if (ExplorerMenu.IsInstalled()) ExplorerMenu.Install(_store.Data.Profiles);
        _store.Save();
        OnPropertyChanged(nameof(ModernMenuEnabled));
    }

    /// <summary>동시 실행 claude 하단에 계정 상태줄 표시 여부. 끄면 모든 프로필에서 우리 statusLine 을 즉시 제거한다.</summary>
    public bool StatusLineEnabled
    {
        get => _store.Data.StatusLine;
        set
        {
            _store.Data.StatusLine = value;
            _store.Save();
            _launch.EnsureStatusLines();
            OnPropertyChanged();
        }
    }

    /// <summary>시작 시·주기적 자동 업데이트 확인.</summary>
    public bool AutoUpdateCheck
    {
        get => _store.Data.AutoUpdateCheck;
        set { _store.Data.AutoUpdateCheck = value; _store.Save(); OnPropertyChanged(); }
    }

    /// <summary>켜질 때 새 버전이 있으면 묻지 않고 설치할지.</summary>
    public bool AutoInstallUpdates
    {
        get => _store.Data.AutoInstallUpdates;
        set
        {
            _store.Data.AutoInstallUpdates = value;
            _store.Data.AutoInstallTriedVersion = null; // 켜고 끄면 다시 해 볼 수 있게
            _store.Save();
            OnPropertyChanged();
        }
    }

    partial void OnSelectedShellChanged(ShellOption value)
    {
        if (value is null) return;
        _store.Data.Shell = value.Kind;
        _store.Save();
    }

    // ---------------- 권한 확인(--dangerously-skip-permissions) ----------------
    // 세그먼트 세 칸: 실행할 때 고르기(null) / 확인받기(false) / 확인 없이(true). 고르는 즉시 저장한다.

    public bool PermAsk
    {
        get => _store.Data.SkipPermissions is null;
        set { if (value) SetSkip(null); }
    }

    public bool PermConfirm
    {
        get => _store.Data.SkipPermissions == false;
        set { if (value) SetSkip(false); }
    }

    public bool PermSkip
    {
        get => _store.Data.SkipPermissions == true;
        set { if (value) SetSkip(true); }
    }

    private void SetSkip(bool? value)
    {
        if (_store.Data.SkipPermissions == value) return;
        _store.Data.SkipPermissions = value;
        _store.Save();
        OnPropertyChanged(nameof(PermAsk));
        OnPropertyChanged(nameof(PermConfirm));
        OnPropertyChanged(nameof(PermSkip));
        OnPropertyChanged(nameof(PermDescription));
    }

    /// <summary>고른 권한 방식의 한 줄 설명.</summary>
    public string PermDescription => _store.Data.SkipPermissions switch
    {
        null => L["SetPermAskDesc"],
        false => L["SetPermConfirmDesc"],
        true => L["SetPermSkipDesc"],
    };

    partial void OnSelectedLanguageChanged(LanguageOption value)
    {
        if (value is null) return;
        L.Culture = value.Culture;
        _store.Data.Language = value.Culture;
        _store.Save();
        // 코드로 만든 표시 문자열은 수동 갱신
        BuildRetentionOptions();
        Shells = ShellOptions();
        SelectedShell = Shells.First(o => o.Kind == _store.Data.Shell);
        ListFonts(TerminalFonts.Select(f => f.Name).OfType<string>().ToList());
        DiagnosticsText = L["SetCopyDiagnostics"];
        RetentionStatus = ShareStatus = ModernMenuStatus = ""; // 방금 한 일의 결과 한 줄 — 앞의 언어로 남기지 않는다
        _ = MeasureHistoryAsync();
        OnPropertyChanged(nameof(PermDescription));
        OnPropertyChanged(nameof(VersionText));
    }

    /// <summary>앱 버전 문구(예: "버전 0.12.0").</summary>
    public string VersionText => L.Tr("SetVersionFmt", UpdateService.CurrentVersion.ToString(3));

    /// <summary>지금 업데이트 확인: 업데이트 창이 확인부터 적용까지 이어 간다.</summary>
    [RelayCommand]
    private void CheckUpdates() => _updates.Open();

    /// <summary>[진단 정보 복사] 버튼의 글자. 복사한 직후 잠깐 "복사했어요"로 바뀐다.</summary>
    [ObservableProperty] private string _diagnosticsText = LocalizationManager.Instance["SetCopyDiagnostics"];

    /// <summary>문제를 알릴 때 붙여 넣을 정보(버전·환경·설정)를 클립보드에 담는다. 이메일·키·폴더 이름은 들어가지 않는다.</summary>
    [RelayCommand]
    private async Task CopyDiagnostics()
    {
        string text = Diagnostics.Build(_store.Data, UpdateService.CurrentVersion.ToString(3), Cli.Version, Cli.Path, Cli.HasGitBash,
            _terminals.Sessions.Count, Services.Terminal.TerminalHostLocator.Resolve() is not null);
        if (!ClipboardHelper.TrySetText(text)) return;
        DiagnosticsText = L["SetCopied"];
        await Task.Delay(1800);
        DiagnosticsText = L["SetCopyDiagnostics"];
    }

    [RelayCommand]
    private static void OpenDataFolder()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.AppDataDir);
            Process.Start(new ProcessStartInfo(SystemTools.Explorer, $"\"{AppPaths.AppDataDir}\"") { UseShellExecute = true });
        }
        catch { /* best effort */ }
    }

    [RelayCommand]
    private static void OpenRepository()
    {
        try { Process.Start(new ProcessStartInfo(RepoUrl) { UseShellExecute = true }); }
        catch { /* best effort */ }
    }
}
