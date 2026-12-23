# Claude Account Switcher

> 여러 **Claude Code(CLI)** 계정을 Windows에서 전환·동시 실행 — 시스템 트레이에서.

*[English README](README.md)*

[![Release](https://img.shields.io/github/v/release/akon47/claude-account-switcher-windows?logo=github)](https://github.com/akon47/claude-account-switcher-windows/releases/latest)
[![winget](https://img.shields.io/winget/v/akon47.ClaudeAccountSwitcher?label=winget)](https://github.com/microsoft/winget-pkgs/tree/master/manifests/a/akon47/ClaudeAccountSwitcher)
[![Downloads](https://img.shields.io/github/downloads/akon47/claude-account-switcher-windows/total?color=brightgreen)](https://github.com/akon47/claude-account-switcher-windows/releases)
![.NET](https://img.shields.io/badge/.NET%209-WPF-512BD4)
[![License: MIT](https://img.shields.io/badge/License-MIT-green.svg)](LICENSE)

<p align="center">
  <img src="docs/images/main-window.png" alt="계정 관리 창 — 클릭 한 번으로 Claude Code 계정 전환" width="860">
</p>

**Claude Account Switcher**는 Windows 시스템 트레이에 상주하며 여러 Claude Code(CLI) 로그인
계정을 관리합니다. 각 계정은 격리된 *프로필*로 보관되어, 활성 계정을 클릭 한 번으로 바꾸거나
여러 계정을 동시에 병렬로 사용할 수 있습니다.

## 무엇을 하나요

- **전환 (Switch)** — 저장된 계정을 클릭 한 번으로 활성 계정으로. 평소 쓰는 `claude` 명령이
  바로 그 계정으로 동작합니다.
- **동시 실행 (Concurrent)** — 계정마다 격리된 설정 폴더를 두고, 여러 터미널에서 서로 다른
  계정을 충돌 없이 동시에 사용합니다.

## 어떻게 동작하나요

Claude Code는 로그인 정보를 `~/.claude/.credentials.json`(OAuth 토큰)에, 계정 정보(이메일·플랜
등)를 `~/.claude.json`의 `oauthAccount`에 저장합니다. 이 앱은 이를 프로필별로 보관합니다.

- **전환**: 선택한 프로필의 `.credentials.json`을 `~/.claude/`로 복사하고, `~/.claude.json`의
  `oauthAccount`도 그 계정으로 패치해 `claude /status`가 올바른 계정을 표시하게 합니다.
  (전환 전 현재 자격증명을 백업하고, 떠나는 계정에는 갱신된 토큰을 되돌려 저장)
- **동시 실행**: 새 터미널을 `CLAUDE_CONFIG_DIR=<프로필 폴더>`로 띄웁니다. `~/.claude`를 건드리지
  않으므로 계정 간 충돌이 없습니다.
- **API 키 계정**: 자격증명 파일이 없습니다. 키(와 선택 사항인 연결 주소·모델)를 그 프로필 `settings.json`의
  `env`(`ANTHROPIC_API_KEY` 또는 `ANTHROPIC_AUTH_TOKEN`, `ANTHROPIC_BASE_URL`, `ANTHROPIC_MODEL`)에 적어 두면
  claude가 시작할 때마다 읽습니다. 이 계정으로 전환하면 같은 값을 `~/.claude/settings.json`에 넣고(바꾸기 전 파일은 백업)
  구독 로그인은 그대로 둡니다 — 키가 우선할 뿐이고, 구독 계정으로 돌아가면 그 값만 다시 뺍니다.

프로필 데이터는 `%APPDATA%\ClaudeAccountSwitcher\`에 저장됩니다. (저장소에는 포함되지 않음)

## 기능

- 시스템 트레이 상주, 다크 테마 UI, 커스텀 타이틀바(Windows 11 스냅 레이아웃·둥근 모서리), 모니터별 DPI,
  단일 인스턴스(다시 실행하면 기존 창이 앞으로), 창 위치·크기 기억.
- 이 PC에 로그인된 계정 가져오기, 새 계정 추가(격리 로그인), 전환, 이름 바꾸기(F2), 삭제.
  묻는 창을 줄였습니다: 계정 이름은 로그인한 계정 정보로 자동으로 붙고, 전환·삭제는 확인 없이 바로 하되 토스트의
  **[되돌리기]**로 취소할 수 있습니다(지운 계정 폴더는 30일 동안 보관). 이 PC의 로그인이 목록에 없으면 안내 띠에서 한 번에 추가합니다.
- **Claude Code 자동 설치** — CLI 를 미리 깔아 둘 필요가 없습니다. 이 PC 에 `claude` 가 없으면 계정을 추가하거나
  실행할 때 공식 네이티브 빌드 설치를 제안합니다. 진행률과 함께 내려받아 배포본의 SHA-256 으로 검증한 뒤 설치하고,
  `%USERPROFILE%\.local\bin` 을 PATH 에 넣어 줍니다(Windows 에서 공식 설치기는 이 단계를 사용자에게 맡깁니다).
  관리자 권한은 필요 없습니다. 관리 창의 안내 띠와 설정의 **Claude Code** 카드에서 설치 여부·버전·위치와
  Git for Windows(선택 사항 — 없으면 Claude 가 PowerShell 로 동작) 유무를 확인할 수 있습니다.
- **앱 안의 탭으로 열기(선택)** — **설정 → 새 창 → 앱 안의 탭으로 열기**를 켜면 Claude Code 가 따로 뜨는 터미널 창 대신
  이 앱의 *대화 창*에 탭으로 열립니다(Windows Terminal 과 같은 엔진으로 그립니다). 새로 설치하면 켜져 있고, 쓰던 사용자는 꺼진 채(예전처럼 새 창) 관리 창에서 한 번 안내를 받습니다.
  - **한 창에 여러 대화**: 탭마다 다른 계정을 쓸 수 있고, 창을 좌우·상하로 나눠 여러 대화를 나란히 볼 수 있습니다. 탭을 끌어 순서를
    바꾸거나 다른 칸으로 옮기고, 칸의 가장자리에 놓아 나누고, 창 밖에 놓아 새 창으로 떼어 냅니다(탭 메뉴와 단축키로도 됩니다).
  - **상태 막대**: 창 아래에 계정·플랜·작업 폴더·모델·컨텍스트·남은 한도(5시간·주간)가 Claude 가 알려 주는 값으로 바로바로 보입니다.
    한도를 다 쓰면 그 자리에서 **다른 계정으로 이어하기**를 고를 수 있습니다.
  - **앱이 꺼져도 대화는 계속**: 창을 닫아도, 앱을 종료하거나 업데이트해도 탭의 Claude 는 계속 일합니다. 앱을 다시 켜면 탭과 배치가
    그대로 돌아옵니다. 대화를 끝내려면 탭을 닫으면 됩니다.
  - **알림**: 보고 있지 않은 탭에서 Claude 가 일을 마쳤는지, 권한 확인이나 질문의 답을 기다리는지 가려서 알려 줍니다(탭의 점,
    트레이 메뉴의 "답을 기다려요", 작업 표시줄 깜빡임). 한도를 다 썼을 때도 알려 줍니다. 원하면 Claude 가 일하는 동안 PC 가 잠들지 않게 할 수 있습니다.
  - **파일·그림 넣기**: 파일이나 폴더를 탭에 끌어다 놓으면 경로가 들어가고, 캡처한 그림은 Ctrl+V 로 바로 붙여넣습니다.
  - **탭 정리**: F2 로 탭에 이름을 붙이고, 닫은 탭은 Ctrl+Shift+Z 로 그 대화 그대로 다시 엽니다. 나눈 칸 하나만 크게 보거나(Ctrl+Shift+M)
    칸 크기를 같게 맞출 수 있고, 탭이 많으면 탭 목록에서 고릅니다. 글꼴은 설정에서 바꿉니다.
  - **적어 준 명령 바로 실행**: Claude 가 "PowerShell 에 붙여 넣으세요" 하고 명령을 적어 주면 상태 막대에 **명령 실행** 이 나타납니다.
    고르면 내용을 확인한 뒤 아래 칸의 셸에서 돌아갑니다 — 끌어서 복사하고 붙여 넣을 필요가 없습니다.
  - **권한 확인에 바로 답하기**: 보고 있지 않은 탭이 권한을 물으면 화면 구석의 작은 창에 실행할 내용이 뜨고, 거기서 허용하거나 거절합니다.
  - **worktree 로 새 탭**: 같은 저장소의 별도 작업 폴더에서 열어 두 대화가 서로의 파일을 덮지 않습니다.
- **모든 계정에 같은 설정** — `~/.claude` 의 CLAUDE.md·스킬·에이전트·명령·규칙·MCP 서버를 모든 계정에서 씁니다. 계정에 따로 만들어 둔
  것은 건드리지 않고, 끄면 넣은 것만 걷어 냅니다.
- **폴더별 계정** — 폴더에 계정을 정해 두면 다른 계정으로 열 때 묻습니다. **계정 알아서 고르기**는 그 계정이나 한도가 가장 여유 있는 계정으로 엽니다.
- **한도 알림과 추이** — 한도가 10% 아래로 떨어지면 언제 다시 차는지와 여유 있는 계정을 알려 주고, **사용량 추이**에서 7일·30일 변화를 봅니다.
  - 링크는 클릭으로 열리고, 여러 줄을 붙여넣어도 한 덩어리로 들어가며, 글을 선택하고 누른 Ctrl+C 는 작업을 끊지 않고 복사만 합니다.
    글자 크기는 Ctrl + 휠. 관리자 권한 실행은 새 창으로 열립니다.
- **실행할 때 항상 최신 버전** — 새 창을 열거나 세션을 이어하기 직전에 업데이트 채널을 확인해 새 Claude Code 가 있으면
  `claude update` 를 먼저 돌립니다. 세션이 최신 버전으로 열리므로 잠시 뒤 *"업데이트를 설치했습니다. 다시 시작하면 적용됩니다"*
  안내가 뜨지 않습니다. 기본 켜짐이며 **설정 → Claude Code** 에서 끄거나 직접 확인할 수 있습니다(네이티브 설치만 — npm·winget
  설치는 각 패키지 관리자에 맡깁니다).
- 선택한 폴더에서 프로필을 새 터미널로 실행. 새 계정 로그인을 마치면 목록이 저절로 갱신되고, 토스트에서 바로
  그 계정으로 전환할 수 있습니다.
- **대화 기록 보관 기간** — Claude Code는 기본으로 30일 동안 쓰지 않은 대화를 자동으로 지웁니다(`cleanupPeriodDays`).
  **설정 → 대화 기록 보관**에서 90일 / 180일 / 1년 / 계속 보관을 고르면 모든 계정에 한 번에 적용되고, 지금 보관 중인
  대화 수와 용량도 보여 줍니다. 대화 기록 창은 7일 안에 지워질 대화에 **"N일 후 삭제"**를 표시하고, 앱이 교체 전에 남겨 둔
  사본은 **가져오기 → 백업에서 되살리기**로 다시 열 수 있습니다.
- **지금의 플랜·로그인 만료** — 플랜은 로그인 때 저장된 값이 아니라 서버의 현재 값을 보여 주므로 업그레이드·다운그레이드가
  바로 반영됩니다. Claude 로그인은 써도 늘어나지 않는 만료일이 있어, 10일 안에 끝나면 **"로그인 N일 남음"**으로 알려 주고
  누르면 다시 로그인합니다(원래 이메일이 미리 채워짐).
- **사용량 한눈에** — 계정마다 5시간 세션의 남은 한도와 리셋까지 남은 시간을 표시합니다.
  **주간 한도가 소진**되면 **0%**와 주간 리셋까지 남은 시간을 보여줍니다(주간이 소진되면 5시간 창이
  100%여도 실제로는 쓸 수 없으므로). 5시간 세션 제한이 없는 플랜(인증된 **Ultra**)은 주간 잔량을 대신
  보여주고, 툴팁에 세션·주간·모델별 한도를 함께 담습니다. 플랜 뱃지는 새 이름(Pro / Max / **Ultra**)을 따릅니다.
- **최근 세션 바로 이어하기** — 계정 행의 🕘 버튼(또는 우클릭 메뉴, 트레이 메뉴)에서 그 계정의 최근 대화를
  골라 같은 계정으로 즉시 이어갑니다. 행마다 **[전환] · [새 창 ▾](최근 작업 폴더 8곳에서 바로 열기) · 🕘 · ⋯**가 있고,
  ⋯ / 우클릭 메뉴에는 이름 바꾸기·다시 로그인·자동 시작 설정·이메일 복사·계정 폴더 열기·삭제가 단축키와 함께 모여 있습니다
  (F5 / F2 / Enter / Delete / Ctrl+N / Ctrl+L / Ctrl+H).
- **세션 자동 유지**(계정별 토글) — 계정의 5시간 창이 리셋되는 즉시 창 없이 한마디를 보내 새 창을
  곧바로 시작시킵니다(트레이 앱이 상주 중일 때 동작, 대화 기록은 남기지 않음). 목록의 알약을 눌러 **끄기 / 항상**(24시간 내내 리셋 즉시
  재시작) / **시간표**(24시간 띠로 미리보기) — 원하는 리셋 시각(예: *첫 리셋 11:00*)과 하루 창 개수를 정하면 5시간 전(06:00)에 첫
  창을 시작해 11:00 · 16:00 · 21:00 · 02:00 에 리셋되게 맞추고, 그 뒤엔 다음 날 첫 창까지 쉬어 매일 같은
  시간표를 유지합니다. 목록에서 방식과 다음 창 시작 예정을 바로 볼 수 있습니다.
- **계정 간 세션 이어하기** — 특정 계정의 지난 Claude Code 대화 세션을 훑어보고, *다른* 계정으로
  이어서 진행할 수 있습니다(사본으로 열려 원본은 그대로 보존). 계정을 오가며 이어해도 안전합니다: 대상 계정에
  같은 세션의 오래된 사본이 있으면 더 진행된 쪽으로 자동 교체(기존 사본은 백업)하고, 양쪽이 서로 다르게
  진행됐으면 어느 쪽을 쓸지 물어봅니다. 검색, 더블클릭으로 이어하기, `/rename`으로 붙인 이름 표시, 되감기(/rewind) 기록까지
  함께 옮기며, 최신 Claude Code의 계정 확인도 알아서 처리합니다.
- **계정 상태줄** — 동시 실행 시 claude 하단에 계정 이메일 · 플랜 · 이름 · 실시간 세션% 를 표시.
- **프로필을 유지한 채 다시 로그인** — 플랜·구독이 바뀌었거나 토큰이 만료됐을 때 **다시 로그인**을 누르면
  기존 자격증명을 백업한 뒤 격리된 새 창이 **곧바로 로그인 화면**으로 열립니다. 토큰을 더 이상 갱신할 수 없는
  계정은 목록과 트레이 메뉴에 *활성* 대신 **"다시 로그인 필요"**로 표시됩니다.
- **API 키 계정** — 구독 로그인 말고 **API 키**(+선택으로 연결 주소·모델: 회사 게이트웨이나 호환 서비스)로 쓰는 계정도
  **계정 추가 ▾ → API 키로 추가…** 로 등록합니다. 다른 계정과 똑같이 전환·새 창·대화 이어하기가 되므로 구독과 종량제를
  오가며 쓸 수 있습니다. 키는 그 계정 폴더의 `settings.json`(`env`)에만 두고, claude 의 "이 API 키를 쓸까요?" 질문은
  미리 답해 두며, 구독 전용 칸(남은 한도·자동 시작)은 비워 두지 않고 그 계정에 맞는 말로 보여 줍니다.
- **실행 옵션**: **PowerShell / cmd** 선택, **관리자 권한으로 실행**(켜면 실행할 때마다 UAC 확인 창),
  `--dangerously-skip-permissions` 부여 여부 선택(*다시 묻지 않음*으로 선택값 기억 — **설정**에서 언제든 재설정).
  탐색기 우클릭 실행에도 적용됩니다.
- 탐색기 우클릭 **"Claude로 실행"** 서브메뉴(계정별, 선택). Windows 11에서는 **설정 → "Windows 11 새 우클릭 메뉴에도 표시"**를
  켜면 *더 많은 옵션 표시*를 거치지 않고 새 메뉴에 바로 나타납니다(최근 Windows 11은 *더 많은 옵션 표시*가 기본으로 꺼져 있어
  이 옵션 없이는 Shift+우클릭을 하거나 Windows 설정에서 그 항목을 켜야 보입니다). 새 메뉴는 서명된 앱 패키지만 받아 주기 때문에, 처음 켤 때 자체 서명 인증서를
  등록하는 관리자 승인(UAC) 창이 한 번 뜹니다. 인증서는 앱을 제거할 때 함께 지울 수 있습니다.
- Windows 시작 시 자동 실행(선택).
- **자동 업데이트** — 시작 시와 6시간마다(끌 수 있음) GitHub Releases를 확인해, 새 버전이 있으면 하던 일을 막지 않고
  관리 창 위쪽 안내 띠(**[업데이트]** / **[이 버전 건너뛰기]**)와 트레이 알림으로 알려 줍니다. 트레이 메뉴·설정에서 직접 확인할 수도 있습니다.
  업데이트는 손댈 것 없이 진행됩니다 — 설치 창은 진행 막대만 보이고([다음]을 누를 필요 없음) 끝나면 앱을 다시 켜고 바뀐 버전을 알려 줍니다.
  업데이트는 **서명을 확인**합니다: 릴리스마다 서명된 설명서가 함께 올라오고, 앱은 자기 안의 공개키로 그 서명을 확인한 뒤 파일의 크기와
  SHA-256 이 맞는 설치 파일만 실행합니다. 서명이 없거나 바뀐 파일은 실행하지 않고 지웁니다.
- **14개 UI 언어** — Windows 표시 언어에 맞춰 자동 선택(English, 한국어, 日本語, 简体中文, 繁體中文,
  Español, Français, Deutsch, Português, Русский, Italiano, Türkçe, Tiếng Việt, Bahasa Indonesia).
  각 언어는 런타임에 탐색되는 `Localization/<culture>.json` 한 파일 — JSON만 추가하면 언어 확장.

## 스크린샷

탐색기에서 폴더를 우클릭 → **Claude로 실행** → 계정 선택. 전환 없이 그 폴더에서 선택한 계정으로
`claude`가 실행되는 새 터미널이 열립니다:

![탐색기 우클릭 "Claude로 실행" 서브메뉴](docs/images/explorer-context-menu.png)

<p align="center">
  <img src="docs/images/tray-menu.png" alt="시스템 트레이 메뉴 — 빠른 계정 전환" height="340">
  &nbsp;&nbsp;
  <img src="docs/images/settings.png" alt="설정 창" height="340">
  &nbsp;&nbsp;
  <img src="docs/images/api-key-account.png" alt="API 키로 쓰는 계정 추가" height="340">
</p>

<p align="center"><sub>트레이 메뉴(기본 계정 · 새 창 · 최근 대화) · 설정 · API 키 계정 추가</sub></p>

## 설치

### winget

```powershell
winget install akon47.ClaudeAccountSwitcher
```

### 인스톨러

[Releases](https://github.com/akon47/claude-account-switcher-windows/releases)에서
`Claude-Account-Switcher-Setup_vX.Y.Z-x64.exe`를 받아 실행하세요. 자기완결·현재 사용자 설치
(`%LOCALAPPDATA%\Programs`, 관리자 불필요, ~45MB).

## 소스 빌드

**.NET 10 SDK** 필요. 인스톨러 빌드에는 NSIS(`makensis`)가 추가로 필요합니다.

```powershell
dotnet build Claude-Account-Switcher.csproj -c Debug     # 빌드
dotnet run --project Claude-Account-Switcher.csproj      # 실행(트레이)
powershell Installer\build-installer.ps1                 # 인스톨러 빌드 -> dist\Claude-Account-Switcher-Setup_vX.Y.Z-x64.exe
```

## 릴리스 (메인테이너)

릴리스는 GitHub Actions로 자동화돼 있습니다:

- **`build`** — `main` 푸시/PR마다 컴파일 검증.
- **`bump-version`**(수동) — csproj `<Version>`을 올리고 커밋 + `vX.Y.Z` 태그 푸시.
- **`release`** — `vX.Y.Z` 태그가 올라오면 자기완결 인스톨러를 빌드해 GitHub Release로 게시.
- **`winget`** — 릴리스 공개 시 `microsoft/winget-pkgs`로 업데이트 PR 자동 생성
  (저장소 변수 `PUBLISH_WINGET=true` + 시크릿 `WINGET_TOKEN` 필요. [`winget/README.md`](winget/README.md) 참고).

릴리스하려면: **bump-version**을 새 버전으로 실행(또는 직접 `vX.Y.Z` 태그 푸시).

## 기술 스택

- .NET 10 / WPF (Windows 전용), MVVM(`Microsoft.Extensions.DependencyInjection` +
  `CommunityToolkit.Mvvm`).
- 자체 디자인 다크 테마; 시스템 트레이는 `H.NotifyIcon.Wpf`.

## 보안 참고

Claude Code 자체가 Windows에서 `.credentials.json`을 평문으로 저장합니다. 이 앱도 동일한 수준으로
계정별 자격증명을 사용자 프로필 폴더(`%APPDATA%`)에 보관합니다. 추가한 API 키도 같은 방식으로 그 계정의
`settings.json`에 둡니다. 향후 DPAPI 기반 암호화 저장을 검토합니다.

## 면책 고지

이 프로젝트는 **비공식·독립 도구**이며 **Anthropic과 제휴·후원·보증 관계가 없습니다**.
"Claude", "Claude Code"는 각 권리자의 상표입니다.

이 앱은 **사용자가 정당하게 보유한 계정**을 본인 PC에서 로컬 자격증명 파일 복사와 환경변수 설정으로
관리할 뿐, 인증이나 기술적 보호조치를 우회하지 않습니다. 추가하는 각 계정을 해당 서비스의 이용약관·
사용정책(계정 공유 제한, 사용량/레이트 리밋 우회 금지 등)에 맞게 사용할 책임은 사용자에게 있습니다.
사용에 따른 책임은 사용자에게 있으며, 본 소프트웨어는 어떠한 보증도 없이 "있는 그대로" 제공됩니다
([MIT](LICENSE) 참고).

## 라이선스

[MIT](LICENSE)
