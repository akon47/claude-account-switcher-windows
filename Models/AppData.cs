namespace ClaudeAccountSwitcher.Models;

/// <summary>앱 영속 데이터. %APPDATA%\ClaudeAccountSwitcher\profiles.json 에 저장된다.</summary>
public sealed class AppData
{
    public List<Profile> Profiles { get; set; } = [];

    /// <summary>현재 ~/.claude 에 활성화된 프로필 Id (없으면 null).</summary>
    public string? ActiveProfileId { get; set; }

    /// <summary>
    /// 앱이 ~/.claude 에 얹어 둔 API 키의 지문(키 자체가 아니다). 구독 계정으로 돌아갈 때 "앱이 얹은 키"를 알아보고 걷어 내는 데 쓴다 —
    /// 계정 폴더의 설정이 깨졌거나 그 사이 키를 바꿨어도 알아볼 수 있다.
    /// </summary>
    public string? HomeApiKeyFingerprint { get; set; }

    /// <summary>바꾸는 중인 기본 계정. 바꾸다 앱이 꺼졌으면 다음에 켜질 때 마저 바꾼다(평소에는 null).</summary>
    public string? SwitchingToId { get; set; }

    /// <summary>동시 실행 시 마지막으로 선택한 작업 폴더.</summary>
    public string? LastWorkingDir { get; set; }

    /// <summary>최근에 새 창을 띄운 작업 폴더(최근 순, 최대 8개). [새 창 ▾]·트레이 메뉴가 폴더 선택 창 없이 바로 띄운다.</summary>
    public List<string> RecentWorkingDirs { get; set; } = [];

    /// <summary>"이 PC에 로그인된 계정이 목록에 없어요" 안내에서 [무시]한 이메일(같은 계정이면 다시 묻지 않는다).</summary>
    public string? IgnoredHomeEmail { get; set; }

    /// <summary>새 창 실행에 사용할 셸.</summary>
    public ShellKind Shell { get; set; } = ShellKind.PowerShell;

    /// <summary>
    /// 새 창을 관리자 권한(UAC 승격)으로 띄울지. 앱 자신은 일반 권한이라 켜면 실행할 때마다 UAC 창이 뜬다.
    /// 로그인 실행(새 계정 추가/다시 로그인)은 브라우저 인증 때문에 승격하지 않는다.
    /// </summary>
    public bool RunAsAdmin { get; set; }

    /// <summary>
    /// claude 를 따로 뜨는 셸 창 대신 앱의 대화 창 탭으로 열지. 탭 아래에 계정·모델·남은 한도가 보인다.
    /// 관리자 권한 실행(<see cref="RunAsAdmin"/>)이 켜져 있으면 따로 창으로 열린다.
    /// <para>
    /// null = 아직 고른 적 없음: 이 기능이 생기기 전부터 쓰던 사용자다. 꺼진 것으로 다루고(업데이트했다고 쓰던 방식이 바뀌면 안 된다)
    /// 관리 창에 한 번 알려 준다. 처음 설치한 사용자는 켜진 채로 시작한다(<c>ProfileStore.Load</c>).
    /// </para>
    /// </summary>
    public bool? OpenInApp { get; set; }

    /// <summary>
    /// 앱 안 탭에서 Claude 가 일을 마치거나 확인을 기다릴 때 알릴지(그 탭을 보고 있지 않을 때만). 기본 켜짐.
    /// </summary>
    public bool TerminalNotifications { get; set; } = true;

    /// <summary>탭에서 Claude 가 일하는 동안 PC 가 절전으로 들어가지 않게 할지(화면이 꺼지는 것은 막지 않는다). 기본은 꺼짐.</summary>
    public bool KeepAwakeWhileWorking { get; set; }

    /// <summary>
    /// 대화 창의 배치(첫째 = 대화 창, 나머지 = 떼어 낸 창들). 탭이 호스트에서 계속 돌고 있을 때, 앱을 다시 켜면 이 배치대로 되돌려 놓는다.
    /// </summary>
    public List<PaneLayout> TerminalLayout { get; set; } = [];

    /// <summary>대화 창 오른쪽의 작업 패널(작업 목록 · 변경 내용)이 열려 있는지와 그 너비.</summary>
    public bool WorkPanelOpen { get; set; }

    public double? WorkPanelWidth { get; set; }

    /// <summary>
    /// 업데이트하려고 끝날 때 대화 창이 보이고 있었는지. 새 버전으로 다시 켜지면 그랬을 때만 창을 다시 연다(닫아 두고 작은 창만 보던
    /// 사람에게 창이 튀어나오지 않게). 읽고 나면 null 로 비운다 — null 이면 이 값을 모르는 옛 버전에서 올라온 것이라 연다.
    /// </summary>
    public bool? ReopenTerminals { get; set; }

