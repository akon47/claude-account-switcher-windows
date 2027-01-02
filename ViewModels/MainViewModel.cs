using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using ClaudeAccountSwitcher.Localization;
using ClaudeAccountSwitcher.Models;
using ClaudeAccountSwitcher.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ClaudeAccountSwitcher.ViewModels;

/// <summary>토스트의 종류(왼쪽 점 색). 완료=녹색, 안내=파랑, 주의=주황.</summary>
public enum ToastKind { Success, Info, Warning }

/// <summary>관리 창의 메인 ViewModel. 프로필 목록 + 캡처/추가/전환/실행/이름변경/삭제/새로고침/설정 + 행 메뉴(최근 세션 이어하기).</summary>
public sealed partial class MainViewModel : ObservableObject
{
    private const int RecentSessionsInMenu = 10;
    private static readonly TimeSpan ToastDuration = TimeSpan.FromSeconds(3.5);
    private static readonly TimeSpan ToastWithActionDuration = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan ToastHoverPoll = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan ToastAfterHover = TimeSpan.FromSeconds(1.5);

    private readonly ProfileStore _store;
    private readonly IDialogService _dialogs;
    private readonly UsageService _usage;
    private readonly SessionStore _sessions;
    private readonly LaunchService _launch;

    // 로그인 창을 띄워 두고 결과를 기다리는 프로필(새 계정 추가·다시 로그인). 자격증명이 생기면 토스트로 알리고 뺀다.
    private readonly HashSet<string> _pendingLogins = [];

    private int _usageGen;
    private CancellationTokenSource? _toastCts;

    private static LocalizationManager L => LocalizationManager.Instance;

    public MainViewModel(ProfileStore store, IDialogService dialogs, UsageService usage, SessionStore sessions, LaunchService launch, ClaudeCliService cli, UpdateCoordinator updates,
        Services.Terminal.TerminalService terminals)
    {
        Updates = updates;
        Terminals = terminals;
        _store = store;
        _dialogs = dialogs;
        _usage = usage;
        _sessions = sessions;
        _launch = launch;
        Cli = cli;
        cli.Installed += version => ShowToast(L.Tr("ToastCliInstalled", version ?? ""));
        launch.FellBackToWindow += p => ShowToast(L.Tr("ToastTabFallback", p.Name), ToastKind.Warning);
        cli.Updated += version => ShowToast(L.Tr("ToastCliUpdated", version));
    }

    /// <summary>앱 업데이트(목록 위 안내 띠 [나중에] [업데이트], 접으면 제목 표시줄 배지).</summary>
    public UpdateCoordinator Updates { get; }

    /// <summary>앱 안 탭으로 열어 둔 대화들. 하나라도 있으면 머리줄에 [대화 창] 버튼이 보인다.</summary>
    public Services.Terminal.TerminalService Terminals { get; }

    /// <summary>대화 창을 앞으로 가져와 달라(창은 App 이 가진다).</summary>
    public event Action? ShowTerminalsRequested;

    [RelayCommand]
    private void ShowTerminals() => ShowTerminalsRequested?.Invoke();

    // 행의 [새 창] 버튼·메뉴는 설정에 따라 실제로 일어나는 일을 적는다: 따로 뜨는 창이면 "새 창", 앱 안 탭이면 "새 탭".
    public string LaunchButtonText => L[_launch.OpensTabs ? "BtnLaunchTab" : "BtnLaunch"];

    public string LaunchMenuText => L[_launch.OpensTabs ? "CtxLaunchTab" : "CtxLaunch"];

    public string LaunchTip => L[_launch.OpensTabs ? "TipLaunchBtnTab" : "TipLaunchBtn"];

    /// <summary>Claude Code CLI 설치 상태(목록 위 안내 띠: 없으면 [지금 설치]).</summary>
    public ClaudeCliService Cli { get; }

