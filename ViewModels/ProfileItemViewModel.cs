using System.Collections.ObjectModel;
using ClaudeAccountSwitcher.Localization;
using ClaudeAccountSwitcher.Models;
using ClaudeAccountSwitcher.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ClaudeAccountSwitcher.ViewModels;

/// <summary>행 상태 표시등(왼쪽 동그라미)이 나타내는 계정 상태.</summary>
public enum AccountStatus
{
    /// <summary>저장된 자격증명이 아예 없다.</summary>
    NeedLogin,

    /// <summary>자격증명 보관 중(기본 계정이 아님).</summary>
    SignedIn,

    /// <summary>현재 ~/.claude 에 적용된 계정(터미널의 claude 가 쓰는 기본 계정).</summary>
    Active,

    /// <summary>자격증명은 있지만 토큰이 만료·폐기됐다 → 다시 로그인해야 한다.</summary>
    Expired,
}

/// <summary>남은 한도 색 구간. Unknown = 미조회/해당없음.</summary>
public enum SessionLevel { Unknown, High, Medium, Low }

/// <summary>
/// ListView 표시용 프로필 행. 목록을 다시 읽을 때 같은 계정의 행은 버리지 않고 <see cref="Sync"/> 로 값만 바꾼다
/// (스크롤·선택·열린 메뉴·이름 편집이 창을 다시 볼 때마다 끊기지 않게). 행 메뉴의 명령은 <see cref="Owner"/> 에 위임한다.
/// </summary>
public sealed partial class ProfileItemViewModel : ObservableObject
{
    private static LocalizationManager L => LocalizationManager.Instance;

    public required Profile Profile { get; init; }

    /// <summary>행 컨텍스트 메뉴/버튼이 호출하는 명령의 소유자(메인 VM).</summary>
    public required MainViewModel Owner { get; init; }

    /// <summary>기본 계정(~/.claude 에 적용된 계정)인지.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSwitch))]
    private bool _isActive;

    /// <summary>자격증명이 저장돼 있는지(전환/실행/세션 메뉴 활성 조건).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSwitch))]
    private bool _hasCredentials;

    /// <summary>행의 [전환] 버튼을 보일지: 로그인된 다른 계정일 때만(기본 계정 행은 상태 칸이 "기본 계정"이라 버튼이 필요 없다).</summary>
    public bool CanSwitch => HasCredentials && !IsActive && StatusKind != AccountStatus.Expired;

    public string Name => Profile.Name;

    /// <summary>인라인 이름 편집 버퍼. 확정 시 RenameProfile 이 이 값으로 프로필 이름을 바꾼다.</summary>
    [ObservableProperty]
    private string _editName = "";

    /// <summary>지금 이름을 고치는 중인지(이름 칸이 알려 준다). 그동안은 밖에서 바뀐 이름으로 덮지 않는다.</summary>
    [ObservableProperty]
    private bool _isEditingName;

    // 고치기가 끝났다(확정했든 그만두었든): 칸에는 실제 이름이 보인다 — 고치는 사이 이름이 바뀌었거나, 앞뒤 빈칸이 다듬어졌을 수 있다.
    partial void OnIsEditingNameChanged(bool value)
    {
        if (!value) EditName = Profile.Name;
    }

    /// <summary>true 가 되면 이름 칸이 편집 모드로 들어간다("이름 바꾸기" 메뉴·F2).</summary>
    [ObservableProperty]
    private bool _isRenameRequested;

    /// <summary>API 키로 쓰는 계정인지. 구독 전용 칸(남은 한도·자동 시작·로그인 만료)은 이 계정에 맞는 말로 바꿔 보여 준다.</summary>
    public bool IsApiKey => Profile.IsApiKey;

    /// <summary>구독으로 로그인하는 계정인지(구독 전용 메뉴 항목을 보일지).</summary>
    public bool IsSubscription => !Profile.IsApiKey;

    /// <summary>이름 아래 둘째 줄: 구독은 이메일, API 키 계정은 연결 서버(예: api.anthropic.com).</summary>
    public string Subtitle => IsApiKey ? Profile.ApiHost : string.IsNullOrEmpty(Profile.Email) ? "—" : Profile.Email;

    /// <summary>둘째 줄 꼬리: API 키 계정의 키 끝자리(" · …ab12"). 같은 서버의 키 여럿을 구분한다. 칸이 좁아도 잘리지 않는다.</summary>
    public string SubtitleTail => IsApiKey && Profile.ApiKeyHint is { Length: > 1 } hint ? $" · {hint}" : "";

    // ---------------- 플랜 뱃지 ----------------
    public string PlanLabel => Profile.PlanLabel;
    public PlanKind PlanKind => PlanFormatter.KindOf(PlanLabel);

    // ---------------- 상태 표시등 ----------------

