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

- **.NET 10 WPF** (`net10.0-windows`, 세 프로젝트 모두). 9(STS)의 지원 기간이 끝나 LTS 인 10 으로 올렸다(2026-12). CI 의
  setup-dotnet 도 `10.0.x`. 네임스페이스 `ClaudeAccountSwitcher`, 어셈블리/exe `Claude-Account-Switcher`.
- **MVVM**: `Microsoft.Extensions.DependencyInjection`(MS IoC) + `CommunityToolkit.Mvvm`
  (`ObservableObject`/`[ObservableProperty]`/`[RelayCommand]`). App.xaml.cs가 합성 루트(DI 컨테이너 구성).
- **테마(자체 디자인)**: `Theme/` 리소스 사전. 어두운 테마(배경 `#1E1E1F` / 컨트롤 `#212121`) + **밝은 테마(0.23.0)**, 액센트 Azure `#0078D4`.
  커스텀 타이틀바(WindowChrome)·컨트롤 스타일 전부 스톡 WPF 대상으로 디커플드.
  - **밝게 · 어둡게 · 시스템 설정 따라가기(0.23.0, 기본 = 시스템)**: `Theming/ThemeManager.cs`, 설정 > 일반 "테마"(`AppData.Theme`). 색은 `Colors.xaml`(어두운)과
    `Colors.Light.xaml`(밝은)에 **같은 이름으로** 있고(토큰을 더하면 두 파일에 함께), `XxxColor…` 의 짝이 브러시 `XxxBrush…` 다. 이름은 어두운
    테마의 색을 따랐다 — `WhiteBrush` 는 "가장 또렷한 글자색"(밝은 테마에서는 거의 검정)이다. 강조색으로 칠한 것 위의 글자·기호는
    `OnAccentBrush`(늘 흰색), 올렸을 때 얹는 빛은 `OverlayBrush`(어두운 테마 흰빛 · 밝은 테마 검은빛)를 쓴다.
    `ThemeManager.Apply` 가 고른 테마의 색·브러시 묶음을 앱 리소스 맨 뒤에 갈아 끼우면 열려 있는 창까지 그 자리에서 바뀐다
    (Windows 의 앱 모드가 바뀔 때도: `SystemEvents.UserPreferenceChanged`). 창의 시스템 테두리·프레임 밝기는 `ThemeManager.Changed` 를 듣고 맞춘다.
  - **그래서 테마의 브러시는 어디서나 `DynamicResource` 로 쓴다**(스타일·템플릿 안에서도 — 0.23.0 에서 202곳을 바꿨다). `StaticResource` 로 쓰면
    그곳만 어두운 테마에 머문다(애니메이션의 값처럼 DynamicResource 를 쓸 수 없는 곳은 두 테마에서 같은 색을 직접 적는다).
    **브러시의 색을 그 자리에서 바꾸는 방식은 안 된다**(두 번 해 봤다): WPF 가 앱 리소스의 브러시를 얼리고, 얼지 않게 해 두어도(표현식)
    스타일의 Setter 와 템플릿이 값을 따로 쥐어서 창이 열린 채 바꾸면 절반만 바뀐다. 색을 DynamicResource 로 보는 브러시도 같은 까닭으로 반만 된다.
  - **대화 창의 터미널 본문은 늘 어둡다**: 글자색은 claude 가 자기 테마(계정마다의 설정)로 정하는데, 그것과 어긋나면 흰 바탕에 흰 글자가 된다.
    탭 줄·상태 막대만 테마를 따른다. 끌 때의 이름표(`TabDrag`)도 어두운 채다.
  - **창 유리 배경(0.23.0, 설정 > 일반 "창 배경": 기본 · 은은하게 · 유리 — `AppData.WindowGlass`, 기본은 꺼짐, Windows 11 22H2 이상에서만 보인다)**:
    `ThemedWindow.ApplyBackdrop` 이 `DWMWA_SYSTEMBACKDROP_TYPE`(Mica 2 / 아크릴 3)를 걸고 WPF 의 바탕을 비운다. 스타일은 `HasBackdrop` 일 때
    프레임을 창 전체로 넓힌 WindowChrome(`GlassFrameThickness=-1`)으로 바꾸고 불투명한 바탕 대신 `GlassTintBrush` 만 얹는다(제목 줄·본문 줄은
    늘 Transparent — 바탕은 창이 한 번만 칠한다). 카드·목록·터미널은 불투명한 채라 그 사이의 여백과 제목 줄에서 유리가 보인다.
    **함정**: ① 프레임을 창 전체로 넓히면 시스템이 자기 창 버튼을 우리 버튼 밑에 한 벌 더 그린다(겹쳐 보인다 — 사용자가 봤다) → 유리를 켤 때
    `WS_SYSMENU` 를 뗀다. ② 시스템은 **쓰고 있는 창에만** 유리를 깐다(다른 창은 단색) — Windows 의 다른 앱과 같다. ③ 유리 위의 글자는
    ClearType 이 아니라 회색 농담으로 그려진다(불투명한 카드 안은 그대로). 작은 창(`FloatingWindow`)의 유리는 이 설정과 상관없이 늘 켜져 있다.
  - **화면 확인**: `--theme light|dark` · `--then-theme light|dark`(창이 뜬 뒤에 바꾼다 — 열린 창이 다 따라오는지) · `--glass mica|acrylic`
    (그림을 깐 창 위에서 화면을 그대로 뜬다). 밝은 테마로 모든 화면(관리 창·설정·대화 기록·사용량·다이얼로그·대화 창·작은 창)을 찍어 확인했고,
    어두운 → 밝은 → 어두운으로 되돌린 화면이 처음과 바이트까지 같았다. **사람 손으로 안 해 본 것**: Windows 의 앱 모드를 바꿨을 때 따라오는 것 ·
    유리를 켠 채 창을 최대화·스냅·끌기 · 유리를 켠 대화 창의 모습 · 유리를 켠 창에서 Alt+F4.
  - **글과 줄 맞춤(0.24.2)**: ① 여러 줄이 될 수 있는 글은 `TextBlock` + `TextWrapping` 이 아니라 **`ctrl:WordWrapTextBlock`**(작은 설명은
    `DescriptionWordWrapStyle`)로 쓴다 — WPF 는 한글을 글자 사이 아무 데서나 끊어 "그대로/예요"가 된다. 한글이 든 글에만 우리 줄 바꿈을 쓰고
    나머지 언어는 WPF 에 맡긴다(`WordWrap.Applies` — 일본어·중국어는 낱말로 나누면 안 된다). 골라 복사하는 글은 `WordWrapTextBox`(`Source`) —
    넣은 줄바꿈이 복사한 글에 섞이지 않는다. ② 글자 그리기 방식은 `TextClarity` 가 배율로 정한다(125% 미만 Display, 이상 Ideal). 창에
    `TextFormattingMode` 를 직접 적지 않는다. ③ 입력칸의 안쪽 여백은 템플릿에서 따로 주지 않는다(WPF 가 PART_ContentHost 에 넣어 줘 두 번 들어간다).
    높이는 단추와 같은 32. ④ 대화 상자의 본문과 버튼 줄은 좌우 24. ⑤ 1px 선·꺾쇠·체크는 픽셀 가운데(.5)를 지나게 그린다.
    ⑥ 관리 창의 칸 폭은 14개 언어의 가장 긴 글에 맞춘다 — 문구를 고치면 `--lang` 을 바꿔 가며 찍어 본다.
    **배율 확인**: `--screenshot … --dpi 120|144`(모니터를 바꾸지 않고 그 배율로 배치해 찍는다. 창은 화면 밖에 뜬다).
