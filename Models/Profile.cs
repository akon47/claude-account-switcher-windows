using System.IO;
using System.Text.Json.Serialization;
using ClaudeAccountSwitcher.Services;

namespace ClaudeAccountSwitcher.Models;

/// <summary>
/// 하나의 Claude 계정 = 하나의 프로필. 각 프로필은 자기만의 격리된 설정 폴더(CLAUDE_CONFIG_DIR)를 가진다.
/// </summary>
public sealed class Profile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";

    /// <summary>아직 이름을 정하지 않은 새 계정("새 계정"). 로그인이 끝나면 계정 정보로 이름을 붙인다 — 그 사이 앱을 껐다 켜도 잊지 않게 적어 둔다.</summary>
    public bool AwaitsName { get; set; }

    /// <summary>로그인 방법. 구독(기본)이면 아래 구독 정보가, API 키면 <see cref="ApiBaseUrl"/> 쪽이 의미가 있다.</summary>
    public AccountKind Kind { get; set; }

    /// <summary>
    /// API 키 계정이 연결하는 주소(ANTHROPIC_BASE_URL). null 이면 Anthropic. 표시용 사본이고, 진짜 값은 계정 폴더
    /// settings.json 의 env 에 있다(<see cref="ApiKeyAccount"/>) — 새로 고칠 때 그쪽에서 다시 읽는다.
    /// </summary>
    public string? ApiBaseUrl { get; set; }

    /// <summary>API 키의 끝자리 표시("…ab12"). 키 자체는 profiles.json 에 두지 않는다.</summary>
    public string? ApiKeyHint { get; set; }

    /// <summary>API 키를 Authorization: Bearer 로 보내는지(ANTHROPIC_AUTH_TOKEN). 아니면 x-api-key(ANTHROPIC_API_KEY).</summary>
    public bool ApiUsesBearer { get; set; }

    /// <summary>API 키 계정이 쓸 모델(ANTHROPIC_MODEL). null 이면 Claude Code 기본.</summary>
    public string? ApiModel { get; set; }

    public string? SubscriptionType { get; set; }
    public string? RateLimitTier { get; set; }

    /// <summary>서버가 준 플랜 표시 이름(예: "Ultra"). 없으면 등급으로 추정한다. <see cref="PlanType"/> 과 같은 출처의 값이다.</summary>
    public string? PlanDisplayName { get; set; }

    /// <summary>
    /// 서버가 알려 준 지금의 플랜 종류(organization_type: claude_pro / claude_max …)와 등급. 로그인 때 자격증명에 굳은
    /// subscriptionType 은 업그레이드·다운그레이드 뒤에도 그대로라, 이 값이 있으면 이것을 쓴다(claude 자신도 서버 값으로 보여 준다).
    /// 출처는 앱이 직접 조회한 oauth/profile 이나 claude 가 받아 둔 oauthAccount 중 <see cref="PlanCheckedAt"/> 이 더 최근인 쪽.
    /// </summary>
    public string? PlanType { get; set; }

    public string? PlanTier { get; set; }

    /// <summary><see cref="PlanType"/> 을 서버에서 받은 시각(UTC).</summary>
    public DateTime? PlanCheckedAt { get; set; }

    public DateTime? LastUsed { get; set; }

    // 계정 식별 정보 (oauthAccount 에서 가져온다)
    public string? Email { get; set; }
    public string? DisplayName { get; set; }
    public string? OrganizationName { get; set; }

    /// <summary>
    /// 세션(5시간) 자동 유지. 켜면 백그라운드 감시자가 이 계정의 5시간 창이 리셋되는 즉시
    /// claude 에 한마디(headless)를 보내 새 5시간 창을 곧바로 시작시킨다. profiles.json 에 영속.
    /// </summary>
    public bool KeepSessionAlive { get; set; }

    /// <summary>
    /// 세션 자동 유지의 시간표(원하는 첫 리셋 시각 + 하루 창 개수). null 이면 "항상" 모드
    /// (창이 리셋되는 즉시 24시간 내내 재시작). <see cref="KeepSessionAlive"/> 가 켜져 있을 때만 의미가 있다.
    /// </summary>
    public KeepAliveSchedule? KeepAliveSchedule { get; set; }

    /// <summary>이 프로필 전용 격리 설정 폴더. 동시 실행 시 CLAUDE_CONFIG_DIR 로 사용.</summary>
    [JsonIgnore]
    public string ConfigDir => Path.Combine(AppPaths.ProfilesDir, Id);

    /// <summary>이 프로필이 보관하는 자격증명 파일 경로.</summary>
    [JsonIgnore]
    public string CredentialsPath => Path.Combine(ConfigDir, ".credentials.json");

    /// <summary>격리 로그인 시 claude 가 만드는 설정 파일(여기 oauthAccount 가 들어있음).</summary>
    [JsonIgnore]
    public string ClaudeJsonPath => Path.Combine(ConfigDir, ".claude.json");

    /// <summary>전환 시 ~/.claude.json 에 써넣을 oauthAccount 원본 보관 파일.</summary>
    [JsonIgnore]
    public string OAuthAccountPath => Path.Combine(ConfigDir, "oauthAccount.json");

    [JsonIgnore]
    public bool IsApiKey => Kind == AccountKind.ApiKey;

    /// <summary>API 키 계정이 연결하는 서버 이름(예: api.anthropic.com, gateway.example.com:8443).</summary>
    [JsonIgnore]
    public string ApiHost => ApiKeyAccount.HostOf(ApiBaseUrl);

    /// <summary>이름 옆에 붙여 계정을 구분하는 정보: 구독은 이메일, API 키는 연결 서버. 모르면 null.</summary>
    [JsonIgnore]
    public string? Identity => IsApiKey ? ApiHost : string.IsNullOrEmpty(Email) ? null : Email;

    /// <summary>표시용 플랜 라벨("Pro" / "Max" / "Ultra" …, API 키 계정은 "API").</summary>
    [JsonIgnore]
    public string PlanLabel => IsApiKey ? PlanFormatter.ApiLabel
        : PlanType is { Length: > 0 } ? PlanFormatter.Format(PlanType, PlanTier, PlanDisplayName)
        : PlanFormatter.Format(SubscriptionType, RateLimitTier, PlanDisplayName);

    /// <summary>로그인이 끝나는 시각(자격증명의 refreshTokenExpiresAt, 현지 시각). 모르면 null. 시작할 때 파일에서 다시 읽는다.</summary>
    [JsonIgnore]
    public DateTime? LoginExpiresAt { get; set; }

    /// <summary>마지막 사용량 조회 결과. 네트워크 조회 결과의 메모리 캐시(영속 안 함). null = 미조회/실패.</summary>
    [JsonIgnore]
    public SessionUsage? LastUsage { get; set; }

    /// <summary>
    /// 저장된 자격증명이 더 이상 유효하지 않음(토큰 갱신 거부 = 다시 로그인 필요).
    /// 사용량 조회 결과에서 판정하는 메모리 캐시(영속 안 함).
    /// </summary>
    [JsonIgnore]
    public bool NeedsRelogin { get; set; }

    /// <summary>
    /// 로그인돼 있지만 앱이 읽을 수 있는 파일이 아닌 곳(Windows 자격 증명 관리자)에 있다. 새 창·탭은 되지만 전환과 사용량 조회는 할 수 없다.
    /// <see cref="CredentialStoreCheck"/> 가 claude 에 물어 채우는 메모리 값(영속 안 함).
    /// </summary>
    [JsonIgnore]
    public bool LoginOutOfReach { get; set; }
}