    /// <summary>상태 표시등 종류. 사용량 조회에서 토큰 만료가 확인되면 Expired 로 바뀐다.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanKeepAlive), nameof(KeepAliveTipEffective), nameof(NeedsLoginAction), nameof(LoginActionText), nameof(CanSwitch), nameof(IsLoginExpiringSoon))]
    private AccountStatus _statusKind;

    /// <summary>상태 텍스트(기본 계정 / 로그인됨 / 로그인 필요 / 다시 로그인 필요).</summary>
    [ObservableProperty]
    private string _status = "";

    /// <summary>로그인이 필요한 상태면 상태 칸에 글 대신 바로 누를 수 있는 링크("로그인하기" / "다시 로그인")를 둔다.</summary>
    public bool NeedsLoginAction => StatusKind is AccountStatus.NeedLogin or AccountStatus.Expired;

    public string LoginActionText => L[IsApiKey ? "StatusKeyAction" : StatusKind == AccountStatus.Expired ? "StatusReloginAction" : "StatusLoginAction"];

    /// <summary>행 메뉴에서 로그인 정보를 고치는 항목의 글자: 구독은 "다시 로그인…", API 키 계정은 "API 키·주소 바꾸기…".</summary>
    public string ReloginMenuText => L[IsApiKey ? "CtxEditApiKey" : "CtxRelogin"];

    private const int LoginWarnDays = 10;

    /// <summary>로그인이 끝나기까지 남은 날(올림). 모르면 null.</summary>
    public int? LoginDaysLeft => Profile.LoginExpiresAt is { } at
        ? Math.Max(0, (int)Math.Ceiling((at - DateTime.Now).TotalDays))
        : null;

    /// <summary>
    /// 로그인이 곧 끝난다(10일 이내) — 상태 칸 아래에 주황 "로그인 N일 남음" 링크(누르면 다시 로그인).
    /// Claude Code 를 써도 로그인 만료일은 늘어나지 않으므로 미리 알려 준다.
    /// </summary>
    public bool IsLoginExpiringSoon => HasCredentials && !NeedsLoginAction && LoginDaysLeft is <= LoginWarnDays;

    public string LoginExpiryText => LoginDaysLeft switch
    {
        null => "",
        0 => L["LoginEndsToday"],
        { } d => L.Tr("LoginEndsIn", d),
    };

    public string LoginExpiryTip => Profile.LoginExpiresAt is { } at ? L.Tr("LoginEndsTip", at.ToString("g")) : "";

    /// <summary>행 전체 툴팁: 이메일·조직·플랜·마지막 사용. API 키 계정은 주소·키 끝자리·모델·마지막 사용.</summary>
    public string RowTip
    {
        get
        {
            List<string> lines = [];
            if (IsApiKey)
            {
                lines.Add(L.Tr("TipApiEndpoint", Profile.ApiBaseUrl is { Length: > 0 } url ? url : "https://" + ApiKeyAccount.DefaultHost));
                if (Profile.ApiKeyHint is { Length: > 0 } hint) lines.Add(L.Tr(Profile.ApiUsesBearer ? "TipApiToken" : "TipApiKey", hint));
                if (Profile.ApiModel is { Length: > 0 } model) lines.Add(L.Tr("TipApiModel", model));
                lines.Add(L.Tr("TipLastUsed", Profile.LastUsed is { } used ? used.ToString("g") : L["TipNever"]));
                return string.Join('\n', lines);
            }

            if (!string.IsNullOrEmpty(Profile.Email)) lines.Add(Profile.Email);
            if (!string.IsNullOrEmpty(Profile.OrganizationName)) lines.Add(L.Tr("TipOrg", Profile.OrganizationName));
            if (PlanLabel != "—") lines.Add(L.Tr("TipPlan", PlanLabel));
            lines.Add(L.Tr("TipLastUsed", Profile.LastUsed is { } t ? t.ToString("g") : L["TipNever"]));
            if (Profile.LoginExpiresAt is { } exp) lines.Add(L.Tr("TipLoginEnds", exp.ToString("d")));
            return string.Join('\n', lines);
        }
    }

    // ---------------- 세션 자동 유지 ----------------

    /// <summary>세션 자동 유지가 켜져 있는지(알약이 "꺼짐"인지 방식 요약인지).</summary>
    [ObservableProperty]
    private bool _keepAlive;

    /// <summary>이 플랜에 5시간 세션 창이 있는지. null = 아직 모름. false(인증된 Ultra)면 세션 유지가 의미 없어 비활성.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanKeepAlive), nameof(KeepAliveTipEffective))]
    private bool? _hasSessionWindow;

    /// <summary>로그인된 구독 계정이고 5시간 창이 있는 플랜일 때만 자동 유지 가능(API 키 계정엔 5시간 한도가 없다).</summary>
    public bool CanKeepAlive => IsSubscription && StatusKind != AccountStatus.NeedLogin && HasSessionWindow != false;