- 트레이: **H.NotifyIcon.Wpf `2.3.2` 핀 고정**. 2.4.x는 net9 자산을 빼고 net10만 제공해서, net9 시절에는 net462로
  폴백되어 런타임 로드에 실패했다. 지금은 net10 이라 올릴 수는 있지만 2.3.2 로 문제가 없어 그대로 둔다
  (올리면 트레이 아이콘·알림·메뉴를 다시 확인할 것).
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
  csproj가 `Localization\*.json`을 `Content`(TargetPath=`locale\…`)로 출력 폴더에
  복사하고, 인스톨러 `File /r`가 설치 폴더로 옮긴다. 각 JSON이 `_culture`/`_name` 메타를 품는다.
  **언어 추가 = 설치 폴더 `locale\`에 JSON 1개 떨궈 넣기(재컴파일 불필요)** 또는 `Localization\`에 추가 후 빌드.
  첫 실행 시 윈도우 UI 언어로 자동 선택.
- **자동 업데이트의 서명 확인(0.19.0)**: 예전에는 릴리스의 Setup.exe 를 받아 그대로 실행했다 — 릴리스 자산이 바꿔치기되면 모든 사용자 PC 에서
  실행된다. 이제 릴리스에 설명서 `update.json`(앱 식별자·버전·파일 이름·크기·SHA-256)과 그 서명 `update.json.sig`(ECDSA P-256/SHA-256,
  r·s 를 이은 64바이트의 Base64)가 함께 올라오고, 앱은 **자기 안의 공개키로 서명을 확인한 설치 파일만** 실행한다(`Services/UpdateVerifier.cs`).
  - **순서**: 서명 확인 → 그때서야 설명서를 읽어 앱 식별자·"태그의 버전 = 설명서의 버전"·지금보다 높은 버전·파일 이름꼴 확인 → 설명서가
    말한 파일을 받아 크기·해시 대조(말한 크기를 넘으면 받다가 그만둔다) → 확인한 핸들을 쥔 채(쓰기·지우기 막음, `VerifiedInstaller`) 실행.
    GitHub 가 알려 준 값(자산 크기 등)은 화면 표시에만 쓴다. 확인하지 못하면 파일을 지우고 오류 화면 — **"그래도 설치"는 만들지 않는다**.
  - **키**: 공개키는 `Installer\update-keys\*.pub`(여러 개 가능, csproj 가 `UpdateKey.*` 로 임베드). 개인키는 GitHub 시크릿
    `UPDATE_SIGNING_KEY`(PKCS#8 의 Base64)에만 있다 — MSIX 서명 키와 다른 키다. `Installer\new-update-key.ps1` 이 키를 만들어 개인키를
    메모리에서 곧바로 `gh secret set` 의 표준 입력으로 보낸다(파일·화면·명령줄에 남기지 않는다). **시크릿은 다시 꺼낼 수 없다** — 지우면
    그 키로는 더 서명할 수 없다. 키를 바꿀 때는 새 공개키를 더한 버전을 **예전 키로 서명해 먼저 내보낸 뒤** 시크릿을 바꾼다
    (`-ReserveKeyFile` 로 예비 키를 만들어 두면 주 키를 잃어도 이어 갈 수 있다).
  - **릴리스 쪽**: `Installer\sign-update.ps1`(Windows PowerShell 로도 돈다: CNG)이 설명서를 만들고 서명한 뒤 앱에 넣는 공개키로 다시 확인한다 —
    맞지 않으면 릴리스가 멈춘다. release.yml 은 서명 단계에만 키를 넘기고, 태그 릴리스에서 키가 없으면 실패하며, 릴리스를 **초안으로 만들어
    세 파일이 모두 올라간 것을 확인한 뒤 공개**한다. 서드파티 액션은 커밋 SHA 로 고정했다.
  - **호환**: 0.18.x 까지의 앱은 서명을 모르고 이름에 "Setup" 이 든 .exe 를 받아 실행한다 → Setup exe 의 이름·자산 형식을 바꾸지 말 것.
  - **시험**: `UpdateVerifierTests`(정상·서명 없음·틀린 서명·변조·다른 앱·낮은 버전·태그 불일치·이상한 파일 이름·키 여러 개 + 서명 스크립트를
    실제로 돌려 앱이 받아들이는지). 끝까지 가는 시험은 시험 키로: `build-installer.ps1 -OutRoot <폴더> -UpdateTestKey <공개키>` 로 두 버전을
    만들고 Windows Sandbox 에서 `--sandbox S --update-feed <로컬 주소> --apply-update <결과 파일>`(쓰는 앱에는 없는 길 — `--sandbox` 에서만 읽고,
    주소를 바꿔도 서명 확인은 그대로다)로 "서명 없음·다른 키·변조는 거절, 정상은 설치"를 돌린다.
  - **릴리스 뒤에 확인한 것(0.19.0)**: 러너가 진짜 키로 서명한 릴리스를 내려받아 앱의 검증 코드·임베드한 공개키로 확인(주 키로 서명됨) ·
    **손대지 않은 0.18.2 가 스스로 0.19.0 으로 업데이트**(Sandbox). 0.19.1 릴리스 뒤에는 **진짜 키로 "새 버전 → 그다음 버전"** 도 확인했다:
    공개된 0.19.0 이 공개된 0.19.1 로 스스로 업데이트하고, 같은 자리에서 설치 파일을 한 바이트 바꿔 놓으면 "안전을 위해 업데이트를 설치하지
    않았어요" 화면이 뜨며 버전이 그대로이고 받은 파일이 지워진다.
  - **함정**: ① 이 PC 의 Windows Sandbox 는 네트워크가 안 된다(켜 두어도 접속 실패) — 옛 버전은 GitHub 만 보므로, Sandbox 안에 GitHub 역할을
    세운다: 임시 인증서(api.github.com·github.com)를 만들어 Sandbox 의 루트 저장소에 넣고 `netsh http add sslcert` 로 443 에 묶은 뒤 hosts 로
    두 이름을 127.0.0.1 로 돌리고, 미리 받아 둔 `releases/latest` 응답과 자산 파일을 HttpListener 로 내준다. 버튼은 UI 자동화(InvokePattern)로
    누른다. ② PowerShell 에서 `CngKey.Create(알고리즘, $null, …)` 은 **$null 이 빈 문자열로 넘어가 키가 이 PC 의 키 저장소에 남는다**
    (시험 키로 실제로 겪음 — 두 번째 호출이 "개체가 이미 있습니다"로 실패해서 알았다). `[NullString]::Value` 를 쓰고 `IsEphemeral` 로 확인한다.
    ③ Sandbox 는 하나만 뜬다: 창 프로세스를 끝내도 VM(vmmemWindowsSandbox)이 잠깐 남아 다음 실행이 조용히 안 뜬다 — 끝난 것을 확인하고 띄운다.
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
  **자동으로 업데이트(0.23.0 — 사용자 요청. Simple Remote Desktop·SimpleVPN 과 같은 방식)**: 설정 "자동으로 업데이트"
  (`AppData.AutoInstallUpdates` — **처음 설치하면 켜짐, 쓰던 사용자는 꺼짐**(알리기만), `ProfileStore.Load`). 켜 두면 새 버전을 찾을 때마다
  백그라운드에서 받아 서명까지 확인해 `%LOCALAPPDATA%\ClaudeAccountSwitcher\update\` 에 둔다(설치 파일 + `update.json` + `.sig` + 태그의 버전,
  `UpdateService.StageAsync`). 다음에 앱이 켜질 때 — 단일 인스턴스를 잡고 목록을 읽은 직후, 창·트레이를 만들기 전 — 그것을 **내려받을 때와
  똑같이 다시 확인하고**(`TakeStaged`: 서명 → 설명서 → 크기·해시, 확인한 핸들을 쥔 채) 설치 프로그램을 띄운 뒤 끝난다(`UpdateCoordinator.InstallStaged`).
  켜진 직후(3분 안)의 확인에서 찾았고 앱의 창을 아무도 쓰고 있지 않으면 받자마자 바꾼다 — PC 가 꺼져 있던 사이에 나온 버전도 켜자마자 적용된다.
  쓰는 중(보이는 창이 있다 · 앱과 함께 닫힐 탭이 있다)에는 받아만 두고 다음에 켜질 때로 미룬다. 건너뛰기로 한 버전은 하지 않는다.
  **되풀이 막기**: 설치를 시작한 버전을 `AutoInstallTriedVersion` 에 적는다 — 설치가 끝났는데도 버전이 그대로면(실패) 다음부터는 알리기만 한다.
  **되돌리기는 없다**(설치 프로그램이 옛 폴더를 비우고 새로 깐다 — 중간에 실패하면 사용자가 설치 파일을 다시 돌려야 한다). 정식 릴리스만 대상이다
  (확인 단계가 사전 릴리스를 건너뛴다). 시험: `StagedUpdateTests` 5개(정상 · 받아 둔 뒤 바뀐 파일 · 다른 키 · 이미 그 버전 · 버전 불일치) +
  `StartupUpdateTests`. **끝까지는 안 해 봤다**: 진짜 릴리스 피드로 받아 두고 다음 시작에 적용되는 것(서명된 두 버전이 있어야 한다 — 위 "끝까지
  가는 시험"의 Sandbox 방식에 `--apply-update` 대신 평소 시작을 쓰면 된다. 지금은 `--sandbox` 에서 자동 확인이 돌지 않는다).
- **버전**: csproj `<Version>`(현재 0.30.0). CI는 `vX.Y.Z` 태그에서 버전을 주입(`build-installer.ps1 -Version`).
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
- **앱 안 탭 — 대화 창(0.18.0)**: claude 를 따로 뜨는 셸 창 대신 앱의 **대화 창**(`Views/TerminalWindow`)에
  탭으로 연다. 설정 "앱 안의 탭으로 열기"(`AppData.OpenInApp`, bool? — **처음 설치하면 켜짐**, 쓰던 사용자는 null = 꺼진 것으로 다루고 관리 창 안내 띠로 한 번 묻는다. 아래 "기본값"). 새 창·이어하기·로그인·탐색기 메뉴가
  모두 `LaunchService` 한곳에서 탭/새 창으로 갈린다(`OpensInApp`). 관리자 권한 실행은 늘 새 창(일반 권한 앱은 승격된 프로그램의
  화면을 품을 수 없다).
  - **기본값(사용자 결정, 2026-12-22)**: 업데이트했다고 쓰던 방식이 바뀌면 안 되므로 기존 사용자에게는 켜지 않는다. `ProfileStore.Load` 가
    profiles.json 이 없을 때만(처음 설치) `OpenInApp = true` 로 시작하고, 파일은 있는데 값이 없으면 null 로 둔다 → 관리 창의 안내 띠
    "대화를 앱 안의 탭으로 열 수 있어요 [괜찮아요][켜 보기]"(`MainViewModel.ShowTabsIntro`). 누르면 값이 적혀 다시 묻지 않는다.
    며칠 써 보고 문제가 없으면 다음 릴리스에서 기존 사용자도 기본으로 바꾸기로 했다(그때는 null 을 켜짐으로 다루면 된다).
    켜고 끄는 일은 `LaunchService.SetOpensTabs` 한곳(상태줄 스크립트 깔기 포함).
  - **탭으로 못 열면 새 창으로**: 프로그램을 띄우지 못했거나(가상 콘솔) 화면을 만들지 못하면(터미널 컨트롤) `TerminalSession.StartFailed` →
    `LaunchService.FallBackToWindow` 가 탭을 닫고 같은 명령을 새 창으로 연 뒤 토스트로 알린다. 탭이 기본인 사용자가 "아무것도 안 열린다"에
    갇히지 않게 하는 장치다. 호스트를 거쳐 띄운 프로그램이 스스로 끝난 것(없는 exe 등)은 실패가 아니라 끝난 탭으로 남는다.
  - **그리기**: `CI.Microsoft.Terminal.Wpf`(Windows Terminal 과 같은 엔진, Simple Remote Desktop 의 원격 터미널과 같은 패키지·버전).
    **가상 콘솔**: `Services/Terminal/PseudoConsole.cs`(ConPTY 직접 호출). 띄우는 명령은 새 창과 똑같다 —
    `Launcher.PrepareInProfile` 이 만든 `ShellCommand`(PowerShell/cmd → `CLAUDE_CONFIG_DIR` → claude)를 그대로 가상 콘솔에 올린다.
  - **배치(칸 나누기 · 옮기기 · 떼기)**: 창의 배치는 나무다 — 잎 = 탭 묶음(`PaneGroup`: 탭 줄 하나), 가지 = 좌우/상하로 나눈 칸
    (`PaneSplit`, 비율 15~85%). `TerminalWorkspace` 가 대화 창 하나와 떼어 낸 창들을 갖고 탭을 옮긴다. 탭을 끌어서: 탭 줄 = 그 자리에
    끼우기, 칸의 가장자리 20% = 그쪽으로 나누기, 가운데 = 그 칸으로 옮기기, 창 밖 = 새 창으로 떼기(`Controls/TabDrag.cs`).
    같은 일을 탭 우클릭 메뉴와 단축키로도 한다(끌기에만 기대지 않는다): Ctrl+Shift+D 오른쪽에 새 탭 · Alt+Shift+D 아래에 새 탭 ·
    F6/Shift+F6 다음·이전 칸 · Ctrl+Tab · Ctrl+Shift+T(같은 곳 새 탭) · Ctrl+Shift+W · Ctrl+Shift+Z(닫은 탭 다시 열기) · Ctrl+Shift+M(이 칸만 크게 보기) · F2(탭 이름) · Ctrl+=/−/0 · Ctrl+휠(글자 크기).
    칸이 비면 접히고, 떼어 낸 창이 비면 닫히고, 떼어 낸 창을 X 로 닫으면 그 탭들은 대화 창으로 돌아간다(대화는 끝나지 않는다).
    탭의 화면(`TerminalView`)은 탭마다 하나뿐이고 칸·창을 옮길 때 그대로 옮겨 온다(`TerminalViewHost`) — 내용·스크롤이 유지된다.
  - **앱이 꺼져도 대화는 계속(터미널 호스트)**: 탭의 가상 콘솔은 앱이 아니라 **호스트 프로세스**(`TerminalHost\` — NativeAOT 2.3MB exe,
    탭마다 하나)가 쥔다. 앱은 이름 있는 파이프(같은 사용자만)로 붙어 입출력을 주고받고, 앱이 종료·업데이트로 사라져도 호스트와 claude 는
    계속 돈다. 앱이 다시 켜지면 `terminal\hosts\<id>.json` 기록을 보고 다시 붙고(`TerminalService.RestoreSessions`), 적어 둔 배치
    (`AppData.TerminalLayout`)대로 탭을 칸에 되돌려 놓는다. 호스트 exe 는 설치 폴더의 `terminal-host\` 에서
    `%LOCALAPPDATA%\ClaudeAccountSwitcher\terminal-host\<빌드>\` 로 **복사해서** 띄운다 — 설치 폴더에서 돌면 업데이트가 그 파일을
    못 바꾼다. 이름이 앱과 달라(`…TerminalHost.exe`) 설치 프로그램의 `taskkill /IM` 에 걸리지 않는다. 제거(업데이트 아님)할 때만
    Setup.nsi 가 호스트를 끝내고 그 폴더를 지운다. 호스트 exe 가 없는 빌드(개발 빌드)는 앱이 직접 쥔다(`LocalTerminal`) — 그때만
    종료·업데이트 전에 "대화가 닫혀요"를 묻는다. 호스트가 쥔 탭은 트레이 [종료]에서 처음 한 번 "계속 실행돼요"만 알린다.
  - **다시 붙었을 때 화면 되살리기**: 호스트가 지난 출력 2MB 와 터미널 모드를 보관한다(`TerminalHost\OutputHistory.cs`). 평소 화면이면
    그 출력을 다시 흘려보내고, 전체 화면(claude)이면 "대체 화면으로"와 켜져 있던 모드·창 제목만 보낸 뒤 앱이 "화면 다시 그리기" 키
    (Ctrl+L)를 보내 claude 가 화면을 새로 그리게 한다(아래 함정. 0.18.1 까지는 `CLAUDE_CODE_ALT_SCREEN_FULL_REPAINT=1` 을 걸었다).
  - **상태 막대**(창 아래, WPF 로 그린다): 플랜 뱃지 · 계정 · 폴더 | 모델 · 컨텍스트 · 5시간/주간 한도 막대와 초기화까지 남은 시간.
    claude 가 상태줄 명령에 주는 JSON 을 그대로 받는다: 탭의 셸에 환경 변수 `CAS_STATUS_FILE` 을 걸어 두면 `cas-statusline.ps1` 이
    그 파일에 JSON 을 적고 **아무것도 출력하지 않는다**(탭 안에서는 글자 상태줄 대신 이 막대가 보인다). claude 가 알려 주기 전·
    알려 주지 않는 값은 `UsageService` 조회값으로 메운다. 사용자 상태줄이 따로 있으면 스크립트를 깔지 않으므로 조회값만 쓴다.
    한도를 다 쓰면 막대에 **[다른 계정으로 이어하기 ▾]** 가 뜬다(탭 메뉴에도 있다): 상태 JSON 의 `session_id` 로 그 대화를 찾아
    다른 계정으로 복사해 같은 칸에 새 탭으로 연다(기존 `LaunchService.ResumeAsync`).
  - **탭의 상태 · 알림**: 점 = 쉬는 중(회색)/일하는 중(하늘색 깜빡임)/확인 필요(주황)/안 보는 사이 끝남(초록)/끝난 탭(빨강).
    claude 가 창 제목 앞에 두는 글리프로 읽는다(✳ = 쉬는 중, 돌아가는 글리프 = 일하는 중). 일하다 멈추면 — 그 탭을 보고 있지 않을 때 —
    트레이 알림("Claude가 기다리고 있어요", 누르면 그 탭). 설정 "Claude가 멈추면 알림"(`AppData.TerminalNotifications`, 기본 켜짐).
    **"확인 필요"는 훅으로 가린다**(`Services/AttentionHooks.cs`): 제목으로는 일을 마친 것과 권한을 물으며 멈춘 것을 가릴 수 없어서,
    계정 폴더 `settings.json` 의 `hooks` 에 `PermissionRequest` · `PreToolUse`(AskUserQuestion 만) · `Elicitation` 을 건다. 훅(`cas-hook.ps1`)은
    탭의 사건 파일(`<상태 파일>.events`)에 "훅 이름 탭 도구 이름" 한 줄을 적을 뿐 아무것도 출력하지 않고, 이 앱의 탭이 아니면(`CAS_STATUS_FILE`
    없음) 곧바로 끝난다. 1초 틱이 그 파일을 읽어 `TerminalSession.ReportWaiting` → 주황 점 + "권한 확인을 기다리고 있어요"/"질문에 답을
    기다리고 있어요". 사용자가 그 탭에서 키·클릭·붙여넣기를 하거나 claude 가 다시 일하기 시작하면 푼다. 훅이 걸린 탭이 일하다 멈췄는데
    기다린다는 소식이 없으면 "작업이 끝났어요"라고 알린다(그래서 멈춘 뒤 1.5초 기다렸다 알린다). 사용자의 훅은 건드리지 않는다 — 우리
    스크립트 이름이 든 항목만 넣고 뺀다. "일하는 중"에 부르는 훅(도구를 쓸 때마다)은 걸지 않는다(훅 하나가 PowerShell 을 한 번 띄운다).
    Claude Code 2.1.63 이상에만 걸고, 탭을 쓰지 않으면 걷어 낸다(`LaunchService.EnsureAttentionHooks`).
    **절전 막기**: 설정 "Claude가 일하는 동안 PC 절전 막기"(`AppData.KeepAwakeWhileWorking`, 기본 꺼짐) — 일하는 탭이 있는 동안만
    `SetThreadExecutionState`(화면은 꺼진다)를 걸고 틱에서 푼다(`TerminalService.UpdateKeepAwake`, 걸고 푸는 일은 같은 스레드에서).
    탭 글자 = 계정 · 폴더(· claude 가 정한 대화 주제). 셸이 종료 코드 0 으로 끝나면 탭도 닫고, 로그인 탭은 로그인이 끝나면 닫는다.
  - **창을 닫아도 대화는 계속**(숨기기만 한다). 다시 여는 곳: 화면의 **작은 창**(아래), 트레이 "대화 창 열기 (N)", 관리 창 머리줄 [대화 창 N].
  - **작은 창(0.23.0 — 사용자 요청)**: 탭이 열려 있는데 대화 창(떼어 낸 창 포함)이 하나도 보이지 않으면 화면 구석에 작은 창이
    뜬다(`Views/StatusPillWindow` · `ViewModels/StatusPillViewModel`, 설정 "대화 창을 닫으면 작은 창 띄워 두기" = `AppData.StatusPill`, 기본 켜짐).
    예전에는 트레이 → 관리 창 → [대화 창]을 거쳐야 다시 열 수 있었다. 최소화한 창은 작업 표시줄에 있으므로 띄우지 않는다.
    - **보이는 것**: 탭마다 점 하나(대화 창 탭의 점과 같은 색·뜻, 5개까지 + "+N") + 지금 가장 알아야 할 한 줄. 먼저 알릴 순서는
      답을 기다림 > 안 보는 사이 끝남 > 일하는 중 > 쉬는 중 > 끝난 탭(`PillState` 의 순서가 곧 그 순서). 그 상태의 탭이 하나면 "계정 · 폴더"를,
      여럿이면 개수를 말한다. 일한 지 1분이 넘으면 "3분". 창을 두른 선이 답을 기다리면 주황, 끝났으면 초록(글자를 안 읽어도 보인다).
    - **동작**: 누르면 대화 창 — 답을 기다리거나 방금 끝난 탭이 있으면 그 탭이 바로 열린다(`Target`). 마우스를 잠깐(0.3초) 올리면 탭 목록이
      펼쳐지고(탭이 둘 이상일 때) 줄을 누르면 그 탭. 어디든 잡고 끌면 옮겨진다. 올렸을 때 오른쪽 끝의 [×] = 지금만 숨기기(대화 창을 다시
      닫으면 또 뜬다, 처음 한 번 "설정에서 끌 수 있어요" 알림). 전체 화면 프로그램 위에는 띄우지 않는다(1초마다 `CanShowPopup`).
    - **자리**: `FloatingPlacement` = 모니터 + 구석 + 거리(DIP). 놓은 곳에서 가장 가까운 구석에 붙은 것으로 기억해서 해상도·작업 표시줄이
      바뀌어도 같은 구석에 있다. 옮긴 적이 없으면 **방금 닫은 대화 창이 있던 모니터**의 오른쪽 아래. 위쪽 구석에 있으면 목록은 아래로 열린다.
      같은 구석에 뜨는 권한 확인 창은 작은 창 위에 놓이고(`CornerPopupBehavior.Occupied`) 그동안 목록은 펼치지 않는다.
    - **유리 배경**(`Controls/FloatingWindow.cs`): Windows 11 22H2 이상에서 DWM 아크릴(`DWMWA_SYSTEMBACKDROP_TYPE` = 3) + 창 전체를
      프레임으로 넓히기 + WPF 바탕 투명. 둥근 모서리·그림자·1px 선도 시스템이 그린다(선의 색 = `FrameColor`). 그 위에 어두운 빛 50%를
      얹어 흰 배경 위에서도 글자가 읽힌다(밝은 문서·검은 글자 위에서 찍어 확인). 그 밖의 Windows 는 불투명한 테마 배경.
      **비치는 창(AllowsTransparency)으로 만들면 시스템 배경이 깔리지 않는다.** 포커스를 받지 않는 창이라 시스템이 "쓰지 않는 창"으로 보고
      유리를 단색으로 바꾸려 하므로 `WM_NCACTIVATE` 를 늘 "쓰는 창"으로 답한다. 내용이 늘고 줄 때는 `WM_WINDOWPOSCHANGING` 에서
      크기와 위치를 한 번에 고쳐 붙은 구석이 튀지 않는다.
    - **함정**: 끌기를 시작하며 창이 마우스를 가져오면, 안의 버튼이 "마우스를 놓쳤다"고 알리는 소식(LostMouseCapture)이 **창까지 올라온다** —
      그것을 끌기가 끝난 것으로 읽어 창이 한 걸음만 따라오고 마우스를 쥔 채 남았다(진짜 마우스로 해 보고서야 찾음). 창이 아직 쥐고 있으면 무시한다.
    - **확인**: `--screenshot <png> --page pill [--state mixed|working|waiting|question|done|idle|ended] [--tabs n] [--expand] [--hover] [--corner tl|tr|bl|br]`
      — 꾸민 탭으로 띄우고, 유리는 창더러 그려 달라는 방식으로는 안 찍히므로 그림을 깐 창 위에서 **화면을 그대로** 뜬다(`RenderFromScreen`).
      끝까지 가는 확인은 `--sandbox` + 가짜 API 키 계정으로: 대화 창에 WM_CLOSE → 작은 창이 뜨고 포커스를 가져가지 않음 → UI 자동화로 누르면
      대화 창이 다시 열림. 올리기·끌기·숨기기는 진짜 마우스(SetCursorPos·mouse_event)로 했다 — **누르기 전에 커서 아래가 그 창인지
      (`WindowFromPoint`) 확인할 것**: 시험 도중 둘째 모니터의 해상도가 바뀌어 창이 옮겨 갔고, 옛 좌표로 누른 것이 엉뚱한 곳에 들어갔다
      (그때 창이 새 구석으로 스스로 옮겨 붙는 것은 덕분에 확인됐다). 시험 스크립트는 `SetThreadDpiAwarenessContext(-4)` 로 좌표를 진짜 픽셀로 본다.
    - **사람 손으로 안 해 본 것**: 배율이 다른 모니터 사이로 끌어 옮기기 · 권한 확인 창과 함께 떴을 때의 자리 · 전체 화면 프로그램을 띄웠을 때
      숨는 것 · Windows 10 과 "투명 효과 끔"에서의 모습(불투명 배경으로 그려지는 길).
  - **PC 를 껐다 켜도 탭이 돌아온다(0.23.0 — 사용자 요청)**: PC 를 끄면 호스트까지 모두 끝나 탭이 사라졌다. 이제 열어 둔 대화 탭을
    `terminal\tabs\<id>.json`(`Services/Terminal/RememberedTab.cs`: 계정 · 폴더 · claude 가 상태로 알려 준 대화 ID · 탭 이름 · 권한 확인을
    건너뛰는지)에 적어 두고, 다음에 켜질 때 호스트가 없는 탭을 **같은 Id 로** 다시 연다(`TerminalService.RestoreSessions` 의 `reopen` →
    `LaunchService.PrepareReopen`: 그 계정 폴더에 대화 기록이 있으면 `--resume <id>`, 없으면 같은 폴더에서 새 대화). Id 가 같아 적어 둔 배치의
    자리로 돌아가고, 창은 띄우지 않는다(작은 창이 뜬다. 작은 창을 껐으면 알림). 설정 "PC를 껐다 켜도 열어 둔 탭 다시 열기"(`AppData.RestoreTabs`, 기본 켜짐).
    - **지우는 때가 핵심**: 사용자가 탭을 닫았거나 프로그램이 스스로 끝났을 때만 지운다. 호스트의 기록(`hosts\`)을 쓰지 않고 따로 두는 까닭 —
      PC 가 꺼질 때 claude 가 먼저 죽으면 호스트가 "프로그램이 끝났다"며 제 기록을 지우고, 앱이 살아 있으면 앱도 탭을 닫아 버린다.
      그래서 앱은 Windows 가 끝날 때 탭의 프로그램보다 **먼저** 듣게 해 두고(`SetProcessShutdownParameters(0x3FF)`), 그 소식
      (`App.OnSessionEnding`)을 들으면 배치를 적은 뒤 `TerminalService.SystemShuttingDown` 을 켠다 — 그 뒤에 끝나는 탭은 지우지 않고
      배치도 다시 적지 않는다. 앱이 꺼져 있던 사이(트레이 [종료] 뒤 PC 종료)·전원이 나간 경우는 지울 사람이 없어 그대로 남는다.
    - 앱이 직접 쥔 탭(호스트 없는 빌드)은 사용자가 앱을 끝내며 닫기로 한 것이라 끝날 때 지운다. `--screenshot` 이 연 탭은 적지 않는다
      (`AppPaths.IsReadOnly` — 적으면 쓰는 앱이 다음에 켜질 때 그 탭을 연다). 대화 ID 는 명령줄에 들어가므로 GUID 꼴일 때만 쓴다.
    - **확인**: `TabRestoreTests` 8개 + 끝까지: `--sandbox` 에 설치본의 호스트 exe 를 넣고(개발 빌드에는 없다) 가짜 API 서버(SSE 로 한마디 답)로
      진짜 claude 와 대화 → 앱의 창들에 `WM_QUERYENDSESSION` → 앱이 끝남 → 호스트와 그 자식을 죽임 → 다시 켜니 같은 Id 의 탭이
      `--resume` 으로 열리고 화면에 앞의 대화가 그대로 나왔다. 터미널에 글자를 넣을 때는 터미널 창(`HwndTerminalClass`)에 `WM_CHAR` 를
      보내면 된다(진짜 키 입력 없이). Enter 는 `WM_KEYDOWN`/`WM_KEYUP` 만 — `WM_CHAR(13)` 까지 보내면 두 번 눌린다.
      시험 폴더는 `.claude.json` 의 `projects[경로].hasTrustDialogAccepted` 를 켜 둘 것(폴더 신뢰 물음의 기본 선택이 "No, exit" 다).
      **사람 손으로 안 해 본 것**: 실제로 PC 를 껐다 켜기(종료 소식 → 다시 열기는 흉내로 확인) · 여러 칸으로 나눈 배치가 그대로 돌아오는 모습.
  - **경로를 눌러 열기(0.23.0 — 사용자 요청)**: Claude 가 답에 적은 파일·폴더 경로를 끌어서 복사해 탐색기에 붙여 넣는 대신,
    그냥 누르면 열린다(`Services/Terminal/TerminalPaths.cs` + `TerminalView`). 올리면 손 모양, 우클릭하면 메뉴(○○ 열기 · 탐색기에서 보기 ·
    경로 복사 · 붙여넣기). **이 PC 에 실제로 있는 것만** 경로로 친다 — 그래서 빈칸이 든 경로(끝을 글자만으로 알 수 없다)는 "있는 것 가운데
    가장 긴 것"으로, 줄을 넘겨 잘린 긴 경로는 위·아랫줄을 이어 붙여(`TerminalScreenReader.LinesAt`) 찾는다. 절대 경로(드라이브 · `\\서버` · `~`)와
    탭의 작업 폴더 기준 상대 경로(`Views/Main.xaml:120`, 도구 이름의 괄호 안, git 의 `a/` `b/`)를 본다. 상대 경로는 구분자나 확장자가 있어야
    한다(아무 낱말이나 폴더 이름과 같다고 열지 않는다).
    - **누르는 것만으로 무언가 실행되면 안 된다**(화면의 글자는 믿을 수 없는 입력): 그림·문서·글·소스처럼 보기만 하는 종류(`Viewable`)만 기본
      프로그램으로 열고, 실행 파일·스크립트·바로 가기·모르는 종류는 탐색기에서 그 파일을 골라 보이기만 한다(메뉴에도 "열기"가 없다).
    - 마우스가 0.12초 멈추면 그 자리를 읽어(백그라운드) 손 모양을 켠다 — 멈춰 있는 동안에는 `WM_SETCURSOR` 가 오지 않아 한 번 일으킨다.
    - **확인**: `TerminalPathTests` 19개 + `--screenshot --page terminal --run <경로를 echo 하는 .cmd> --clickpath "글1;글2"` — 터미널 창에 마우스
      메시지를 보내 올리기·누르기·우클릭을 하고, 실제로 열지는 않은 채 무엇을 열려 했는지를 `<png>.paths.txt` 에, 메뉴를 `<png>.pathmenu.png` 에 남긴다.
      **우클릭 시험은 경로 위에서만** — 다른 자리의 우클릭은 붙여넣기라 클립보드의 글이 시험 탭(cmd)에 들어가 실행될 수 있다.
  - **탭 끌어 순서 바꾸기(0.23.0 — 사용자 요청 "크롬처럼")**: 자기 탭 줄 안에서는 탭이 마우스를 따라 움직이고, 그 가운데가 옆 탭의
    가운데를 지나면 옆 탭이 미끄러져 자리를 내준다(`TabDrag.LiveReorder`, 0.17초). 모델은 놓을 때 한 번만 바꾼다 — 끄는 동안에는 탭의 그릇에
    `RenderTransform` 만 준다(순서를 실제로 바꾸면 화면 요소가 다시 만들어져 마우스를 붙잡은 것이 풀린다). 탭 줄을 위아래로 26px 넘게 벗어나면
    탭들은 제자리로 돌아가고 예전의 이름표 + 놓을 자리 표시로 바뀐다. 다른 칸의 탭 줄에 끼울 자리는 3px 반투명 네모 대신 가는 하늘색 선.
    탭 밑줄은 탭 폭을 다 채운다(예전에는 양쪽 6px 가 비었다). 진짜 마우스로 끌어 네 단계(옆 탭 지남 · 탭 줄 벗어남 · 돌아옴 · 놓음)를 찍어 확인했다.
  - **탐색기 메뉴**: `--launch` 실행은 띄우고 곧 끝나서 탭을 품지 못한다 → `Services/LaunchRelay`(이름 있는 파이프, 같은 사용자만)로
    트레이의 앱에 넘긴다. 앱이 떠 있지 않으면 예전처럼 새 창.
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
Theme/                     (0.23.0 에서 밝은 테마가 생기며 구조가 바뀌었다: Colors.Light.xaml · 브러시는 DynamicResource · SharedBrushes — 다른 두 프로그램에
                          같은 파일을 가져갈 때는 Theming/ 도 함께.) **세 프로그램 공통 디자인 기준의 원본**. SimpleVPN(client/SimpleVpnClient/Theme)은 같은 파일을 쓰고(네임스페이스만 다름,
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
Views/TerminalWindow       대화 창·떼어 낸 창: 칸의 나무(탭 묶음·나눈 칸 템플릿) + 상태 막대. 대화 창 X = 숨기기, 떼어 낸 창 X = 탭을 대화 창으로
Views/ToolRail             대화 창 오른쪽 끝의 도구 줄(그림 + 이름). 그림은 Theme/Icons.xaml, 그리기는 Controls/LineIcon
Views/WorkPanel            작업 패널(WorkTasksView 작업 목록 · WorkChangesView 바뀐 내용). 뷰모델은 WorkPanel/WorkTasks/ChangesViewModel
Services/Git/              git.exe 부르기(GitRunner) · 저장소의 상태와 일(GitRepository) · 디프 읽기와 덩어리 패치(FileDiff)
Views/StatusPillWindow     대화 창을 닫아 둔 동안 화면에 떠 있는 작은 창(탭마다 점 + 한 줄, 올리면 탭 목록). 내용은 ViewModels/StatusPillViewModel,
                          언제 뜨고 숨는지는 App(UpdateStatusPill)
Services/Terminal/RememberedTab.cs 열어 둔 대화 탭의 기억(PC 를 껐다 켜도 다시 열리게) · TerminalPaths.cs 화면의 글자에서 파일·폴더 경로 찾기와 안전하게 열기
Theming/ThemeManager.cs    밝게·어둡게·시스템 따라가기(테마별 브러시 묶음을 앱 리소스에 갈아 끼운다) + 창 유리 배경의 종류. SharedBrushes = 스타일 사전들이 같이 쓰는 브러시 한 벌
Controls/FloatingWindow.cs 떠 있는 작은 창의 베이스: 포커스 안 가져가기 · 유리 배경(DWM 아크릴) · 구석에 붙는 자리(Models/FloatingPlacement) · 끌어서 옮기기
Controls/TerminalView.cs   탭 하나의 화면(탭과 수명이 같다): 터미널 컨트롤 + 연결, 붙여넣기(묶음)·선택 복사·우클릭·링크 클릭·Ctrl+휠.
                          같은 파일의 TerminalViewHost 가 그 화면을 칸·창 사이로 옮겨 놓는다. 탭이 닫힐 때 컨트롤을 놓는다
Controls/TerminalInputMethod.cs 탭의 입력기(IME): 컨트롤의 TSF 를 떼고 IMM 메시지로 조합을 받아, 조합 글자를 커서 자리에 그린다(아래 함정)
Controls/PaneSplitView.cs  나눈 칸: 첫째 · 끄는 경계 · 둘째(두 번 누르면 반반)
Controls/TabDrag.cs        탭 끌기(마우스를 붙잡아 화면 좌표로 본다) + 끄는 동안의 표시 창(이름표·놓을 자리 — 터미널 위에도 보이게 따로 띄운 투명 창).
                          놓았을 때의 일은 DropAt 한곳(화면 확인의 --drop 도 같은 길)
Controls/TabStripPanels.cs 탭 줄 배치: 자리가 모자라면 넓은 탭부터 줄이고(ShrinkingTabPanel), [+] 는 마지막 탭 뒤에 붙되 밀려 사라지지 않는다(TabStripPanel)
Views/ApiKeyDialog         API 키 계정 추가·수정(키 · 주소 · 모델 · 보내는 방식 세그먼트 · 이름; 빈 칸 안내 글은 뷰의 Placeholder 스타일)
Views/FindWindow           탭에서 글 찾기(Ctrl+Shift+F): 대화 탭은 대화 기록에서, 명령 탭은 화면과 지나간 출력에서
Views/InputDialog          이름 입력 다이얼로그(테마, 빈 값이면 확인 잠금, 아래 도움말 한 줄)
Views/MessageDialog        정보/오류/확인 다이얼로그(종류 아이콘 + 굵은 제목(첫 문단) + 흐린 본문, 버튼 문구 지정, 위험이면 빨강·Enter=취소)
Views/SkipPermissionsDialog 권한 확인 건너뛸지(안전한 "확인받으며 실행"이 강조·기본, "확인 없이 실행"은 빨강) + "이 선택 기억하기"
Views/SettingsWindow       설정(카드, 켜기·끄기는 토글 스위치 행): 일반(자동실행/탐색기(+Win11 새 메뉴는 켜져 있을 때만)/상태줄/언어) ·
                          새 창(셸 이름·관리자·권한 확인 세 칸 세그먼트) · 대화 기록 보관 · Claude Code(상태·업데이트·Git) · 정보·업데이트(건너뛰기 포함)
Views/KeepAliveDialog      자동 시작 다이얼로그: 끄기|항상|시간표 세그먼트 + 시간표면 첫 초기화 시각·하루 횟수·24시간 띠 미리보기.
                          목록 "자동 시작" 칸의 알약("꺼짐"/"항상"/"11:00부터 4번")을 누르면 열림. 끄기는 시간표를 남겨 둔다
Views/SessionBrowserWindow 세션 브라우저: 소스 계정 선택→세션 목록(프로젝트/이름/마지막사용/미리보기), 대상 계정 골라 이어하기(resume).
                          다중선택 후 "내보내기"로 번들(.claudesession) 저장 / "파일에서 가져오기"로 다른 PC 번들 열어 이어하기
ViewModels/*               MainViewModel / TerminalWorkspace(창들과 배치: 옮기기·나누기·떼기·접기·배치 저장/복원) / TerminalPanes(PaneGroup·PaneSplit) /
                          TerminalWindow(창 하나: 명령·[+] 메뉴·다른 계정으로 이어하기·상태 막대) / InputDialog / MessageDialog / SkipPermissionsDialog / KeepAliveDialog / Settings / ProfileItem
                          / SessionMenuEntry(최근 세션 메뉴 한 줄: Session/Loading/Empty/Browse). ProfileItem 은 Owner(MainViewModel)에
                          명령을 위임하고 RecentSessions 를 메뉴가 열릴 때 채운다(LoadRecentSessionsCommand).
Services/IDialogService    테마 다이얼로그 추상화(ShowInput/Confirm/ShowInfo/ShowError/AskSkipPermissions/ShowSettings)
Services/DialogService     IDialogService 구현(IServiceProvider 주입 — 창 VM 은 컨테이너에서 꺼내 순환 참조 없음). 활성 창을 owner로.
Services/LaunchService.cs  "이 계정으로 띄운다" 사용자 흐름 한곳: claude 설치 확인 → 스킵권한 결정 → 폴더 선택/복원 → 세션 복사 → 실행.
                          관리창 [새 창 실행]·행 메뉴 최근 세션·세션 브라우저·트레이·탐색기 --launch·로그인(LaunchLoginAsync)이 공유.
Services/Terminal/         앱 안 탭. PseudoConsole(ConPTY + 프로세스) · TerminalConnection(컨트롤과의 연결, 지난 출력 2MB 를 다시 그려 줌) ·
                          TerminalSession(탭 하나: 띄우기·다시 붙기·출력 모으기·상태 판정·붙여넣기) · TerminalService(탭 목록, 다시 붙기, 1초 틱) ·
                          TerminalProcess(ITerminalProcess: 호스트에 맡긴 HostedTerminal / 앱이 직접 쥔 LocalTerminal) ·
                          HostProtocol(앱↔호스트 틀·주문서 — 호스트 프로젝트와 함께 컴파일) · TerminalRecord(도는 탭의 기록 + 호스트 exe 찾기·복사) ·
                          TerminalOutputScanner(출력에서 창 제목·상태 글리프·묶음 붙여넣기·마우스 추적·OSC 8 링크·OSC 7501 만 골라내는 상태 기계) ·
                          ProgramStatus(OSC 7501 보고) · TerminalStatus(claude 상태 JSON) · TerminalScreenReader · UiAutomation(COM UI 자동화로 화면 글자 읽기) ·
                          TerminalLinks(주소 찾기·열기) · TerminalAppearance(글자 크기)
TerminalHost/              별도 프로젝트(NativeAOT exe): 탭 하나의 가상 콘솔을 쥐고 앱 밖에서 돈다. Program(파이프 서버·수명) · OutputHistory(지난 출력 +
                          터미널 모드 추적 → 다시 붙을 때 되살리기). PseudoConsole·NativeMethods·HostProtocol 을 앱과 함께 컴파일. 루트 csproj 는 이 폴더를 뺀다
Services/AttentionHooks.cs 탭이 "답을 기다린다"를 알 수 있게 계정 폴더에 거는 Claude Code 훅(스크립트 + settings.json 의 hooks, 사용자 훅 보존)
Services/LaunchRelay.cs    탐색기 메뉴 실행(--launch) → 트레이의 앱으로 "탭으로 열어 달라" 넘기기(이름 있는 파이프)
Services/ClaudeCli.cs      claude 찾기(Locate)·버전(GetVersionAsync)·창 없는 실행(RunAsync/StartInfo)·사용자 PATH 추가(EnsureOnUserPath,
                          WM_SETTINGCHANGE)·Git Bash/winget 찾기. SimulateMissing 은 --screenshot --no-cli 전용
Services/ClaudeInstaller.cs 네이티브 설치(공식 install.ps1 절차 + PATH). 내려받는 동안만 취소 가능, 요청 30초·무응답 45초 제한
Services/ClaudeCliService.cs 설치 상태(Path/Version/IsInstalling/GitBashPath/StatusText, 관찰 가능) + 사용자 흐름(묻기→진행률 설치→
                          Installed 이벤트). 관리창 안내 띠·설정 카드·트레이 "Claude Code 설치…"가 같은 인스턴스(싱글턴)를 본다
Services/UpdateCoordinator.cs  업데이트 상태(Available/IsNoticeVisible/IsBadgeVisible)와 자동 확인. Found(트레이 알림)·Open(업데이트 창)·Skip·Install.
                          창의 단계는 ViewModels/UpdateWindowViewModel, 속도·남은 시간은 Services/DownloadRateEstimator(Aurora 와 같은 계산).
Services/SingleInstance.cs 뮤텍스 + 이름 있는 이벤트. 두 번째 인스턴스는 첫 인스턴스에 "창 보여라" 신호만 보내고 종료.
Services/UsageFormatter.cs 사용량 → 문자열(목록/트레이 "73%" 또는 "주간 85%", 리셋 카운트다운, 상세 툴팁). 목록·트레이가 공유.
Services/ClipboardHelper.cs 클립보드 쓰기(잠김 재시도) + 클립보드의 그림을 PNG 파일로 적기(탭에 붙여넣을 때).
Services/Diagnostics.cs    설정 > 정보의 [진단 정보 복사] 글(버전·환경·설정 — 누구인지 알 수 있는 것은 넣지 않는다)
Services/Launcher.cs        CLAUDE_CONFIG_DIR 격리로 PowerShell/cmd + claude 를 띄우는 명령을 만든다(PrepareInProfile/PrepareLogin →
                          ShellCommand) + 새 창으로 실행(Start). 앱 안 탭은 같은 ShellCommand 를 가상 콘솔에 올린다.
                          (셸·스킵권한·관리자권한 선택).
                          CLAUDE_CONFIG_DIR 은 ProcessStartInfo 가 아니라 셸 명령 안에서 설정한다 — 관리자 승격은
                          ShellExecute(Verb=runas) 라 EnvironmentVariables 를 못 쓰기 때문(두 경로를 한 방식으로 통일).
                          LaunchLogin = `claude auth login` 만 띄우는 로그인 전용(브라우저 인증 때문에 승격하지 않음)
Services/ApiKeyAccount.cs   API 키 계정의 연결 정보(settings.json env) 읽기/쓰기, ~/.claude 에 얹기(ApplyToHome)·걷기(ClearHome),
                          키 끝자리·서버 이름·주소 다듬기. 키 승인은 ClaudeConfig.ApproveApiKey
Services/ProfileStore.cs    캡처/전환/삭제/메타갱신 핵심 로직. CredentialSources(계정의 자격증명 후보:
                          활성이면 ~/.claude + 프로필 보관본) / HomeBelongsTo(~/.claude 가 이 프로필 계정인지).
                          Save 는 tmp→Replace(+.bak), Load 는 깨지면 .bak 폴백. oauthAccount.json 은 내용이 바뀔 때만 쓴다.
Services/UpdateService.cs   GitHub Releases 기반 자동 업데이트(최신 확인 → 서명된 설명서 확인 → 다운로드·대조 → 인스톨러 실행)
Services/UpdateVerifier.cs  업데이트 서명 확인: 임베드한 공개키들 · 설명서(update.json) 검증 · 설치 파일 크기/해시 대조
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
Services/SessionSearch.cs  대화 기록의 내용 검색(이름·미리보기에 없는 낱말을 대화 파일에서 — 사람과 Claude 가 쓴 글만) + 대화의 글 모두 읽기(ReadAll — 탭에서 찾기)
Services/LimitResets.cs    남은 초기화권: claude 가 .claude.json 에 적어 둔 것만 읽는다(앱이 서버에 묻지 않는다)
Services/ClaudeModel.cs    그 계정이 쓰도록 정해 둔 모델(계정을 고를 때 그 모델의 주간 한도까지 본다)
Services/ClaudeUpdateWatchService.cs 탭에서 도는 claude 보다 새 버전이 설치됐는지 지켜보기(상태 막대의 [다시 시작])
Services/McpWatchService.cs MCP 서버 설정 지켜보기(모든 계정에 맞추기 · 탭에 알리기) · McpServers.cs 어떤 폴더의 claude 가 읽을 서버들과 "더해지기만 했는지" ·
                          ClaudeConfigLock.cs claude 와 같이 쓰는 .claude.json 잠금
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
Models/AppData.cs          profiles.json 영속 데이터(Profiles, ActiveProfileId, LastWorkingDir, RecentWorkingDirs, Shell, RunAsAdmin, OpenInApp, SkipPermissions,
                          Language, StatusLine, AutoUpdateCheck, AutoUpdateCli, SessionRetentionDays, SkippedUpdateVersion, IgnoredHomeEmail,
                          MainWindowPlacement, CloseToTrayHintShown)
Models/WindowPlacement.cs  창 위치/크기 기억값(DIP)
Models/PaneLayout.cs       대화 창 배치 기억값(칸의 나무 + 탭 Id)
Models/ShellKind.cs        PowerShell | Cmd
ViewModels/ProfileItemVM   행 표시. PlanKind/PlanLabel(뱃지), StatusKind(표시등), SessionLevel(색 구간), HasSessionWindow(세션 창 유무) 계산
Theme/                     Colors/Brushes(실제 쓰는 토큰만; Gold=Ultra, Violet=Max) + Effects(그림자·모션 토큰·전역 포커스 링)
                          + Theme.xaml(엔트리) + Controls/*.xaml(컨트롤 스타일 10종: ProgressBar·InfoBar 포함, CheckRadio 에 키 스타일 ToggleSwitchStyle).
                          컨버터 라이브러리는 없다(필요하면 뷰에서 DataTrigger 또는 내장 BooleanToVisibilityConverter).
Behaviors/                 첨부 동작: DoubleClick / FocusOnLoad / Hover(IsHovered 를 VM 으로) / ListView(DragReorder·SelectedItems·RenameOnF2) / Menu(Opened·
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
powershell Installer\new-update-key.ps1                  # 자동 업데이트 서명 키 만들기(공개키 → update-keys\, 개인키 → 시크릿 UPDATE_SIGNING_KEY)
```