    public ObservableCollection<ProfileItemViewModel> Profiles { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SwitchCommand), nameof(LaunchCommand), nameof(ReloginCommand), nameof(DeleteProfileCommand))]
    private ProfileItemViewModel? _selectedProfile;

    /// <summary>등록된 계정이 하나도 없음(빈 상태 안내 표시).</summary>
    [ObservableProperty]
    private bool _isEmpty;

    /// <summary>사용량 조회가 진행 중(목록 위 얇은 진행 표시줄).</summary>
    [ObservableProperty]
    private bool _isRefreshing;

    /// <summary>창 아래쪽에 잠깐 떠서 사라지는 안내(전환 완료 등).</summary>
    [ObservableProperty]
    private string? _toast;

    [ObservableProperty]
    private bool _isToastVisible;

    [ObservableProperty]
    private ToastKind _toastKind;

    /// <summary>토스트 오른쪽 동작 버튼 문구(예: "전환"). 없으면 버튼을 숨긴다.</summary>
    [ObservableProperty]
    private string? _toastActionText;

    [ObservableProperty]
    private IRelayCommand? _toastAction;

    /// <summary>마우스가 토스트 위에 있는 동안은 사라지지 않는다(HoverBehavior 가 갱신).</summary>
    [ObservableProperty]
    private bool _isToastHovered;

    /// <summary>관리 창 위치/크기 기억값(WindowPlacementBehavior 가 읽고 쓴다).</summary>
    public WindowPlacement WindowPlacement => _store.Data.MainWindowPlacement ??= new();

    /// <summary>목록이 바뀌어 트레이 메뉴/탐색기 서브메뉴를 갱신해야 할 때 발생.</summary>
    public event Action? Changed;

    /// <summary>세션 사용량 조회가 끝나 트레이 메뉴 라벨만 갱신하면 될 때 발생.</summary>
    public event Action? UsageUpdated;

    /// <summary>로그인 창에서 로그인이 끝났다(안내 문구). 관리 창이 숨어 있으면 App 이 트레이 알림으로 띄운다.</summary>
    public event Action<string>? LoginCompleted;

    /// <summary>스토어 상태로 목록을 다시 그린다. (외부 변경 후에도 호출)</summary>
    /// <param name="forceUsage">true면 사용량 캐시를 무시하고 새로 조회한다(새로고침 버튼).</param>
    public void ReloadFromStore(bool forceUsage = false)
    {
        FinishStagedLogins(); // 먼저: 옮겨 넣은 새 로그인이 아래에서 그려진다
        _store.RefreshAll();
        string? selectedId = SelectedProfile?.Profile.Id;
        string? activeId = _store.Data.ActiveProfileId;

        // 같은 계정의 행은 재사용하고 값만 맞춘다 — 창을 다시 볼 때마다 목록을 통째로 갈아엎으면 스크롤·열린 메뉴·
        // 이름 편집이 끊기고 진행줄이 깜빡인다. (Load 로 프로필 객체 자체가 바뀌었으면 새 행을 만든다)
        var existing = Profiles.ToDictionary(r => r.Profile.Id);
        List<ProfileItemViewModel> ordered = [];
        foreach (var p in _store.Data.Profiles)
        {
            bool isActive = p.Id == activeId;
            bool hasCreds = _store.HasCredentials(p);
            var (kind, status) = ResolveStatus(p, hasCreds, isActive);
            var (kaSummary, kaTip) = DescribeKeepAlive(p);

            bool isNew = !(existing.TryGetValue(p.Id, out var item) && ReferenceEquals(item.Profile, p));
            if (isNew) item = new ProfileItemViewModel { Profile = p, Owner = this };
            item!.Sync(isActive, hasCreds, kind, status, p.KeepSessionAlive, kaSummary, kaTip);

            // 마지막 조회값이 있으면 즉시 보여주고, 처음 보는 행은 로딩/미표시 상태로 시작
            if (p.IsApiKey) ApplyApiUsage(item);
            else if (!hasCreds) ApplyUsage(item, null, loading: false);
            else if (p.LastUsage is not null || isNew) ApplyUsage(item, p.LastUsage, loading: p.LastUsage is null);
            ordered.Add(item);
        }

        for (int i = Profiles.Count - 1; i >= 0; i--)
            if (!ordered.Contains(Profiles[i])) Profiles.RemoveAt(i);
        for (int i = 0; i < ordered.Count; i++)
        {
            int at = Profiles.IndexOf(ordered[i]);
            if (at < 0) Profiles.Insert(i, ordered[i]);
            else if (at != i) Profiles.Move(at, i);
        }

        IsEmpty = Profiles.Count == 0;
        // 이전 선택을 유지하고, 처음 열렸으면 기본 계정을 선택한다.
        // 고른 계정이 지워졌으면 아무것도 고르지 않는다 — 기본 계정으로 옮겨 가면 Delete 를 한 번 더 누른 손이 그 계정까지 지운다.
        SelectedProfile = Profiles.FirstOrDefault(r => r.Profile.Id == selectedId) ?? (_selectedOnce ? null : Profiles.FirstOrDefault(r => r.IsActive));
        _selectedOnce |= SelectedProfile is not null;
        // 고른 행은 그대로인데 그 행의 상태(기본 계정·로그인)가 바뀌었을 수 있다 → 버튼이 눌리는지 다시 묻는다.
        SwitchCommand.NotifyCanExecuteChanged();
        LaunchCommand.NotifyCanExecuteChanged();
        ReloginCommand.NotifyCanExecuteChanged();
        DeleteProfileCommand.NotifyCanExecuteChanged();

        // 설정에서 "앱 안의 탭으로 열기"를 바꿨을 수 있다 → 버튼 글자를 다시 맞춘다.
        OnPropertyChanged(nameof(ShowTabsIntro));
        OnPropertyChanged(nameof(LaunchButtonText));
        OnPropertyChanged(nameof(LaunchMenuText));
        OnPropertyChanged(nameof(LaunchTip));
        UpdateShareIntro();
        _ = CheckCredentialStoreAsync();

        UpdateHomeLogin();
        OnPropertyChanged(nameof(UnlistedHomeLoginText)); // 언어를 바꿨을 수 있다
        OnPropertyChanged(nameof(CaptureButtonText));
        Cli.Refresh();
        AnnounceCompletedLogins();
        _ = RefreshUsageAsync(forceUsage);
    }

    private bool _selectedOnce;

    /// <summary>
    /// 이 PC 의 기본 로그인(~/.claude)이 목록에 없는 계정이면 안내 띠로 알린다 — "캡처"라는 개념을 몰라도
    /// [목록에 추가] 한 번으로 등록되게. 사용자가 [무시]한 이메일은 다시 묻지 않는다.
    /// </summary>
    private void UpdateHomeLogin()
    {
        var account = File.Exists(AppPaths.ClaudeCredentials) ? ClaudeConfig.FromClaudeJson(ClaudeConfig.HomeConfigPath) : null;
        string? email = account?.Email;
        HomeLoginEmail = email;
        HasHomeLogin = File.Exists(AppPaths.ClaudeCredentials);
        bool listed = account is not null && _store.FindAccount(account) is not null;
        ShowUnlistedHomeLogin = email is not null && !listed
            && !string.Equals(_store.Data.IgnoredHomeEmail, email, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>기본 로그인(~/.claude)의 이메일(없으면 null). 빈 목록의 [가져오기] 버튼과 안내 띠에 쓴다.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UnlistedHomeLoginText), nameof(CaptureButtonText))]
    private string? _homeLoginEmail;

    /// <summary>~/.claude 에 로그인 정보가 있는지(빈 목록에서 [가져오기]를 주 버튼으로 둘지).</summary>
    [ObservableProperty]
    private bool _hasHomeLogin;

    /// <summary>기본 로그인이 목록에 없는 계정이라 안내 띠를 보일지.</summary>
    [ObservableProperty]
    private bool _showUnlistedHomeLogin;

    public string UnlistedHomeLoginText => L.Tr("HomeUnlistedTitle", HomeLoginEmail ?? "");

    /// <summary>빈 목록의 [가져오기] 버튼 문구("akon@… 가져오기" / 이메일을 모르면 "로그인된 계정 가져오기").</summary>
    public string CaptureButtonText => HomeLoginEmail is { Length: > 0 } e ? L.Tr("BtnCaptureEmail", e) : L["BtnCapture"];

    /// <summary>
    /// "대화를 앱 안의 탭으로 열 수 있어요" 안내 띠를 보일지: 이 기능이 생기기 전부터 쓰던 사용자가 아직 켜지도 끄지도 않았을 때.
    /// 업데이트했다고 쓰던 방식을 바꾸지 않고(꺼진 채로 둔다), 한 번 알려서 고르게 한다.
    /// </summary>
    public bool ShowTabsIntro => _store.Data.OpenInApp is null;

    /// <summary>안내 띠의 [켜 보기]. 마음에 안 들면 토스트의 [되돌리기]나 설정에서 끈다.</summary>
    [RelayCommand]
    private void EnableTabs()
    {
        SetOpensTabs(true);
        // 관리자 권한으로 실행을 켜 두었으면 탭으로 열리지 않는다 — 켰는데 왜 새 창인지 말해 준다.
        bool admin = _store.Data.RunAsAdmin;
        ShowToast(L[admin ? "SetOpenInAppAdmin" : "ToastTabsOn"], admin ? ToastKind.Info : ToastKind.Success, L["ToastUndo"], new RelayCommand(() => SetOpensTabs(false)));
    }

    /// <summary>안내 띠의 [괜찮아요]: 예전처럼 새 창으로 열고, 다시 묻지 않는다(설정에서 켤 수 있다).</summary>
    [RelayCommand]
    private void DismissTabsIntro() => SetOpensTabs(false);

    private void SetOpensTabs(bool value)
    {
        _launch.SetOpensTabs(value);
        UpdateShareIntro();
        OnPropertyChanged(nameof(ShowTabsIntro));
        OnPropertyChanged(nameof(LaunchButtonText));
        OnPropertyChanged(nameof(LaunchMenuText));
        OnPropertyChanged(nameof(LaunchTip));
    }

    /// <summary>
    /// "꾸며 둔 설정을 모든 계정에서" 안내 띠를 보일지: 쓰던 사용자가 아직 고르지 않았고, ~/.claude 에 나눌 것이 있을 때.
    /// 안내 띠가 겹치지 않게 탭 안내에 답한 뒤에 보인다.
    /// </summary>
    [ObservableProperty] private bool _showShareIntro;

    private void UpdateShareIntro() => ShowShareIntro = _store.Data.ShareConfig is null && !ShowTabsIntro && Profiles.Count > 0 && SharedConfig.HasAnything();

    [RelayCommand]
    private async Task EnableShare()
    {
        var missed = await SetShareAsync(true);
        ShowToast(missed.Count == 0 ? L["ToastShareOn"] : L.Tr("SharePartial", string.Join(", ", missed.Select(p => p.Name))),
            missed.Count == 0 ? ToastKind.Success : ToastKind.Warning, L["ToastUndo"], new AsyncRelayCommand(() => SetShareAsync(false)));
    }

    [RelayCommand]
    private Task DismissShareIntro() => SetShareAsync(false);

    private Task<List<Profile>> SetShareAsync(bool value)
    {
        ShowShareIntro = false;
        return _launch.SetShareConfigAsync(value);
    }

    /// <summary>로그인이 앱이 읽을 수 없는 곳(Windows 자격 증명 관리자)으로 옮겨 간 계정이 있다.</summary>
    [ObservableProperty] private bool _hasOutOfReachLogin;

    private async Task CheckCredentialStoreAsync()
    {
        bool changed = await CredentialStoreCheck.UpdateAsync(_store.Data.Profiles.ToList());
        HasOutOfReachLogin = _store.Data.Profiles.Any(p => p.LoginOutOfReach);
        if (!changed) return;
        ReloadFromStore();
        Changed?.Invoke();
    }

    /// <summary>사용량 추이 창(머리줄 버튼 · 행 메뉴). 행에서 열면 그 계정을 보여 준다.</summary>
    [RelayCommand]
    private void UsageHistory(ProfileItemViewModel? item) => _dialogs.ShowUsageHistory(item?.Profile);

    /// <summary>안내 띠의 [무시]: 이 이메일은 다시 묻지 않는다.</summary>
    [RelayCommand]
    private void IgnoreHomeLogin()
    {
        _store.Data.IgnoredHomeEmail = HomeLoginEmail;
        _store.Save();
        ShowUnlistedHomeLogin = false;
    }

    // 앱 안 탭으로 띄운 로그인이면 그 탭은 할 일을 마쳤다 — 빈 셸을 남기지 않고 닫는다.
    private void CloseLoginTabs(Profile p)
    {
        foreach (var tab in Terminals.Sessions.Where(t => t.Kind == Services.Terminal.TerminalKind.Login && t.Profile.Id == p.Id).ToList())
            Terminals.Close(tab);
    }

    /// <summary>
    /// 임시 폴더에서 치른 다시 로그인이 끝났으면 계정에 옮겨 넣는다(<see cref="ProfileStore.CommitRelogin"/>). 다른 계정으로 로그인했으면
    /// 바꿀지 묻는다 — 그대로 두면 계정의 지금 로그인은 손대지 않은 채 남는다. 앱이 꺼져 있던 사이에 끝난 로그인도 여기서 마무리된다.
    /// </summary>
    private void FinishStagedLogins()
    {
        // 화면 확인(--screenshot)은 아무것도 바꾸지 않는다. 묻는 창이 떠 있는 동안 목록이 다시 그려져도 겹쳐 묻지 않는다.
        if (AppPaths.IsReadOnly || _finishingLogins) return;
        _finishingLogins = true;
        try
        {
            foreach (var p in _store.Data.Profiles.ToList())
            {
                if (ProfileStore.FinishedRelogin(p) is not { } account) continue;
                CloseLoginTabs(p);

                // 같은 이메일이라도 조직(개인 · 팀)이 다르면 다른 계정이다 — 그때는 이메일만 보여서는 가릴 수 없으니 조직도 적는다.
                bool sameEmail = string.Equals(p.Email, account.Email, StringComparison.OrdinalIgnoreCase);
                string from = sameEmail ? $"{p.Email} ({p.OrganizationName})" : p.Email!, to = sameEmail ? $"{account.Email} ({account.OrganizationName})" : account.Email!;
                if (!ProfileStore.IsSameAccount(p, account) && !_dialogs.Confirm(L["MsgReloginTitle"], L.Tr("MsgReloginOther", p.Name, from, to),
                        L["MsgReloginOtherOk"], L["MsgReloginOtherCancel"]))
                {
                    ProfileStore.DiscardRelogin(p);
                    continue;
                }

                try
                {
                    _store.CommitRelogin(p);
                    _usage.Forget(p.Id); // 앞 로그인의 한도를 보이지 않게
                    _reloginErrors.Remove(p.Id);
                    string done = L.Tr("ToastReloginDone", $"{p.Name} ({account.Email})");
                    ShowToast(done, ToastKind.Success);
                    LoginCompleted?.Invoke(done);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // 임시 폴더는 남아 있다 — 다음에 목록을 다시 그릴 때 다시 옮긴다. 같은 오류를 그릴 때마다 띄우지는 않는다.
                    if (_reloginErrors.Add(p.Id)) _dialogs.ShowError(ex.Message);
                }
            }
        }
        finally { _finishingLogins = false; }
    }

    private bool _finishingLogins;
    private readonly HashSet<string> _reloginErrors = [];

    /// <summary>
    /// 로그인 창을 띄워 둔 프로필에 자격증명이 생겼으면(로그인 완료) 토스트로 알린다. 같은 이메일이 이미 다른 프로필에
    /// 있으면 중복임을 알린다(같은 계정을 두 번 추가하면 토큰이 서로를 밀어낸다).
    /// </summary>
    private void AnnounceCompletedLogins()
    {
        // 이름을 아직 안 정한 새 계정: 로그인 정보가 생겼으면 이름을 붙인다(앱이 꺼진 사이에 끝난 로그인도).
        foreach (var p in _store.Data.Profiles.Where(p => p.AwaitsName && !string.IsNullOrEmpty(p.Email) && _store.HasCredentials(p)).ToList())
        {
            _store.Rename(p, SuggestName(p.Email, p.OrganizationName));
            var (kind, status) = ResolveStatus(p, true, p.Id == _store.Data.ActiveProfileId);
            Find(p)?.Sync(p.Id == _store.Data.ActiveProfileId, true, kind, status,
                p.KeepSessionAlive, DescribeKeepAlive(p).Summary, DescribeKeepAlive(p).Tip);
            Changed?.Invoke();
        }

        foreach (string id in _pendingLogins.ToList())
        {
            if (_store.Data.Profiles.FirstOrDefault(x => x.Id == id) is not { } p) { _pendingLogins.Remove(id); continue; }
            if (!_store.HasCredentials(p)) continue;
            _pendingLogins.Remove(id);
            CloseLoginTabs(p);

            var duplicate = ProfileStore.SavedAccount(p) is { } account ? _store.FindAccount(account, except: p) : null;
            if (duplicate is not null)
            {
                string warning = L.Tr("ToastLoginDuplicate", p.Email!, duplicate.Name);
                ShowToast(warning, ToastKind.Warning);
                LoginCompleted?.Invoke(warning);
                continue;
            }

            string done = L.Tr("ToastLoginDone", string.IsNullOrEmpty(p.Email) ? p.Name : $"{p.Name} ({p.Email})");
            bool canSwitch = p.Id != _store.Data.ActiveProfileId;
            ShowToast(done, ToastKind.Success, canSwitch ? L["CtxSwitch"] : null, canSwitch ? new RelayCommand(() => DoSwitch(p)) : null);
            LoginCompleted?.Invoke(done);
        }
    }

    /// <summary>안내 띠·트레이·설정의 [지금 설치]. 진행 중에는 잠긴다.</summary>
    [RelayCommand]
    private Task InstallCli() => Cli.InstallAsync();

    /// <summary>각 프로필의 사용량을 비동기로 조회해 행/트레이 라벨을 갱신한다.</summary>
    private async Task RefreshUsageAsync(bool force)
    {
        int gen = ++_usageGen;
        var items = Profiles.ToList();
        string? activeId = _store.Data.ActiveProfileId;
        _ = ShowRefreshingLaterAsync(gen);
        bool planChanged = false;

        var tasks = items.Select(async item =>
        {
            var p = item.Profile;
            if (p.IsApiKey)
            {
                // API 키 계정은 조회할 구독 한도가 없다 — 요금·한도는 키를 발급한 쪽에서 정한다.
                p.LastUsage = null;
                p.NeedsRelogin = false;
                ApplyApiUsage(item);
                return;
            }

            if (!ProfileStore.HasLogin(p))
            {
                p.LastUsage = null;
                p.NeedsRelogin = false; // 자격증명 자체가 없음 = "로그인 필요"(재로그인 상태가 아님)
                ApplyUsage(item, null, loading: false);
                return;
            }

            // 활성 프로필은 ~/.claude 의 살아있는 토큰을 먼저 보고, 안 되면 프로필 보관본으로 넘어간다.
            var result = await _usage.GetSessionUsageAsync(_store.CredentialSources(p), p.Id, force);
            if (gen != _usageGen) return; // 더 최신 새로고침이 시작됨

            // 토큰 갱신이 거부되면(만료·폐기) 사용량을 못 읽는 데서 끝나지 않고 계정을 쓸 수 없다
            // → "활성"이 아니라 "다시 로그인 필요"로 보여준다.
            if (result.State != UsageState.Unavailable) p.NeedsRelogin = result.NeedsRelogin; // 물어보지 못한 것은 되살아난 것이 아니다
            (item.StatusKind, item.Status) = ResolveStatus(p, true, p.Id == activeId);

            p.LastUsage = result.Usage;
            ApplyUsage(item, result.Usage, loading: false);

            // 함께 받은 지금의 플랜(업그레이드·다운그레이드 즉시 반영). 바뀌었으면 저장하고 트레이·상태줄도 새 이름으로.
            if (result.Plan is { } plan && _store.ApplyLivePlan(p, plan))
            {
                planChanged = true;
                item.Sync(item.IsActive, item.HasCredentials, item.StatusKind, item.Status, item.KeepAlive, item.KeepAliveSummary, item.KeepAliveTip);
            }
        });

        _usageDone = false;
        try { await Task.WhenAll(tasks); } catch { /* 개별 실패는 "—"로 처리됨 */ }
        if (planChanged)
        {
            _store.Save();
            Changed?.Invoke();
        }
        if (gen == _usageGen)
        {
            _usageDone = true;
            IsRefreshing = false;
            UsageUpdated?.Invoke();
        }
    }

    /// <summary>다른 곳(10분마다의 조회 · 탭의 claude)에서 안 이 계정의 한도와 로그인 상태를 목록에 옮긴다. 목록을 다시 읽지 않는다 — 탭이 자주 알려 온다.</summary>
    public void ShowUsage(Profile p)
    {
        if (Find(p) is { IsApiKey: false, HasCredentials: true } row)
        {
            (row.StatusKind, row.Status) = ResolveStatus(row.Profile, true, row.Profile.Id == _store.Data.ActiveProfileId);
            ApplyUsage(row, row.Profile.LastUsage, loading: false);
        }
        UsageUpdated?.Invoke();
    }

    /// <summary>조회가 0.3초 넘게 걸릴 때만 진행줄을 보인다(캐시로 바로 끝나는 새로고침마다 깜빡이지 않게).</summary>
    private async Task ShowRefreshingLaterAsync(int gen)
    {
        await Task.Delay(300);
        if (gen == _usageGen && !_usageDone) IsRefreshing = true;
    }

    private bool _usageDone;

    /// <summary>사용량 결과를 행 표시로 옮긴다. 주간 소진 시 0% + 주간 리셋, 세션 창이 없는 플랜은 주간 값을 주 표시로.</summary>
    private static void ApplyUsage(ProfileItemViewModel item, SessionUsage? u, bool loading)
    {
        item.SessionRemaining = loading ? "…" : UsageFormatter.Inline(u);
        item.SessionPercent = u?.DisplayPercent;
        item.IsUsageOutdated = !loading && u?.IsDisplayOutdated(DateTimeOffset.Now) == true;
        (item.SessionResetsIn, item.SessionResetsTip) = UsageFormatter.Reset(u);
        item.UsageTip = u is null ? null : UsageFormatter.Detail(u);
        item.HasUsageWarning = u?.HasScopedWarning == true;
        item.HasSessionWindow = u?.HasSessionWindow;
    }

    /// <summary>
    /// API 키 계정의 "남은 한도" 칸: 비워 두지 않고 왜 숫자가 없는지를 말해 준다 — Anthropic 에 바로 연결하면 "종량제",
    /// 다른 서버면 "서버 정책"(자세한 설명은 툴팁).
    /// </summary>
    private static void ApplyApiUsage(ProfileItemViewModel item)
    {
        var p = item.Profile;
        bool anthropic = ApiKeyAccount.IsAnthropic(p.ApiBaseUrl);
        item.SessionRemaining = L[anthropic ? "UsagePayg" : "UsageCustom"];
        item.SessionPercent = null;
        (item.SessionResetsIn, item.SessionResetsTip) = ("", null);
        item.UsageTip = anthropic ? L["UsagePaygTip"] : L.Tr("UsageCustomTip", p.ApiHost);
        item.HasUsageWarning = false;
        item.HasSessionWindow = null;
    }

    /// <summary>
    /// 계정 상태(표시등 종류 + 텍스트)를 계산한다.
    /// 자격증명 없음 &gt; 만료(다시 로그인 필요) &gt; 활성 &gt; 로그인됨 순으로 우선한다 —
    /// 토큰이 죽은 계정을 "활성"으로 보여주면 왜 안 되는지 알 수 없기 때문.
    /// API 키 계정은 로그인이 아니라 키가 있고 없고로 본다("키 등록됨" / "API 키 필요").
    /// </summary>
    private static (AccountStatus Kind, string Text) ResolveStatus(Profile p, bool hasCredentials, bool isActive)
    {
        if (!hasCredentials) return (AccountStatus.NeedLogin, L[p.IsApiKey ? "StatusNeedKey" : "StatusNeedLogin"]);
        if (p.LoginOutOfReach && !p.IsApiKey) return (isActive ? AccountStatus.Active : AccountStatus.SignedIn, L["StatusOutOfReach"]);
        if (p.NeedsRelogin && !p.IsApiKey) return (AccountStatus.Expired, L["StatusExpired"]);
        if (isActive) return (AccountStatus.Active, L["StatusActive"]);
        return (AccountStatus.SignedIn, L[p.IsApiKey ? "StatusKeySaved" : "StatusSignedIn"]);
    }

    /// <summary>창이 활성화될 때(앞으로 올 때) 목록을 다시 그린다. WindowActivated 동작에서 호출.</summary>
    [RelayCommand]
    private void Reload() => ReloadFromStore();

    /// <summary>창 위치/크기를 저장한다(WindowPlacementBehavior 가 닫힐 때 호출).</summary>
    [RelayCommand]
    private void SavePlacement() => _store.Save();

    /// <summary>세션 자동 유지 방식(끄기 / 항상 / 시간표) 다이얼로그. 목록의 알약을 누르면 열린다. 감시자는 다음 틱에 새 값을 본다.</summary>
    [RelayCommand]
    private void KeepAliveSettings(ProfileItemViewModel? item)
    {
        if (item is null || item.IsApiKey) return; // API 키 계정엔 미리 시작해 둘 5시간 한도가 없다
        var p = item.Profile;
        if (_dialogs.ShowKeepAliveSettings(p) is not { } result) return; // 취소

        p.KeepSessionAlive = result.Enabled;
        if (result.Enabled) p.KeepAliveSchedule = result.Schedule; // 끌 때는 시간표를 남겨 다시 켤 때 그대로
        _store.Save();
        ReloadFromStore();
    }

    /// <summary>
    /// 세션 유지 방식 요약("항상" / "11:00 ×4")과 툴팁. 시간표면 창 시작·리셋 시각과 다음 창 시작 예정을 담아
    /// 사용자가 "지금 무엇이 언제 일어나는지"를 목록에서 바로 알 수 있게 한다.
    /// </summary>
    private static (string Summary, string Tip) DescribeKeepAlive(Profile p)
    {
        if (p.IsApiKey) return (L["KeepAliveNotNeeded"], L["TipKeepAliveApi"]);
        if (!p.KeepSessionAlive) return (L["KeepAliveOff"], L["KaTipOff"]);
        if (p.KeepAliveSchedule is not { } s) return (L["KeepAliveAlways"], L["KaTipAlways"]);

        var n = s.Normalized();
        string summary = L.Tr("KeepAliveScheduleSummary", KeepAliveScheduler.FormatTime(n.FirstResetAt), n.WindowsPerDay);
        string tip = L.Tr("KaTipSchedule",
            KeepAliveScheduler.FormatTime(KeepAliveScheduler.FirstStartOf(n)),
            KeepAliveScheduler.FormatResetTimes(n),
            KeepAliveScheduler.NextSlotStart(n, DateTime.Now).ToString("g"));
        return (summary, tip);
    }

    /// <summary>드래그로 행 순서를 바꾼다(삽입선 위치 기준). ListView 드래그 동작에서 호출.</summary>
    [RelayCommand]
    private void Reorder(ReorderRequest? request)
    {
        if (request?.Item is not ProfileItemViewModel dragged) return;
        int from = Profiles.IndexOf(dragged);
        if (from < 0) return;

        int insertIndex = Math.Clamp(request.InsertIndex, 0, Profiles.Count);
        // dragged 를 먼저 빼면 그 뒤 항목들이 한 칸 당겨지므로 목적 인덱스를 보정한다.
        int to = from < insertIndex ? insertIndex - 1 : insertIndex;
        if (to == from || to < 0 || to >= Profiles.Count) return;

        Profiles.Move(from, to);
        _store.Reorder(Profiles.Select(p => p.Profile.Id)); // 저장 순서도 표시 순서에 맞춰 영속
        Changed?.Invoke();                                  // 트레이/탐색기 메뉴 순서도 갱신
    }

    /// <summary>명령 인자(행 메뉴) 또는 현재 선택(버튼) 중 대상을 정한다.</summary>
    private ProfileItemViewModel? Target(ProfileItemViewModel? item) => item ?? SelectedProfile;

    /// <summary>
    /// 이 PC 의 기본 로그인(~/.claude)을 목록에 가져온다. 이름은 묻지 않고 계정 정보로 정한다(나중에 F2로 바꾼다) —
    /// 모달 하나를 줄이고, 무엇을 가져왔는지는 토스트로 알린다.
    /// </summary>
    [RelayCommand]
    private void Capture()
    {
        if (!File.Exists(AppPaths.ClaudeCredentials))
        {
            // 가져올 로그인이 없다 → 새 계정 추가(격리 로그인)로 바로 이어간다(CLI 가 없으면 그 흐름이 설치부터 한다).
            // 명령으로 부른다 — 설치를 기다리는 동안 여러 번 눌러도 계정이 누른 만큼 생기지 않는다.
            if (AddNewCommand.CanExecute(null)) AddNewCommand.Execute(null);
            return;
        }

        var acct = ClaudeConfig.FromClaudeJson(ClaudeConfig.HomeConfigPath);

        // 같은 계정(이메일과 조직)이 이미 등록돼 있으면 중복 추가하지 않는다.
        if (acct?.Email is { Length: > 0 } email && _store.FindAccount(acct) is { } dup)
        {
            ShowToast(L.Tr("MsgCaptureDuplicate", email, dup.Name), ToastKind.Info);
            return;
        }

        try
        {
            var p = _store.CaptureCurrent(SuggestName(acct?.Email, acct?.OrganizationName));
            ReloadFromStore();
            Changed?.Invoke();
            ShowToast(L.Tr("ToastCaptured", p.Name), ToastKind.Success, L["CtxRename"], new RelayCommand(() => BeginRename(Find(p))));
        }
        catch (Exception ex) { _dialogs.ShowError(ex.Message); }
    }

    /// <summary>
    /// 계정 이름 제안: 회사·팀 조직명이 있으면 그것, 아니면 이메일의 @ 앞부분. 둘 다 모르면 "계정 N".
    /// 개인 계정의 조직명("…'s Organization")은 이름으로 쓰기 어색해 건너뛴다.
    /// </summary>
    private string SuggestName(string? email, string? organization)
    {
        if (organization is { Length: > 0 } org && !org.EndsWith("'s Organization", StringComparison.OrdinalIgnoreCase)
            && !org.Contains('@'))
            return org;
        if (email is { Length: > 0 } && email.IndexOf('@') is > 0 and var at) return email[..at];
        return L.Tr("DefaultAccountName", _store.Data.Profiles.Count + 1);
    }

    private ProfileItemViewModel? Find(Profile p) => Profiles.FirstOrDefault(r => r.Profile.Id == p.Id);

    /// <summary>행 이름 칸을 편집 모드로("이름 바꾸기" 메뉴·토스트). F2 는 ListView 동작이 직접 처리한다.</summary>
    [RelayCommand]
    private void BeginRename(ProfileItemViewModel? item)
    {
        if (Target(item) is not { } row) return;
        SelectedProfile = row;
        row.IsRenameRequested = true;
        RenamingProfile = row;
    }

    /// <summary>이름을 고치려는 행. 목록이 이 행을 화면 안으로 굴려 온다 — 화면 밖의 행은 만들어져 있지 않아 고칠 칸이 없다.</summary>
    [ObservableProperty]
    private ProfileItemViewModel? _renamingProfile;

    /// <summary>
    /// 새 계정 추가: claude 가 없으면 설치부터 → 이름 → 격리 폴더로 `claude auth login`. 로그인이 끝나면 파일 감시가 목록을
    /// 다시 그리고 <see cref="AnnounceCompletedLogins"/> 가 알린다(모달 안내 대신 토스트 — 로그인하는 동안 창을 막지 않는다).
    /// </summary>
    [RelayCommand]
    private async Task AddNewAsync()
    {
        if (!await Cli.EnsureInstalledAsync()) return;

        // 이름은 묻지 않는다 — 로그인이 끝나면 계정 정보(조직명·이메일)로 정하고, 그 전까지는 "새 계정"으로 보인다.
        var p = _store.CreateForLogin(L["NewAccountName"]);
        try
        {
            // 평범한 claude 대신 `claude auth login` 으로 띄운다 — 로그인 화면이 곧바로 열린다.
            if (!await _launch.LaunchLoginAsync(p)) return;
            _pendingLogins.Add(p.Id);
            ReloadFromStore();
            Changed?.Invoke();
            ShowToast(L["ToastLoginOpened"], ToastKind.Info, duration: ToastWithActionDuration);
        }
        catch (Exception ex) { _dialogs.ShowError(ex.Message); }
    }

    /// <summary>
    /// API 키 계정 추가: 키(+주소·모델)를 입력받아 계정 폴더에 저장한다. 구독 로그인과 달리 브라우저를 거치지 않으므로
    /// 확인을 누르면 바로 쓸 수 있다 — 무엇이 추가됐는지는 토스트로 알리고 [기본 계정으로 바꾸기]를 준다.
    /// </summary>
    [RelayCommand]
    private void AddApiKey()
    {
        if (_dialogs.ShowApiKeyAccount() is not { } result) return;
        try
        {
            var p = _store.CreateApiKey(result.Name, result.Settings);
            ReloadFromStore();
            Changed?.Invoke();
            SelectedProfile = Find(p);
            ShowToast(L.Tr("ToastCaptured", p.Name), ToastKind.Success, L["CtxSwitch"], new RelayCommand(() => DoSwitch(p)));
        }
        catch (Exception ex) { _dialogs.ShowError(ex.Message); }
    }

    /// <summary>API 키 계정의 키·주소·모델·이름을 고친다(행 메뉴, 키가 없을 때의 "키 입력하기" 링크).</summary>
    private void EditApiKey(Profile p)
    {
        if (_dialogs.ShowApiKeyAccount(p) is not { } result) return;
        try
        {
            _store.UpdateApiKey(p, result.Name, result.Settings);
            ReloadFromStore();
            Changed?.Invoke();
            ShowToast(L.Tr("ToastApiSaved", p.Name));
        }
        catch (Exception ex) { _dialogs.ShowError(ex.Message); }
    }

    private bool CanRelogin(ProfileItemViewModel? item) => Target(item) is not null;

    /// <summary>프로필을 다시 로그인시킨다. 구독/플랜이 바뀌었을 때 갱신용.
    /// 저장된 자격증명을 백업 후 비우고, 격리 로그인으로 claude 를 띄워 로그인 프롬프트를 자동으로 낸다.</summary>
    [RelayCommand(CanExecute = nameof(CanRelogin))]
    private async Task Relogin(ProfileItemViewModel? item)
    {
        if (Target(item)?.Profile is not { } p) return;
        if (p.IsApiKey) { EditApiKey(p); return; } // 다시 로그인할 것이 없다 — 키·주소를 고치는 창을 연다
        if (!await Cli.EnsureInstalledAsync()) return;

        try
        {
            // 로그인이 있는 계정은 임시 폴더에서 로그인하고, 끝났을 때만 바꿔 넣는다 — 중간에 그만두거나 실패해도 지금 로그인이
            // 그대로라 묻지 않고 바로 연다. 로그인이 없는 계정은 잃을 것이 없으니 계정 폴더에서 바로 로그인한다.
            bool staged = File.Exists(p.CredentialsPath);
            if (staged)
            {
                if (!await _launch.LaunchLoginAsync(p, _store.BeginRelogin(p))) return;
            }
            else
            {
                _store.PrepareRelogin(p);
                if (!await _launch.LaunchLoginAsync(p)) return;
                _pendingLogins.Add(p.Id);
            }
            ReloadFromStore();
            Changed?.Invoke();
            ShowToast(L[staged ? "ToastReloginOpened" : "ToastLoginOpened"], ToastKind.Info, duration: ToastWithActionDuration);
        }
        catch (Exception ex) { _dialogs.ShowError(ex.Message); }
    }

    private bool CanSwitch(ProfileItemViewModel? item) => Target(item) is { HasCredentials: true, IsActive: false };

    [RelayCommand(CanExecute = nameof(CanSwitch))]
    private void Switch(ProfileItemViewModel? item) => DoSwitch(Target(item)?.Profile);

    /// <summary>
    /// 기본 계정의 한도가 바닥나 앱이 스스로 바꾼다(설정에서 켰을 때 — <c>UsageMonitor.AutoSwitchDue</c>). 묻지 않고 바꾸되 무엇을 왜 바꿨는지 말하고
    /// 되돌리기를 준다. 바꿨으면 알릴 글, 못 바꿨으면 null(창이 숨어 있으면 App 이 그 글을 트레이 알림으로 보인다).
    /// </summary>
    public string? AutoSwitch(Profile from, Profile to)
    {
        if (_store.Data.ActiveProfileId != from.Id || !_store.HasCredentials(to)) return null;
        HomeState before;
        try
        {
            before = _store.SwitchTo(to);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.Text.Json.JsonException)
        {
            return null; // 다음에 다시 — 스스로 하는 일이라 오류 창을 띄우지 않는다
        }
        ReloadFromStore();
        Changed?.Invoke();
        string room = to.LastUsage is { } usage ? AccountAdvisor.Headroom(usage, DateTimeOffset.Now).ToString("0") : "?";
        string text = L.Tr("AutoSwitched", from.Name, to.Name, room);
        if (RunningSwitchNote(from, to) is { } note) text = Join(text, note);
        ShowToast(text, ToastKind.Info, L["ToastUndo"], new RelayCommand(() => UndoSwitch(before)), ToastWithActionDuration);
        return text;
    }

    /// <summary>지정 프로필로 전환. 트레이 빠른 전환에서도 호출된다. 성공하면 true.</summary>
    public bool DoSwitch(Profile? p)
    {
        if (p is null) { _dialogs.ShowInfo(L["MsgSwitchTitle"], L["MsgSwitchSelect"]); return false; }
        if (!_store.HasCredentials(p)) { _dialogs.ShowInfo(L["MsgSwitchTitle"], L[p.IsApiKey ? "MsgNeedKey" : "MsgSwitchNeedLogin"]); return false; }
        if (p.Id == _store.Data.ActiveProfileId) { _dialogs.ShowInfo(L["MsgSwitchTitle"], L["MsgSwitchAlready"]); return false; }

        // 묻지 않고 바로 바꾸고, 되돌리기를 준다(전환은 언제든 되돌릴 수 있는 동작이다).
        // 이미 떠 있는 기본 claude 창이 있으면 그 창이 어느 계정을 쓰게 되는지 함께 알린다.
        string? note = RunningSwitchNote(_store.Active, p);
        bool running = note is not null;
        try
        {
            var before = _store.SwitchTo(p);
            ReloadFromStore();
            Changed?.Invoke();
            string text = L.Tr("ToastSwitched", p.Name);
            if (note is not null) text = Join(text, note);
            if (before.CanRestore)
                ShowToast(text, running ? ToastKind.Info : ToastKind.Success, L["ToastUndo"], new RelayCommand(() => UndoSwitch(before)));
            else
                ShowToast(text, running ? ToastKind.Info : ToastKind.Success);
            return true;
        }
        catch (Exception ex)
        {
            _dialogs.ShowError(ex.Message);
            return false;
        }
    }

    /// <summary>전환 토스트의 [되돌리기]: 목록에 없던 로그인이나 직접 넣어 둔 연결 정보도 바꾸기 전으로 돌아간다.</summary>
    private void UndoSwitch(HomeState before)
    {
        try
        {
            _store.RestoreHome(before);
            ShowToast(L["ToastSwitchUndone"], ToastKind.Success);
        }
        catch (Exception ex) { _dialogs.ShowError(ex.Message); }
        ReloadFromStore();
        Changed?.Invoke();
    }

    private bool CanLaunch(ProfileItemViewModel? item) => Target(item) is { HasCredentials: true };

    [RelayCommand(CanExecute = nameof(CanLaunch))]
    private Task Launch(ProfileItemViewModel? item) => Target(item)?.Profile is { } p ? DoLaunchAsync(p) : Task.CompletedTask;

    /// <summary>폴더를 물어 이 계정으로 새 창을 띄운다. 트레이 메뉴에서도 호출된다.</summary>
    public async Task DoLaunchAsync(Profile p)
    {
        if (!_store.HasCredentials(p)) { _dialogs.ShowInfo(L["MsgLaunchTitle"], L[p.IsApiKey ? "MsgNeedKey" : "MsgLaunchNeedLogin"]); return; }
        try { await _launch.LaunchNewWindowAsync(p); }
        catch (Exception ex) { _dialogs.ShowError(ex.Message); }
    }

    /// <summary>
    /// [새 창 ▾] 메뉴를 채운다: 최근 작업 폴더(있는 것만) + "다른 폴더 선택…". 폴더를 고르면 묻지 않고 바로 그 폴더에서 띄운다
    /// — 매번 폴더 선택 창을 거치지 않게.
    /// </summary>
    public void FillLaunchMenu(ProfileItemViewModel item)
    {
        var p = item.Profile;
        item.LaunchMenu.Clear();
        foreach (string dir in _launch.RecentFolders())
            item.LaunchMenu.Add(SessionMenuEntry.ForFolder(dir, new AsyncRelayCommand(() => LaunchInFolderAsync(p, dir))));
        item.LaunchMenu.Add(SessionMenuEntry.Action(L["CtxLaunchPick"], new AsyncRelayCommand(() => DoLaunchAsync(p))));
    }

    /// <summary>지정 폴더에서 이 계정으로 새 창을 띄운다(최근 폴더 메뉴·트레이).</summary>
    public async Task LaunchInFolderAsync(Profile p, string folder)
    {
        if (!_store.HasCredentials(p)) { _dialogs.ShowInfo(L["MsgLaunchTitle"], L[p.IsApiKey ? "MsgNeedKey" : "MsgLaunchNeedLogin"]); return; }
        try
        {
            p = _launch.ConfirmFolderAccount(p, folder); // 폴더에 정한 계정으로 바꿔 열 수 있다 — 알림도 그 계정으로 말한다
            if (await _launch.LaunchNewWindowAsync(p, folder, askFolderAccount: false) && !_launch.OpensTabs) ShowToast(L.Tr("ToastLaunched", p.Name, Path.GetFileName(folder.TrimEnd('\\')) is { Length: > 0 } n ? n : folder));
        }
        catch (Exception ex) { _dialogs.ShowError(ex.Message); }
    }

    /// <summary>인라인 편집(EditableTextBlock) 확정 시 호출. item.EditName 으로 이름을 바꾼다.</summary>
    [RelayCommand]
    private void RenameProfile(ProfileItemViewModel? item)
    {
        if (item is null) return;
        var p = item.Profile;
        string name = item.EditName.Trim();

        // 비었거나 변경 없음 → 표시값만 원래대로 되돌리고 종료
        if (string.IsNullOrWhiteSpace(name) || name == p.Name)
        {
            item.EditName = p.Name;
            return;
        }

        _store.Rename(p, name);
        ReloadFromStore();
        Changed?.Invoke();
    }

    private bool CanDelete(ProfileItemViewModel? item) => Target(item) is not null;

    /// <summary>행 메뉴·Delete 키에서 호출. 인자가 없으면 선택된 행을 삭제한다(토스트의 [되돌리기]로 복원).</summary>
    [RelayCommand(CanExecute = nameof(CanDelete))]
    private void DeleteProfile(ProfileItemViewModel? item)
    {
        if (Target(item)?.Profile is not { } p) return;

        // 묻지 않고 지우되 되돌릴 수 있다: 폴더(로그인 정보·대화 기록)는 backups\deleted 로 옮겨 30일 보관한다.
        var deleted = _store.Delete(p);
        ReloadFromStore();
        Changed?.Invoke();
        ShowToast(L.Tr("ToastDeleted", p.Name), ToastKind.Info, L["ToastUndo"], new RelayCommand(() =>
        {
            try
            {
                _store.Restore(deleted);
                ReloadFromStore();
                SelectedProfile = Find(p);
                Changed?.Invoke();
                ShowToast(L.Tr("ToastRestored", p.Name));
            }
            catch (Exception ex) { _dialogs.ShowError(ex.Message); }
        }));
    }

    [RelayCommand]
    private void Refresh()
    {
        ReloadFromStore(forceUsage: true); // 사용자가 명시적으로 새로고침 → 캐시 무시
        Changed?.Invoke();
    }

    [RelayCommand]
    private void Settings() => _dialogs.ShowSettings();

    [RelayCommand]
    private void Sessions() => _dialogs.ShowSessionBrowser();

    /// <summary>행 메뉴: 프로필 격리 폴더를 탐색기로 연다.</summary>
    [RelayCommand]
    private void OpenProfileFolder(ProfileItemViewModel? item)
    {
        if (Target(item)?.Profile is not { } p) return;
        try
        {
            Directory.CreateDirectory(p.ConfigDir);
            Process.Start(new ProcessStartInfo(SystemTools.Explorer, $"\"{p.ConfigDir}\"") { UseShellExecute = true });
        }
        catch (Exception ex) { _dialogs.ShowError(ex.Message); }
    }

    /// <summary>행 메뉴: 계정 이메일을 클립보드로.</summary>
    [RelayCommand]
    private void CopyEmail(ProfileItemViewModel? item)
    {
        if (Target(item)?.Profile.Email is not { Length: > 0 } email) return;
        if (ClipboardHelper.TrySetText(email)) ShowToast(L.Tr("ToastCopied", email));
    }

    /// <summary>
    /// 행 메뉴의 "최근 세션 이어하기" 목록을 채운다(메뉴가 열릴 때마다). 이미 항목이 있으면 그대로 두고 조용히 갱신하고,
    /// 처음이면 "불러오는 중…" 자리표시자를 먼저 보여준다. 마지막엔 항상 "세션 브라우저에서 모두 보기…".
    /// </summary>
    public async Task LoadRecentSessionsAsync(ProfileItemViewModel item)
    {
        var p = item.Profile;
        if (!item.HasCredentials) return;

        if (item.RecentSessions.Count == 0)
            item.RecentSessions.Add(SessionMenuEntry.Placeholder(SessionMenuEntryKind.Loading));

        bool isActive = p.Id == _store.Data.ActiveProfileId;
        IReadOnlyList<SessionEntry> list = [];
        try { list = await Task.Run(() => _sessions.ListRecentForProfile(p, isActive, RecentSessionsInMenu)); }
        catch { /* 목록을 못 읽어도 메뉴 자체는 뜬다 */ }

        List<SessionMenuEntry> entries = [.. list.Select(e => SessionMenuEntry.For(e, new RelayCommand(() => _ = ResumeAsync(e, p))))];
        if (entries.Count == 0) entries.Add(SessionMenuEntry.Placeholder(SessionMenuEntryKind.Empty));
        entries.Add(SessionMenuEntry.Browse(SessionsCommand));

        // 비웠다 채우지 않고 자리마다 바꾼다: 잠깐이라도 비면 행 메뉴의 하위 메뉴가 닫힌다.
        var shown = item.RecentSessions;
        for (int i = 0; i < entries.Count; i++)
        {
            if (i < shown.Count) shown[i] = entries[i];
            else shown.Add(entries[i]);
        }
        while (shown.Count > entries.Count) shown.RemoveAt(shown.Count - 1);
    }

    /// <summary>세션을 지정 계정으로 이어한다(행 메뉴·트레이 메뉴 공용). 실행됐으면 토스트.</summary>
    public async Task ResumeAsync(SessionEntry entry, Profile dest)
    {
        try
        {
            if (await _launch.ResumeAsync(entry, dest) && !_launch.OpensTabs) ShowToast(L.Tr("ToastResumed", dest.Name));
        }
        catch (Exception ex) { _dialogs.ShowError(ex.Message); }
    }

    /// <summary>
    /// 창 아래쪽에 잠깐 떠 있다 사라지는 안내를 띄운다. 연속 호출하면 마지막 것만 남는다.
    /// 동작 버튼(<paramref name="actionText"/>)을 주면 더 오래 머물고, 마우스를 올려 둔 동안은 사라지지 않는다.
    /// </summary>
    public async void ShowToast(string text, ToastKind kind = ToastKind.Success, string? actionText = null, IRelayCommand? action = null, TimeSpan? duration = null)
    {
        _toastCts?.Cancel();
        var cts = _toastCts = new CancellationTokenSource();
        Toast = text;
        ToastKind = kind;
        ToastActionText = action is null ? null : actionText;
        ToastAction = action is null ? null : new RelayCommand(() => { IsToastVisible = false; action.Execute(null); });
        IsToastVisible = true;
        try
        {
            await Task.Delay(duration ?? (action is null ? ToastDuration : ToastWithActionDuration), cts.Token);
            while (IsToastHovered)
            {
                await Task.Delay(ToastHoverPoll, cts.Token);
                if (!IsToastHovered) await Task.Delay(ToastAfterHover, cts.Token); // 떠난 뒤 잠깐 더 보여 준다(다시 올리면 계속)
            }
            IsToastVisible = false;
        }
        catch (OperationCanceledException) { /* 새 토스트로 교체됨 */ }
    }

    /// <summary>
    /// 기본 로그인(~/.claude)을 쓰는 claude 가 떠 있는지. 격리 창(새 창)·세션 유지 한마디는 다른 설정 폴더를 쓰므로 세지 않는다
    /// — 예전처럼 claude.exe 를 모두 세면 거의 매번 "실행 중인 claude 가 있다"가 떠 경고가 의미를 잃었다.
    /// </summary>
    internal static bool IsClaudeRunning() => ClaudeSessions.LiveCount(AppPaths.ClaudeHome) > 0;

    private static string Join(string sentence, string next) => sentence + (sentence.EndsWith('。') ? "" : " ") + next;

    /// <summary>켜진 채로 바뀐 로그인을 따라오는 것을 확인한 첫 버전.</summary>
    private static readonly Version FollowsLoginVersion = new(2, 1, 358);

    /// <summary>
    /// 기본 계정을 바꿀 때, 이미 떠 있는 claude 에 대해 할 말(없으면 null). claude 는 로그인 파일이 바뀌면 다음 메시지부터 새 로그인을 쓴다
    /// (2.1.358 에서 확인). 그것을 확인하지 못한 옛 버전과, 켜질 때 환경 변수로 읽는 API 키는 다시 시작해야 적용된다고 말한다.
    /// </summary>
    public static string? RunningSwitchNote(Profile? from, Profile to)
    {
        if (!IsClaudeRunning()) return null;
        var live = ClaudeSessions.LiveSessions(AppPaths.ClaudeHome);
        bool follows = from is not { IsApiKey: true } && !to.IsApiKey && live.Count > 0
            && live.All(s => ClaudeCli.ParseVersion(s.Version) is { } v && v >= FollowsLoginVersion);
        return L[follows ? "SwitchNoteLive" : "SwitchNoteRestart"];
    }
}
