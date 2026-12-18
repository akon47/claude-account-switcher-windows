# CLAUDE.md — Claude Account Switcher 작업 인수인계

> 이 파일은 다른 세션/계정에서 작업을 이어가기 위한 컨텍스트다. Claude Code는 이 폴더에서
> 작업할 때 이 파일을 자동으로 읽는다. (저장소: https://github.com/akon47/claude-account-switcher-windows)

## 무엇을 만드는가

**Claude Account Switcher** — 여러 **Claude Code(CLI) 계정**을 Windows에서
전환·동시 실행하는 **시스템 트레이 앱**.

- 각 계정 = "프로필" = 자기만의 격리 설정 폴더(`%APPDATA%\ClaudeAccountSwitcher\profiles\<id>\`).
- **전환(Switch)**: 프로필의 자격증명을 `~/.claude`로 복사 → 평소 `claude`가 그 계정으로 동작.
- **동시 실행(Concurrent)**: 새 터미널을 `CLAUDE_CONFIG_DIR=<프로필폴더>`로 띄워 병렬 사용.

## 기술 스택 / 핵심 사실

- **.NET 9 WPF** (`net9.0-windows`). 네임스페이스 `ClaudeAccountSwitcher`, 어셈블리/exe `Claude-Account-Switcher`.
- **MVVM**: `Microsoft.Extensions.DependencyInjection`(MS IoC) + `CommunityToolkit.Mvvm`
  (`ObservableObject`/`[ObservableProperty]`/`[RelayCommand]`). App.xaml.cs가 합성 루트(DI 컨테이너 구성).
- **다크 테마**(자체 디자인): `Theme/` 리소스 사전. 배경 `#1E1E1F` / 컨트롤 `#212121` / 액센트 Azure `#0078D4`.
  커스텀 타이틀바(WindowChrome)·다크 컨트롤 스타일 전부 스톡 WPF 대상으로 디커플드.
- 트레이: **H.NotifyIcon.Wpf `2.3.2` 핀 고정**. (주의) 2.4.x는 net9 자산을 빼고 net10만 제공 →
  net462로 폴백되어 런타임 로드 실패. **버전 올리지 말 것** (올리려면 TFM 확인 필수).
- Claude 인증 구조 (중요):
  - 토큰: `~/.claude/.credentials.json` 의 `claudeAiOauth` (accessToken/refreshToken…).
    accessToken은 `sk-ant-` **불투명 토큰(JWT 아님)** → 토큰에서 이메일 못 뽑음.
  - 계정 정보(이메일): `~/.claude.json` 의 `oauthAccount` (emailAddress/displayName/organizationName…).
  - `CLAUDE_CONFIG_DIR=X` 설정 시 **X 폴더 안에 전부** 생성됨 (`.credentials.json` + `.claude.json` + projects/…).
    → 격리 로그인 프로필의 이메일은 `<프로필폴더>/.claude.json` 에서 읽는다.
- **전환은 두 파일을 모두 손댄다**: `.credentials.json` 교체 + `~/.claude.json`의 `oauthAccount`도
  대상 계정 것으로 패치(백업 후). 안 그러면 Claude `/status` 표시가 어긋남.
- **다국어(14개)**: `Localization/<culture>.json`. 하드코딩 목록 없음 — `LocalizationManager`가 런타임에
  **exe 옆 `locale\` 폴더**의 `*.json`을 스캔(`AppContext.BaseDirectory\locale`). exe에 임베드하지 않는다 —
  csproj가 `Localization\*.json`을 `Content`(TargetPath=`locale\…`, `ExcludeFromSingleFile`)로 출력 폴더에
  복사하고, 인스톨러 `File /r`가 설치 폴더로 옮긴다. 각 JSON이 `_culture`/`_name` 메타를 품는다.
  **언어 추가 = 설치 폴더 `locale\`에 JSON 1개 떨궈 넣기(재컴파일 불필요)** 또는 `Localization\`에 추가 후 빌드.
  첫 실행 시 윈도우 UI 언어로 자동 선택.
- **자동 업데이트**: `Services/UpdateService.cs` 가 GitHub `releases/latest` 태그를 현재 어셈블리 버전과
  비교 → 새 버전이면 `*Setup.exe` 자산을 받아 인스톨러 실행(켜자마자 1회 + 6시간마다, 실패하면 30초~30분 간격 재시도, 트레이·설정의 수동 확인).
  **알림은 한 번에 한 군데**(Simple Remote Desktop·SimpleVPN 과 같은 흐름): 관리 창이 보이면 안내 띠 [나중에][업데이트] → 나중에/창을 닫으면
  제목 표시줄 배지 → 창이 숨어 있으면 트레이 알림. 어디를 눌러도 `Views/UpdateWindow` 하나가 확인→안내→받기(속도·남은 시간)→적용을 잇는다.
  "바뀐 점"은 릴리스 본문(release.yml 이 직전 태그부터의 커밋으로 만든다)을 `Services/ReleaseNotes.cs` 가 다듬어 보여 준다.
  **업데이트 모드(0.15.1)**: 인스톨러를 `/UPDATE`(관리 창이 열려 있었으면 `/SHOW` 도)로 띄운다 — Setup.nsi 가 시작·마침 페이지를
  건너뛰고(MUI_PAGE_CUSTOMFUNCTION_PRE → Abort) 진행 막대만 보이며(SetDetailsView hide), 앱의 단일 인스턴스 뮤텍스가 풀릴 때까지
  최대 10초 기다렸다가(남아 있으면 taskkill) 설치하고, SetAutoClose 로 닫은 뒤 `.onInstSuccess` 에서 앱을 `--updated [--show]` 로
  다시 띄운다(앱은 "N 버전으로 업데이트했어요" 알림). 사용자가 직접 실행한 인스톨러는 예전처럼 안내 페이지가 나온다.
  0.15.0 이하 앱은 `/UPDATE` 를 모르니 그 버전에서 올라올 때 한 번은 예전 마법사가 뜬다.
  **인스톨러·언인스톨러에서 앱을 끝낼 때 `taskkill /T` 금지(0.15.1 수정)**: 앱이 띄운 새 창(PowerShell·cmd → claude)은 앱의 자식
  프로세스라, 트리째 끝내면 업데이트·제거할 때마다 사용자가 열어 둔 claude 대화가 전부 꺼졌다(0.15.0 까지 실제로 그랬고,
  0.15.1 시험 중에도 이 세션이 그렇게 꺼졌다). `taskkill /F /IM <exe>` 로 앱만 끝낸다 — 자식 창은 부모가 죽어도 살아 있다.
- **버전**: csproj `<Version>`(현재 0.17.0). CI는 `vX.Y.Z` 태그에서 버전을 주입(`build-installer.ps1 -Version`).
- **플랜 이름(2026-10-30 변경)**: Max 5x → **Max**, Max 20x → **Ultra**. 자격증명의 `subscriptionType`/`rateLimitTier`
  는 그대로(`max` / `default_claude_max_20x`)이고 `oauthAccount.planDisplayName`("Ultra")이 새로 들어온다.
  `PlanFormatter` 는 표시 이름이 있으면 그대로, 없으면 등급으로 추정(20x→Ultra, 5x/없음→Max). `claude_` 접두(서버 값)도 받는다.
- **플랜은 서버 값으로(0.15.0)**: 자격증명의 `subscriptionType` 은 **로그인 때 값에 머문다** — Pro→Max 로 올려도 계속 pro
  (사용자가 실제로 겪음). 그래서 사용량 조회 때 `GET api.anthropic.com/api/oauth/profile`(같은 토큰·헤더)의
  `organization.organization_type`(claude_pro / claude_max …)·`rate_limit_tier` 를 함께 받아 `Profile.PlanType/PlanTier/PlanCheckedAt` 에
  둔다(profiles.json). claude 가 받아 둔 `oauthAccount.organizationType`(+`profileFetchedAt`)은 더 최근일 때만 쓰는 차선.
  `PlanLabel` = PlanType 이 있으면 그것, 없으면 자격증명. `account.has_claude_max/pro` 도 응답에 있다.
- **로그인 만료일(0.15.0)**: `claudeAiOauth.refreshTokenExpiresAt`(ms) — **써도 늘어나지 않는다**(문서·바이너리 확인). 10일 안이면
  목록 상태 칸 아래 "로그인 N일 남음"(누르면 다시 로그인). 다시 로그인은 `claude auth login --email <이메일>`(이메일 미리 채움).
- **인증된 Ultra 는 5시간 세션 창이 없다**: usage 응답이 `five_hour: null` + `seven_day` 만 온다. `UsageService` 는
  이를 `SessionUsage.HasSessionWindow=false` 로 다루고(예전엔 통째로 버려 "—"만 보였음), 목록은 "주간 NN%"를 주 표시로,
  세션 자동 유지는 비활성(체크박스 잠금 + 감시자 스킵), 상태줄 ps1 도 `seven_day` 로 폴백한다.
  응답의 `limits[]`(모델별 `weekly_scoped`, severity)도 읽어 툴팁에 보여주고 경고면 ⚠ 를 붙인다.

- **API 키 계정(0.17.0, 이슈 #1)**: 구독 로그인 대신 **API 키(+연결 주소·모델)** 로 쓰는 계정. `Profile.Kind = AccountKind.ApiKey`.
  키는 **계정 폴더 `settings.json` 의 `env`** 한 곳에만 둔다(`ANTHROPIC_API_KEY` 또는 Bearer 면 `ANTHROPIC_AUTH_TOKEN`,
  `ANTHROPIC_BASE_URL`, `ANTHROPIC_MODEL`) — claude 가 격리 폴더에서도 세션마다 읽으므로 새 창·이어하기는 구독 계정과 같은
  실행 경로를 그대로 쓴다(명령줄·profiles.json 에 키를 싣지 않는다; profiles.json 엔 표시용 끝자리·주소·모델만).
  env 의 다른 변수는 건드리지 않으므로 고급 사용자는 그 파일에 변수를 더 적어 쓸 수 있다. `Services/ApiKeyAccount.cs` 한곳.
  - **키 승인**: 대화형 claude 는 처음 보는 `ANTHROPIC_API_KEY` 를 "Do you want to use this API key?"(**기본 선택이 No**)로
    되묻고, 거절하면 구독 로그인 화면으로 간다. 그래서 `.claude.json` 의 `customApiKeyResponses.approved` 에 **키 끝 20자**를
    미리 올린다(`ClaudeConfig.ApproveApiKey`, 저장할 때 + 실행 직전). `ANTHROPIC_AUTH_TOKEN` 은 묻지 않는다.
    새 폴더의 온보딩(테마·보안 안내)은 그대로 한 번 뜨고, 승인돼 있으면 로그인 단계는 건너뛴다(2.1.352 에서 화면으로 확인).
  - **전환**: `~/.claude/settings.json` 의 env 에 같은 네 변수를 통째로 맞춘다(바꾸기 전 파일은 `backups\home-settings-*.json`).
    **`~/.claude` 의 구독 로그인은 지우지 않는다** — 키가 로그인보다 우선하고(확인함) 되돌릴 때 잃는 것이 없다.
    구독 계정으로 돌아갈 때·기본이던 API 키 계정을 지울 때는 거기 있는 키가 **앱에 등록된 계정의 키일 때만** 걷어 낸다
    (사용자가 직접 넣은 키는 보존). API 키 계정에서 떠날 때는 `~/.claude` 의 자격증명을 그 계정 폴더로 되돌려 저장하지 않는다
    (남의 구독 로그인이 섞인다 — `SwitchTo` 의 `Active is { IsApiKey: false }`).
  - **화면**: 구독 전용 칸을 비워 두지 않는다(사용자 요청). 둘째 줄 = "서버 · …키끝자리", 플랜 뱃지 = 색 없는 "API",
    남은 한도 = "종량제"(Anthropic) / "서버 정책"(다른 주소) + 툴팁, 상태 = "키 등록됨" / "키 입력하기" 링크,
    자동 시작 = "필요 없음"(알약이 아닌 글자 + 툴팁), 행 메뉴는 "다시 로그인" 대신 "API 키·주소 바꾸기…"이고 자동 시작·이메일
    복사는 뺀다. 사용량 조회·세션 유지 감시·로그인 만료는 이 계정을 건너뛴다. 입력 창은 `Views/ApiKeyDialog`
    (수정할 때 저장된 키는 다시 보여 주지 않고, 칸을 비우면 그대로 쓴다).
- **Claude Code(CLI) 자동 설치(0.14.0)**: 이 PC 에 `claude` 가 없으면 계정 추가·다시 로그인·새 창 실행·세션 이어하기·
  탐색기 실행이 모두 `ClaudeCliService.EnsureInstalledAsync()` 를 먼저 거쳐 설치를 제안한다(예전엔 터미널이
  "명령을 찾을 수 없음"으로 멈췄다). `ClaudeInstaller` 는 공식 install.ps1 과 같은 절차를 앱 안에서 밟는다:
  `downloads.claude.ai/claude-code-releases/latest` → `<v>/manifest.json` 의 SHA-256 → `<v>/win32-x64|arm64/claude.exe`
  내려받기(진행률·검증) → `<바이너리> install latest`(창 없이, 입력 닫음) → `~/.local/bin` 을 사용자 PATH 에 추가.
  **공식 설치기는 Windows 에서 PATH 를 건드리지 않는다**("Setup notes: ... not in your PATH") — 그래서 우리가 넣는다.
  실행 경로는 `ClaudeCli.Locate()`(레지스트리의 시스템·사용자 PATH → 프로세스 PATH → 네이티브·npm·winget 위치)로 찾고,
  `Launcher` 가 그 폴더를 띄우는 셸의 PATH 앞에 붙인다(앱이 켜진 뒤 설치돼 앱의 환경 변수가 낡았어도 실행되게).
  Git for Windows 는 선택 사항(없으면 claude 가 PowerShell 도구로 동작) — 설정 카드에서 안내만 한다.
  **실행 직전 업데이트**(`AppData.AutoUpdateCli`, 기본 켜짐): 새 창·세션 이어하기·탐색기 실행 직전에 네이티브 설치면
  채널(`~/.claude/settings.json` 의 autoUpdatesChannel, 기본 latest) 최신 버전과 비교해 더 새것이 있으면 진행률 창과 함께
  `claude update` 를 먼저 돌린다 — 안 그러면 열자마자 claude 의 백그라운드 업데이트가 받아 놓고 "다시 시작하면 적용"을 띄운다.
  최신이면 10분간 다시 묻지 않고, 확인(4초 제한)·업데이트가 실패해도 실행은 막지 않는다. npm·winget 설치는 건드리지 않는다.
- **대화 기록 보관 기간(0.15.0)**: Claude Code 는 세션을 시작할 때마다(대화형·`-p` 모두, `--bare` 만 제외) 백그라운드로
  `cleanupPeriodDays`(기본 30, **최소 1 — 0 은 검증 실패**)보다 오래 쓰지 않은 대화·서브에이전트·file-history·plans 등을 지운다
  (나이 = 파일 수정 시각). `SessionRetention` 이 고른 값(`AppData.SessionRetentionDays`, null=Claude 기본)을 ~/.claude 와 모든 프로필의
  settings.json 에 쓰고(시작·실행 직전·세션 유지 직전), "계속 보관"은 문서가 권하는 3650. 기본값으로 되돌리면 **앱이 쓴 값과 같은 것만** 지운다.
  사용자가 모르게 지워지는 걸 막으려 대화 기록 창에 "N일 후 삭제"와 안내 줄을 둔다. 백업(`backups\sessions`)은 이 정리 대상이 아니라
  "백업에서 되살리기"의 원본이 된다(1년·300개 보관). 복사·되살린 대화는 수정 시각을 지금으로 맞춘다(안 그러면 곧바로 다시 지워짐).
- **Windows 11 새 우클릭 메뉴(스파스 패키지)**: 2026-10 선택 업데이트(KB5127936)부터 "더 많은 옵션 표시"가 **기본 꺼짐**이라
  레지스트리 동사(클래식 메뉴)는 Shift+우클릭이나 Windows 설정 변경 없이는 안 보인다. 새 메뉴는 **패키지 ID 가 있는 앱의
  IExplorerCommand** 만 받으므로, 설치 폴더를 외부 위치로 삼는 스파스 패키지(`shell\Claude-Account-Switcher.msix`)와
  NativeAOT 셸 확장 DLL(`ShellExtension\` 프로젝트)을 함께 배포한다. 설정 "Windows 11 새 우클릭 메뉴에도 표시"(기본 꺼짐,
  `AppData.ModernExplorerMenu`)를 켜면 `ShellPackage` 가 현재 사용자에게 패키지를 등록한다. 패키지는 **자체 서명**
  (`CN=akon47`, 공개 인증서 `Installer\Package\signing.cer` 는 exe 에 임베드)이라 처음 한 번 UAC 로 인증서를
  `LocalMachine\TrustedPeople` 에 넣는다. 메뉴 내용은 셸 확장이 **`ExplorerMenu` 가 쓰는 레지스트리 키를 그대로 읽어** 그린다
  (`ExplorerMenuContract` 를 두 프로젝트가 공유) → 앱이 꺼져 있어도 뜨고 두 메뉴가 항상 같다.

## 아키텍처 (파일 맵)

```
App.xaml(.cs)              합성 루트(DI). 단일 인스턴스(SingleInstance) + 전역 예외 처리(테마 오류창, 앱은 계속) + 트레이 상주
                          + 트레이 메뉴(관리 창 열기 / 기본 계정 바꾸기(✓ 기본 계정) / 새 창 열기▸계정▸최근 폴더·다른 폴더 /
                          최근 대화 이어하기▸(전 계정, 열 때 비동기) / 설정 / 업데이트 / 종료 — 켜고 끄는 항목은 설정 창에만;
                          툴팁에 기본 계정·잔량). --launch <id> --dir <path>(탐색기 메뉴),
                          --show, --autostart, --updated(업데이트 인스톨러가 다시 띄움 → "업데이트했어요" 알림), --screenshot <png> [--page main|settings|sessions|rowmenu|keepalive|skip|confirm|input|update] [--height <DIP>] [--update notice|badge] [--stage available|downloading|applying|uptodate|error](UI 검증용 렌더 후 종료. 읽기 전용 — 목록 저장·토큰 갱신을 하지 않는다),
                          --trust-package-cert(관리자 권한으로 다시 띄워져 패키지 인증서만 신뢰 등록하고 종료).
                          관리 창 X = 트레이로 숨김(최초 1회 안내 풍선). 창은 DI로 resolve.
app.manifest               PerMonitorV2 DPI + longPathAware + asInvoker.
Theme/                     **세 프로그램 공통 디자인 기준의 원본**. SimpleVPN(client/SimpleVpnClient/Theme)은 같은 파일을 쓰고(네임스페이스만 다름,
                          ThemedWindow·InfoBar 포함), Simple Remote Desktop 은 자체 컨트롤(Rd*)의 값을 이 기준에 맞춘다. 고치면 나머지도 맞춘다.
Controls/InfoBar.cs        안내 띠(심각도 Info/Success/Warning/Error/Update 아이콘 + 제목 + 설명 + 오른쪽 동작 Content). 모양은 Theme/Controls/InfoBar.xaml
Controls/ThemedWindow.cs   커스텀 다크 타이틀바 Window 베이스. SystemCommands 바인딩 + DWM 힌트(다크 프레임·둥근 모서리·테두리색)
                          + Win11 스냅 레이아웃(WM_NCHITTEST→HTMAXBUTTON, 호버/클릭 직접 처리) + 최대화 프레임 여백(ContentMargin, DPI).
                          P/Invoke 는 Controls/NativeMethods.cs 한곳에.
Views/MainWindow.xaml(.cs) 관리 창(ThemedWindow). 안내 띠(Claude Code 설치 · 앱 새 버전 · 목록에 없는 이 PC 로그인) + 계정 목록
                          (계정=이름+이메일 두 줄 / 플랜 색뱃지 / 잔량 색·⚠ / 상태: 표시등 또는 "로그인하기"·"다시 로그인" 링크, 아래에 "로그인 N일 남음" /
                          자동 시작 알약 / 행 동작 [전환]·[새 창 ▾ 최근 폴더]·🕘 최근 대화·⋯ 행 메뉴) + 아래 [계정 추가 ▾](로그인 / 이 PC 로그인 가져오기).
                          행 메뉴(우클릭·⋯ 같은 것, x:Shared=False): 기본 계정으로·새 창·최근 대화▸·이름 바꾸기 F2·다시 로그인·자동 시작·이메일 복사·
                          폴더 열기·삭제. 빈 상태는 상황별 주 버튼(로그인돼 있으면 "<이메일> 가져오기"), 진행줄은 0.3초 넘을 때만, 토스트(종류 색·동작 버튼
                          [전환]/[되돌리기]·호버 유지), 단축키(F5·F2·Enter·Delete·Ctrl+N·Ctrl+Shift+N·Ctrl+L·Ctrl+H·Ctrl+,). 행 어디든 더블클릭=전환
                          (이름 칸은 EditOnDoubleClick=False — F2·메뉴로 편집). 목록은 ReloadFromStore 가 행을 재사용해 제자리 갱신(ProfileItemViewModel.Sync).
Views/ApiKeyDialog         API 키 계정 추가·수정(키 · 주소 · 모델 · 보내는 방식 세그먼트 · 이름; 빈 칸 안내 글은 뷰의 Placeholder 스타일)
Views/InputDialog          이름 입력 다이얼로그(테마, 빈 값이면 확인 잠금, 아래 도움말 한 줄)
Views/MessageDialog        정보/오류/확인 다이얼로그(종류 아이콘 + 굵은 제목(첫 문단) + 흐린 본문, 버튼 문구 지정, 위험이면 빨강·Enter=취소)
Views/SkipPermissionsDialog 권한 확인 건너뛸지(안전한 "확인받으며 실행"이 강조·기본, "확인 없이 실행"은 빨강) + "이 선택 기억하기"
Views/SettingsWindow       설정(카드, 켜기·끄기는 토글 스위치 행): 일반(자동실행/탐색기(+Win11 새 메뉴는 켜져 있을 때만)/상태줄/언어) ·
                          새 창(셸 이름·관리자·권한 확인 세 칸 세그먼트) · 대화 기록 보관 · Claude Code(상태·업데이트·Git) · 정보·업데이트(건너뛰기 포함)
Views/KeepAliveDialog      자동 시작 다이얼로그: 끄기|항상|시간표 세그먼트 + 시간표면 첫 초기화 시각·하루 횟수·24시간 띠 미리보기.
                          목록 "자동 시작" 칸의 알약("꺼짐"/"항상"/"11:00부터 4번")을 누르면 열림. 끄기는 시간표를 남겨 둔다
Views/SessionBrowserWindow 세션 브라우저: 소스 계정 선택→세션 목록(프로젝트/이름/마지막사용/미리보기), 대상 계정 골라 이어하기(resume).
                          다중선택 후 "내보내기"로 번들(.claudesession) 저장 / "파일에서 가져오기"로 다른 PC 번들 열어 이어하기
ViewModels/*               MainViewModel / InputDialog / MessageDialog / SkipPermissionsDialog / KeepAliveDialog / Settings / ProfileItem
                          / SessionMenuEntry(최근 세션 메뉴 한 줄: Session/Loading/Empty/Browse). ProfileItem 은 Owner(MainViewModel)에
                          명령을 위임하고 RecentSessions 를 메뉴가 열릴 때 채운다(LoadRecentSessionsCommand).
Services/IDialogService    테마 다이얼로그 추상화(ShowInput/Confirm/ShowInfo/ShowError/AskSkipPermissions/ShowSettings)
Services/DialogService     IDialogService 구현(IServiceProvider 주입 — 창 VM 은 컨테이너에서 꺼내 순환 참조 없음). 활성 창을 owner로.
Services/LaunchService.cs  "이 계정으로 띄운다" 사용자 흐름 한곳: claude 설치 확인 → 스킵권한 결정 → 폴더 선택/복원 → 세션 복사 → 실행.
                          관리창 [새 창 실행]·행 메뉴 최근 세션·세션 브라우저·트레이·탐색기 --launch·로그인(LaunchLoginAsync)이 공유.
Services/ClaudeCli.cs      claude 찾기(Locate)·버전(GetVersionAsync)·창 없는 실행(RunAsync/StartInfo)·사용자 PATH 추가(EnsureOnUserPath,
                          WM_SETTINGCHANGE)·Git Bash/winget 찾기. SimulateMissing 은 --screenshot --no-cli 전용
Services/ClaudeInstaller.cs 네이티브 설치(공식 install.ps1 절차 + PATH). 내려받는 동안만 취소 가능, 요청 30초·무응답 45초 제한
Services/ClaudeCliService.cs 설치 상태(Path/Version/IsInstalling/GitBashPath/StatusText, 관찰 가능) + 사용자 흐름(묻기→진행률 설치→
                          Installed 이벤트). 관리창 안내 띠·설정 카드·트레이 "Claude Code 설치…"가 같은 인스턴스(싱글턴)를 본다
Services/UpdateCoordinator.cs  업데이트 상태(Available/IsNoticeVisible/IsBadgeVisible)와 자동 확인. Found(트레이 알림)·Open(업데이트 창)·Skip·Install.
                          창의 단계는 ViewModels/UpdateWindowViewModel, 속도·남은 시간은 Services/DownloadRateEstimator(Aurora 와 같은 계산).
Services/SingleInstance.cs 뮤텍스 + 이름 있는 이벤트. 두 번째 인스턴스는 첫 인스턴스에 "창 보여라" 신호만 보내고 종료.
Services/UsageFormatter.cs 사용량 → 문자열(목록/트레이 "73%" 또는 "주간 85%", 리셋 카운트다운, 상세 툴팁). 목록·트레이가 공유.
Services/ClipboardHelper.cs 클립보드 쓰기(잠김 재시도).
Services/Launcher.cs        CLAUDE_CONFIG_DIR 격리로 PowerShell/cmd + claude 실행(셸·스킵권한·관리자권한 선택).
                          CLAUDE_CONFIG_DIR 은 ProcessStartInfo 가 아니라 셸 명령 안에서 설정한다 — 관리자 승격은
                          ShellExecute(Verb=runas) 라 EnvironmentVariables 를 못 쓰기 때문(두 경로를 한 방식으로 통일).
                          LaunchLogin = `claude auth login` 만 띄우는 로그인 전용(브라우저 인증 때문에 승격하지 않음)
Services/ApiKeyAccount.cs   API 키 계정의 연결 정보(settings.json env) 읽기/쓰기, ~/.claude 에 얹기(ApplyToHome)·걷기(ClearHome),
                          키 끝자리·서버 이름·주소 다듬기. 키 승인은 ClaudeConfig.ApproveApiKey
Services/ProfileStore.cs    캡처/전환/삭제/메타갱신 핵심 로직. CredentialSources(계정의 자격증명 후보:
                          활성이면 ~/.claude + 프로필 보관본) / HomeBelongsTo(~/.claude 가 이 프로필 계정인지).
                          Save 는 tmp→Replace(+.bak), Load 는 깨지면 .bak 폴백. oauthAccount.json 은 내용이 바뀔 때만 쓴다.
Services/UpdateService.cs   GitHub Releases 기반 자동 업데이트(최신 확인/다운로드/인스톨러 실행)
Services/SessionStore.cs   프로필별 대화 세션(트랜스크립트) 열거 + 다른 계정으로 복사해 이어하기(resume) 지원.
                          세션 파일 `<configdir>\projects\<enc>\<id>.jsonl`(enc 는 cwd 로만 결정→계정 무관).
                          ListForProfile: 프로필 폴더(+활성이면 ~/.claude) 훑어 cwd/미리보기/이름 파싱(양쪽에 있으면 더 최근 것).
                          ImportInto: enc 로 복사. **대상에 이미 있으면 두 사본을 prefix 비교**해 — 같음→그대로, 소스가 더 진행
                          (대상이 소스의 앞부분)→소스로 교체(기존 사본은 backups\sessions\ 백업), 대상이 더 진행→대상 유지,
                          갈라짐→SessionConflictResolver(VM 이 확인 다이얼로그)로 결정. 계정을 오가며 이어해도 최신 상태로 열리게.
                          서브에이전트(sidechain) 트랜스크립트는 제외(agent-*.jsonl 파일명 + isSidechain). 세션 자동 유지가 보낸
                          headless 한마디(sdk 진입점 + Launcher.KeepAlivePrompt)도 대화가 아니므로 목록에서 숨김. 미리보기는
                          summary 우선, 없으면 첫 '실제' 사용자 메시지(isMeta·<태그> 합성 메시지는 건너뜀 → 영어 보일러플레이트 방지).
                          세션 이름은 트랜스크립트의 `ai-title`(대화 진행 중 갱신 → 파일 꼬리에서 마지막 값 = 현재 이름; ReadLastAiTitle).
                          서브에이전트는 신구조 모두 복사: (신) 세션 사이드카 폴더 `<enc>\<id>\`(subagents 등) 통째 + (구) 평면 agent-*.jsonl(내부 sessionId==부모).
                          ImportInto(overrideProjectFolder): 다른 PC 로 옮겨 작업 폴더가 바뀌면 새 cwd 로 다시 인코딩한 enc 폴더로 복사(resume 가 찾게)
Services/SessionRetention.cs 대화 기록 보관 기간(cleanupPeriodDays)을 모든 설정 폴더에 맞춤 + 보관 중인 양 계산 + 트랜스크립트→설정 폴더
Services/ClaudeSettingsJson.cs settings.json 안전 편집(JSONC 허용, 못 읽으면 안 씀, 바뀐 게 없으면 안 씀). 상태줄·보관 기간이 공유
Services/ClaudeSessions.cs 설정 폴더의 살아 있는 claude 수(`sessions\<pid>.json` 의 pid + procStart(FILETIME) 확인). 전환 경고·토큰 갱신 양보에 씀
Services/DemoData.cs       --screenshot --demo 의 예시 계정·꾸민 사용량(README 스크린샷용, 임시 폴더). UsageService.SampleSource 로 조회를 대신한다
Services/SizeFormatter.cs  바이트 → "1.3 GB"
Services/SessionBundle.cs  세션 내보내기/가져오기(단일 파일 `.claudesession`, 실체는 zip). 저장소 구조(projects\<enc>\)를 그대로 미러링
                          (본문 + 사이드카/서브에이전트) + manifest.json(id/enc/cwd/이름/미리보기/원본계정). Read 는 임시폴더에 풀어 ImportInto 가능.
                          선택 시 작업 폴더(cwd)도 workdirs\<enc>\ 로 담음(무거운/재생성 폴더 제외: node_modules·.git·bin/obj·dist 등).
                          Read 는 담긴 작업 폴더를 SessionEntry.BundleWorkdirPath 로 노출 → 가져올 때 사용자가 고른 위치에 RestoreWorkdir.
                          Export/Read/RestoreWorkdir 모두 IProgress+CancellationToken(진행률 다이얼로그, 큰 폴더 대비)
Services/ProjectFolderEncoder.cs  cwd → projects\<enc> 폴더명 인코딩(영숫자 아닌 문자 → '-', 문자당 1개). 다른 PC resume 시 새 폴더 기준 재인코딩용
Services/SessionKeepAliveService.cs  세션 자동 유지 백그라운드 감시(App 시작 시 가동, 시작 직후 1회 + 60초 주기).
                          KeepSessionAlive 켜진 프로필을 점검해 5시간 창이 없으면(resets_at null/지남) Launcher.FireKeepAlive 로
                          `claude -p "hi"`(headless) 발동 → 새 창 즉시 시작. 5분 쿨다운으로 중복 발동 방지.
                          시간표(Profile.KeepAliveSchedule)가 있으면 KeepAliveScheduler.CurrentSlot 이 null 인 공백 구간에선
                          조회조차 안 함. 활성 프로필이라도 HomeBelongsTo 가 아니면 격리본으로 발동(남의 계정에 발동 금지)
Services/KeepAliveScheduler.cs  시간표 슬롯 계산(로컬 시각). 하루 슬롯 = (첫 리셋 − 5h) 부터 5시간 간격 N개(N≤4, 25h 겹침 방지).
                          어제/오늘/내일 슬롯을 함께 봐 자정 넘김·전날 시작을 처리. CurrentSlot / NextSlotStart / 표시 포맷
Models/KeepAliveSchedule.cs  시간표 설정(FirstResetAt: TimeSpan, WindowsPerDay 1~4). Normalized() 로 손편집 값 방어
Services/StatusLineProvisioner.cs  동시 실행 시 프로필 settings.json 에 claude statusLine 설치(👤 이메일·플랜·이름·세션%). powershell -File <ps1>, ps1 은 prefix 바이트 + stdin five_hour 세션%(없으면 seven_day 주간%)
Services/PlanFormatter.cs   구독→플랜 라벨(Pro / Max / Ultra; planDisplayName 우선) + PlanKind(뱃지 색) 공유 포맷(목록 뱃지 + statusLine)
Services/AppPaths/ClaudeConfig/CredentialsReader/AutoStart/ExplorerMenu  경로/설정/자동실행/탐색기메뉴
                          (ExplorerMenu.Sync 는 비파괴적: 바뀐 값만 쓰고 남는 항목만 지운다 — 아래 함정 참조.
                          IsInstalled 의 기준은 계정 목록 키 ClaudeAccountSwitcher.Sub — 제목·아이콘도 이 키에 둔다.
                          새 메뉴 패키지가 등록돼 있으면 클래식 동사(Directory\shell\…)는 내린다)
Services/ExplorerMenuContract.cs  탐색기 메뉴 레지스트리 계약(키·값 이름, CLSID, 패키지 이름). 앱과 ShellExtension 이 같은 파일을 컴파일
Services/ShellPackage.cs   Windows 11 새 메뉴용 스파스 패키지: IsSupported(Win11 + shell\ 에 msix·DLL) / IsRegistered / IsUpToDate(버전+설치
                          위치) / IsCertificateTrusted / Enable(필요하면 UAC→인증서 신뢰→등록) / Register / Unregister.
                          등록·해제는 Windows PowerShell 의 Add-/Remove-AppxPackage(창 없음, -EncodedCommand)
ShellExtension/            별도 프로젝트(NativeAOT, 약 1.5MB DLL). IExplorerCommand 구현: 최상위 "Claude로 실행" + 계정별 하위 명령.
                          레지스트리(ExplorerMenuContract)에서 제목·계정·명령줄을 읽고, 고르면 %V 자리에 폴더를 넣어 CreateProcess.
                          COM 은 소스 생성([GeneratedComInterface]/[GeneratedComClass]), 진입점은 DllGetClassObject/DllCanUnloadNow 내보내기.
                          루트 csproj 는 DefaultItemExcludes 로 이 폴더를 뺀다
Localization/              LocalizationManager(런타임 스캔) + LocExtension + <culture>.json 14개(_culture/_name 메타)
Models/AccountKind.cs      Subscription | ApiKey
Models/Profile.cs          프로필 모델(계산 속성). Kind + API 키 계정의 표시 정보(ApiBaseUrl/ApiKeyHint/ApiUsesBearer/ApiModel),
                          Identity(이름 옆 구분: 이메일 또는 연결 서버). PlanDisplayName(서버 표시 이름) / PlanLabel / LastUsage(SessionUsage 메모리 캐시).
                          KeepSessionAlive(토글) + KeepAliveSchedule(null=항상 모드, 값 있으면 시간표 모드)
Models/AppData.cs          profiles.json 영속 데이터(Profiles, ActiveProfileId, LastWorkingDir, RecentWorkingDirs, Shell, RunAsAdmin, SkipPermissions,
                          Language, StatusLine, AutoUpdateCheck, AutoUpdateCli, SessionRetentionDays, SkippedUpdateVersion, IgnoredHomeEmail,
                          MainWindowPlacement, CloseToTrayHintShown)
Models/WindowPlacement.cs  창 위치/크기 기억값(DIP)
Models/ShellKind.cs        PowerShell | Cmd
ViewModels/ProfileItemVM   행 표시. PlanKind/PlanLabel(뱃지), StatusKind(표시등), SessionLevel(색 구간), HasSessionWindow(세션 창 유무) 계산
Theme/                     Colors/Brushes(실제 쓰는 토큰만; Gold=Ultra, Violet=Max) + Effects(그림자·모션 토큰·전역 포커스 링)
                          + Theme.xaml(엔트리) + Controls/*.xaml(컨트롤 스타일 10종: ProgressBar·InfoBar 포함, CheckRadio 에 키 스타일 ToggleSwitchStyle).
                          컨버터 라이브러리는 없다(필요하면 뷰에서 DataTrigger 또는 내장 BooleanToVisibilityConverter).
Behaviors/                 첨부 동작: DoubleClick / FocusOnLoad / Hover(IsHovered 를 VM 으로) / ListView(DragReorder·SelectedItems·RenameOnF2) / Menu(Opened·SubmenuOpened·
                          IsDropDown) / Window(DialogResult·Activated·Closing·Placement)
Installer/                 Setup.nsi(UTF-8 BOM!) + build-installer.ps1(-Version 주입 지원)
                          + build-package.ps1(셸 확장 AOT publish → makeappx → signtool; 서명 키 없으면 건너뜀)
                          + Package/(AppxManifest.xml, 로고 PNG, signing.cer) + new-signing-cert.ps1 / publish-signing-secrets.ps1
Resources/app.ico          트레이/앱 아이콘(0.14.0: Windows 11 둥근 사각 타일 + 클레이 그라디언트 + 겹친 계정 두 개, 32px 이상은 ⇄ 배지).
                          generate-icon.ps1 로 재생성(4배로 그려 줄이는 슈퍼샘플링, -Preview <png> 로 전 크기 미리보기)
Resources/app.png          같은 그림의 256px PNG — 화면에 크게 그릴 때(설정 > 정보) 쓴다. .ico 를 Image 소스로 쓰면 WPF 가
                          16px 프레임을 골라 늘려서 흐려진다(창 Icon/트레이는 .ico 그대로)
.github/workflows/         build / bump-version / release(태그→인스톨러→릴리스) / winget(자동 제출)
winget/                    winget 매니페스트 3종 + README(식별자 akon47.ClaudeAccountSwitcher)
```

데이터: `%APPDATA%\ClaudeAccountSwitcher\` (profiles.json, profiles/<id>/, backups/). 저장소엔 안 들어감.

## 명령 / 빌드

```
dotnet build Claude-Account-Switcher.csproj -c Debug      # 빌드
dotnet run --project Claude-Account-Switcher.csproj       # 실행(트레이)
powershell Installer\build-installer.ps1                  # 인스톨러 빌드 -> dist\Claude-Account-Switcher-Setup_v<버전>-x64.exe
powershell Installer\build-installer.ps1 -Version 0.3.0   # 버전 주입(CI는 태그값 전달)
powershell Resources\generate-icon.ps1                    # app.ico + 패키지 로고(Installer\Package\shell\*.png) 재생성
powershell Installer\publish-signing-secrets.ps1          # 패키지 서명 키를 GitHub 시크릿(MSIX_CERT_PFX/PASSWORD)으로 등록
```

- 인스톨러 빌드는 스파스 패키지도 만든다 → **VS C++ 빌드 도구**(NativeAOT 링크)와 **Windows SDK**(makeappx/signtool)가 필요.
  서명 인증서(`signing.cer` 와 같은 지문 + 개인 키)가 `CurrentUser\My` 에 없으면 패키지만 건너뛰고 인스톨러는 만들어진다
  (그 빌드에서는 "새 우클릭 메뉴" 옵션이 숨는다).

- **재빌드 전 실행 중인 `Claude-Account-Switcher.exe`를 종료**해야 함 (exe 잠금).
  `Get-Process Claude-Account-Switcher | Stop-Process -Force`
- 인스톨러: 자기완결(.NET 불필요), per-user(`%LOCALAPPDATA%\Programs`, 관리자 불필요),
  ~61MB. NSIS(makensis) 필요.
- **릴리스**: `vX.Y.Z` 태그 푸시(또는 Actions의 `bump-version` 수동 실행) → `release` 워크플로가
  자기완결 인스톨러를 빌드해 GitHub Release 로 올림 → 공개되면 `winget` 워크플로가 winget-pkgs PR 생성.

## 진행 상황

- 트레이+창 뼈대 / 캡처·전환·삭제 + 트레이 빠른전환 / 이메일 표시 + oauthAccount 동기화
- 동시 실행(새 창) + 자동 실행 / 탐색기 우클릭 "Claude로 실행" 서브메뉴 / .sln + NSIS 인스톨러
- **다크 테마 + MVVM(DI) 전면 적용**
- **실행 옵션**: --dangerously-skip-permissions 묻는 다이얼로그(+다시 묻지 않음) / cmd·PowerShell 선택 / 설정 창
- **UI 폴리시**: 새 아이콘 / 플랜 색뱃지 / 세션 한도 색(녹색·주황·버밀리온) / 활성 녹색 표시등 / 이름 더블클릭 충돌 해결
- **다국어 14개** + 런타임 JSON 스캔(메타 기반) / **자동 업데이트**(GitHub Releases)
- **계정 상태줄**(claude statusLine): 동시 실행 시 하단에 `👤 이메일·플랜·이름·세션%` 고정. 세션%는 claude stdin(rate_limits.five_hour)에서 실시간. 설정 토글로 on/off(기본 on, 사용자 커스텀 statusLine 보존)
- **CI/CD**: GitHub Actions(build/bump-version/release/winget) + winget 매니페스트 + README(영/한)
- **winget 정식 등록 완료**(2026-07): `winget install akon47.ClaudeAccountSwitcher` 동작(0.5.0부터 게시).
  이후 릴리스는 release 워크플로의 `winget` 잡(winget-releaser)이 winget-pkgs 업데이트 PR을 자동 생성
- **계정 간 세션 이어하기(resume)**: 메인창 툴바 🕘 → 세션 브라우저. 소스 계정의 대화 세션 목록(이름=ai-title 포함)을 보고,
  대상 계정을 골라 "이어하기"하면 그 세션 `.jsonl`을 대상 프로필 폴더의 같은 `projects\<enc>`로 복사하고
  `claude --resume <id>`를 원본 cwd에서 새 창으로 실행. 사본이므로 원본은 소스 계정에 보존(포크).
  **원본 cwd 가 이 PC 에 없으면 폴더를 물어(ProjectFolderEncoder 로 재인코딩) 그 폴더에서 이어하기**(예전엔 중단).
  `Launcher.LaunchInProfile(..., resumeSessionId)` 로 실행.
  **되돌아오기(0.11.0)**: 예전엔 대상에 같은 세션 파일이 있으면 무조건 보존해서 "1→2 로 이어하고 2에서 더 진행한 뒤
  2→1 로 되돌아오면 1의 옛 상태로 열리는" 문제가 있었다. 이제 두 사본을 prefix 비교해 소스가 더 진행됐으면 자동 교체
  (기존 사본은 `backups\sessions\` 에 백업, 30개 보관), 대상이 더 진행됐으면 유지, 갈라졌으면 확인 다이얼로그
  (SessReplaceAsk)로 묻는다. 교체 시 사이드카/서브에이전트도 더 새로운 파일로 갱신.
- **세션 내보내기/가져오기(다른 PC 이식)**: 세션 브라우저에서 다중선택(Ctrl/Shift) 후 "내보내기" → 단일 번들
  `*.claudesession`(zip: 본문+사이드카/서브에이전트+manifest) 저장(선택 없으면 목록 전체). 다른 PC 에서 "파일에서
  가져오기"로 그 번들을 열면 안의 세션들(이름/미리보기)이 목록에 뜨고, 로컬 계정을 골라 이어하기 가능. 원본 폴더가
  이 PC 에 없으면 위 폴더 선택 흐름으로 진행(SessionBundle.Export/Read + ProjectFolderEncoder).
  **작업 폴더 포함(옵션)**: 내보낼 때 "작업 폴더도 포함할까요?"를 크기와 함께 물어봄(무거운/재생성 폴더 제외). 포함하면
  번들이 cwd 내용을 담고, 가져와 이어할 때 원본 폴더가 없으면 "복원할까요?"→위치 선택→그 자리에 풀고 그 폴더에서 resume.
  목록에서 폴더 포함 세션은 📁 로 표시. 내보내기/가져오기/복원은 진행률 다이얼로그(취소 가능)로 처리(큰 폴더 대비).
- **세션 자동 유지**: 프로필별 토글(목록 "세션 유지" 체크박스). 켜면 그 계정의 5시간 창이 리셋되는 즉시
  `claude -p "hi"`(headless, 창 없음)로 새 창을 시작시킴. 활성 프로필은 ~/.claude, 그 외는 CLAUDE_CONFIG_DIR
  격리본으로 발동. 트레이 앱 상주 중에만 동작(서비스 분리해도 PC 켜짐·로그인 전제는 동일해 앱 내부 감시자로 둠).
  판정: **유효한 usage 응답**인데 5시간 창 resets_at 가 **null(=100%, 활성 창 없음)이거나 지났으면 발동**
  (예전엔 null 을 놓쳐 100%+리셋없음에 고착되던 구멍이 있었음). usage 가 null(무료/조회실패)이거나 미래면 미발동.
  주간(seven_day) 한도 소진 시엔 어차피 못 쓰므로 미발동.
  **시간표 모드(0.11.0)**: "항상"(24시간 내내 리셋 즉시 재시작 → 창 시각이 매일 밀려 언제 리셋되는지 예측 불가)의
  불편을 풀기 위해 프로필별 `KeepAliveSchedule`(첫 리셋 시각 + 하루 창 개수 1~4)을 뒀다. 첫 창은 첫 리셋 5시간 전에
  시작하고 5시간 간격으로 N개를 연속 유지, 마지막 창이 끝나면 다음 날 첫 창까지 **공백 구간**(조회도 안 함)을 둬
  매일 같은 시간표로 재정렬한다(24h 가 5 의 배수가 아니라 공백 없이는 매일 밀림). 슬롯 안에서 창이 없으면 즉시
  시작하므로 PC 가 늦게 켜지거나 사용자가 직접 써서 창이 생겼으면 그만큼 밀린다(의도한 단순 규칙, 다이얼로그에 명시).
  목록 "세션 유지" 칸: 체크박스(on/off) + 라벨 버튼("항상" / "11:00 ×4", 툴팁에 창 시작·리셋 시각·다음 시작 예정)
  → KeepAliveDialog. 확인하면 KeepSessionAlive 도 켠다.
- **세션 사용량 표시(UsageService)**: oauth/usage 의 `five_hour`(5시간) + `seven_day`(주간) 파싱. 평소엔 5시간
  잔여%+리셋 카운트다운 표시. **주간 소진 시(seven_day 잔여 0) 0%로 표시하고 카운트다운을 주간 리셋까지로 전환**
  (SessionUsage.DisplayPercent/DisplayResetsAt). 주간 소진이어도 keep-alive 5시간 판정엔 원본 five_hour resets_at 사용.
- **다시 로그인(재로그인)**: 하단 버튼 바 "다시 로그인". 구독/플랜이 바뀌면 재로그인해야 새 값이 읽히는데,
  삭제 후 재추가 대신 **프로필을 유지한 채 재로그인**한다. `ProfileStore.PrepareRelogin` 가 프로필 폴더의
  `.credentials.json` 을 백업 후 삭제하고 **`.claude.json` 의 `oauthAccount` 도 제거**(온보딩/폴더 신뢰 상태는 보존)
  → `Launcher.LaunchLogin` 이 격리(`CLAUDE_CONFIG_DIR`)로 **`claude auth login`** 을 띄워 로그인 화면이 곧바로 열린다.
  (예전엔 자격증명만 지우고 평범한 `claude` 를 띄웠는데, `oauthAccount` 가 남아 있어 claude 가 "로그인됨"으로 보고
  REPL 로 들어가 → 첫 대화에서야 "Run /login" 오류가 났다. 그래서 두 가지를 같이 손본다.)
  스킵권한은 로그인 실행과 무관하므로 묻지 않는다. 활성 프로필이어도 ~/.claude(라이브 토큰)는 안 건드림
  (격리 폴더 사본만 비움 → 현재 활성 세션 유지). 화면 표시용 이메일은 `oauthAccount.json` 사본에서 계속 읽는다.
  로그인 후 [새로고침]하면 갱신된 플랜/이메일이 반영.
- **토큰 만료 표시("다시 로그인 필요")**: `UsageService` 가 결과를 `UsageResult(Usage, UsageState)` 로 돌려준다 —
  `Ok` / `Unauthorized`(**서버가 OAuth 거부를 명시**: invalid_grant 등·토큰 없음 = 재로그인만이 답) /
  `Unavailable`(오프라인·429·5xx·404·WAF·무료 플랜 등 불확실). Unauthorized 면 목록 상태가
  **활성/로그인됨이 아니라 "다시 로그인 필요"**(주황 표시등, `AccountStatus.Expired`)로 바뀌고 트레이 라벨에도
  같은 문구가 붙는다(`Profile.NeedsRelogin` 메모리 캐시). 캐시는 TTL(5분) 외에 **자격증명 파일의 수정 시각**도
  키로 삼는다 → 재로그인/토큰 회전 직후 바로 반영된다.
  판정 자료는 **계정의 자격증명 후보 전부**(`ProfileStore.CredentialSources`) — 활성 프로필이면 ~/.claude 와
  프로필 보관본 둘 다. **하나라도 살아 있으면 정상**으로 본다(거부면 다음 후보, 불확실이면 거기서 중단).
- **관리자 권한으로 실행**: 설정 > 실행 셸 아래 체크박스(`AppData.RunAsAdmin`). 켜면 새 창(전환 후 실행/새 창 실행/
  탐색기 메뉴/세션 이어하기)을 `Verb=runas` 로 띄운다 — 앱 자신은 일반 권한이라 **실행할 때마다 UAC 창**이 뜨고,
  취소(ERROR_CANCELLED 1223)는 오류로 취급하지 않고 조용히 넘어간다. 로그인 실행(새 계정 추가/다시 로그인)은
  브라우저 인증이 끼어들어 승격하지 않는다.

- **0.12.0 상용 수준 정비**: 단일 인스턴스 / 전역 예외 처리 / 창 위치 기억 / PerMonitorV2 DPI / DWM 다크 프레임·둥근 모서리·
  Win11 스냅 레이아웃 / 전역 포커스 링 / 빈 상태·진행줄·토스트 / 행 우클릭 메뉴 + 🕘 **최근 세션 바로 이어하기**(행·트레이) /
  단축키 / 설정 창 카드 레이아웃(업데이트 자동 확인 토글·정보) / 6시간 주기 업데이트 확인 / profiles.json 원자적 저장(.bak) /
  **Ultra 플랜·five_hour null 대응** / 탐색기 서브메뉴 비파괴 동기화 / 미사용 코드 제거(Converters 40여 개, 테마 토큰,
  로컬라이즈 키) / 최신 C# 문법(primary ctor·컬렉션 식·GeneratedRegex·Lock·raw string) / `--screenshot` 검증 모드.
- **0.14.0 Claude Code 자동 설치 + UI 정비**: CLI 가 없으면 계정 추가·실행 전에 설치를 제안(진행률·SHA-256·PATH, 위 참조) /
  관리 창 안내 띠(InfoBar) + 설정의 Claude Code 카드(버전·위치·다시 확인·Git 안내) + 트레이 "Claude Code 설치…" /
  처음 실행(계정 0개)이면 관리 창을 바로 연다 / 새 계정·다시 로그인은 모달 안내 대신 토스트, 로그인이 끝나면 자동 감지해
  "로그인했습니다 [전환]" 토스트(창이 숨어 있으면 트레이 알림), 같은 이메일이 이미 있으면 경고 / 캡처할 로그인이 없으면 새 계정 추가로 안내 /
  토스트: 종류 색(완료·안내·주의)·동작 버튼·마우스를 올리면 유지 / 설정 켜기·끄기를 토글 스위치로 / 버튼 호버·눌림 오버레이 애니메이션,
  텍스트박스 포커스 페이드, 닫기 버튼 페이드, 스크롤바가 레이아웃을 밀지 않고 넓어짐(Aurora UI 참고) / 메시지 창 종류 아이콘 /
  .NET 6+ 툴팁 전환 버그 우회(BetweenShowDelay=0) / 진행률 창: 단계 문구·흐르는 막대·취소 불가 단계 잠금 / 미사용 로컬라이즈 키 정리 /
  **실행 직전 Claude Code 자동 업데이트**(설정 토글 + [업데이트 확인]) / 앱 아이콘 새로 그림.
- **0.13.0 Windows 11 새 우클릭 메뉴**: 스파스 패키지 + NativeAOT 셸 확장으로 새 메뉴에 "Claude로 실행"을 직접 등록
  (설정 옵션, 기본 꺼짐, 켜고 끌 때 체크박스 아래에 "적용 중… → 등록했습니다" 한 줄) / 탐색기 메뉴를 쓰는데 옵션이 꺼진
  Windows 11 사용자에게 1회 트레이 안내(`AppData.ModernMenuHintShown`, 누르면 설정 창) / **드라이브 루트에서 탐색기 메뉴 실행이
  안 되던 버그 수정**(`--dir "C:\"` 가 `C:"` 로 들어옴) / 설정 > 정보 아이콘 흐림 수정(app.png) / release 워크플로 수동 실행(시험 빌드).

- **0.15.0 최신 Claude Code 대응 + 상용 수준 UI/UX**: 대화 기록 보관 기간(위) · 서버 플랜 · 로그인 만료 표시 ·
  다른 계정 이어하기 `--allow-account-switch` · /rename 이름 · 긴 폴더 해시 · file-history/memory 복사 · 세션 유지 한마디 기록 안 남김 ·
  토큰 갱신 경합 방지. UI: 행 동작([전환]·[새 창 ▾ 최근 폴더]·🕘·⋯), 확인 대신 토스트 [되돌리기](전환·삭제), 이름 자동,
  목록 제자리 갱신, 확인 창 제목/본문·동작 버튼·위험 빨강, 대화 기록 검색·가져오기 ▾·내보내기 ▾, 자동 시작 끄기|항상|시간표 + 24시간 띠,
  설정 재배치·권한 확인 세그먼트, 트레이 재구성, 앱 업데이트는 안내 띠 + [이 버전 건너뛰기], 한국어 해요체·용어 정리(14개 언어 반영).

- **0.17.0 API 키 계정**: 구독 로그인 대신 API 키(+연결 주소·모델)로 쓰는 계정을 추가·수정하고 전환·새 창·이어하기까지 지원
  (위 "API 키 계정" 참조). 구독 전용 칸은 그 계정에 맞는 말로 채운다. `--screenshot` 에 `--home`/`--data`/`--row`/`--edit`, `apikey` 페이지.

## 남은 일 / 다음 후보

- **Windows 11 새 우클릭 메뉴에서 아직 안 해 본 것(0.13.0)**: ① 사람이 직접 하는 제거(조용하지 않은 제거)에서 certutil 로 인증서를
  지우는 UAC 단계, ② UAC 창이 실제로 뜨는 PC 에서의 옵션 켜기(개발 PC 는 "확인 없이 승격" 정책이라 창이 안 떴다),
  ③ KB5127936 이후 빌드의 새 메뉴 화면("앱 확장" 하위 메뉴로 묶이는 모습) — 개발 PC 는 26200.9457 이라 그 전 화면만 봤다.
  나머지(옵션 켜기·끄기, 덮어 설치, 버전이 바뀌는 업데이트 후 재등록, DLL 잠김, 조용한 제거와 재설치)는 이 PC 에서 확인했다.
- 코드 서명(SmartScreen 제거 — 인증서 필요). 공인 인증서가 생기면 스파스 패키지도 그걸로 서명해 UAC 단계를 없앨 수 있다
  (build-package.ps1 의 서명 단계와 `ShellPackage` 의 인증서 신뢰 단계만 바뀐다).
- DPAPI로 저장 자격증명 암호화
- 다국어 추가. 토스트 여러 개 쌓기(지금은 한 칸 — 새 토스트가 이전 것을 덮는다).
- Windows 자격 증명 관리자 저장소: 바이너리에 `windows-credman-with-plaintext-fallback`(플래그 `tengu_windows_credman`, 2026-12 기준 꺼짐)이
  있다. 켜지면 `.credentials.json` 이 없어져 캡처·전환·사용량이 모두 근거를 잃는다 — 그때는 `claude auth status --json` 으로 감지해 안내할 것.

## 알아둘 점 / 함정

- **WPF StaticResource 함정(중요)**: 스타일/템플릿 안의 `{StaticResource X}`는 **그 사전의 머지 클로저**에서
  해석된다(앱 리소스의 형제 사전을 못 봄). 그래서 `Theme/Controls/*.xaml` 각 파일은 자기 의존 브러시를 위해
  `Brushes.xaml`+`Effects.xaml`을 직접 머지한다. **뷰(Views/*.xaml)에서는 테마 리소스를 `DynamicResource`로**
  참조한다(런타임 FindResource는 앱 리소스까지 재귀 탐색). 새 컨트롤 스타일/뷰 추가 시 이 규칙을 지킬 것.
- **탐색기 서브메뉴가 가끔 비어 보이던 문제(0.12.0 수정)**: 예전 `ExplorerMenu.Sync` 가 서브키 트리를 통째로 지우고 다시
  만들었는데, 격리 실행 중인 claude 가 `.claude.json` 을 쓸 때마다 파일 감시자가 Sync 를 호출해 그 빈 순간이 자주 생겼다
  (빠른 우클릭에서 계정 목록이 안 나오던 증상). 이제 원하는 값을 먼저 전부 써 넣고(같으면 건너뜀) 남는 항목만 지운다 —
  어느 순간에도 목록이 비지 않는다. 다시 파괴적으로 되돌리지 말 것.
- **ThemedWindow 와 DWM/스냅 레이아웃**: WindowChrome 은 `GlassFrameThickness=1`(0 이면 DWM 그림자·테두리·둥근 모서리가
  사라짐). 리사이즈 가능 창은 DWM 이 테두리를 그리므로 우리 BorderThickness=0, NoResize/CanMinimize 만 1px. 스냅 레이아웃은
  `WM_NCHITTEST` 에 `HTMAXBUTTON` 을 돌려주는 대신 그 영역의 호버/클릭을 ThemedWindow 가 직접 처리한다(비클라이언트 메시지라
  WPF 버튼이 못 받음). 최대화 여백은 `ContentMargin`(SM_CXFRAME+SM_CXPADDEDBORDER, DPI 반영)으로 템플릿에 바인딩.
- **단일 인스턴스**: `Local\ClaudeAccountSwitcher.SingleInstance` 뮤텍스. 두 번째 실행은 기존 창을 앞으로 올리고 끝난다.
  탐색기 `--launch` 와 `--screenshot` 은 이 검사 전에 처리된다(트레이 없이 바로 끝나는 모드).
- **UI 문구·대화 규칙(0.15.0, 사용자 요청 "토스·카카오 수준")**: 한국어는 **해요체**, 용어는 계정(프로필 X)·기본 계정(활성 X)·
  대화(세션 X, 5시간 창은 "5시간 한도")·가져오기(캡처 X)·새 창. 확인 창은 `Confirm(title, message, okText, cancelText, danger)` —
  메시지의 빈 줄 앞 첫 문단이 굵은 제목, 버튼엔 실제 동작을 적는다("예/아니오" 금지). 위험한 동작은 danger(빨강, Enter 기본 아님).
  되돌릴 수 있는 동작은 묻지 말고 토스트 [되돌리기]. 새 문자열은 ko·en 을 먼저 정하고 나머지 12개 언어도 같이 채운다.
- **작은 버튼의 글자 세로 위치(0.15.1)**: UI 글꼴은 Segoe UI(한글은 맑은 고딕으로 이어진다, 0.16.0 부터 ThemedWindowStyle 이 지정. 글자 위치는 전과 같음을 픽셀로 확인)이고, 줄 상자 아래쪽에 내림 글자
  자리를 두어 상자 안 글자가 원래 0.5px 쯤 위에 있다(정상 범위). 그런데 **높이를 고정한 버튼에 작은 글자**(예전 Compact: Height 26 +
  11px)를 가운데 두면 줄 상자가 소수 픽셀에 놓여 반올림으로 2px 떠 보였다(사용자가 "한글 아래 여백이 크다"고 느낀 원인).
  작은 버튼은 높이를 고정하지 말고 12px 글자 + 정수 여백(1+4+16+4+1=26)으로 만든다. 전역으로 글자를 1px 내리는 보정은 대부분의
  컨트롤을 반대로 0.5px 낮게 만들어서 쓰지 않았다(픽셀로 재서 확인). 글자 위치를 고칠 때는 스크린샷을 확대해 위/아래 여백을 잰다.
- **UI 검증은 `--screenshot`**: `Claude-Account-Switcher.exe --screenshot out.png --page main|settings|sessions|rowmenu|keepalive|skip|confirm|input|apikey` 이 창을
  렌더링해 PNG 로 저장하고 종료한다(사람이 보지 않아도 에이전트가 확인 가능). 실행 중인 설치본과 무관하게 동작.
  `--no-cli` 를 붙이면 claude 가 없는 PC 의 화면(안내 띠·설정 카드)을 그린다.
  `--home <폴더> --data <폴더>` 는 사용자 홈·앱 데이터 폴더를 꾸며 놓은 폴더로 돌린다(`AppPaths.HomeOverride/DataOverride`) —
  실제 계정을 건드리지 않고 API 키 계정 같은 화면을 볼 수 있다(`--row <n>` = rowmenu 가 열 행, `--edit` = apikey 수정 화면).
  같은 두 속성을 켠 콘솔 하니스로 추가·전환·수정·삭제·되돌리기가 파일에 맞게 반영되는지도 확인했다.
  **README 스크린샷은 `--demo`** 로 찍는다(`Services/DemoData.cs`: 임시 폴더에 예시 계정 다섯 개 — 구독 셋 + API 키 둘 — 와 꾸민 사용량.
  실제 계정·이메일이 들어가지 않고 서버에 묻지 않는다). `--page main|tray|settings|apikey --demo --lang en-US` 결과를
  `docs/images/` 의 main-window·tray-menu·settings·api-key-account.png 로 쓴다. explorer-context-menu.png 만 탐색기 실제 화면이라 손으로 찍는다.
- **claude 설치/실행 함정(0.14.0)**:
  - 공식 install.ps1 을 `irm | iex` 로 돌리지 않는다 — 실행 정책·창 깜빡임·진행률 없음, 그리고 PATH 를 안 넣는다. 같은 절차를
    `ClaudeInstaller` 가 직접 밟는다. 엔드포인트·매니페스트 형식(`platforms.<plat>.checksum/size`)이 바뀌면 여기만 고치면 된다.
  - `claude install latest` 와 `claude update` 는 입력을 닫고 출력을 리디렉션해도(창 없이) 정상 동작한다(샌드박스 홈에서
    2.1.339 를 깔고 update 로 2.1.340 이 되는 것까지 확인, 약 4초). 설치 단계는 중간에
    끊으면 반쯤 설치된 상태가 남으므로 취소를 받지 않는다(진행률 창이 취소·Esc·닫기를 잠근다 — WindowClosingCommandBehavior 는
    명령을 실행할 수 없으면 닫기를 막는다).
  - 앱의 환경 변수는 시작 시점 그대로라 `claude` 를 PATH 이름으로 부르면 앱이 켜진 뒤 설치된 claude 를 못 찾는다. 그래서 실행은
    항상 `ClaudeCli.Locate()` 결과를 쓴다(새 창은 셸 PATH 앞에 폴더를 붙이고, 세션 유지는 전체 경로로 직접 실행). 되돌리지 말 것.
  - `ClaudeCli.Locate()` 는 지난번 경로가 그대로 있으면 파일 하나만 확인하고, 없을 때만 PATH 전체를 훑는다(끊긴 네트워크 드라이브가
    PATH 에 있으면 몇 초씩 걸릴 수 있다). 그래서 화면 갱신(창 활성화·트레이·설정)은 `ClaudeCliService.Refresh()`(백그라운드)로만 하고,
    세션 유지 틱은 대상 프로필이 있을 때만 백그라운드에서 찾는다. 첫 확인 전에는 IsMissing=false(안내 띠 깜빡임 방지).
    진행률 창은 보이는 관리 창에만 붙인다 — 설정 창에 붙이면 설정을 닫을 때 함께 닫혀 설치가 조용히 취소된다.
  - 사용자 PATH 는 기존 값의 종류(보통 REG_EXPAND_SZ)를 유지하고 `%…%` 를 풀지 않은 원문에 덧붙인다(DoNotExpandEnvironmentNames).
  - 개발 PC 에서 설치기를 시험할 때 실제 `~/.local/bin` 을 건드리지 말 것(지금 돌고 있는 claude 가 그 파일이다). 내려받기·검증은
    리플렉션 하니스로, `install` 단계는 USERPROFILE/HOME 을 임시 폴더로 바꾼 셸에서 따로 확인했다.
- Win11은 새 트레이 아이콘을 `^`(숨겨진 아이콘)에 넣음 — 안 보이는 게 정상. ForceCreate() 사용 중.
- 탐색기 메뉴는 Win11에선 기본적으로 "더 많은 옵션 표시"(Shift+우클릭) 안에 나타난다(클래식 메뉴). 2026-10 업데이트부터는
  그 항목도 기본 꺼짐(설정 > 개인 설정 > 상황에 맞는 메뉴). 새 메뉴에 직접 넣는 길은 스파스 패키지뿐이다(아래).
- **스파스 패키지/셸 확장 함정(2026-11, 이 PC 에서 확인한 것)**:
  - 서명은 필수이고 인증서는 **LocalMachine** 에 있어야 한다. `CurrentUser\TrustedPeople` 에만 넣으면 `Add-AppxPackage` 가
    0x800B0109 로 거부한다(직접 시험함) → UAC 1회는 피할 수 없다. 개발자 모드 PC 에서는 서명 없이
    `Add-AppxPackage -Register <AppxManifest.xml> -ExternalLocation <폴더>` 로 시험할 수 있다.
  - **인증서를 다시 만들면 기존 사용자는 UAC 를 한 번 더 거쳐야 한다**(임베드된 지문이 바뀜). 개인 키는 만든 PC 의
    `CurrentUser\My` 와 GitHub 시크릿에만 있다 — 잃어버리지 말 것. Publisher(`CN=akon47`)는 매니페스트와 글자 그대로 같아야 한다.
  - `DllCanUnloadNow` 는 남은 객체가 없을 때 S_OK 를 돌려줘야 한다. 늘 S_FALSE 면 서로게이트(dllhost)가 안 죽고 DLL 을 잡고 있어
    업데이트가 파일을 못 바꾼다. 지금은 메뉴를 닫고 약 5초 뒤 깨끗이 종료된다(확인함). 그래도 설치 직전에 잠겨 있을 수 있어
    Setup.nsi 가 못 지우면 `.old` 로 이름을 바꿔 치운다.
  - **탐색기는 패키지 항목을 클래식 메뉴(Shift+우클릭)에도 보여 준다**(2026-11-16 사용자가 눈으로 확인: 클래식 동사와
    패키지 항목이 둘 다 떴다). 그래서 패키지가 등록되면 `ExplorerMenu.Install` 이 클래식 동사를 내린다 — 되돌리면 중복된다.
    반대로 **탐색기 밖의 IContextMenu 호스트(서드파티 파일 관리자 등)에는 패키지 항목이 나오지 않는다**(하니스로 확인) →
    그런 환경의 사용자는 새 메뉴 옵션을 꺼야 클래식 동사가 유지된다.
  - 새 메뉴는 "클래식 메뉴 복원" 트윅(`HKCU\Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}\InprocServer32`)이
    걸린 PC 에서는 아예 안 뜬다(개발 PC 가 이 상태). 새 메뉴 화면을 보려면 그 키를 지우고 탐색기를 재시작해야 한다.
  - 셸 확장이 띄운 프로세스는 패키지 ID 를 물려받지 않는다(확인함) → 터미널/claude 는 평소와 같은 환경.
  - NativeAOT 링크는 `vswhere.exe` 를 PATH 에서 찾는다. 없으면 "vswhere.exe은(는) 내부 또는 외부 명령…" 이 링커 경로에 섞여
    exit 123 으로 죽는다 → build-package.ps1 이 VS Installer 폴더를 PATH 에 넣는다.
  - 한글이 든 `.ps1` 은 **UTF-8 BOM** 으로 저장할 것(Windows PowerShell 5.1 이 BOM 없는 파일을 ANSI 로 읽어 깨진다).
  - 버전은 exe 와 패키지가 같아야 한다(`IsUpToDate` 가 어셈블리 버전과 비교) — build-installer.ps1 이 exe 의 파일 버전을 넘긴다.
  - UAC 정책이 "관리자는 확인 없이 승격"(`ConsentPromptBehaviorAdmin=0`)인 PC 에서는 옵션을 켜도 UAC 창이 안 뜬다(정상).
- **시작 순서: `InitLanguage()` 가 `ReconcileStartupSettings()` 보다 먼저**여야 한다. 복원 단계가 탐색기 메뉴 제목을 현재 언어로
  레지스트리에 쓰는데, 순서가 뒤집히면 영어("Run with Claude")로 써 버린다(0.13.0 작업 중 실제로 냈던 회귀).
- **탐색기가 넘기는 드라이브 루트 경로**: `"%V"` 가 `"C:\"` 로 치환되면 `\"` 가 따옴표 이스케이프로 읽혀 인자가 `C:"` 가 된다.
  `TryHandleCliLaunch` 가 끝의 따옴표를 떼고 역슬래시를 되돌린다. 셸 확장 쪽은 처음부터 끝 역슬래시를 두 배로 적어 넘긴다.
- 탐색기 `--launch` 실행: 스킵권한이 "매번 묻기"(SkipPermissions=null)면 실행 전에 스킵권한 다이얼로그를
  띄운다(취소하면 실행 안 함). 기억값이 있으면 UI 없이 그 값으로 바로 실행.
- **oauth 토큰 갱신(반드시 지킬 것)**: 갱신 엔드포인트는 `https://api.anthropic.com/v1/oauth/token` 이다.
  예전 주소 `console.anthropic.com/v1/oauth/token` 은 **404**(0.10.0 까지 이 주소여서 갱신이 조용히 실패 →
  안 쓰는 계정의 리프레시 토큰이 그대로 만료됐다). 또 **User-Agent 를 안 보내면 Cloudflare 가 1010(403)** 으로
  막는다 — 토큰 요청에도 usage 와 동일한 CLI 헤더(`AddCliHeaders`)를 붙일 것.
  실패를 **상태코드로만 판정하지 말 것**: 404/403/5xx/429 를 "재로그인 필요"로 오인하면 멀쩡한 계정이
  만료로 보인다(0.10.0 의 실제 증상). 본문의 OAuth 오류코드(`invalid_grant` 등)일 때만 거부로 취급한다.
- **~/.claude 가 활성 프로필 것이 아닐 수 있다**: 전환 없이 오래 두면 `ActiveProfileId` 와 ~/.claude 의 실제
  계정이 어긋난다(사용자가 격리 실행만 쓰면 ~/.claude 는 몇 달 전 상태로 멈춘다 — 액세스 토큰뿐 아니라
  **리프레시 토큰까지 만료**된다). 그래서 ~/.claude 를 그 프로필 것으로 믿기 전에 `ProfileStore.HomeBelongsTo`
  (= ~/.claude.json 의 oauthAccount 이메일 비교)로 확인한다. 두 곳에서 쓴다:
  ① 사용량/상태 판정의 자격증명 후보(`CredentialSources`), ② `SwitchTo` 에서 떠나는 프로필로 토큰을 되돌려
  저장할 때(아니면 **남의 낡은 토큰으로 멀쩡한 보관본을 덮어써** 계정이 망가진다).
- **관리자 권한 실행과 CLAUDE_CONFIG_DIR**: `Verb=runas`(ShellExecute) 경로에선 `ProcessStartInfo.EnvironmentVariables`
  를 쓸 수 없다(설정해 두면 Start 에서 예외). 그래서 격리 폴더는 **셸 명령 안에서** 건다
  (`cmd: set "CLAUDE_CONFIG_DIR=…" & …` / `pwsh: $env:CLAUDE_CONFIG_DIR='…'; …`). 일반 실행도 같은 방식으로
  통일했으니 한쪽만 되돌리지 말 것(경로에 공백·`&`·작은따옴표가 들어가도 이 인용 방식으로 안전).
- **세션 유지 한마디**: 0.15.0 부터 `claude -p --no-session-persistence --safe-mode --model haiku "hi"` — 기록을 남기지 않고
  훅·플러그인·MCP 를 띄우지 않으며 모델별 주간 한도를 아낀다. `--bare` 는 **claude.ai 로그인을 쓰지 않아** 쓸 수 없다.
  예전 버전이 남긴 "hi" 기록(entrypoint sdk-cli)은 세션 브라우저가 계속 숨긴다(SessionStore.IsSdkEntry + KeepAlivePrompt) —
  프롬프트 문자열을 바꾸지 말 것.
- **다른 계정 대화 이어하기(2.1.341+)**: 트랜스크립트에 `session-owner`(accountUuid/organizationUuid)가 남고, 다른 계정으로
  `--resume` 하면 claude 가 묻거나(대화형) 멈춘다(-p). 앱이 확인을 받은 뒤 `--allow-account-switch`(같은 세션) 를 붙인다(버전 확인 후).
  `--fork-session` 은 새 id 사본이라 앱의 복사 모델과 겹쳐서 쓰지 않는다.
- **세션 이름**: `/rename` → `custom-title`(customTitle) 이 `ai-title` 보다 우선. claude 는 둘(+last-prompt)을 **파일 끝에 다시 적어 둔다**
  → 꼬리 128KB 만 읽으면 된다. 트랜스크립트 앞부분엔 수백 KB 짜리 요청 기록 줄이 있어 cwd 를 안 뒤에는 64KB 넘는 줄을 파싱하지 않는다.
  목록 대상은 이름이 GUID 인 `projects\<enc>\<id>.jsonl` 만(agent-*, `<id>.orphaned-….jsonl`, 사이드카 폴더 안 파일 제외).
- **projects 폴더명**: 영숫자 아닌 문자 → '-', **200자를 넘으면 200자 + "-" + 해시**(cwd 의 31 곱셈 32비트 해시 절댓값의 36진수).
  206자 cwd 로 claude 가 만든 폴더명과 일치 확인(ProjectFolderEncoder).
- **토큰 갱신 경합**: claude 는 `.oauth_refresh.lock` 로 갱신을 잠그고 임시 파일로 쓴다. 앱이 같은 리프레시 토큰으로 동시에 갱신하면
  한쪽이 거부될 수 있어, 그 설정 폴더에 살아 있는 claude(`sessions\<pid>.json`)가 있으면 갱신을 claude 에 맡기고(Unavailable — 화면은
  직전 값 유지) 앱이 쓸 때는 임시 파일 → File.Replace. 갱신 주소는 api.anthropic.com 먼저, 404/403 이면 platform.claude.com(claude 현재 주소).
- **전환 경고**: 예전 `IsClaudeRunning` 은 claude.exe 를 모두 세서 격리 창·세션 유지까지 걸려 늘 경고가 떴다. 이제 ~/.claude 의
  `sessions\<pid>.json` 으로 **기본 로그인을 쓰는 claude 만** 센다. 전환·삭제는 확인 창 없이 하고 토스트 [되돌리기]를 준다
  (삭제한 프로필 폴더는 `backups\deleted\<id>-<시각>` 으로 옮겨 30일 뒤 시작할 때 정리).
- **빈 프로필 폴더 정리**: 시작 시 `ProfileStore.PruneOrphanDirs` 가 profiles.json 에 없고 `.credentials.json`/`.claude.json`/
  `projects` 가 전부 없는 폴더(plugins/ 만 남은 껍데기)만 지운다. 데이터가 있는 폴더는 절대 건드리지 않는다.
- **`--show` 인자**: 트레이 토스트 대신 관리 창을 바로 연다(바로가기/UI 자동화용). `--autostart` 는 토스트 억제.
- 설치 후엔 자동실행/탐색기메뉴 토글을 껐다 켜서 레지스트리가 설치된 exe 경로를 가리키게.
- 커밋 작성자는 이 repo 의 로컬 git config 에 설정된 값을 그대로 쓴다(바꾸거나 문서에 적지 말 것).
- 외부 프로젝트명/브랜드는 코드·주석·식별자·경로 어디에도 넣지 말 것(사용자 요청).
- 작업 방식: 모호하면 먼저 묻고, 큰 변경은 작은 마일스톤으로 나눠 진행(사용자 선호).
- **시험(2026-12-18~)**: `tests/Claude-Account-Switcher.Tests`(xUnit) — 가짜 홈·데이터 폴더(`AppPaths.HomeOverride/DataOverride`)에서
  캡처·전환·토큰 되돌려 저장·남의 로그인 보호·profiles.json 복구·API 키 얹기/걷기·자격증명 읽기·플랜 이름.
  `ClaudeCliCompatTests` 는 `CAS_CLAUDE_EXE`(claude.exe 경로)가 있을 때만, 앱이 바꾼 파일을 **진짜** `claude auth status --json` 이
<<<<<<< Updated upstream
  같은 계정으로 읽는지 본다(네트워크 안 씀) — Claude Code 가 로그인 파일 자리·필드를 바꾸면 여기서 깨진다.
=======
  같은 계정으로 읽는지 본다(네트워크 안 씀) — Claude Code 가 로그인 파일 자리·필드를 바꾸면 여기서 깨진다. build.yml 도 `dotnet test` 를 돈다(호환 시험은 건너뜀).
>>>>>>> Stashed changes
  **릴리스 전 전체 시험**: `ci/vm-test.ps1 -Version X.Y.Z` — 실제 Windows 11 에서 최신 Claude Code 받기 → 단위·호환 시험 → 설치 파일 빌드 →
  최신 릴리스 설치 후 새 설치 파일로 업데이트(버전·locale·등록 정보) → 설치된 exe 로 화면 46장(모든 페이지 x 한/영, 기본·설정 x 14개 언어) → 조용한 제거.
  결과는 `-Out` 폴더의 `result.json`·`screens\`. 하나라도 실패하면 릴리스하지 않는다.
- **릴리스 모델**: `main`에 **일반 커밋**을 선형으로 쌓는다(squash/force-push 안 함 — CONTRIBUTING.md 기준).
  배포 시 `<Version>`을 올린 커밋을 푸시하고 `vX.Y.Z` 태그를 밀면 `release` 워크플로가 자기완결 인스톨러를
  빌드해 GitHub Release로 올린다(공개되면 `winget` 워크플로가 PR 생성). 브랜치는 `main` 유지(master로 안 바꿈).
- **release 잡은 `windows-2022` 러너 고정(NSIS 3.10 내장)**: `windows-latest`(=windows-2025)에는 NSIS 가 없고,
  choco 는 피드가 503 을 돌려 패키지를 못 찾아도 exit 0("installed 0/0")을 내며, SourceForge 는 러너에서 429/403 을
  준다 → v0.11.0 릴리스 런이 두 번 연속 "makensis.exe 를 찾지 못했습니다"로 실패했다. 이제 내장 makensis 를
  `Find-Makensis`(실제 파일 존재)로 먼저 찾고, 없을 때만 choco 3회 → SourceForge portable 순으로 시도한다.
  windows-2022 이미지가 은퇴하면 NSIS 를 내장한 다른 이미지로 옮기거나 zip 을 저장소 릴리스 자산으로 셀프호스트할 것.
  릴리스가 이 단계에서 죽으면(릴리스 객체가 아직 없을 때) 태그를 지우고 다시 밀면 새 워크플로 파일로 재실행된다.
- **winget 자동 제출은 패키지가 winget-pkgs에 이미 존재해야 성공**(winget-releaser는 업데이트만 처리).
  최초 등록(0.5.0) 심사 중에 낸 릴리스(0.6.0~0.7.3)는 winget 잡이 실패했음(continue-on-error라 런은 초록으로 보임).
  이런 경우 버전을 새로 올릴 필요 없이 해당 release 런의 **winget 잡만 재실행**하면 그 태그 버전으로 제출된다.
- **winget 잡 `CreateRef` 권한 오류(0.10.0~0.11.0 연속 실패, 2026-09-22 원인 확정)**:
  `akon47 does not have the correct permissions to execute CreateRef`. 토큰(classic `public_repo`)·포크·push 권한은
  모두 정상이었다. 진짜 원인은 포크 `akon47/winget-pkgs` 의 master 가 upstream 보다 수만 커밋 뒤처진 상태에서
  komac 이 upstream 최신 커밋을 가리키는 브랜치를 포크에 만들 때 **워크플로 파일 변경이 포크로 들어오므로
  `workflow` 스코프가 필요**한 것(winget-releaser README 명시: classic PAT 에 `public_repo` + `workflow`,
  fine-grained 미지원). 7월엔 포크가 최신이라 통과했고 8월부터 밀려서 실패.
  근본 해결은 `WINGET_TOKEN` 을 **`public_repo` + `workflow`** 스코프의 classic PAT 로 재발급하는 것.
  **현재 운영 방식(사용자 결정, 2026-09-22)**: 토큰은 `public_repo` 만 유지한다. 대신 릴리스 후 winget 잡이
  `CreateRef` 로 실패하면 **사용자가 GitHub 웹 https://github.com/akon47/winget-pkgs 에서 "Sync fork → Update branch"**
  를 누른 뒤 그 release 런의 winget 잡만 재실행한다(`gh run rerun <id> --failed`). 0.11.0 은 이 절차로
  winget-pkgs PR #438723 이 열렸다. `gh repo sync` 는 gh 토큰(`repo, read:org, gist`)에 `workflow` 가 없어 같은 이유로
  거부되므로 Claude 가 대신 동기화할 수 없다(사용자가 `gh auth refresh -s workflow` 를 해 주면 가능).
  릴리스 자체(인스톨러·자동 업데이트)는 이 문제와 무관하게 항상 정상이다.
- **winget 매니페스트 아키텍처(중요)**: NSIS 스텁은 x86 PE 라 komac(winget-releaser)이 파일 분석만으로는
  아키텍처를 x86 으로 오검지 → 게시된 x64 매니페스트와 불일치로 winget-pkgs 검증이 거부("Missing x64 installer",
  0.7.3 PR 에서 실제 발생 → fork 브랜치에서 x86→x64 수동 수정으로 해결). komac 은 **URL 에 x64 가 있으면 그 값을
  우선**하므로 인스톨러 파일명에 `-x64` 를 붙였다(Setup.nsi OutFile + release.yml installers-regex, v0.7.3 이후).
  파일명을 바꾸거나 접미사를 빼지 말 것. `Target amd64-unicode`(진짜 x64 스텁)는 표준 NSIS 배포판에 스텁이
  없어(로컬 3.11·choco 동일) 쓸 수 없다. 구버전 자동 업데이트는 무영향(UpdateService 는 "Setup" 포함 + .exe 로 매칭).
- **API 키 계정 시험 함정**: claude 를 시험 폴더로 띄울 때 `cmd /k set "CLAUDE_CONFIG_DIR=…" & claude` 의 따옴표가
  `Start-Process` 를 거치며 벗겨지면 값 끝에 공백이 붙어 **엉뚱한 빈 폴더**로 열린다(전부 온보딩 화면으로 보여 한참 헤맸다).
  시험 스크립트에서는 `set VAR=값&명령` 처럼 공백 없이 잇는다. 요청 헤더·주소·모델은 로컬 가짜 서버(/v1/messages 에 SSE 응답)로 본다.
- **다국어 추가는 JSON만**: 빌드에 포함하려면 `Localization/xx-XX.json`에 `_culture`/`_name` 포함해 추가
  (csproj `Content` 글롭이 출력 `locale\`로 복사). 재컴파일 없이 늘리려면 **설치 폴더 `locale\`에 JSON을
  직접 떨궈** 넣으면 된다(런타임에 그 폴더를 스캔). 매니저엔 손대지 말 것. JSON은 UTF-8(BOM 무관),
  문자열 안 따옴표는 이스케이프하거나 전각 “ ” 사용.
- 탐색기 우클릭 메뉴 아이콘은 exe 아이콘(`"<exe>",0`)을 가리킴 → 아이콘 바꿔도 옛것 보이면 **윈도우 아이콘 캐시**.
- **코드 스타일**: `.editorconfig`(C#/네이밍/분석기 심각도) + `Settings.XamlStyler`(XAML 포맷) + `stylecop.json`.
  StyleCop/Roslynator 빌드 강제는 `Directory.Build.props`에서 **옵트인**(현재 간결한 한 줄 스타일이라 켜면 ~300 포맷 경고).
- **MVVM 노코드비하인드 지향**(사용자 선호): 뷰 상호작용은 커맨드(`[RelayCommand]`)+ `Behaviors/<타입>/` 첨부 동작으로,
  `*.xaml.cs` 이벤트 핸들러 지양. 단축키는 네이티브 `InputBindings`. 자세한 규약은 `CONTRIBUTING.md`.
  행 메뉴는 ProfileItemViewModel.Owner(MainViewModel) 로 명령을 위임한다(ContextMenu 의 DataContext = 행).
- **코드 스타일은 최신 C#**(사용자 요청): primary constructor(DI 서비스/VM), 컬렉션 식 `[]`, target-typed `new()`,
  패턴 매칭(`is { } x`, 속성 패턴), `sealed` 기본, `[GeneratedRegex]`, `Lock`, raw string literal. 미사용 코드는 두지 않는다
  (0.12.0 에서 Converters 라이브러리 전체·테마 토큰·로컬라이즈 키를 제거했다). 로거는 넣지 않는다(사용자 결정).