- 인스톨러 빌드는 터미널 호스트(NativeAOT)와 스파스 패키지도 만든다 → **VS C++ 빌드 도구**(NativeAOT 링크)와 **Windows SDK**(makeappx/signtool)가 필요.
  터미널 호스트는 필수(publish 실패면 빌드가 멈춘다).
  서명 인증서(`signing.cer` 와 같은 지문 + 개인 키)가 `CurrentUser\My` 에 없으면 패키지만 건너뛰고 인스톨러는 만들어진다
  (그 빌드에서는 "새 우클릭 메뉴" 옵션이 숨는다).

- **재빌드 전 실행 중인 `Claude-Account-Switcher.exe`를 종료**해야 함 (exe 잠금).
  `Get-Process Claude-Account-Switcher | Stop-Process -Force`
- 인스톨러: 자기완결(.NET 불필요), per-user(`%LOCALAPPDATA%\Programs`, 관리자 불필요),
  약 45MB. NSIS(makensis) 필요.
- **단일 exe 로 묶지 않는다(2026-12 변경)**: 예전엔 `PublishSingleFile`(압축)로 exe 하나였다. 설치 프로그램이 풀어 놓는 앱이라
  묶어서 얻는 것이 없고, 같은 PC 에서 재 보니 폴더째 두는 쪽이 켜지는 시간 394ms → 271ms(탐색기 메뉴를 누를 때마다 드는 시간),
  설치 파일 57MB → 44MB 였다(묶으면 켤 때마다 압축을 풀고 네이티브 DLL 을 임시 폴더에 푼다). 설치 폴더에 파일이 420개쯤 놓인다.
  업데이트는 옛 제거 프로그램이 폴더를 통째로 비운 뒤 새로 깔아서 남는 파일이 없다. ReadyToRun 은 차이가 없어(268ms) 쓰지 않는다.