    /// <summary>대화 창 터미널의 글자 크기(pt). null 이면 기본값. 창에서 Ctrl + 휠 · Ctrl+= · Ctrl+- 로 바꾼다.</summary>
    public short? TerminalFontSize { get; set; }

    /// <summary>대화 창 터미널의 글꼴(null = 자동: 이 PC 에 있는 터미널용 글꼴).</summary>
    public string? TerminalFontFamily { get; set; }

    /// <summary>대화 창의 마지막 위치/크기.</summary>
    public WindowPlacement? TerminalWindowPlacement { get; set; }

    /// <summary>"앱을 종료해도 대화는 계속 실행돼요" 안내를 이미 보였는지(최초 1회만).</summary>
    public bool TerminalKeepRunningHintShown { get; set; }

    /// <summary>
    /// PC 를 끄거나 다시 시작해 탭이 사라졌을 때, 다음에 켜지면 같은 자리에 다시 열고 하던 대화를 이을지. 기본 켜짐.
    /// 사용자가 직접 닫은 탭은 다시 열지 않는다.
    /// </summary>
    public bool RestoreTabs { get; set; } = true;

    /// <summary>
    /// 대화가 열려 있는데 대화 창을 닫아 두었을 때, 화면에 작은 창(탭마다 점 하나 + 지금 상태 한 줄)을 띄워 둘지. 기본 켜짐.
    /// 누르면 대화 창이 다시 열린다.
    /// </summary>
    public bool StatusPill { get; set; } = true;

    /// <summary>그 작은 창의 자리(사용자가 끌어 옮긴 곳). null 이면 주 모니터의 오른쪽 아래.</summary>
    public FloatingPlacement? StatusPillPlacement { get; set; }

    /// <summary>"작은 창을 숨겼어요 — 설정에서 끌 수 있어요" 안내를 이미 보였는지(최초 1회만).</summary>
    public bool StatusPillDismissHintShown { get; set; }

    /// <summary>"대화 창을 닫아도 대화는 계속돼요" 안내를 이미 보였는지(최초 1회만).</summary>
    public bool TerminalHideHintShown { get; set; }

    /// <summary>
    /// --dangerously-skip-permissions 부여 여부 기억값.
    /// null 이면 실행할 때마다 사용자에게 묻는다. (true/false 면 그 값을 자동 적용)
    /// </summary>
    public bool? SkipPermissions { get; set; }

    /// <summary>테마: Windows 의 설정을 따라가기(기본) · 밝게 · 어둡게.</summary>
    public Theming.AppTheme Theme { get; set; }

    /// <summary>창 뒤에 까는 유리 배경(Windows 11 22H2 이상). 기본은 없음(불투명한 테마 배경).</summary>
    public Theming.WindowGlass WindowGlass { get; set; }

    /// <summary>표시 언어 컬처(ko-KR/en-US). null 이면 첫 실행 시 윈도우 언어로 결정한다.</summary>
    public string? Language { get; set; }

    /// <summary>
    /// Windows 시작 시 자동 실행 사용자 설정(진짜 값). null = 아직 미초기화(시작 시 레지스트리 상태로 시드).
    /// 레지스트리(HKCU Run)는 업데이트가 구버전 언인스톨러를 돌리면 지워지므로, 이 값을 원본으로 두고
    /// 시작 시 레지스트리를 이 값에 맞춰 복원한다.
    /// </summary>
    public bool? RunAtStartup { get; set; }

    /// <summary>탐색기 우클릭 메뉴 등록 사용자 설정(진짜 값). null = 아직 미초기화. (자동실행과 동일한 복원 로직)</summary>
    public bool? ExplorerMenu { get; set; }

    /// <summary>
    /// 탐색기 메뉴를 Windows 11 새 우클릭 메뉴에도 넣을지(스파스 패키지 등록). 처음 켤 때 UAC 가 한 번 필요해 기본은 꺼짐.
    /// 업데이트로 버전이 바뀌면 시작 시 이 값대로 패키지를 다시 등록한다.
    /// </summary>
    public bool ModernExplorerMenu { get; set; }

    /// <summary>"Windows 11 새 우클릭 메뉴에 표시할 수 있다"는 안내를 이미 보여줬는지(최초 1회만). 옵션을 직접 켜고 꺼도 true 가 된다.</summary>
    public bool ModernMenuHintShown { get; set; }

    /// <summary>동시 실행 시 claude 하단에 계정 상태줄(👤 이메일·플랜·이름·세션%)을 설치할지. 기본 켜짐.</summary>
    public bool StatusLine { get; set; } = true;