    /// <summary>알약 글자: 꺼져 있으면 "꺼짐", 켜져 있으면 방식 요약("항상" / "11:00부터 4번").</summary>
    [ObservableProperty]
    private string _keepAliveSummary = "";

    /// <summary>세션 유지 방식 상세 툴팁(시간표면 창 시작·리셋 시각과 다음 시작 예정).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(KeepAliveTipEffective))]
    private string? _keepAliveTip;

    /// <summary>실제 툴팁: 5시간 창이 없는 플랜이면 그 설명으로 대체한다.</summary>
    public string? KeepAliveTipEffective => HasSessionWindow == false ? L["TipKeepAliveNoSession"] : KeepAliveTip;

    // ---------------- 한도 ----------------

    /// <summary>남은 한도 표시 텍스트(예: "73%" / "주간 85%"). 비동기 조회가 끝나면 갱신된다.</summary>
    [ObservableProperty]
    private string _sessionRemaining = "…";

    /// <summary>남은 비율(0~100). null = 미조회/해당없음. 색 구간(SessionLevel)을 결정한다.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SessionLevel))]
    private double? _sessionPercent;

    /// <summary>지금 것이 아닐 수 있는 값이다(초기화가 지났거나 한참 새로 받지 못했다) — 흐리게, 색 없이 보인다.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SessionLevel))]
    private bool _isUsageOutdated;

    public SessionLevel SessionLevel => SessionPercent switch
    {
        _ when IsUsageOutdated => SessionLevel.Unknown,
        null => SessionLevel.Unknown,
        >= 50 => SessionLevel.High,
        >= 20 => SessionLevel.Medium,
        _ => SessionLevel.Low,
    };

    /// <summary>리셋까지 남은 시간 표시(예: "↻ 2시간 13분"). 빈 문자열이면 표시하지 않는다.</summary>
    [ObservableProperty]
    private string _sessionResetsIn = "";

    /// <summary>리셋 카운트다운 툴팁(예: "2시간 13분 후 세션 초기화 …"). null 이면 툴팁 없음.</summary>
    [ObservableProperty]
    private string? _sessionResetsTip;

    /// <summary>한도 상세 툴팁(세션·주간·모델별). null 이면 툴팁 없음.</summary>
    [ObservableProperty]
    private string? _usageTip;

    /// <summary>모델별 범위 한도 중 경고 단계가 있어 ⚠ 를 붙일지.</summary>
    [ObservableProperty]
    private bool _hasUsageWarning;

    // ---------------- 메뉴 ----------------

    /// <summary>행 메뉴의 "최근 대화 이어하기" 항목. 메뉴가 열릴 때 <see cref="LoadRecentSessionsCommand"/> 가 채운다.</summary>
    public ObservableCollection<SessionMenuEntry> RecentSessions { get; } = [];

    /// <summary>[새 창 ▾] 메뉴: 최근 작업 폴더 + "다른 폴더 선택…". 열릴 때 <see cref="LoadLaunchMenuCommand"/> 가 채운다.</summary>
    public ObservableCollection<SessionMenuEntry> LaunchMenu { get; } = [];

    [RelayCommand]
    private Task LoadRecentSessions() => Owner.LoadRecentSessionsAsync(this);

    [RelayCommand]
    private void LoadLaunchMenu() => Owner.FillLaunchMenu(this);

    /// <summary>
    /// 스토어의 최신 상태를 행에 옮긴다(새 행이면 처음 채우고, 있던 행이면 바뀐 값만). 사용자가 이름을 편집하는 중이면
    /// 이름은 건드리지 않는다.
    /// </summary>
    public void Sync(bool isActive, bool hasCredentials, AccountStatus kind, string status, bool keepAlive, string keepAliveSummary, string? keepAliveTip)
    {
        IsActive = isActive;
        HasCredentials = hasCredentials;
        StatusKind = kind;
        Status = status;
        KeepAlive = keepAlive;
        KeepAliveSummary = keepAliveSummary;
        KeepAliveTip = keepAliveTip;

        if (!IsEditingName) EditName = Profile.Name;

        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(Subtitle));
        OnPropertyChanged(nameof(SubtitleTail));
        OnPropertyChanged(nameof(ReloginMenuText));
        OnPropertyChanged(nameof(PlanLabel));
        OnPropertyChanged(nameof(PlanKind));
        OnPropertyChanged(nameof(RowTip));
        OnPropertyChanged(nameof(LoginActionText));
        OnPropertyChanged(nameof(IsLoginExpiringSoon));
        OnPropertyChanged(nameof(LoginExpiryText));
        OnPropertyChanged(nameof(LoginExpiryTip));
    }
}