- **릴리스**: `vX.Y.Z` 태그 푸시(또는 Actions의 `bump-version` 수동 실행) → `release` 워크플로가
  자기완결 인스톨러를 빌드하고 업데이트 설명서에 서명해(`UPDATE_SIGNING_KEY` 필수 — 없으면 실패) **초안 릴리스**로 올린 뒤,
  설치 파일·update.json·update.json.sig 가 모두 올라간 것을 확인하고 공개 → 같은 워크플로의 `winget` 잡이 winget-pkgs PR 생성.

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
- **다시 로그인은 임시 폴더에서(0.20.0)**: 로그인이 있는 계정의 "다시 로그인"은 계정 폴더 옆의 임시 폴더(`profiles\<id>.relogin`)에서
  `claude auth login` 을 치르고, 자격증명과 계정 정보가 다 적힌 뒤에만 옮겨 넣는다(`ProfileStore.BeginRelogin` → `FinishedRelogin` →
  `CommitRelogin`, 옮기는 일은 `MainViewModel.FinishStagedLogins` — 파일 감시가 부르고, 앱이 꺼진 사이 끝난 로그인도 다음에 마무리된다).
  예전에는 로그인을 먼저 지워서 브라우저를 닫거나 실패하면 멀쩡하던 계정이 "로그인하기"로 남았다. 이제 잃는 것이 없으므로 **묻지 않고
  바로 연다**. 다른 이메일로 로그인했으면 바꿀지 묻고(그대로 두면 임시 폴더만 버린다), 기본 계정이면 `~/.claude` 도 새 로그인으로 맞춘다
  (안 그러면 다른 계정으로 바꿀 때 `~/.claude` 의 옛 로그인이 계정 폴더로 되돌려 저장돼 새 로그인을 덮는다). 계정 폴더의 온보딩·폴더 신뢰는
  그대로 두고 `oauthAccount` 만 바꾼다. 끝내지 않은 임시 폴더는 하루 뒤 시작할 때 치운다(`PruneOrphanDirs`). `--screenshot` 은 옮기지 않는다.
  로그인이 없는 계정("로그인하기")은 잃을 것이 없어 아래의 예전 길로 계정 폴더에서 바로 로그인한다.
- **다시 로그인(재로그인) — 로그인이 없는 계정의 길**: 하단 버튼 바 "다시 로그인". 구독/플랜이 바뀌면 재로그인해야 새 값이 읽히는데,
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

- **0.18.0 앱 안 탭(대화 창)**(2026-12-22): **앱 안 탭(대화 창)** — 위 "앱 안 탭" 참조. 처음 설치하면 켜짐, 쓰던 사용자는 안내 띠로 묻는다.
  칸 나누기·탭 옮기기·떼어 내기·배치 복원 / 터미널 호스트(앱이 꺼지거나 업데이트돼도 대화 유지, 다시 붙기) / 상태 막대(모델·컨텍스트·한도) /
  탭 상태 점 + "Claude가 멈추면 알림" / 한도를 다 쓰면 다른 계정으로 이어하기 / 링크 클릭 · 안전한 붙여넣기 · 선택 복사 · 글자 크기.
  **.NET 10** · **단일 exe → 폴더 배포**(설치 파일 약 45MB) · `--sandbox`(끝까지 가는 시험용 실행) · `--screenshot --page terminal` ·
  시험 65개(터미널 33개 · 업데이트 서명 14개: 출력 훑기·주소 찾기·상태 JSON·가상 콘솔 실제 실행·상태줄 스크립트·배치·호스트를 실제로 띄워 붙었다 떨어지기).