    /// <summary>시작 시·주기적으로 GitHub 릴리스에서 새 버전을 확인할지. 끄면 트레이/설정의 수동 확인만 동작.</summary>
    public bool AutoUpdateCheck { get; set; } = true;

    /// <summary>
    /// 자동으로 업데이트: 새 버전을 미리 받아 서명까지 확인해 두고, 앱이 켜질 때(PC 를 켠 직후 등) 창을 띄우기 전에 묻지 않고 바꿀지.
    /// 사용자가 앱의 창을 쓰고 있을 때는 바꾸지 않는다. 처음 설치하면 켜짐(<c>ProfileStore.Load</c>), 쓰던 사용자는 꺼짐(알리기만 한다).
    /// </summary>
    public bool AutoInstallUpdates { get; set; }

    /// <summary>켜질 때 알아서 설치해 본 버전. 설치했는데도 버전이 그대로면(실패) 켤 때마다 되풀이하지 않으려고 적어 둔다.</summary>
    public string? AutoInstallTriedVersion { get; set; }

    /// <summary>
    /// claude 를 띄우기 직전에 새 버전이 있으면 먼저 업데이트할지(네이티브 설치만). 기본 켜짐 —
    /// 그래야 새 창이 최신 버전으로 열리고 "업데이트를 설치했으니 다시 시작하라"는 안내가 뜨지 않는다.
    /// </summary>
    public bool AutoUpdateCli { get; set; } = true;

    /// <summary>
    /// 대화 기록 보관 기간(일). Claude Code 의 cleanupPeriodDays 를 모든 계정 설정에 이 값으로 맞춘다.
    /// null = Claude 기본값(30일)을 따르고 앱은 손대지 않는다. 자세한 규칙은 SessionRetention.
    /// </summary>
    public int? SessionRetentionDays { get; set; }

    /// <summary>예전에 고른 보관 기간 가운데 아직 걷어 내지 못한 폴더가 있을 수 있는 것. 고른 적이 없으면 null.</summary>
    public RetentionCleanup? RetentionCleanup { get; set; }

    /// <summary>
    /// ~/.claude 의 지침·스킬·에이전트·명령·규칙·MCP 서버를 모든 계정에서 쓰게 할지(<c>SharedConfig</c>). null = 아직 고른 적 없음(꺼진 것으로
    /// 다루고 관리 창에 한 번 알린다). 처음 설치한 사용자는 켜진 채로 시작한다.
    /// </summary>
    public bool? ShareConfig { get; set; }

    /// <summary>폴더마다 정해 둔 계정. 하위 폴더도 따른다(가장 가까운 상위 폴더의 것).</summary>
    public List<FolderAccount> FolderAccounts { get; set; } = [];

    /// <summary>한도가 얼마 남지 않았을 때 미리 알릴지. 기본 켜짐.</summary>
    public bool LowUsageAlerts { get; set; } = true;

    /// <summary>
    /// 기본 계정의 한도가 거의 바닥나면 가장 여유 있는 구독 계정을 기본 계정으로 바꿀지(<c>AccountAdvisor.SwitchTarget</c>). 기본은 꺼짐 —
    /// 계정을 스스로 바꾸는 일이라 사용자가 켰을 때만 한다. 앱 안의 탭은 탭마다 계정이 정해져 있어 영향을 받지 않는다.
    /// </summary>
    public bool AutoSwitchDefault { get; set; }

    /// <summary>보고 있지 않은 탭의 권한 확인을 화면 구석의 창에서 바로 답할 수 있게 할지. 기본 켜짐.</summary>
    public bool ApproveFromPopup { get; set; } = true;

    /// <summary>"이 버전 건너뛰기"로 고른 앱 버전(자동 확인에서 이 버전은 다시 알리지 않는다).</summary>
    public string? SkippedUpdateVersion { get; set; }

    /// <summary>관리 창의 마지막 위치/크기. 다음에 열 때 같은 자리에 복원한다.</summary>
    public WindowPlacement? MainWindowPlacement { get; set; }

    /// <summary>"창을 닫아도 트레이에서 계속 실행됩니다" 안내를 이미 보였는지(최초 1회만).</summary>
    public bool CloseToTrayHintShown { get; set; }
}

/// <summary>앱이 설정 폴더들에 써 둔 보관 기간 값과, 이미 걷어 낸 폴더. 배열은 통째로 바꾼다(저장하는 사이에 고쳐지지 않게).</summary>
public sealed class RetentionCleanup
{
    public int[] Values { get; set; } = [];
    public string[] Done { get; set; } = [];
}