- **0.20.0**(2026-12-22): 다른 통합 터미널을 다시 조사해 추린 것들. 위 "탭의 상태 · 알림"·"다시 로그인은 임시 폴더에서" 참조.
  ① 훅으로 "확인 필요" 구분(권한 확인·질문 / 끝남) ② 다시 로그인을 임시 폴더에서(끝났을 때만 바꿔 넣기, 확인 창 없음)
  ③ 닫은 탭 다시 열기(Ctrl+Shift+Z · [+] 메뉴 — 대화가 있던 탭 10개까지 기억했다 같은 계정·폴더에서 `--resume`, `TerminalWorkspace.TakeClosed`)
  ④ Claude 가 일하는 동안 PC 절전 막기(설정, 기본 꺼짐)
  ⑤ **파일 끌어다 놓기**: 탭에 파일·폴더를 놓으면 경로가 입력 자리에 들어간다(빈칸이 있으면 따옴표, `TerminalSession.PasteFiles`). 터미널은
  자식 창이라 창이 직접 받는 옛 방식(`DragAcceptFiles` + `WM_DROPFILES`)과 WPF 의 끌어다 놓기(가장자리) 두 길을 다 받는다.
  ⑥ **클립보드의 그림 붙여넣기**(사용자가 겪음 — 캡처한 그림은 안 붙고 파일을 복사한 것만 됐다): Ctrl+V·우클릭 때 글이 없고 그림만 있으면
  `terminal\pasted\` 에 PNG 로 적어 그 경로를 넣는다(`ClipboardHelper.TrySaveImage`, 하루 지난 것은 치운다). claude 는 붙여넣어진 그림 경로를
  첨부(`[Image #1]`)로 읽는다(2.1.355 화면으로 확인). 클립보드의 "PNG" 를 먼저 쓰고, 없으면 비트맵의 알파를 떼어 적는다 — 클립보드 비트맵은
  알파 자리가 0 으로 와서 그대로 적으면 통째로 투명해진다. 글이 있으면 글이 먼저다. 복사한 파일은 예전처럼 claude 가 스스로 읽게 둔다.
  ⑦ **탭 이름 바꾸기**(F2 · 탭 메뉴): `TerminalSession.CustomName` 이 폴더·주제 자리에 보이고, 호스트가 쥔 탭은 기록(`TerminalRecord.Name`)에
  적혀 앱을 다시 켜도 남는다. 원래 이름을 그대로 두고 확인하면 자동으로 돌아간다.
  ⑧ **답을 기다리는 탭 모아 보기**: 트레이 메뉴에 "답을 기다려요: 계정 · 탭"(누르면 그 탭) + 툴팁에 개수 + 뒤에 있는 창의 작업 표시줄 단추
  깜빡임(`FlashWindowEx`). ⑨ **한도를 다 쓰면 알림**(`TerminalService.LimitReached`, 한도가 풀릴 때까지 탭마다 한 번 — 누르면 그 탭, 상태 막대에
  [다른 계정으로 이어하기]). ⑩ **진단 정보 복사**(설정 > 정보, `Services/Diagnostics.cs` — 버전·환경·설정만, 이메일·계정 이름·키·폴더는 넣지
  않고 경로의 사용자 폴더는 %USERPROFILE% 로).
  시험 74개. 진짜 claude 로 확인: 권한 확인·질문·답한 뒤 풀림 · 절전 요청이 일하는 동안만 걸림 · 놓은 그림 경로가 첨부로 읽힘.
  `--screenshot --page terminal --dropfiles "a;b"` 는 WM_DROPFILES 를 만들어 터미널 창에 보낸다.
  **사람 손으로 안 해 본 것**: 실제 브라우저 로그인으로 임시 폴더 로그인이 옮겨지는 것(폴더 모양은 새 계정 추가와 같다) · 닫은 탭을 단축키로
  다시 여는 것 · 탐색기에서 실제로 끌어다 놓기(메시지를 받은 뒤의 길만 확인) · 실제 클립보드 그림으로 Ctrl+V(저장하는 부분만 시험) ·
  알림 풍선의 문구와 작업 표시줄 깜빡임 · 트레이의 "답을 기다려요" 줄.
- **0.21.0**(2026-12-22): 남은 후보 가운데 다섯 가지.
  ① **이 칸만 크게 보기**(Ctrl+Shift+M · 탭 메뉴 · 탭 줄의 [원래대로]): `TerminalWindowViewModel.Zoomed` 가 있으면 창은 나무(`Root`) 대신 그 칸만
  그린다(`View`). 배치는 그대로고 다른 칸의 대화도 그대로 돈다. 다른 칸을 쓰게 되거나(새 탭이 다른 칸에 열림 · F6) 칸이 하나만 남으면 풀린다.
  **칸 크기 같게 맞추기**(탭 메뉴, `TerminalWorkspace.Equalize`): 같은 방향으로 이어 나눈 칸끼리 같은 크기(셋이면 1/3 씩).
  ② **탭이 넘칠 때**: 탭이 가장 작은 폭(84)으로도 다 안 들어가면 [+] 옆에 탭 목록 버튼(▾)이 나오고(`TabStripPanel.OverflowOnly`), 탭 줄은
  보이는 탭이 잘리지 않게 왼쪽으로 밀린다(`ShrinkingTabPanel.SelectedItem`). 예전에는 넘친 탭이 그냥 잘렸다.
  ③ **한도가 풀리면 알림**(`TerminalService.LimitReset`): 한도를 다 쓴 탭은 풀리는 시각을 적어 두었다가 그 시각이 지나면 한 번 알린다
  (claude 는 일이 있을 때만 상태를 알려 주므로 시각으로 안다. 주간을 다 썼으면 주간이 풀리는 때).
  ④ **대화 기록의 내용 검색**(`Services/SessionSearch.cs`): 이름·프로젝트·미리보기에 없는 낱말을 대화 파일에서 찾아 목록에 더하고 미리보기
  칸에 찾은 자리의 글을 보인다. 사람과 Claude 가 쓴 글만 본다(도구가 읽은 파일·명령 출력·주입된 메시지는 빼고). 백그라운드에서 0.3초 뒤
  시작해 찾는 대로 더하고, 검색어가 바뀌면 그만둔다. 낱말은 2자 이상.
  ⑤ **탭의 글꼴**(설정 > 새 창, `AppData.TerminalFontFamily` → `TerminalAppearance.FontFamily`): 자동 + 이 PC 의 고정폭 글꼴('i' 와 'W' 의 폭이
  같은 글꼴). 고르면 열려 있는 탭이 바로 따라온다. 없는 글꼴이면 자동으로 돌아간다.
  시험 78개. 화면 확인: `--split grid+zoom|grid+equal|none+last`, `--tabs 16`(넘침), `--page sessions --search <글>`.
  **사람 손으로 안 해 본 것**: 단축키로 크게 보기를 오가는 것(화면이 칸을 옮겨 다닌다 — 그리기는 찍어서 확인) · 탭 목록 메뉴에서 고르기 ·
  한도 풀림 알림(시각이 지나야 뜬다) · 대화가 아주 많을 때 내용 검색의 속도.
- **0.21.1**(2026-12-22): 떼어 낸 창을 X 로 닫으면 "예상하지 못한 오류" 창이 뜨고 빈 창이 남던 것(아래 함정).
- **0.22.0**(2026-12-23): 버그 둘 + 기능 여덟. 아래 "0.22.0 함정"도 볼 것.
  ① **로그인 되돌려 저장 보호**: 전환할 때 `~/.claude` 의 로그인을 떠나는 계정 폴더에 무조건 덮어썼다 — 새 창(계정 폴더)에서 이미 갱신한
  토큰을 옛것으로 되돌려 로그인이 풀릴 수 있었다. 이제 더 새것일 때만(`CredentialsReader.IsNewer` = expiresAt, 같으면 파일 시각) 옮기고
  백업한다(`ProfileStore.PullHomeLogin`). 반대로 기본 계정의 새 창을 띄우기 직전에는 `~/.claude` 의 더 새 토큰을 계정 폴더로 가져온다.
  ② **자동 시작 되풀이**: 사용량 조회가 실패해 옛 값을 다시 쓰는 동안(`UsageResult.IsStale`) "창이 끝났다"로 읽고 5분마다 "hi" 를 보낼 수 있었다.
  ③ **모든 계정에 같은 설정**(`Services/SharedConfig.cs`, `AppData.ShareConfig` null=아직 안 물음): 스킬 등 폴더는 정션, 낱개 파일은 복사, CLAUDE.md 는
  `@~/.claude/CLAUDE.md` 한 줄, MCP 는 항목만. 넣은 것은 계정 폴더 `.cas-shared.json` 에 적고 그것만 바꾸고 지운다(settings.json 은 나누지 않는다).
  쓰던 사용자는 관리 창 안내 띠로 한 번 묻는다. 실행 직전마다 맞춘다(`LaunchService.PrepareConfig`).
  ④ **폴더별 계정**(`FolderAccounts`, 설정 카드 · 탭 메뉴) + **계정 알아서 고르기**(트레이 · [+] 메뉴, `LaunchService.Suggest` → `AccountAdvisor`).
  ⑤ **한도 알림**(`UsageMonitor`, 10분마다 + 탭의 상태): 10% 아래로 떨어지는 순간 한 번, 40% 위로 차야 다시. ⑥ **Windows 자격 증명 관리자 감지**
  (`CredentialStoreCheck`): 파일이 없는데 `claude auth status` 는 로그인됨이면 "앱이 읽을 수 없음"으로 보이고 까닭을 띠로 말한다(다시 로그인하라고 하지 않는다).
  ⑦ **권한 확인에 바로 답하기**(`ApprovalService` · `Views/ApprovalWindow`): PermissionRequest 훅이 요청을 `<상태>.ask-<번호>` 로 넘기고
  `<상태>.answer-<번호>` 를 기다렸다가 결정을 출력한다. 앱이 살아 있을 때만(`.owner` 의 프로세스 번호) 기다린다. claude 는 그동안에도 터미널에
  확인 창을 띄우므로 어느 쪽에서 답해도 된다. 질문·계획 승인은 넘기지 않는다. ⑧ **사용량 추이**(`UsageHistory` → `usage-history.jsonl`,
  `Controls/UsageChart`). ⑨ **worktree 로 새 탭**(`claude --worktree`, git 저장소일 때만 메뉴에). ⑩ **적어 준 명령 바로 실행**(사용자 요청,
  `CommandBlocks`): 상태 JSON 의 `transcript_path` 에서 마지막 답의 셸 코드 블록을 원문으로 읽어 상태 막대 [명령 실행 ▾] 에 보인다. 고르면 전체를
  보여 주고 확인받은 뒤 아래 칸의 셸 탭(`TerminalKind.Shell`)에서 돌린다. 셸이 쉬고 있으면 이어서 쓴다(변수·cd 유지).
  시험 99개. 진짜 claude(2.1.356)+가짜 서버로 허용·거절·명령 실행·스킬/에이전트/CLAUDE.md 불러오기·worktree 를 확인했다.
  **사람 손으로 안 해 본 것**: 구석 창의 실제 클릭(누른 뒤의 길만 확인) · 터미널에서 먼저 답했을 때 구석 창이 사라지는 것 · 한도 알림 풍선 ·
  폴더 계정 확인 창 · Git Bash 로 도는 명령 · 자격 증명 관리자로 옮겨 간 실제 PC(claude 가 아직 켜지 않아 만들 수 없다).
- **0.22.1**(2026-12-23): **같은 계정의 탭끼리 남은 한도가 달랐던 것**(사용자 지적). 상태 막대가 "그 탭의 claude 가 마지막으로 알려 준 값"을
  그려서, 같은 계정의 탭 셋이 저마다 마지막 답을 받은 때의 숫자를 보였다. 한도는 계정의 것이므로 `TerminalWorkspace.OnStatusReported` 가 탭이 들은
  값을 계정(`Profile.LastUsage` + `UsageService` 의 조회 캐시)에 합치고 `UsageReported` 로 그 계정을 보는 모든 창의 막대를 다시 그린다.
  어느 값이 새것인지는 **들은 때가 아니라 값으로** 가린다(`SessionUsage.Merge`) — claude 는 답이 오지 않아도(모드 바꾸기 등) 예전 한도를 다시
  알려 주므로, 나중에 들은 것을 믿으면 오래 쉬던 탭이 숫자를 되돌린다. 규칙: 초기화 시각이 지난 값은 버림 · 초기화 시각이 뒤인 쪽이 지금 한도 ·
  같은 한도에서는 더 적게 남은 쪽. 서버 조회는 그대로 덮어쓴다(한도가 늘어난 드문 경우는 다음 조회에서 바로잡힌다).
  시험 101개. 화면 확인: `--page terminal --tabs 3 --same`(모든 탭을 같은 계정으로) + 탭마다 다른 값을 상태 파일에 적는 `--run` 스크립트.
- **0.23.0**(2026-12-24): 사용자가 한 대화에서 이어 요청한 일곱 가지. ① **작은 창**(대화 창을 닫아 둔 동안 화면 구석에서 탭들의 상태를 보여 주고
  누르면 대화 창) ② **PC 를 껐다 켜도 탭이 돌아온다** ③ **경로를 눌러 열기** ④ **탭을 크롬처럼 끌어 순서 바꾸기** + 탭 밑줄 ⑤ **자동으로 업데이트**
  (미리 받아 두고 다음에 켜질 때 적용 — 새로 설치하면 켜짐, 쓰던 사용자는 꺼짐) ⑥ **밝은 테마 + 시스템 설정 따라가기**(기본) ⑦ **창 유리 배경**(기본 꺼짐).
  ①~④는 위 "앱 안 탭", ⑤는 "자동 업데이트", ⑥⑦은 "테마"에 적었다. 14개 언어 문구 포함, 시험 142개.
  **기본값이 바뀌어 보이는 것**: 쓰던 사용자도 작은 창이 뜨고 · 탭이 다시 열리고 · Windows 가 밝은 모드면 앱도 밝게 뜬다.
- **0.23.1**(2026-12-24): 사용자가 짚은 모양 넷(계정 추가의 + 굵기 · 펼침 화살표 끝 뭉개짐 · 설정의 고르는 칸 시작선 · 작은 창을 펼쳤을 때 아래 줄이
  가운데로 몰림)과 사용량 추이 창의 Esc, 그리고 같은 종류를 훑다가 찾은 것: **행 메뉴 "최근 대화 이어하기"와 탭 메뉴 "다른 계정으로 이어하기"의 하위
  메뉴가 열리지 않던 버그**(아래 함정) · 밝은 테마의 업데이트 창에서 ✓ ! 가 검게 나오던 것 · 상태 막대의 글자 ▾. 작은 기호는
  `PlusGlyphStyle`/`ChevronGlyphStyle`(Button.xaml) 한 벌을 쓴다. 설정의 "이름 + 고르는 칸" 줄은 `SharedSizeGroup="SettingLabel"` 로 맞춘다.
- **0.23.2**(2026-12-25): **Windows 11 21H2 에서 앱 안 탭의 커서 자리(한글 조합 글자를 그릴 곳)를 읽지 못하던 것**(매일 점검의 전체 시험이 찾음, #2).
  터미널 글자 읽기를 COM UI 자동화로 바꿨다(아래 함정). 전체 시험은 커서 자리와 경로 올리기·누르기도 보고, 앱이 꺼지면 스택을 `crashes.log` 로 남긴다.
- **0.24.0**(2026-12-25): 비슷한 프로그램들(계정 전환기 · 통합 터미널 · 사용량 도구)을 다시 조사하고 코드를 훑어 고친 것. 아래 "0.24.0 함정"도 볼 것.
  **보안** ① **남에게 받은 대화 번들(`.claudesession`)이 명령을 실행하거나 계정 폴더 밖에 파일을 쓸 수 있었다**: 설명서의 대화 ID 가 `--resume` 뒤에
  그대로 붙고(셸 명령이 된다) 폴더 이름이 경로에 그대로 쓰였다(`..\`). 이제 ID 는 GUID 꼴(`ProjectFolderEncoder.IsSessionId`), 폴더 이름은 claude 가
  만드는 꼴(`IsFolderName`)일 때만 받는다 — 번들을 읽을 때 · 복사할 때(`ImportInto`) · 명령을 만들 때(`Launcher.PrepareInProfile`) 세 곳에서.
  ② **셸을 이름만으로 띄웠다**(`powershell.exe` · `cmd.exe` · `explorer.exe`): Windows 는 이름만 주면 현재 폴더에서도 찾는데, 탐색기 메뉴로 켜진 앱의
  현재 폴더는 우클릭한 폴더다 — 내려받은 저장소에 `powershell.exe` 가 들어 있으면 그것이 실행된다. 시스템 프로그램은 전체 경로(`SystemTools`)로 띄우고,
  앱은 켜지자마자 현재 폴더를 시스템 폴더로 옮긴다. ③ **화면에 비친 네트워크 경로(`\\서버\공유`)가 있는지 물어봤다**: 묻는 것만으로 그 서버에 Windows
  로그인 정보(NTLM)를 내민다 — Claude 가 읽은 글에 그런 경로를 심어 둘 수 있다. 이제 사용자가 그 공유에서 일하고 있을 때와 WSL 경로만 본다
  (`TerminalPaths.MayProbe`). ④ 계정 이름의 따옴표(굽은 따옴표 포함)가 창 제목 명령을 끊지 못하게(`Launcher.PsQuote` · `CleanTitle`).
  ⑤ **설치 폴더를 직접 주면(/D=, winget `--location`) 그 폴더가 통째로 지워질 수 있었다**: 제거 프로그램이 설치 폴더를 `RMDir /r` 하고, 덮어 설치할 때는
  옛 제거 프로그램이 새 폴더를 먼저 비운다. 우리 앱이 없고 비어 있지도 않은 폴더면 그 안에 앱 이름의 폴더를 만든다(`Setup.nsi` 의 `GuardInstallDir`).
  **로그인 지키기** ⑥ **같은 로그인의 두 사본(`~/.claude` 와 계정 폴더)이 어긋나 한쪽이 죽은 토큰을 쥐던 것**: 리프레시 토큰은 한 번 쓰면 바뀌므로,
  탭의 claude(계정 폴더)가 갱신하면 `~/.claude` 의 것은 죽은 토큰이 된다(그 반대도). `CredentialsSync.Sync` 가 사용량을 볼 때마다 더 새 사본의
  로그인(`claudeAiOauth` 만 — 다른 값은 그대로)을 뒤처진 사본에 옮긴다. **같은 계정(`accountUuid`)일 때만**, claude 가 지금 갱신 중인 폴더
  (`.oauth_refresh.lock`)는 건드리지 않는다. 앱이 갱신한 토큰은 옛 토큰을 쥔 모든 사본에 함께 적고(`StoreRefreshed`), 파일을 못 썼으면 기억했다가
  다음에 적는다(그 전에는 서버에 묻지 않는다 — 파일의 토큰은 이미 죽은 것이다). ⑦ 설정 파일을 임시 파일로 쓴 뒤 바꿔 넣고(`SafeFile` — 쓰다 꺼져도
  반쯤 쓴 파일이 남지 않는다), `.claude.json` 백업은 20개만 남긴다.
  **기능** ⑧ **기본 계정의 한도를 다 쓰면 여유 있는 계정으로 바꾸기**(설정, 기본 꺼짐 — `AppData.AutoSwitchDefault`): 비슷한 프로그램들의 대표 기능이다.
  기본 계정의 남은 한도가 3% 이하이고 20% 이상 남은 다른 구독 계정이 있으면(`AccountAdvisor.SwitchTarget`) 가장 여유 있는 계정으로 바꾸고 토스트
  [되돌리기] + 트레이 알림으로 알린다(`UsageMonitor.AutoSwitchDue` → `MainViewModel.AutoSwitch`). 한 번 바꾸면 30분은 다시 하지 않는다(되돌린 것을 곧바로
  또 바꾸지 않게). 앱 안의 탭은 탭마다 계정이 정해져 있어 영향이 없다 — 탭을 다른 계정으로 스스로 잇는 것은 하지 않았다(진짜 한도로 확인할 수 없다).
  ⑨ **작은 창이 한도를 안다**(사용자 요청 "정말 유용한 것만"): 한도를 다 써서 멈춘 일은 claude 에게는 그냥 끝난 일이라 "작업이 끝났어요"로 보였다.
  이제 `PillState.Limited`(빨간 점 · "한도를 다 썼어요 · 1시간 19분 뒤" · 줄에는 "N 뒤 다시 차요") — 누르면 그 탭(거기서 다른 계정으로 이어할 수 있다).
  일하는 탭의 계정이 10% 아래면 주황 글자 "한도 7% 남음"을 덧붙인다. 순서는 답을 기다림 > 끝남 > 일하는 중 > 한도 > 쉬는 중.
  **버그** ⑩ **추천 글(회색) 위에서 한글을 치면 조합 밑줄이 길게 그려지던 것**(사용자가 겪음 — 아래 함정).
  시험 172개. 화면 확인: `--page pill --state limit|low`, 설정. 전체 시험(`ci/vm-test.ps1`)에 "custom folder" 단계(다른 파일이 든 폴더에
  설치 → 제거해도 원래 파일이 남는지)를 더했다. **릴리스 워크플로도 만든 설치 파일을 러너에서 실제로 돌려 본다**("Smoke-test the installer": 설치 ·
  덮어 설치 · 다른 파일이 든 폴더 · 제거 — 어긋나면 서명도 릴리스도 하지 않는다). 설치 폴더 보호 함수는 NSIS 3.10 으로 함수만 떼어 열 가지 경우를 돌려 봤다.
  **이번에 못 해 본 것**: `ci/vm-test.ps1` 전체 시험(이 PC 에 NSIS · C++ 빌드 도구 · Sandbox 가 없었다) ·
  진짜 입력기로 claude 의 추천 글 위에서 한글 치기(커서 폭 정규화는 화면으로 확인) · 진짜 계정에서 두 사본이 맞춰지는 것과 자동 전환(규칙은 시험).
- **0.24.1**(2026-12-25): **업데이트를 두 번 해야 하던 것**(사용자가 겪음 — 0.23.1 에서 [업데이트]를 누르니 0.23.2 가 깔리고 한 번 더 해야 0.24.0 이 됐다).
  업데이트 창이 앱이 **찾아 둔 버전**(길게는 여섯 시간 전의 소식)을 다시 확인하지 않고 그대로 받았다 — 릴리스가 이어 나온 날이면 한 단계 낮은 버전이 깔린다.
  이제 창을 열 때 조용히 다시 확인해 더 새 버전이 있으면 그것을 보여 주고, **받기 직전에도 한 번 더 확인한다**(`UpdateCoordinator.LatestAsync` —
  확인하지 못하면 찾아 둔 것을 그대로 받고, 찾아 둔 릴리스가 내려갔으면 "최신이에요"). 화면 확인(`--screenshot`)은 서버에 묻지 않는다.
  `UpdateWindowTests` 4개: 로컬 서버가 릴리스 목록을 흉내 내고, 서명된 설명서가 없어 받기는 늘 서명 확인에서 멈춘다(어느 버전을 받으려 했는지만 본다).
  고치기 전 코드로 돌리면 3개가 "v99.0.1 을 받으려 했다"로 실패한다. **그대로 둔 것**: 미리 받아 둔 버전을 켜질 때 적용하는 길은 인터넷 없이 하므로
  받아 둔 것이 한 단계 낮을 수 있다 — 그렇게 켜진 앱이 곧바로 다시 확인해 다음 버전을 받는다(창을 쓰고 있지 않으면 그 자리에서, 아니면 다음에 켜질 때).
  README 의 "Windows 10" 은 "돌게 만들었지만 시험하지 않음"으로 고쳤다(실제로 돌려 본 적이 없다). 시험 176개.

- **0.24.2**(2026-12-27): **화면 전체 손질**(위 "글과 줄 맞춤"). 낱말 가운데에서 끊기던 안내 · 125%·150% 에서 들쭉날쭉하던 글자 사이 · 33~37 로 제각각이던
  입력칸 높이와 자리 표시 글보다 안쪽에서 시작하던 검색칸 · 본문과 2px 어긋난 버튼 줄 · 양 끝이 비던 목록 머리줄 · 번지던 업데이트 창 화살표와 굵은 꺾쇠 ·
  8개 언어에서 잘리던 "남은 한도"·"자동 시작" 칸. 14개 언어 · 두 테마 · 96/120/144 로 찍어 확인. `WordWrapTests` 포함 시험 191개.

- **0.25.0**(2026-12-28): **대화 창 전체 화면**(사용자 요청) + 훑어보며 찾은 것.
  ① **전체 화면**(F11 · 제목 표시줄 버튼, `ThemedWindow.CanFullScreen`/`IsFullScreen` — `Controls/ThemedWindow.FullScreen.cs`): 제목 표시줄을 숨기고 모니터
  전체를 덮는다(작업 표시줄까지). 마우스를 맨 위 끝에 0.18초 두면 제목 표시줄이 내려오고, 벗어나면 0.35초 뒤 올라간다. 들어갈 때 1.8초 동안 한 번 보여 준다.
  제목 표시줄은 하나뿐이고 전체 화면 동안 `Popup` 안으로 옮겨 간다 — 터미널이 자식 창이라 같은 창의 WPF 요소는 그 위에 그려지지 않는다.
  창은 Normal 인 채 모니터 크기로 늘리고 `WM_WINDOWPOSCHANGING` 에서 붙잡는다. 기억하는 자리는 들어가기 전의 것이다.
  **함정**: Popup 은 내용의 `RenderTransform` 까지 셈해 자리를 잡는다 — 미끄러뜨리는 것을 바로 넣으면 두 번째부터 40px 아래에 떠서 버튼을 눌러도 뒤의 창이
  받는다(눈에는 제자리로 보였다). 움직이지 않는 `ClipToBounds` Border 로 한 겹 감싼다.
  ② **F1 단축키 목록**(`Views/ShortcutsWindow`) · **Ctrl+1–9**(9 는 마지막 탭). ③ **떼어 낸 창의 자리 기억**(`PaneLayout.Window`).
  ④ 업데이트로 다시 켜질 때 대화 창을 닫아 두었던 사람에게는 창을 띄우지 않는다(`AppData.ReopenTerminals`). ⑤ **대화 창을 닫아 둔 사이 끝난 탭이 작은 창에
  "쉬는 중"으로 보이던 것**: "안 보는 사이"를 앞에 있는 탭인지로만 봤다 → 그 창을 실제로 쓰고 있는지까지 본다(`TerminalService.Watching`).
  ⑥ 대화 기록에서 계정을 빠르게 바꾸면 먼저 읽던 계정의 목록이 나중에 도착해 덮던 것(`SessionBrowserViewModel._loads`).
  **함정**: 창의 자리를 되돌릴 때 `Left` 하나를 바꾸면 곧바로 "자리가 바뀌었다"가 와서 기억값이 고쳐진다 — 기억값을 읽어 가며 놓지 말고 먼저 다 읽어 둔다
  (되살리기 시험은 모델만 봐서 통과했고, `--sandbox` 로 진짜 창을 띄우고서야 찾았다).
  시험 194개. 진짜 마우스·키로 확인: 드나들기 · 내려오기/올라가기 · 끝내기 버튼 · 최대화에서 드나들기 · 최소화 · Win+방향키 · F1 · Ctrl+숫자 · 떼어 낸 창의 자리.
  화면 확인: `--page terminal --fullscreen`, `--page shortcuts`. **안 해 본 것**: 모니터가 둘 이상일 때의 전체 화면 · 진짜 업데이트를 거친 ④ ·
  ⑥ 은 코드로만 고쳤다(경합을 재현한 시험은 없다).

- **0.25.1**(2026-12-28): **그림자와 실금**. ① 글자가 든 요소에 `Effect` 를 걸지 않는다 — 글자까지 그림으로 바뀌어 번진다. 메뉴 · 풍선 도움말 · 펼침 목록 ·
  토스트는 그림자를 가진 빈 Border 를 뒤에 깔고 그 위에 내용을 얹는다. ② 같은 색의 테두리와 바탕을 나란히 그리지 않는다 — 125% 같은 배율에서 사이가 비친다.
  켜진 체크 칸과 강조 버튼은 테두리 두께만큼 안쪽 여백을 두고 바탕 하나로 칠한다. 관리 창 · 설정을 96/120 으로 찍어 확인(토스트 · 메뉴는 찍지 않았다).

- **0.26.0**(2026-12-28): **MCP 서버를 탭에서 바로 쓰기 + 탭 깜빡임**(사용자가 겪음 — 평소 터미널에서 `claude mcp add` 한 서버가 탭에 안 보였다: 그 명령은
  `~/.claude.json` 에 적고 탭의 claude 는 계정 폴더의 `.claude.json` 을 읽는다).
  ① "모든 계정에 같은 설정"을 켰으면 `McpWatchService`(3초마다 파일 시각만 본다)가 `~/.claude.json` 의 서버를 **그 계정의 claude 가 돌고 있어도** 곧바로
  맞춘다(`SharedConfig.ApplyMcp`). 예전에는 새로 띄울 때, 도는 claude 가 없을 때만 맞춰서 탭을 늘 열어 두면 영영 안 들어왔다. `.claude.json` 은 claude 와 같은
  잠금(`.claude.json.lock` 폴더, 10초 지나면 버려진 것 — `ClaudeConfigLock`)을 쥐고만 고친다. 못 쥐면 쓰지 않고 다음에 다시 한다.
  ② 탭이 켜진 뒤 그 탭이 읽는 서버가 바뀌면 상태 막대에 버튼이 뜬다(`TerminalSession.McpChanged`). **새 서버가 더해지기만 했으면 다시 시작하지 않는다**:
  입력칸에 `/reload-plugins` 를 쳐서 불러온다(2.1.358 에서 진짜 claude 로 확인 — 문서에는 플러그인 이야기뿐이다. 결과 줄의 "0 plugin MCP servers"는 정상).
  서버를 **빼거나 고친 것**은 그 명령 뒤에도 예전 것이 붙어 있고(확인함) `.mcp.json` 은 켜질 때 묻는 것이라, 그때는 버튼이 "다시 시작"이 된다(`McpServers.OnlyAdded`).
  쓰던 글이 있는 입력칸에 명령을 치면 그 뒤에 붙는다 → 친 다음 화면을 읽어 입력칸(가로줄 다음의 ❯)에 그 명령만 있을 때에만 Enter, 아니면 지우고 물러난다
  (`RunClaudeCommandAsync`). ③ 탭 메뉴 **Claude 다시 시작(대화 유지)**: 같은 자리 · 이름에 `--resume` 으로 다시 연다(`TerminalWorkspace.Replace`, 옛 claude 가 끝나기를
  기다렸다 띄운다). ④ **탭 깜빡임**(사용자 요청 "작업 표시줄 아이콘처럼"): 답을 기다리면 주황, 안 보는 사이 끝났으면 초록으로 다섯 번 깜빡인 뒤 칠해진 채 남고 그 탭을
  열면 꺼진다. Windows 의 애니메이션을 꺼 두었으면 칠하기만 한다. 안 본 탭이 다시 물을 때 점이 주황이 아니라 초록이던 것도 고쳤다.
  화면 확인: `--page terminal --mcp reload|restart|draft [--then "<글>"]`(탭이 켜진 뒤 밖에서 서버를 바꾼다, 결과 `<png>.mcp.txt`) · `--tabstate "2:waiting;3:done"`(깜빡이는 순간은 `<png>.flash.png`).
  **안 되는 것 · 안 해 본 것**: 앱이 꺼져 있던 사이(업데이트 포함) 바뀐 서버는 다시 붙은 탭에서 알아채지 못한다(켜질 때의 설정을 기준으로 삼는다) · 2.1.358 보다 옛 claude 는 다시 시작을 권한다.

- **0.27.0**(2026-12-28): **claude 가 업데이트됐으면 버튼 하나로 다시 시작**(사용자 요청 — claude 는 새 버전을 받아 놓고 "다시 시작하면 적용"이라고만 한다).
  `ClaudeUpdateWatchService`(5초)가 도는 claude 의 버전(`sessions\<pid>.json`)과 설치된 `claude.exe` 의 파일 버전을 견주어 `TerminalSession.Update` 에 적고, 상태 막대에
  "Claude N 설치됨 · 다시 시작"이 뜬다(0.26.0 의 다시 시작과 같은 길). 화면의 글을 읽지 않으므로 다른 탭이 받아 놓은 업데이트도 안다. npm 설치(.cmd)는 파일에 버전이 없어 뜨지 않는다.
  설치 위치는 여기서 다시 찾지 않는다 — 파일이 바뀌는 순간에 찾으면 다른 곳의 claude 를 설치본으로 기억한다. 다시 시작은 이제 **뒤에서 명령이 돌고 있을 때**(`"status":"shell"`)도 먼저 묻는다.
  화면 확인: `--claude <exe> --mcp update|update-show`(옛 버전 사본으로 띄워 두고 밖에서 새 버전으로 바꿔 놓는다).
  **안 해 본 것**: claude 가 스스로 받은 진짜 업데이트(파일을 바꿔 놓아 흉내 냈다) · 뒤에서 도는 명령이 있을 때의 물음(시험은 파일을 읽는 것까지).
- **0.27.1**(2026-12-28): **펼침 목록의 값이 마우스 휠에 바뀌던 것** — WPF 는 닫혀 있어도 포커스가 남은 ComboBox 의 값을 휠로 바꾼다. 설정에서 값을 고른 뒤
  화면을 굴리면 다른 값이 골라져 저장됐다. `Behaviors/Control/ComboBoxWheelBehavior`(ComboBox 스타일이 켠다)가 휠을 부모에게 넘긴다. 값은 ComboBox 의 클래스 처리기가
  바꾸므로 `OnMouseWheel` 재정의로는 막지 못하고 Preview 단계에서 막아야 한다. 시험: `ComboBoxWheelTests`.
- **0.28.0**(2026-12-31): **전체 버그 점검**(사용자 요청 — 새 기능 없음). 영역마다 동시성 · 깨지거나 잠긴 파일 · 중간에 꺼짐 · 보안 · 누수 · 화면 어긋남을 따로 보고, 찾은 것은
  다른 에이전트가 반박해 재현된 것만 확정했다(높음 14 · 보통 60 · 낮음 111). 고친 내용은 0.27.1 뒤의 `fix:` 커밋 제목과 시험에 있다. 시험 536개. **다시 깨기 쉬운 것**:
  - **claude 와 같이 쓰는 파일**: 설정 JSON 은 `JsonNode.Parse` 가 아니라 `JsonTree.ParseObject` 로 읽는다(같은 키가 둘인 파일에서 나중에 예외). 대화 파일은 `SharedFile` 로 연다
    (평소 방식은 claude 가 쓰는 동안 못 열거나 claude 의 쓰기를 막는다). 대화의 글은 `JsonText.Of`(반쪽 이모지).
  - **설정 나누기**(`SharedConfig`): 바꾸기 **전에** 기록에 `Working` 을 적는다. 기록이 깨졌거나 도중에 꺼졌으면 `Adopt` 가 원본과 똑같은 것을 우리 것으로 되찾는다. 지우기 전에
    `InOwnFolder` · `SafeFile.IsSame` 으로 원본이 아닌지 본다. 끄고도 남은 것은 `McpWatchService` 가 다시 걷는다.
  - **네트워크 폴더**: 끊긴 NAS 는 `Directory.Exists` 하나에 20초 넘게 걸린다 — 화면 스레드에서는 `FolderProbe` 로 묻는다. 남이 적었을 수 있는 경로(번들 · 백업)는
    `SessionFolders.MayAsk` 를 먼저 거친다(묻는 것만으로 로그인 정보를 내민다). **남은 곳**: 켜질 때 탭을 다시 여는 `PrepareReopen` 은 아직 그 자리에서 묻는다(끊겨 있으면 켜지는 것이 늦고 그 탭은 돌아오지 않는다).
  - **탐색기 메뉴의 실행**(`--launch`)은 탭을 쓰지 않아도 트레이 앱이 떠 있으면 늘 넘긴다 — 두 프로세스가 profiles.json 을 서로 덮지 않게.
  - **명령 탭이 쉬는지**는 프롬프트마다 바뀌는 번호 제목(`Launcher.PromptTitle`)으로 안다(`TerminalSession.IsAtPrompt`). 명령 번호는 글자로 시작해야 한다 — `12e34567` 은 PowerShell 이 수로 읽는다.
  - **탭이 열린 채 "앱 안의 탭"이나 상태줄을 꺼도** 그 계정의 훅 · 상태줄은 남긴다(`LaunchService.FeedsTabs`). 도는 claude 가 설정을 다시 읽기 때문이다.
  - **번들**: 작업 폴더를 담거나 풀 때 로그인 · 열쇠 · `.git` · `.vscode` 등은 빼고(`Walk` · `MayExtract`) 연결은 따라가지 않는다. 받은 번들의 메모리 · 되감기 기록은 옮기지 않는다.
  - **업데이트**: 받다가 45초 동안 아무것도 안 오면 그만둔다(`StallTimeout`). `new-update-key.ps1` 은 공개키가 이미 있으면 멈춘다(예비 키는 `-SecretName` 을 다르게).
  - **시험**: 창을 띄우는 시험은 `UiThread`(보이지 않는 데스크톱의 UI 스레드 하나)를 함께 쓴다 — `Application` 을 또 만들지 말 것. 백그라운드 일을 띄우는 코드는 폴더 자리를
    **부른 순간에** 정한다(시험의 가짜 폴더가 풀린 뒤 진짜 폴더를 만지지 않게 — 실제로 `%TEMP%\ClaudeAccountSwitcher\import` 를 비운 것 같다).
  - **확인하지 못한 것**: 진짜 서버 · 브라우저 로그인 · 진짜 한도, 진짜 마우스 · 입력기 · 트레이 알림, PC 끄기 · 절전 · UAC, 여러 모니터, Windows 10. 의심으로 남긴 것: 작업 관리자에서 끈 자동 실행이
    켜짐으로 보일 수 있음 · 앞 알림을 눌러도 마지막 알림의 동작이 될 수 있음 · 권한을 여럿 물을 때의 창 제목 · 설치 폴더를 바꿔 다시 설치하면 옛 폴더가 남을 수 있음.
- **0.28.1**(2026-12-31): ① **같은 권한 확인 카드가 둘 뜨던 것**(사용자가 겪음): claude(2.1.358)가 하위 작업의 물음 하나에 `PermissionRequest` 훅을 두 번 부를 때가 있다(언제인지는 재현하지 못했다).
  하위 작업 · 도구 · 내용이 같은 물음이 떠 있으면 카드를 더하지 않고 답을 두 훅에 함께 준다(`ApprovalRequest.Ids`). ② **권한을 묻는데 "작업이 끝났어요"가 먼저 뜨던 것**: 멈추고 1.5초 안에 훅이
  안 오면 끝난 것으로 봤는데, 훅(PowerShell)은 바쁜 PC 에서 몇 초 걸린다. claude 가 `sessions\<pid>.json` 에 곧바로 적는 `"status":"waiting"` 을 보고 기다린다(`TerminalSession.AsksUser`).
  **시험할 때**: 권한을 건너뛰는 방식에서도 `cd $변수` 뒤의 `rm -rf 폴더/*` 는 묻는다. 시험용 claude 창은 한꺼번에 여러 개 띄우지 않는다(돌리던 중 PC 가 블루스크린으로 꺼졌다 — 까닭은 모른다).
- **0.29.0**(2027-01-02): 비슷한 프로그램들을 다시 조사해 반박·시험을 거친 것 가운데 셋 + 사용자 요청 둘.
  ① **탭에서 claude 를 끝내면 탭도 닫힌다**(`PrepareInProfile(closeOnExit)` — 탭만, 새 창은 그대로): 종료 코드 0(exit · /exit · Ctrl+C 두 번, 2.1.358 에서 확인)이면
  셸도 끝난다. 오류로 끝나면 셸이 남는다. npm 설치의 `claude.cmd` 는 cmd 에서 `call` 로 불러야 한다(안 그러면 `&&` 가 오류 종료도 성공으로 읽는다).
  셸만 쓰고 싶으면 [+] 메뉴의 "명령 탭". ② **[관리자 권한으로 실행]**(적어 준 명령을 확인하는 창, `Launcher.PrepareAdmin`): 그 명령만 돌리는 새 창 — 명령을 파일이 아니라
  명령줄에 싣는다(앱 폴더의 파일은 승인하는 사이 바꿔치기될 수 있다), 사용자 프로필을 읽지 않고, 작업 폴더에 못 들어가면 돌리지 않으며, Enter 로 닫힌다.
  **함정**: PowerShell 은 표로 나올 결과를 미뤄 뒤의 Write-Host 보다 늦게 쓴다 → 끝에 빈 표를 하나 내보낸다. ③ **오래된 한도 값**(`SessionUsage.AsOf`/`IsOutdated`): 초기화 시각이 지났거나
  30분 넘게 새로 받지 못한 값은 색 없이 흐리게 + 툴팁 "N 전에 확인한 값", 메뉴에는 "(N 전)". ④ **기본 계정을 바꿀 때의 말**(`MainViewModel.RunningSwitchNote`): 켜져 있는 claude 는
  로그인 파일이 바뀌면 다시 시작하지 않아도 다음 메시지부터 새 로그인을 쓴다(2.1.358, 가짜 토큰 두 개와 로컬 서버로 확인). 옛 버전 · API 키는 예전 문구. ⑤ **Ctrl+Shift+A** = 답을 기다리는
  다음 탭(없으면 안 보는 사이 끝난 탭, 떼어 낸 창까지). 화면 확인: `--page runadmin`. **함정**: Window 의 Width 를 바인딩하면 모든 확인 창이 1440 으로 늘어난다 — MinWidth 로 한다.
  **안 해 본 것**: 실제 UAC 승인을 거친 실행(같은 명령줄을 승격 없이 돌려 확인) · 진짜 계정 둘 사이의 전환(claude 가 먼저 물을 수 있다) · 단축키를 손으로 눌러 보기.
  **같은 릴리스에 이어서(2027-01-02, 비슷한 프로그램들의 소스까지 비교해 뒤처진 것)**:
  ⑥ **오래된 값으로 기본 계정을 바꾸지 않는다**: 자동 전환은 15분 안에 확인한 값만 본다(`AccountAdvisor.FreshFor`). 후보의 값이 오래됐으면 먼저 다시 묻고 본다.
  ⑦ **모델별 주간 한도도 본다**: 계정을 고를 때 그 계정이 쓰는 모델(`ClaudeModel`)의 한도까지 셈한다. 모르는 모델이면 다 쓴 모델이 있는 계정을 뒤로 둔다.
  ⑧ **429 의 `Retry-After` 를 지킨다**(`UsageService.WaitAfterTooMany`): 그때까지는 새로고침으로도 묻지 않고 직전 값을 보인다. 말한 시각에 딱 맞춰 물으면 또 막힌다고 알려져 있어 조금 더 기다린다.
  ⑨ **초기화권 표시**(`LimitResets` — 툴팁 · 한도를 다 쓴 탭의 상태 막대 · 알림): 서버는 이 정보를 Claude Code 에만 준다. **Claude Code 인 척 묻지 않기로 했다** — claude 가 `.claude.json` 의
  `cachedUsageUtilization.utilization.cedar_ember` 에 적어 둔 것만 읽는다(같은 계정 · 7일 안). 앱이 쓰지는 않고 `/limit-reset` 을 알려 주기만 한다.
  ⑩ **대화 기록의 "모든 계정"**: 계정이 둘 이상이면 고를 수 있다(처음에는 예전처럼 기본 계정). "이어서 열 계정"은 고른 대화의 계정을 따라간다. 내보낼 때 여러 계정에 사본이 있는 대화는 가장 최근 것 하나만 담는다.
  ⑪ **탭에서 찾기(Ctrl+Shift+F)**: claude 는 전체 화면으로 그려 지나간 글이 터미널에 없다 → 대화 기록에서 찾는다. Ctrl+F 는 claude 와 셸이 쓰는 키라 가로채지 않는다.
  **함정**: WPF 는 포커스를 받은 적 없는 글 상자의 선택을 그리지 않는다 → 찾은 자리는 덧그린다(`TextSpanBehavior`). 잠깐 포커스를 주면 한글 조합이 끊긴다.
  화면 확인: `--page find --transcript <jsonl> --search <글>` · `--page sessions --all` · `--page terminal --find <글>`(결과 `<png>.state.txt`).
  **안 해 본 것**: 진짜 429 · 초기화권이 있는 진짜 계정(기록의 모양은 꾸민 값으로만 시험) · 진짜 계정에서의 자동 전환 · Ctrl+Shift+F 를 손으로 눌러 보기.
- **0.29.1**(2027-01-02): 0.29.0 에서 사용자가 겪은 검색 칸의 버그 둘. ① 안내 글이 친 글보다 2px 왼쪽에서 시작해 캐럿과 겹치던 것(글 상자는 글 옆에 2px 를 둔다). ② **조합 중인 한글이 검색에
  안 들어가던 것**: WPF 는 입력기가 조합하는 동안 `UpdateSourceTrigger=PropertyChanged` 여도 바인딩을 넘기지 않는다 → 치는 대로 찾는 칸은 `LiveTextBehavior`(`SearchBoxStyle` 이 켠다)가 직접 넘긴다. 시험: `SearchBoxTests`(입력기는 흉내).

- **0.30.0**(2027-01-02): **작업 패널** — IDE 를 켜지 않고 여러 일을 시키고 검토하게(사용자 요청). 대화 창 오른쪽 끝의 **도구 줄**(그림 + 이름, 늘 보인다 — 기능이 단축키 뒤에 숨어 있어 모르겠다는 사용자 지적. 새 기능은 반드시 여기나 눈에 보이는 버튼으로도 열 수 있게)이 편다. 터미널은 자식 창이라 겹치지 않고 옆 열에 둔다.
  ① **작업**: 모든 창의 대화와 작업 폴더(git worktree)를 저장소별로 모아 상태(작은 창과 같은 `PillState`) · 바꾼 양을 보인다. [새 작업](Ctrl+Shift+N)은 적은 말로 브랜치 이름을 짓고
  `.claude/worktrees/<이름>` 에서 그 말로 claude 를 시작한다. 끝난 일은 ⋯ 메뉴에서 원래 브랜치에 합치거나(겹치면 되돌린다) 폴더를 지운다(합치지 않은 브랜치는 남긴다).
  ② **변경**: 보고 있는 탭의 저장소를 따라간다. 커밋하지 않은 것 · 브랜치 전체 · 커밋 하나의 디프, 파일/덩어리 단위로 넣기 · 빼기 · 되돌리기(파일은 휴지통으로), 커밋 · 받기(ff 만) · 올리기 · 브랜치.
  줄을 골라 메모를 적어 모은 뒤 그 탭의 입력칸에 넣는다 — Enter 는 사람이 누른다. 답을 기다리는 탭에는 넣지 않는다(붙인 글이 물음의 답이 된다).
  - **시킬 말 넘기기**(`Launcher.AsArgument`): 셸 명령에 적지 않고 파일로 건네 PowerShell 이 읽고 지운 뒤 인자로 준다. PowerShell 5.1 은 인자 안의 따옴표를 깨뜨려서 미리 `\"` 로 바꾸고, 맨 앞에 빈칸을 둔다
    (늘 따옴표로 감싸게 + "-" 로 시작해도 옵션이 아니게). npm 설치(.cmd)는 못 넘겨 클립보드에 복사하고 알린다. 진짜 claude(2.1.358)로 여러 줄 · 따옴표 · `%PATH%` · 끝의 `\` 확인.
    원래 저장소의 폴더를 믿는다고 해 두었으면 그 안의 worktree 에서는 다시 묻지 않는다(확인함).
  - **함정**: git 은 1초 틱에서 묻되 걸린 시간의 8배(2~60초)를 쉰다. `RefreshAsync` 는 도는 중이면 그것까지 기다린다. 확인 창을 띄우는 일은 **묻기 전의 저장소**에 한다(`DoAsync(…, asked)` —
    묻는 동안 탭이 스스로 닫히면 다른 저장소를 보게 된다). 패널의 입력칸에 쓰다 다른 창에 다녀오면 터미널로 포커스를 옮기지 않는다.
  - **도구 줄과 아이콘**(`Views/ToolRail` · `Theme/Icons.xaml` · `Controls/LineIcon`): 그림은 아이콘 글꼴이 아니라 24 눈금의 선 그림이다 — 글꼴은 같은 글자 크기라도 그림 크기가 제각각이고 픽셀에 걸쳐
    번진다. 새 그림은 3~21 안을 꽉 채우고 곧은 선의 점을 정수에 둔다(`ToolRailTests` 가 크기 · 가운데 · 배율마다의 픽셀을 본다). **새 그림은 이름을 가린 채 다른 에이전트에게 보여 무엇으로 읽히는지 물을 것**:
    연필은 "편집", 모두 체크된 목록은 "끝난 할 일", 상자 안의 더하기는 "새 탭"으로 읽혀서 버렸다. 돋보기는 찾기에 쓴다 — 전체 검색을 만들 때 둘을 가를 그림이 필요하다.
    쪽을 펴는 것(작업 · 변경)만 표시(옮겨 다니는 파란 바탕)를 갖고, 배지는 "답을 기다린다" 하나에만 쓴다. 창이 낮으면 이름을 뺀다(`IsCompact`).
  - **움직임**(`MotionBehavior`: 나타나기 · 맥박 · 번쩍임 · 배지): 상태가 바뀐 것을 알리는 데만 쓰고 200ms 안팎, Windows 의 애니메이션을 꺼 두었으면 곧바로 끝 모습. 패널의 **너비는 움직이지 않는다**
    (터미널이 프레임마다 글을 다시 흘린다) — 너비는 한 번에 바꾸고 안의 내용만 민다. 새 움직임도 여기에 더한다.
  - **메모 보내기**는 그 탭의 claude 가 입력을 받고 있을 때만 한다(`TerminalSession.ClaudeTakesTextAsync`: `sessions\<pid>.json` + 묶음 붙여넣기). 그 claude 가 **이 탭의 셸이 띄운 것**인지를 본다(`ProcessTree`) — 폴더나 대화 ID 로 찾으면 같은 폴더의 다른 탭을 이 탭으로 안다. claude 가 오류로 끝난 탭에는 셸이
    남는데, 거기에 붙이면 인용한 소스 줄이 명령으로 실행된다(심사에서 재현). 탭에 글을 넣는 기능을 더할 때는 모두 이것을 거칠 것.
  - **터미널은 창의 입력칸에 쓰는 동안 포커스를 가져가지 않는다**(`Controls/TypingPlace.cs`): 다른 앱에서 돌아오거나 · 보던 탭이 끝나거나 · 새 탭이 열려도. 가져가면 치던 글이 대화에 들어간다.
    창의 다른 곳을 누르거나 단축키를 쓰면 쓰기를 마친 것으로 본다.
  - **깃에서 잃기 쉬운 것**(심사에서 재현해 고침, `GitCareTests`): ① 합치기를 되돌리는 것(`merge --abort`)은 우리가 시작한 합치기일 때만 — 사용자가 하던 합치기를 지웠다. ② 덩어리 하나만
    넘기는 패치는 머리의 줄 번호를 고쳐야 한다(`FileDiff.Patch`) — 안 그러면 같은 글이 되풀이되는 파일에서 오류 없이 다른 자리에 적용된다. 보이는 디프가 지금 파일과 다르면 하지 않는다.
    ③ 브랜치에 없는 커밋이 있는 작업 폴더는 지우지 않는다. ④ 휴지통이 없는 자리(네트워크 · USB)의 파일은 `backups\discarded` 에 30일 둔다. ⑤ 사용자의 git 설정(`diff.noprefix` 등)과
    같은 이름의 태그에 좌우되지 않게 늘 옵션과 `refs/heads/` 로 적는다. ⑥ git 은 그 폴더가 저장소의 맨 위일 때만 돌린다(`exact` — `.git` 을 잃은 작업 폴더에서는 위의 저장소에 커밋했다).
    ⑦ 묶음 보기가 달린 목록에 하나씩 더하지 않는다(`ChangeRows.ReplaceAll` — 파일 2만 개에 1분 멈췄다).
    ⑧ 안에 다른 저장소(무시되는 것 · 서브모듈 · 다른 작업 폴더)가 든 작업 폴더는 지우지 않는다. ⑨ `git worktree list` 의 첫 줄은 작업 폴더가 아닐 수 있다(서브모듈 · bare — `GitWorktree.IsBare`).
    ⑩ 합치는 중의 [모두 빼기]는 겹친 파일을 두고 온다(`UnstageAllAsync` — 함께 빼면 표식이 든 채로 커밋된다).
  - **모든 창 × 14개 언어 × 처음 크기 · 가장 좁은 크기에서 잘림 · 겹침 · 줄임표를 재는 시험**(`EveryWindowTests`, 쪽마다 20초~1분 반). 새 창이나 쪽을 만들면 거기에 더한다.
  화면 확인: `--page terminal --panel changes|tasks|new --dir <저장소>` · `--task "<시킬 말>"`. 시험: `GitTests` · `WorkPanelTests` · `ToolRailTests` · `GitCareTests` · `TypingPlaceTests` · `EveryWindowTests`.
  **안 해 본 것**: 진짜 원격 저장소에 올리기 · 받기(로컬 원격으로만), 마우스로 줄 고르기 · 경계 끌기, 진짜 입력기로 패널에 쓰기, 아주 큰 저장소.
  **다음 단계(정한 것)**: 2 파일 탐색기 · 빠른 열기 · 전체 검색 · 편집 → 3 GitHub PR · 체크 · 리뷰 댓글, 커밋 메시지 · PR 초안을 claude 에게 → 4 미리보기 브라우저.

## 남은 일 / 다음 후보

- **앱 안 탭에서 아직 사람 손으로 안 해 본 것(자동으로는 확인 못 함)**: ① **한글 입력기(IME)** — 실제 키 입력(SendInput)으로
  "안녕"이 맞게 조합되고 조합 글자가 커서 자리에 그려지는 것은 cmd 탭에서 확인했다(아래 함정). 사람이 더 볼 것: claude 화면 안에서의
  조합 글자 위치, 조합 중 백스페이스·Enter, 다른 곳을 눌렀다 돌아온 뒤, 한자 변환·일본어 입력기의 후보 창 위치. ② Shift+Enter 줄바꿈, Alt+V 그림 붙여넣기,
  Ctrl+C(선택 있을 때 복사/없을 때 중단), 우클릭 붙여넣기 — 키 경로는 확인했지만(아래 함정) 조합키는 합성 입력으로 시험하지 못했다.
  ③ **탭 끌기**(순서 바꾸기·다른 칸·가장자리 나누기·창 밖 떼기) — 놓았을 때 일어나는 일(모델)은 시험이 있지만 마우스로 끄는 동작과
  표시 창은 사람이 해 봐야 한다. 같은 일을 탭 메뉴·단축키로도 할 수 있다. ④ claude 전체 화면에서의 마우스(클릭으로 커서 옮기기·끌어서
  선택·휠) — 마우스 추적 모드가 켜지는 것까지만 확인했다. ⑤ 배율이 다른 모니터 사이로 창을 옮길 때. ⑥ 실제 구독 계정에서 한도 막대가
  claude 의 값으로 바뀌는 것과 "다른 계정으로 이어하기"(가짜 API 키 계정으로는 모델·생각 깊이가 넘어오는 것까지 확인). ⑦ 실제 설치
  파일로 업데이트했을 때 탭이 이어지는 것(게시본을 `--sandbox` 로 띄워 "강제 종료 → 다시 켜기 → 탭·배치·화면 복원"은 확인했다).
  문제가 있으면 설정에서 끄면 예전 방식 그대로다.
- **앱 안 탭 다음 단계**: ① 최근에 쓴 순서로 도는 Ctrl+Tab. ② 떼어 낸 창의 제목 표시줄을 끌어
  탭 줄에 다시 붙이기(Simple Remote Desktop 의 방식) — 지금은 탭을 끌거나 창을 닫아서 되돌린다. ③ 색 테마 고르기.
  ⑤ 앱에서 [허용]/[거절]로 답하기(훅이 결정을 돌려주면 된다 — 지금 훅은 알리기만 한다).
  ⑥ 한도를 다 쓰면 그 탭을 다음 계정으로 자동 이어하기(한도가 풀린 뒤 잇는 것은 claude 가 스스로 한다. 다른 통합 터미널을 조사해 추린 후보, 2026-12-22.
    기본 계정을 바꾸는 것은 0.24.0 에 넣었다 — 탭을 스스로 잇는 것은 진짜 한도로 확인할 방법이 있어야 한다).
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
  해석된다(앱 리소스의 형제 사전을 못 봄). 그래서 `Theme/Controls/*.xaml` 각 파일은 `<theming:SharedBrushes />`(브러시 한 벌)와
  `Effects.xaml` 을 직접 머지한다 — 남은 StaticResource(스타일 · 기하 도형 · 애니메이션 값)가 거기서 찾는다.
  **테마의 브러시는 스타일 안에서도 뷰에서도 `DynamicResource` 로** 참조한다(0.23.0 — 안 그러면 밝은 테마를 따라오지 않는다. 위 "테마").
  새 컨트롤 스타일/뷰 추가 시 이 규칙을 지킬 것.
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
- **앱 안 탭 함정(2026-12, 이 PC 에서 확인한 것)**:
  - **터미널 컨트롤은 안쪽 창(HwndHost)이 생긴 뒤에만 말을 듣는다**: 그 전에 준 색·글꼴(`SetTheme`)은 버려져 검은 바탕이 되고, 그 전에
    넘긴 연결의 출력도 버려진다. 그래서 `TerminalView.TryConnect` 가 안쪽 창이 생길 때까지 기다렸다 테마 → 연결 순으로 넘긴다.
  - **컨트롤이 해 주지 않는 것**(소스 release-1.25 의 HwndTerminal 로 확인): 링크를 그리기만 하고 열지 않는다 · 우클릭/붙여넣기를
    **날것으로** 보낸다(여러 줄이 줄마다 실행된다) · Ctrl+C 를 늘 중단 신호로 보낸다 · 화면 글자를 읽는 함수가 없다(선택한 글만).
    → `TerminalView` 가 우클릭을 가로채고(`HwndHost.MessageHook`, handled) 붙여넣기는 묶음 표식으로 감싸며, 화면 글자는
    **UI 자동화(TextPattern)** 로 읽는다. 자기 창을 UI 스레드에서 자동화로 읽으면 멈출 수 있어 **반드시 백그라운드 스레드**에서.
  - **한글 입력(IME)은 컨트롤의 것을 쓰지 않는다**(`Controls/TerminalInputMethod.cs`, 사용자가 "안녕"을 치니 "안ㄴㅕㅇ"이 됐다):
    컨트롤의 입력기 지원(TSF)은 "콘솔용" 표시(TF_TMAE_CONSOLE)로 켜야 한글이 맞는데 — 없으면 다음 글자로 넘어갈 때 조합 중인 낱자를
    곧바로 확정해 보낸다 — WPF 용 껍데기가 그 표시를 일부러 뺀다(`AvoidBuggyTSFConsoleFlags`, 소스 주석: WPF 와 쓰면 Windows 10 에서 죽고
    11 에서 이모지가 안 된다). 우리가 같은 스레드에서 그 표시를 더해 주면 터미널은 고쳐지지만 **앱의 입력칸(이름 바꾸기 등)에서 한글이
    첫 글자만 들어온다**(세 번 재서 확인). 표시는 스레드 전체에 쌓이고 끌 수 없다(확인함) → 그 길은 막혔다.
    그래서 터미널 창만 오래된 방식(IMM)으로 받는다: ① 컨트롤에 `InputMethod.IsInputMethodSuspended` — 안 하면 WPF 가 키를 자기 입력기
    처리로 먼저 가져가 글자가 사라진다. ② 컨트롤이 첫 포커스에 묶은 TSF 문서를 창에서 떼고(`ITfThreadMgr.AssociateFocus(hwnd, null)`)
    포커스를 한 번 다시 넣는다 — TSF 포커스를 비우기만(`SetFocus(null)`) 하면 입력기가 아예 안 켜진다. ③ `WM_IME_COMPOSITION` 에서
    확정 글자는 프로그램에 보내고(컨트롤의 TSF 길도 날것으로 보낸다), 조합 중인 글자는 커서 칸 위에 작은 Popup 으로 그린다 —
    기본 조합 창은 **화면 왼쪽 위 구석**에 뜬다(사용자가 실험 빌드에서 봤다). 커서 칸은 컨트롤이 알려 주지 않아 UI 자동화의
    "선택 범위"(선택이 없으면 커서 자리)로 읽고, 조합하는 동안 40ms 마다 다시 읽는다(확정한 글자를 프로그램이 그려 커서가 옮겨 가므로).
    이 순서를 하나라도 빼면 다시 깨진다. Windows 10·11 모두 같은 길이다.
    **확정한 글자는 프로그램이 그릴 때까지 우리가 계속 보여 준다**: "안" 다음에 ㄴ 을 치면 "안"이 확정되고 ㄴ 의 조합이 시작되는데,
    터미널에 "안"이 그려지는 것은 프로그램이 되비친 뒤라 그 틈에 "안"이 사라지고 그 자리에 ㄴ 이 보였다(사용자 지적 — 한 프레임).
    표시 창은 조합을 시작한 칸에 붙박아 두고(옮기면 옮기는 순간 어긋난다), 커서가 간 만큼은 창의 모양에서 잘라 낸다(`SetWindowRgn`).
    비치는 창(AllowsTransparency)으로 만들면 안 된다 — WPF 가 글자를 회색 농담으로 다듬어 터미널(ClearType)과 가장자리 색이 달라진다.
    글자는 하나씩 터미널의 칸 너비에 맞춰 놓는다(한글은 두 칸). 이렇게 하면 같은 글꼴·크기에서 터미널이 그린 글자와 같은 픽셀에 놓인다
    (연속 캡처로 확인: ㄴ 을 친 뒤 16~124ms 의 프레임이 모두 "안" + 다음 칸의 ㄴ).
  - **다시 붙은 탭에서 Esc 가 먹지 않던 문제(0.18.1 수정, 0.18.0 에 있던 버그)**: 가상 콘솔은 시작할 때 터미널에 "키를 win32 방식으로
    보내라"(`CSI ? 9001 h`)고 요청한다 — 프로그램(claude)이 아니라 가상 콘솔이 한 번 보낸다. 전체 화면 프로그램에 다시 붙을 때 호스트는
    지난 출력을 다시 흘리지 않고 모드만 되살리는데, 그 목록에 9001 이 빠져 있었다. 그러면 새 터미널은 Esc 를 날것(1바이트)으로 보내고,
    win32 방식을 기다리는 가상 콘솔은 그것을 뒤따르는 키와 묶어 버린다 → claude 에서 Esc 로 멈출 수 없고, Esc 뒤의 백스페이스가 엉뚱하게
    먹는다(사용자가 겪음. 키 기록으로 확인: 글자가 1글자씩 날것으로, Esc 가 `1B` 하나로 나갔다). 호스트의 되살리는 모드에 9001 을 넣고
    (`OutputHistory.RestoredModes`), 예전 호스트가 쥔 탭을 위해 앱도 다시 붙을 때 9001 을 켠다(`TerminalSession.Reattach`, Windows 11).
    **터미널이 프로그램에 실제로 무엇을 보내는지는 연결의 입력을 찍어 봐야 안다** — `--type` 은 연결에 바로 넣으므로 키 경로를 지나지 않는다.
  - **탭은 Windows Terminal 이라고 알린다(`WT_SESSION`, 0.18.1)**: 같은 엔진이므로 그렇게 알려도 된다. claude 는 이 값이 있을 때만 화면 한 장을
    다 그린 뒤 한 번에 보여 주는 방식(동기화 출력, DEC 2026)을 쓴다(출력을 재서 확인: 없으면 0번, 있으면 프레임마다). 없으면 지우고 다시
    그리는 과정이 보여 움직이는 표시가 진짜 터미널보다 끊겨 보인다(사용자 지적).
  - **출력은 UI 스레드를 거치지 않고 컨트롤로 보낸다**(0.18.1, 사용자 지적 — claude 의 "일하는 중" 글자 색 흐름이 진짜 터미널보다
    끊겨 보였다): 예전에는 읽은 출력을 모아 UI 스레드의 낮은 순위(Background) 일로 넘겼다 — 창이 탭 줄을 다시 그리거나 애니메이션을 돌리는
    동안 밀린다. 컨트롤은 어느 스레드에서 출력을 받아도 되므로(`TerminalSendOutput` 이 안에서 잠근다) 읽는 스레드에서 곧바로 보내고
    (`TerminalSession.OnOutput` → `TerminalConnection.Write`), 제목·상태를 읽는 일만 UI 스레드로 넘긴다. 그래서 연결의 지난 출력과
    "붙어 있는지"는 잠금으로 지키고, 컨트롤을 놓기 전에는 `Connection.Suspend()` 로 멈춘다(사라진 컨트롤로 출력이 가면 죽는다).
  - **키는 WPF 가 먼저 본다**: 안쪽 창으로 가는 키도 `PreviewKeyDown` 이 뜬다(확인함) → 창의 단축키(Ctrl+Tab 등)와 복사·붙여넣기를
    거기서 처리하면 터미널로 가지 않는다. 마우스는 안쪽 창이 직접 받으므로 `MessageHook` 으로 본다.
  - **Tab·방향키는 터미널에 직접 넘긴다(0.19.1, 사용자가 겪음 — claude 에서 Tab 으로 추천 글을 받아들일 수 없고 포커스가 창의 버튼으로 갔다)**:
    WPF 의 키보드 탐색(KeyboardNavigation)이 KeyDown 뒤에 Tab·방향키로 "다음 컨트롤"을 찾아 포커스를 옮기고 키를 처리한 것으로 친다 —
    그러면 메시지가 안쪽 창에 가지 않는다. HwndHost 를 직접 만든 것이라면 `TranslateAcceleratorCore` 로 "내 키"라고 하면 되지만 컨트롤은
    패키지의 것이라, `PreviewKeyDown` 에서 지금의 키 메시지(`ComponentDispatcher.CurrentKeyboardMessage`)를 `TranslateMessage`·`DispatchMessage`
    로 안쪽 창에 직접 넘기고 처리했다고 한다(`TerminalView.SendToTerminal`). 메시지 그대로라 조합키·입력 방식이 평소와 같다.
    Ctrl+Tab(다음 탭)만 창의 단축키로 남긴다. 실제 키 입력으로 확인: cmd 에서 ↑ 로 지난 명령, Tab 으로 파일 이름 완성.
  - **claude 는 전체 화면에서 마우스를 직접 받는다**(DECSET 1000 계열 — 2.1.354 기본 화면에서 켜지는 것을 확인). 그동안 클릭·끌기·휠은
    컨트롤이 claude 로 보낸다. 앱은 그 위에 우클릭(복사/붙여넣기)과 "링크를 그냥 클릭하면 열기"만 얹는다. claude 의 규칙은 Ctrl+클릭이
    링크 열기라서(그때는 claude 가 스스로 연다) Ctrl+클릭에는 앱이 나서지 않는다 — 둘 다 열면 두 번 열린다.
  - **컨트롤은 크기가 "바뀔 때"만 알려 준다**: 자리를 다 잡은 컨트롤에 연결을 붙이면 크기 알림이 오지 않아, 프로그램이 창 크기와
    상관없이 기본 크기(120×30)로 돈다(처음엔 이렇게 돌고 있었다 — 다시 붙은 탭이 화면을 새로 그리지 않아서 찾았다).
    그래서 연결 직후 `TerminalView.ReportSizeLater` 가 컨트롤의 지금 행·열을 직접 알린다. 지우지 말 것.
  - **가상 콘솔은 화면을 기억했다 다시 그려 주지 않는다**(26200 에서 확인): 크기를 바꿔도 claude 가 "이미 그려 둔 화면"과의 차이만
    보내므로, 다시 붙은 빈 터미널에는 조각만 그려진다. 그래서 다시 붙은 뒤 전체 화면 프로그램에는 **"화면 다시 그리기" 키(Ctrl+L, 0x0C)**
    를 보낸다(`TerminalSession.RepaintAsync`, 전체 화면인지는 `TerminalOutputScanner.AlternateScreen`). claude 는 입력하던 글을 둔 채
    화면 전체를 다시 그린다(쉬는 중·일하는 중 모두 확인. 게시본을 `--sandbox` 로 띄워 강제 종료 → 다시 켜기로 화면이 그대로 돌아오는 것도 확인).
    **`CLAUDE_CODE_ALT_SCREEN_FULL_REPAINT=1` 은 쓰지 않는다(0.18.2)**: 0.18.1 까지 이 값으로 화면을 되살렸는데, 이 값이 있으면 claude 가
    화면 갱신을 스스로 줄인다 — 같은 "일하는 중" 화면이 Windows Terminal 에서는 초당 5~6번, 우리 탭에서는 2.4번 바뀌었고(사용자가
    "프레임이 떨어진다"고 느낌), 값을 빼니 6번이 됐다. **재는 법**: 로컬 가짜 서버(요청을 받아 SSE 를 연 채 붙잡아 둔다)로 claude 를
    "일하는 중"에 세워 두고, 창의 화면 픽셀을 8ms 마다 떠서 바뀐 횟수를 센다 — 같은 방법으로 진짜 Windows Terminal(`wt.exe`)도 잰다.
    느낌으로 고치지 말고 이렇게 양쪽을 재서 비교할 것(처음 두 번의 수정 — 출력 스레드·WT_SESSION — 은 재지 않고 넣어서 원인을 못 맞혔다).
  - **지난 출력을 되살릴 때 터미널이 옛 물음에 또 답한다**(장치 속성·키보드 방식 물음 등). 그 답이 프로그램에 엉뚱한 입력으로 들어가므로
    되살리는 동안은 컨트롤이 보내는 입력을 버린다(`TerminalConnection.MuteInput`).
  - **claude 의 상태 프로토콜(OSC 7501)은 지금 Windows 에서 성립하지 않는다**: claude 는 `OSC 7501 ; ?` 로 묻고 바로 뒤에 장치 속성 물음(DA1)을
    붙여, DA1 의 답보다 먼저 온 답만 인정한다. 그런데 Windows 에 든 가상 콘솔은 DA1 에는 터미널을 거치지 않고 스스로 바로 답한다
    (우리 쪽에는 DA1 이 오지도 않는다) → 우리 답은 늘 늦다. 그래서 상태는 창 제목의 글리프로 읽는다(✳ 쉬는 중 / ◐◑… 일하는 중).
    답하는 코드와 보고를 읽는 코드는 남겨 두었다 — DA1 까지 터미널로 넘겨주는 가상 콘솔을 만나면 저절로 쓰인다.
    "확인 필요"는 그래서 훅으로 가린다(위 "탭의 상태 · 알림").
  - **훅에서 확인한 것(2.1.355, 가짜 서버로 claude 가 실제로 묻게 해서)**: 질문 도구(AskUserQuestion)는 `PreToolUse` 뒤에
    `PermissionRequest` 도 부른다 — 뒤의 것을 "권한 확인"으로 읽으면 질문이 권한으로 보인다(도구 이름으로 가린다). 권한 확인 창이 떠 있는
    동안 창 제목은 "쉬는 중"(✳)이다 → "다시 일하기 시작하면 답한 것"으로 풀 수 있다. `--type` 은 키 경로를 지나지 않으므로 화면 확인에서
    답한 뒤의 상태는 이 길(제목)로 풀린다. **시험하는 법**: 가짜 API 키 계정의 주소를 로컬 서버로 두고, 서버가 마지막 **user** 메시지의
    글에 따라 `tool_use`(Bash·AskUserQuestion)를 SSE 로 돌려준다 — 마지막 메시지는 role 이 system 일 수 있고, 계정 설정에
    `permissions.defaultMode: "default"` 를 두지 않으면 묻지 않고 실행한다(auto mode). 한글 Windows 에서 파이썬 서버가 요청 글을 파일에
    적으면 cp949 오류로 응답이 끊긴다(스트림이 빈 채 끝나 claude 가 비스트리밍으로 다시 묻는다). 결과는 `<png>.state.txt` 로 본다.
  - **호스트는 앱과 운명을 같이하면 안 된다**: 설치 폴더 밖에서 띄우고(복사), 핸들을 물려주지 않고, 작업 개체에서 빼서 띄우고
    (`CREATE_BREAKAWAY_FROM_JOB`, 안 되면 그냥), 이름으로 끝내는 대상(`taskkill /IM 앱.exe`)에 들지 않게 exe 이름을 달리한다.
    호스트는 새 프로세스 그룹이 아니어도 `SetConsoleCtrlHandler(NULL, FALSE)` 를 불러 둔다 — "Ctrl+C 무시"가 물려지면 claude 에서 ^C 가
    먹지 않는다. 종료 소식을 보낸 뒤에는 `WaitForPipeDrain` — 끊으면 안 읽은 출력이 버려진다.
  - **앱↔호스트 규약은 바꾸지 않는다**(`HostProtocol`): 앱이 업데이트돼도 예전 호스트가 계속 돈다. 새 기능은 새 틀 종류로 더하고,
    양쪽 모두 모르는 종류는 건너뛴다.
  - **시작 순서**: 탭에 다시 붙는 일(`RestoreSessions`)은 트레이 메뉴를 만든 뒤에 한다 — 탭이 돌아오면 메뉴를 다시 그리는데, 그 전이면
    메뉴가 아직 없어 죽는다(실제로 냈던 오류. 전역 예외 처리가 받아 오류 창만 뜨고 나머지 시작이 통째로 빠졌다).
  - **화면의 글자는 UI 자동화로, 화면의 모습은 PrintWindow 로**: `--screenshot --page terminal` 이 둘 다 남긴다. 평소 실행(`--sandbox`)의
    창은 밖에서 PrintWindow 로 찍는다(스크립트는 저장소에 없다 — 창 제목과 프로세스 번호로 찾아 PW_RENDERFULLCONTENT).
  - **닫을 때 프로세스 트리를 죽이지 않는다**(작업 개체 kill-on-close 금지): claude 가 띄운 브라우저·편집기까지 같이 꺼진다.
    가상 콘솔만 닫으면 그 콘솔에 붙은 프로그램(셸·claude)만 닫기 신호를 받는다(터미널 창을 닫을 때와 같다).
  - **탭을 닫으면 컨트롤을 바로 놓는다**(`TerminalView.OnSessionDisposed`): 안쪽 창·그리기 스레드를 가진 네이티브 자원이라 쓰레기 수집에
    맡기면 닫은 탭마다 한참 남는다. 놓기 전에 `Connection = null` 로 끊어야 닫힌 컨트롤에 출력이 가지 않는다.
    **화면에서 빠졌다고(Unloaded) 놓으면 안 된다** — 칸·창을 옮길 때도 Unloaded 가 온다. 화면은 탭과 수명이 같다.
  - **끌기 표시 창이 화면에 남던 문제**(사용자가 겪음 — 파란 줄과 탭 이름표가 탭을 다 뗀 뒤에도 남았다): 마우스를 붙잡는 순간 WPF 가
    마우스 이동을 한 번 더 일으켜 끌기 시작이 겹쳐 불리면, 표시 창이 두 벌 뜨고 한 벌은 닫히지 않는다. "끄는 중"을 붙잡기 전에 적고,
    끝날 때는 변수에 든 것만이 아니라 띄운 표시 창을 모두 닫는다(`OverlayWindow.CloseAll`). 단추를 뗀 소식이 안 올 때를 대비해
    끄는 동안 마우스 단추도 직접 지켜본다(`StartWatching`).
  - **떼어 낸 창을 X 로 닫을 때 그 창에 Close 를 또 부르지 않는다(0.21.1 수정, 0.18.0 부터 있던 버그 — 사용자가 겪음)**: X → Closing 에서
    탭을 대화 창으로 돌려보내면 "창이 없어졌다"(WindowRemoved)가 오고, 거기서 닫히는 중인 창에 `Close()` 를 불러 WPF 가
    "창을 닫는 중에는 … Close … 를 호출할 수 없습니다"를 던졌다(오류 창이 뜨고, 닫기를 취소해 둔 탓에 빈 창이 남았다). 이제 Closing 에서
    닫기를 취소하지 않고, 창을 목록(`_terminalWindows`)에서 먼저 뺀 뒤 탭을 돌려보낸다 — 창은 그대로 닫힌다(`App.ReturnTabsOnClose`).
    배치 모델 시험만으로는 못 잡는다(창의 닫기 처리는 앱에 있다) → `--screenshot --page terminal --tabs 2 --split detach+close` 가 같은
    닫기 처리를 단 창을 실제로 닫는다(`<png>.state.txt` 의 open=1 · tabsInMain=2, 고치기 전에는 같은 예외로 죽는다).
  - **놓아도 제자리인 곳에는 놓을 자리 표시를 그리지 않는다**(0.20.0, 사용자 지적): 자기 탭의 앞·뒤(같은 칸의 자기 자리와 바로 다음 자리)는
    순서가 바뀌지 않는데 파란 선이 자기 탭의 왼쪽·오른쪽을 오가서 옮겨지는 것처럼 보였다. `Resolve` 가 그 자리에서는 null 을 돌려준다
    (`--drop` 으로 확인: 자기 탭의 양쪽 반·다음 탭의 왼쪽 반은 nothing, 다음 탭의 오른쪽 반은 moved).
  - **탭 끌기는 OLE 끌어놓기를 쓰지 않는다**: 터미널은 자식 창이라 그 위에서는 WPF 가 마우스를 받지 못하고, 놓을 자리 표시도 WPF 장식으로는
    터미널 위에 그릴 수 없다. 마우스를 붙잡아 `GetCursorPos`/`WindowFromPoint` 로 직접 보고, 표시는 클릭이 통과하는 투명 창으로 그린다.
  - **작은 아이콘은 글꼴 글리프로 그리지 않는다**: 아이콘 글꼴의 + 를 11px 로 쓰니 가로 획은 1px 또렷, 세로 획은 2px 에 번져 굵기가 달라
    보였다(사용자 지적, 픽셀로 확인). + 와 × 는 `Path` 로 픽셀에 맞춰 그린다. 뱃지 글자는 위 2 · 아래 3 여백이라야 가운데로 보인다.
    홀수 크기 그림(11px)은 홀수 크기 버튼(25×25)에 넣어야 정가운데 온다 — 26×24 에서는 올렸을 때의 네모 안에서 반 픽셀씩 치우쳐 보였다
    (사용자 지적). 상태 막대의 버튼은 막대 높이를 채우는 네모난 호버(`FooterButtonStyle`) — 알약 모양은 막대 안에서 떠 보인다(사용자 지적).
  - **패키지의 네이티브 디버그 기호(85MB)** 는 csproj 의 `ExcludeTerminalControlSymbols` 가 출력에서 뺀다. 지우면 설치 파일이 그만큼 커진다.
  - **상태줄 스크립트는 stdin 을 바이트로 읽는다**: 콘솔 코드페이지로 읽으면 한글 경로·대화 이름이 깨진 채 상태 파일에 들어간다.
    환경 변수(`CAS_STATUS_FILE`)는 claude → 상태줄 명령으로 물려진다(문서에는 없고 실제로 확인: 2.1.354).
  - **시험할 때 지금 세션의 환경 변수를 물려주지 말 것**: claude 안에서 앱을 띄우면 `CLAUDE_CONFIG_DIR`·`CLAUDECODE` 등이 탭의 claude 로
    내려간다. 시험 스크립트는 `env -u` 로 `CLAUDE*`·`ANTHROPIC*` 를 지우고 띄운다. 진짜 계정의 자격증명을 시험 폴더로 **복사하지 말 것**
    (같은 리프레시 토큰을 두 곳에서 갱신하면 한쪽이 무효가 된다) — 가짜 API 키 계정(주소 `http://127.0.0.1:9`, 온보딩 완료, 키 승인)으로
    claude 본 화면까지 띄울 수 있다(메시지를 보내지 않으면 네트워크가 필요 없다).
- **터미널 글자는 COM UI 자동화로 읽는다**(`Services/Terminal/UiAutomation.cs`, 0.23.2): .NET 의 `System.Windows.Automation` 은 Windows 11 21H2(22000)에서
  범위를 배열로 주는 함수(`GetSelection` · `GetVisibleRanges`)가 망가진 범위를 준다 — 복사하면 `ElementNotAvailableException`, `GetText` 면 잡을 수 없는
  메모리 접근 오류로 앱이 꺼진다. 인터페이스 함수는 UIAutomationClient.h 의 순서 그대로여야 한다. 21H2 와 새 Windows(windows-2025 러너)에서 확인했다.
  참고: win-ci 에서는 `--page terminal` 의 PNG 가 하얗게 나온다(ssh 로 띄워서인 듯 — 새 Windows 러너에서는 그려졌다) — 거기서는 `.screen.txt` · `.state.txt` 로 본다.
- **비어 있는 MenuItem 은 하위 메뉴가 아니다**(0.23.1): 목록을 `SubmenuOpened` 에서 채우면 처음에 비어 있어 Role 이 SubmenuItem 이 되고, 화살표도
  없고 열리지도 않아 영영 채워지지 않는다. 하위 메뉴의 목록은 **메뉴 자체가 열릴 때**(`MenuBehaviors.OpenedCommand`) 채우고, 열려 있는 동안 바꿀 때는
  비웠다 채우지 말고 자리마다 바꾼다. **선으로 그린 기호의 상자는 선 두께만큼 여유를 둔다** — 꼭 맞으면 뾰족한 끝이 잘린다.
- **0.24.0 함정**: ① **터미널이 알려 주는 커서 칸은 한 칸이 아닐 수 있다**: UI 자동화로 커서 자리의 "글자 하나"를 물으면, 커서가 두 칸짜리 글자(한글)
  위에 있고 뒤에 글이 이어질 때 세 칸 폭(27px, 한 칸은 9px)이 돌아온다 — claude 의 회색 추천 글이 한글이면 늘 그렇다. 조합 글자는 그 폭에 맞춰 그리므로
  밑줄이 길어졌다. 폭은 창 너비 ÷ 열 수로 직접 구한다(`TerminalInputMethod.SingleCell`). **조합 표시는 `--compose "<글>"` 로 입력기 없이 띄워 볼 수 있다**
  (`--page terminal --run ci\fixtures\ghost-suggestion.cmd --compose ㅇ` → `<png>.state.txt` 의 `composing=… cells=2 cursorCells=3`, 그림에도 얹힌다. 고치기 전 코드로는 cells=6 —
  사용자의 스크린샷과 같은 폭이었다. 전체 시험이 이 값을 본다). 처음에는 커서 폭만 재고 고쳤다고 했는데, 사용자는 옛 버전(업데이트가 한 단계만 올라갔다)에서
  그대로인 것을 보았다 — **고쳤다고 말하기 전에 그 증상 자체를 재현해서 잴 것, 그리고 사용자가 돌리는 버전을 확인할 것**.
  ② `ProjectFolderEncoder` 의 `NonAlphaNum` 은 **'-' 도 영숫자가 아닌 것으로 본다** — 폴더 이름 검사에 그대로 쓰면 진짜 폴더 이름이 모두 걸러진다
  (처음에 그렇게 써서 번들 가져오기가 통째로 막혔고, 시험이 잡았다). ③ `Guid.TryParse` 는 중괄호·괄호·하이픈 없는 꼴도 받는다 — 명령줄에 들어갈 값은
  `IsSessionId`(36자 D 꼴)로 본다. ④ 설치 프로그램에는 폴더를 고르는 화면이 없지만 `/D=` 로는 아무 폴더나 줄 수 있다 — 설치 폴더를 "우리 것"으로
  믿고 통째로 지우는 코드를 더할 때는 `GuardInstallDir` 를 거친 뒤인지 볼 것. ⑤ 자격증명 파일에는 `claudeAiOauth` 말고 다른 값(`mcpOAuth` 등)도 있다 —
  사본을 맞출 때 파일을 통째로 복사하지 말 것.
- **0.22.0 함정**: ① .NET 의 재귀 삭제는 정션을 만나면 원본은 건드리지 않지만 **예외를 내고 폴더를 남긴다** → 계정 폴더는 `Junction.DeleteTree` 로
  지운다. ② 셸에 Esc 를 날것(0x1B)으로 보내면 뒤 글자와 묶여 Alt+글자가 된다(`.` 이면 "지난 명령의 마지막 값") → win32 방식 키로 보낸다
  (`Launcher.ClearTypedKeys`). ③ claude 는 **세션 임시 폴더(scratchpad) 안의 CLAUDE.md 를 일부러 읽지 않는다** — 불러오기 시험은 다른 곳에서(`--debug-file`
  에 이유가 나온다). ④ 계정 폴더의 `skills\synced` 는 claude.ai 에서 받아 온 것이라 나누지 않는다. ⑤ 관리 창 목록은 창이 앞으로 올 때 채워진다 —
  포커스를 안 가져가는 `--screenshot` 은 따로 채운다. ⑥ 이 앱에는 `--version` 이 없다 — 모르는 인자로 실행하면 평소처럼 켜진다.
  화면 확인: `--page usage [--month]` · `--page approval` · `--page terminal --answer allow|deny` · `--runcommand` · `--tabmenu`(`<png>.menu.png`).
- **UI 검증은 `--screenshot`**: `Claude-Account-Switcher.exe --screenshot out.png --page main|settings|sessions|rowmenu|keepalive|skip|confirm|input|apikey|terminal` 이 창을
  렌더링해 PNG 로 저장하고 종료한다(사람이 보지 않아도 에이전트가 확인 가능). 실행 중인 설치본과 무관하게 동작.
  `--no-cli` 를 붙이면 claude 가 없는 PC 의 화면(안내 띠·설정 카드)을 그린다.
  **`--page terminal`** 은 대화 창에 탭을 열어 찍는다: `--row` 의 계정으로 진짜 claude 를 띄우거나(`--dir` 폴더), `--run "<명령>"` 으로
  cmd 를 돌린다. `--tabs <n>` 탭 여러 개, `--split right|down|grid|detach` 배치, `--drop "탭:x,y;탭:out"`(탭을 창 안의 그 자리·창 밖에
  끌어다 놓은 것처럼 — 결과는 `<png>.drop.txt`), `--wait <ms>` 기다림,
  `--type "<글>"`(`\r` Enter, `\e` Esc, `\p` 잠깐 쉼) 입력. 이 실행은 호스트를 쓰지 않는다(찍고 끝나므로 남기지 않는다). 터미널은 DirectX 자식 창이라
  WPF 렌더에 안 잡혀 **PrintWindow** 로 찍고, 화면의 글자를 `<png>.screen.txt` 로, 탭의 상태(일하는 중·확인 필요·무엇을 기다리는지·절전 막기)를 `<png>.state.txt` 로도 남긴다(픽셀을 안 봐도 확인된다).
  `--home <폴더> --data <폴더>` 는 사용자 홈·앱 데이터 폴더를 꾸며 놓은 폴더로 돌린다(`AppPaths.HomeOverride/DataOverride`) —
  실제 계정을 건드리지 않고 API 키 계정 같은 화면을 볼 수 있다(`--row <n>` = rowmenu 가 열 행, `--edit` = apikey 수정 화면).
  같은 두 속성을 켠 콘솔 하니스로 추가·전환·수정·삭제·되돌리기가 파일에 맞게 반영되는지도 확인했다.
  **찍을 때는 늘 소프트웨어로 그린다**: 게임이 그래픽 카드를 쥔 동안 이 PC 에서는 새로 뜬 WPF 창이(아주 단순한 것도) 하얗게 비었다. 화면을 쓰는 중이면 `--offscreen`.
  **README 의 그림·움직이는 그림은 `powershell ci\demo\record.ps1` 한 번으로 다시 찍는다**(explorer-context-menu.png 만 손으로). 대화 창은 예시 계정의 탭 셋에서
  진짜 claude 가 로컬 응답 서버(`ci\demo\server.cs`, 정해 둔 답을 흘려보낸다)와 대화하는 것을 `ci\demo\record.cs` 가 60ms 마다 찍어 GIF 로 만든다
  (같은 색 256개 + 바뀐 곳만 담아 17초가 190KB). 화면 확인 옵션: `--demo-api <주소>`(구독 예시 계정이 그 서버와 대화) · `--type` 의 토막 앞머리
  `+`(쉬지 않음) `@2:`(둘째 탭) `~`(한 글자씩) · `--area <너비>x<높이>`(작은 창을 같은 틀로). 파일 하나짜리 .NET 앱은 `dotnet run --file`·`dotnet build <파일>` 로
  돌린다(저장소 폴더에서 `dotnet run <파일>` 이라고 하면 앱 프로젝트가 돈다). 바탕은 `--demo`(`Services/DemoData.cs`: 임시 폴더에 예시 계정 다섯 개 — 구독 셋 + API 키 둘 — 와 꾸민 사용량.
  실제 계정·이메일이 들어가지 않고 서버에 묻지 않는다). `--page main|tray|settings|apikey --demo --lang en-US` 결과를
  `docs/images/` 의 main-window(+-light)·tray-menu·settings·api-key-account·usage-history(`--page usage`)·mini-window(`--page pill --expand`,
  작업 표시줄이 안 나오게 자른다).png 로 쓴다. chat-window.png 는 예시 계정의 탭 셋(`--tabs 3 --split grid`)에서 진짜 claude 를 로컬 가짜 응답
  서버에 붙여 찍는다 — 폴더에 사용자 이름이 보이지 않게 `subst` 드라이브를 작업 폴더로 쓴다. explorer-context-menu.png 만 탐색기 실제 화면이라 손으로 찍는다. social-preview.png(1280×640)은 README 가 아니라 저장소 설정의 Social preview 에 올리는 그림이다.
- **끝까지 가는 시험은 `--sandbox <폴더>`**: 사용자 홈과 앱 데이터를 그 폴더(`home\`·`data\`)로 돌리고 평소처럼 트레이에 뜬다.
  레지스트리(자동 실행·탐색기 메뉴)·업데이트 확인·세션 유지는 하지 않고, 쓰고 있는 앱과 단일 인스턴스·탐색기 넘겨받기 통로도 따로 쓴다.
  `--sandbox S --launch <id> --dir <폴더>` 로 탭을 열 수 있다(탐색기 메뉴와 같은 길). 호스트·다시 붙기·배치 복원을 이렇게 확인했다:
  게시본을 띄워 탭을 열고 → 앱을 `taskkill /F` → 호스트가 살아 있는지 → `--updated` 로 다시 띄워 창을 찍는다. 시험 계정은 가짜 API 키
  계정(위 "앱 안 탭 함정")을 쓰고 `"AutoUpdateCli": false` 로 둔다 — 안 그러면 **진짜 claude 설치를 업데이트하려 든다**.
  창이 뜰 때 포커스를 가져가므로 사용자가 타자 중이면 글자가 시험 창으로 들어간다(실제로 그랬다) — 띄우는 횟수를 줄일 것.
  `--screenshot` 의 창은 포커스를 가져가지 않게 띄운다(행 메뉴만 예외). 입력기처럼 진짜 키 입력이 필요한 시험은 창을 앞으로 올려
  SendInput 으로 치는 수밖에 없다 — 사용자가 키보드를 쉴 때(GetLastInputInfo)만 돌리고, 끝나면 앞에 있던 창으로 되돌릴 것.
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
- **이 PC 의 GitHub 권한**: git 은 GitHub CLI(`C:\Program Files\GitHub CLI\gh.exe` — PATH 에는 없다)의 로그인을 쓴다. 워크플로 파일(`.github/workflows/*`)을
  고쳐 푸시하려면 그 로그인에 `workflow` 권한이 있어야 한다(없으면 "refusing to allow an OAuth App to create or update workflow"로 거절된다 —
  2026-12-25 에 `gh auth refresh -h github.com -s workflow` 로 더했다. 사용자가 브라우저에서 승인해야 한다).
- 커밋 작성자는 이 repo 의 로컬 git config 에 설정된 값을 그대로 쓴다(바꾸거나 문서에 적지 말 것).
- 외부 프로젝트명/브랜드는 코드·주석·식별자·경로 어디에도 넣지 말 것(사용자 요청).
- 작업 방식: 모호하면 먼저 묻고, 큰 변경은 작은 마일스톤으로 나눠 진행(사용자 선호).
- **시험(2026-12-18~)**: `tests/Claude-Account-Switcher.Tests`(xUnit) — 가짜 홈·데이터 폴더(`AppPaths.HomeOverride/DataOverride`)에서
  캡처·전환·토큰 되돌려 저장·남의 로그인 보호·profiles.json 복구·API 키 얹기/걷기·자격증명 읽기·플랜 이름.
  `TerminalTests`: 출력 훑기(제목·상태 글리프·모드·OSC 8 링크·OSC 7501, 조각 경계) · 주소 찾기 · claude 상태 JSON · **가상 콘솔로 cmd 를
  실제로 돌려** 출력·입력·종료 코드 확인 · 상태줄 스크립트를 PowerShell 로 실제로 돌려 상태 다리(파일에 그대로, 탭에서는 무출력) 확인.
  `TerminalLayoutTests`: 배치(나누기·옮기기·접기·떼기·배치 저장과 복원) — 화면 없이 모델만. `TerminalHostTests`: **호스트 exe 를 실제로 띄워**
  떨어졌다 다시 붙기(지난 화면 되살리기)·종료 코드·탭 닫기(시험 프로젝트가 TerminalHost 를 먼저 빌드해 `terminal-host\` 로 복사한다).
  `ClaudeCliCompatTests` 는 `CAS_CLAUDE_EXE`(claude.exe 경로)가 있을 때만, 앱이 바꾼 파일을 **진짜** `claude auth status --json` 이
  같은 계정으로 읽는지 본다(네트워크 안 씀) — Claude Code 가 로그인 파일 자리·필드를 바꾸면 여기서 깨진다. build.yml 도 `dotnet test` 를 돈다(호환 시험은 건너뜀).
  **개발 PC 에서는 Windows Sandbox 로**(0.18.0 부터): 개발 PC 에서 그대로 돌리면 쓰고 있는 설치본을 덮어쓰고 지운다. 만들어 둔 설치 파일을
  `-Installer <경로>` 로 넘기면 Claude Code 올리기·단위 시험·설치 파일 만들기를 건너뛰고 설치·업데이트·화면·제거만 돈다 — 저장소(읽기 전용)와
  결과 폴더를 붙인 `.wsb` 로 Sandbox 를 띄워 그 안에서 돌린다(SDK 가 없어도 된다). 단위·호환 시험은 개발 PC 에서 따로 돈다.
  **릴리스 전 전체 시험**: `ci/vm-test.ps1 -Version X.Y.Z` — 실제 Windows 11 에서 최신 Claude Code 받기 → 단위·호환 시험 → 설치 파일 빌드 →
  최신 릴리스 설치 후 새 설치 파일로 업데이트(버전·locale·등록 정보) → 설치된 exe 로 화면 46장(모든 페이지 x 한/영, 기본·설정 x 14개 언어) → 조용한 제거.
  결과는 `-Out` 폴더의 `result.json`·`screens\`. 하나라도 실패하면 릴리스하지 않는다.
  ssh 로 들어가 돌리면 단위 시험은 예약 작업으로 **로그인해 있는 화면에서 보통 권한으로** 돈다(세션 0 에서는 다이얼로그가 떠도 주인 창이 꺼지지 않고,
  관리자의 백업 권한 때문에 읽기를 막은 폴더도 읽혀 창·권한 시험이 실제와 다르게 나온다).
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
