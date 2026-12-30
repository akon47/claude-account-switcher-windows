; Claude Account Switcher NSIS 설치 스크립트 (현재 사용자 설치, 관리자 불필요)
; build-installer.ps1 이 -DPRODUCT_VERSION / -DPUBLISH_DIR / -DOUT_DIR 을 넘겨준다.

!ifndef PRODUCT_VERSION
  !define PRODUCT_VERSION "0.1.0.0"
!endif
!ifndef SETUP_VERSION
  !define SETUP_VERSION "${PRODUCT_VERSION}"   ; 파일명용(예: 0.2.0). build-installer.ps1 이 3자리로 전달.
!endif
!ifndef PUBLISH_DIR
  !define PUBLISH_DIR "..\publish\win-x64"
!endif

!define PRODUCT_NAME "Claude Account Switcher"
!define PRODUCT_PUBLISHER "Kim, Hwan"
!define PRODUCT_WEB_SITE "https://github.com/akon47/claude-account-switcher-windows"
!define APP_EXE "Claude-Account-Switcher.exe"
; Windows 11 새 우클릭 메뉴용 스파스 패키지(설치 폴더 shell\). 이름은 Services\ExplorerMenuContract.cs 의 PackageName,
; DLL 은 Installer\Package\AppxManifest.xml 의 com:Class Path 와 같아야 한다.
!define SHELL_DLL "Claude-Account-Switcher.ShellExtension.dll"
!define PACKAGE_NAME "akon47.ClaudeAccountSwitcher"
!define PRODUCT_UNINST_KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\${PRODUCT_NAME}"

!include "MUI2.nsh"
!include "FileFunc.nsh"
!include "LogicLib.nsh"

; 앱이 단일 인스턴스로 잡는 뮤텍스(Services\SingleInstance.cs 의 MutexName). 업데이트 때 앱이 스스로 끝날 때까지 기다린다.
!define APP_MUTEX "Local\ClaudeAccountSwitcher.SingleInstance"

RequestExecutionLevel user
Unicode true
SetCompressor /SOLID lzma

; ---- MUI ----
!define MUI_ABORTWARNING
!define MUI_ICON "..\Resources\app.ico"
!define MUI_UNICON "..\Resources\app.ico"
!define MUI_WELCOMEFINISHPAGE_BITMAP "welcome.bmp"
!define MUI_WELCOMEFINISHPAGE_BITMAP_NOSTRETCH
!define MUI_UNWELCOMEFINISHPAGE_BITMAP "welcome.bmp"

; 업데이트 모드(/UPDATE — 앱의 자동 업데이트가 붙인다)에서는 시작·마침 페이지를 건너뛰고 진행 막대만 보여 준 뒤
; 스스로 닫고 앱을 다시 띄운다(사용자가 [다음]을 누를 일이 없다). 그냥 실행하면 예전처럼 안내 페이지가 나온다.
!define MUI_WELCOMEPAGE_TITLE "$(WelcomeTitle)"
!define MUI_WELCOMEPAGE_TEXT "$(WelcomeText)"
!define MUI_PAGE_CUSTOMFUNCTION_PRE SkipPageInUpdateMode
!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_INSTFILES
!define MUI_FINISHPAGE_RUN "$INSTDIR\${APP_EXE}"
!define MUI_FINISHPAGE_RUN_TEXT "$(RunAppText)"
!define MUI_PAGE_CUSTOMFUNCTION_PRE SkipPageInUpdateMode
!insertmacro MUI_PAGE_FINISH

!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES

; 언어: 영어를 먼저 넣어 기본(폴백)으로 두고, 한국어를 추가한다.
; NSIS 가 시스템 UI 언어를 자동 감지 → 한국어 윈도우에서만 한국어, 그 외엔 영어로 표시.
!insertmacro MUI_LANGUAGE "English"
!insertmacro MUI_LANGUAGE "Korean"

LangString WelcomeTitle ${LANG_ENGLISH} "Claude Account Switcher Setup"
LangString WelcomeTitle ${LANG_KOREAN}  "Claude Account Switcher 설치"
LangString WelcomeText  ${LANG_ENGLISH} "A system-tray app to switch and run multiple Claude Code accounts.$\r$\n$\r$\nClick Next to continue."
LangString WelcomeText  ${LANG_KOREAN}  "여러 Claude Code 계정을 전환·실행하는 시스템 트레이 앱입니다.$\r$\n$\r$\n계속하려면 '다음'을 누르세요."
LangString RunAppText   ${LANG_ENGLISH} "Run Claude Account Switcher"
LangString RunAppText   ${LANG_KOREAN}  "Claude Account Switcher 실행"

Name "${PRODUCT_NAME}"
; 파일명의 -x64 는 winget 자동 제출용: NSIS 스텁이 x86 PE 라 komac 이 아키텍처를 x86 으로
; 오검지하는데, URL(파일명)에 x64 가 있으면 그 값을 우선한다. 빼면 winget-pkgs 검증에서
; 기존 x64 매니페스트와 불일치("Missing x64 installer")로 거부된다.
!ifdef OUT_DIR
  OutFile "${OUT_DIR}\Claude-Account-Switcher-Setup_v${SETUP_VERSION}-x64.exe"
!else
  OutFile "Claude-Account-Switcher-Setup_v${SETUP_VERSION}-x64.exe"
!endif
InstallDir "$LOCALAPPDATA\Programs\${PRODUCT_NAME}"
InstallDirRegKey HKCU "${PRODUCT_UNINST_KEY}" "InstallLocation"
ShowInstDetails show
ShowUnInstDetails show
BrandingText "${PRODUCT_NAME} ${PRODUCT_VERSION}"

VIProductVersion "${PRODUCT_VERSION}"
VIAddVersionKey "ProductName" "${PRODUCT_NAME}"
VIAddVersionKey "ProductVersion" "${PRODUCT_VERSION}"
VIAddVersionKey "FileVersion" "${PRODUCT_VERSION}"
VIAddVersionKey "CompanyName" "${PRODUCT_PUBLISHER}"
VIAddVersionKey "LegalCopyright" "(c) ${PRODUCT_PUBLISHER}"
VIAddVersionKey "FileDescription" "${PRODUCT_NAME} Setup"

Var NeedUninstall
Var OldUninst
Var UpdateMode
Var ShowAfterUpdate

; 앱만 끝낸다. /T(프로세스 트리)를 붙이면 앱이 띄운 새 창(PowerShell·cmd → claude)까지 모두 죽어서, 업데이트할 때마다
; 사용자가 열어 둔 claude 대화가 한꺼번에 꺼졌다(0.15.0 까지의 실제 증상). 새 창은 앱이 끝나도 그대로 살아 있다.
Function CloseRunningApp
  nsExec::Exec '"$SYSDIR\taskkill.exe" /F /IM ${APP_EXE}'
  Pop $0
  Sleep 400
FunctionEnd

; 업데이트 모드: 앱이 인스톨러를 띄우고 스스로 끝내는 중이다 — 단일 인스턴스 뮤텍스가 풀릴 때까지(최대 약 10초) 기다려
; 저장을 마치게 하고, 그래도 남아 있으면 그때 강제로 끝낸다.
Function WaitForAppExit
  StrCpy $R0 0
  wait_loop:
    System::Call 'kernel32::OpenMutexW(i 0x00100000, i 0, w "${APP_MUTEX}") p .r0'
    IntPtrCmp $0 0 wait_done
    System::Call 'kernel32::CloseHandle(p r0)'
    Sleep 250
    IntOp $R0 $R0 + 1
    IntCmp $R0 40 wait_done wait_loop wait_done
  wait_done:
  Call CloseRunningApp
FunctionEnd

Function SkipPageInUpdateMode
  ${If} $UpdateMode == "1"
    Abort
  ${EndIf}
FunctionEnd

; 업데이트를 마치면 앱을 다시 띄운다(--updated: "업데이트했어요" 알림, --show: 업데이트 전에 관리 창이 열려 있었다).
Function .onInstSuccess
  ${If} $UpdateMode == "1"
    ${If} $ShowAfterUpdate == "1"
      Exec '"$INSTDIR\${APP_EXE}" --updated --show'
    ${Else}
      Exec '"$INSTDIR\${APP_EXE}" --updated'
    ${EndIf}
  ${EndIf}
FunctionEnd

; 설치 폴더를 직접 준 경우(/D=<폴더> — winget 의 --location 도 이렇게 넘긴다) 그 폴더가 이미 다른 것이 든 폴더일 수 있다.
; 제거 프로그램은 설치 폴더를 통째로 지우고(RMDir /r), 덮어 설치할 때는 옛 제거 프로그램이 새 설치 폴더를 먼저 비운다 —
; 그대로 두면 "문서" 같은 폴더를 골랐을 때 그 안의 파일이 모두 사라진다. 우리 것으로 볼 수 없는 폴더(앱 exe 가 없고, 폴더 이름이
; 앱 이름도 아니고, 비어 있지도 않다)면 그 안에 앱 이름의 폴더를 만들어 거기에 설치한다(대부분의 설치 프로그램이 하는 방식).
; 이름으로도 보는 까닭: 업데이트가 중간에 끊기면 기본 설치 폴더에 앱 exe 없이 찌꺼기만 남는다 — 그때 다시 설치해도 같은 자리여야 한다.
Function GuardInstallDir
  IfFileExists "$INSTDIR\${APP_EXE}" guardDone
  ${GetFileName} "$INSTDIR" $R1
  StrCmp $R1 "${PRODUCT_NAME}" guardDone
  IfFileExists "$INSTDIR\*.*" 0 guardDone
  ClearErrors
  FindFirst $R0 $R1 "$INSTDIR\*.*"
  guardLoop:
    StrCmp $R1 "" guardEmpty
    StrCmp $R1 "." guardNext
    StrCmp $R1 ".." guardNext
    FindClose $R0
    StrCpy $INSTDIR "$INSTDIR\${PRODUCT_NAME}"
    Goto guardDone
  guardNext:
    FindNext $R0 $R1
    Goto guardLoop
  guardEmpty:
    FindClose $R0
  guardDone:
FunctionEnd

Function .onInit
  Call GuardInstallDir
  ${GetParameters} $R9
  ClearErrors
  ${GetOptions} $R9 "/UPDATE" $R8
  ${IfNot} ${Errors}
    StrCpy $UpdateMode "1"
  ${EndIf}
  ClearErrors
  ${GetOptions} $R9 "/SHOW" $R8
  ${IfNot} ${Errors}
    StrCpy $ShowAfterUpdate "1"
  ${EndIf}

  ${If} $UpdateMode == "1"
    Call WaitForAppExit
  ${Else}
    Call CloseRunningApp
  ${EndIf}
  ReadRegStr $OldUninst HKCU "${PRODUCT_UNINST_KEY}" "UninstallString"
  StrCmp $OldUninst "" noOld
  StrCpy $NeedUninstall "1"
  noOld:
FunctionEnd

Section "Install"
  ; 업데이트 모드: 진행 막대만 보이고(세부 목록 숨김) 끝나면 창이 저절로 닫힌다.
  ${If} $UpdateMode == "1"
    SetAutoClose true
    SetDetailsView hide
  ${EndIf}

  ; 기존 설치가 있으면 먼저 조용히 제거
  StrCmp $NeedUninstall "1" 0 skipUninst
    ; 업데이트 중임을 표시 → 언인스톨러가 사용자 HKCU 설정(자동실행/탐색기메뉴)을 보존한다.
    ; (이 마커 인식은 이 버전 이후의 언인스톨러부터 동작 — 이전 버전에서 올라올 땐 1회 초기화됨)
    WriteRegStr HKCU "${PRODUCT_UNINST_KEY}" "Updating" "1"
    ExecWait '"$OldUninst" /S _?=$INSTDIR'
    Call CloseRunningApp
  skipUninst:

  ; 새 우클릭 메뉴의 셸 확장 DLL 은 메뉴를 연 직후 몇 초간 COM 서로게이트(dllhost)가 잡고 있을 수 있다.
  ; 잠긴 파일은 덮어쓸 수 없지만 이름은 바꿀 수 있으므로, 못 지우면 옆으로 치워 두고 새 파일을 쓴다
  ; (치워 둔 파일은 다음 설치/제거 때 지워진다).
  Delete "$INSTDIR\shell\*.old"
  Delete "$INSTDIR\shell\${SHELL_DLL}"
  IfFileExists "$INSTDIR\shell\${SHELL_DLL}" 0 +2
    Rename "$INSTDIR\shell\${SHELL_DLL}" "$INSTDIR\shell\${SHELL_DLL}.old"

  SetOutPath "$INSTDIR"
  SetOverwrite on
  File /r "${PUBLISH_DIR}\*.*"

  CreateDirectory "$SMPROGRAMS\${PRODUCT_NAME}"
  CreateShortCut "$SMPROGRAMS\${PRODUCT_NAME}\${PRODUCT_NAME}.lnk" "$INSTDIR\${APP_EXE}"
  CreateShortCut "$DESKTOP\${PRODUCT_NAME}.lnk" "$INSTDIR\${APP_EXE}"

  WriteUninstaller "$INSTDIR\uninst.exe"
  WriteRegStr HKCU "${PRODUCT_UNINST_KEY}" "DisplayName" "${PRODUCT_NAME}"
  WriteRegStr HKCU "${PRODUCT_UNINST_KEY}" "DisplayVersion" "${PRODUCT_VERSION}"
  WriteRegStr HKCU "${PRODUCT_UNINST_KEY}" "Publisher" "${PRODUCT_PUBLISHER}"
  WriteRegStr HKCU "${PRODUCT_UNINST_KEY}" "DisplayIcon" "$INSTDIR\${APP_EXE}"
  WriteRegStr HKCU "${PRODUCT_UNINST_KEY}" "UninstallString" "$INSTDIR\uninst.exe"
  WriteRegStr HKCU "${PRODUCT_UNINST_KEY}" "QuietUninstallString" '"$INSTDIR\uninst.exe" /S'
  WriteRegStr HKCU "${PRODUCT_UNINST_KEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${PRODUCT_UNINST_KEY}" "URLInfoAbout" "${PRODUCT_WEB_SITE}"
  WriteRegDWORD HKCU "${PRODUCT_UNINST_KEY}" "NoModify" 1
  WriteRegDWORD HKCU "${PRODUCT_UNINST_KEY}" "NoRepair" 1

  ; 업데이트 표시 마커 정리(구버전 언인스톨러가 키째 지우지만, 중단 등 예외에 대비해 명시적으로 제거).
  ; → 이후 '진짜 제거'가 마커를 잘못 보고 설정 정리를 건너뛰는 일이 없게 한다.
  DeleteRegValue HKCU "${PRODUCT_UNINST_KEY}" "Updating"
SectionEnd

Function un.onInit
  ; 앱만 끝낸다(/T 금지 — 앱이 띄운 claude 창까지 죽는다. 위 CloseRunningApp 참고).
  nsExec::Exec '"$SYSDIR\taskkill.exe" /F /IM ${APP_EXE}'
  Pop $0
  Sleep 400
FunctionEnd

Section Uninstall
  ; 업데이트로 인한 자동 언인스톨이면(설치 프로그램이 "Updating" 마커를 남김) 사용자 HKCU 설정을 보존한다.
  ; 진짜 제거(마커 없음)일 때만 자동실행/탐색기메뉴 등록을 지운다.
  ReadRegStr $0 HKCU "${PRODUCT_UNINST_KEY}" "Updating"
  StrCmp $0 "1" skipUserSettings
    ; 앱이 등록한 HKCU 항목 정리 (자동 실행 / 탐색기 우클릭 메뉴)
    ; 주의: 아래 키/값 문자열은 Services\AutoStart.cs(RunKey/ValueName)와 Services\ExplorerMenu.cs
    ;       (Verb/SubKeyName)에 정의된 것과 동일해야 한다. 코드에서 이름을 바꾸면 여기도 함께 고칠 것.
    DeleteRegValue HKCU "Software\Microsoft\Windows\CurrentVersion\Run" "Claude-Account-Switcher"
    DeleteRegKey HKCU "Software\Classes\Directory\shell\ClaudeAccountSwitcher"
    DeleteRegKey HKCU "Software\Classes\Directory\Background\shell\ClaudeAccountSwitcher"
    DeleteRegKey HKCU "Software\Classes\ClaudeAccountSwitcher.Sub"

    ; 터미널 호스트(앱 안 탭의 대화를 쥐고 앱 밖에서 도는 프로세스)를 끝내고, 앱이 설치 폴더 밖에 복사해 둔 실행 파일을 치운다.
    ; 업데이트 때는 건드리지 않는다 — 대화가 업데이트를 넘어 이어져야 한다(그래서 이 블록은 "진짜 제거"에만 있다).
    ; 이름은 Services\Terminal\HostProtocol.cs(HostFileName), 폴더는 Services\AppPaths.cs(TerminalHostDir)와 같아야 한다.
    nsExec::Exec '"$SYSDIR\taskkill.exe" /F /IM Claude-Account-Switcher.TerminalHost.exe'
    Pop $0
    Sleep 300
    RMDir /r "$LOCALAPPDATA\ClaudeAccountSwitcher\terminal-host"
    ; 미리 받아 둔 새 버전(Services\AppPaths.cs 의 StagedUpdateDir).
    RMDir /r "$LOCALAPPDATA\ClaudeAccountSwitcher\update"

    ; Windows 11 새 우클릭 메뉴용 패키지 등록 해제(등록돼 있지 않으면 아무 일도 없다). 업데이트 때는 등록을 유지한다 —
    ; 패키지는 같은 설치 폴더를 가리키고, 새 버전 앱이 시작하면서 버전을 맞춰 다시 등록한다.
    nsExec::Exec '"$SYSDIR\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -NonInteractive -ExecutionPolicy Bypass -Command "Get-AppxPackage -Name ${PACKAGE_NAME} | Remove-AppxPackage"'
    Pop $0

    ; 패키지 서명 인증서를 신뢰 저장소(LocalMachine\TrustedPeople)에 넣어 둔 PC 라면 함께 지운다. 관리자 권한이 필요해
    ; UAC 창이 한 번 뜬다(거절하면 인증서만 남는다). 조용한 제거(/S)에서는 창을 띄우지 않고 남겨 둔다.
    !ifdef CERT_THUMBPRINT
      IfSilent skipCertificate
      SetRegView 64
      ClearErrors
      EnumRegValue $0 HKLM "SOFTWARE\Microsoft\SystemCertificates\TrustedPeople\Certificates\${CERT_THUMBPRINT}" 0
      SetRegView lastused
      IfErrors skipCertificate
        ExecShell "runas" "$SYSDIR\certutil.exe" "-delstore TrustedPeople ${CERT_THUMBPRINT}" SW_HIDE
      skipCertificate:
    !endif
  skipUserSettings:

  Delete "$SMPROGRAMS\${PRODUCT_NAME}\${PRODUCT_NAME}.lnk"
  RMDir "$SMPROGRAMS\${PRODUCT_NAME}"
  Delete "$DESKTOP\${PRODUCT_NAME}.lnk"

  RMDir /r "$INSTDIR"
  DeleteRegKey HKCU "${PRODUCT_UNINST_KEY}"
  ; 참고: 사용자 데이터(%APPDATA%\ClaudeAccountSwitcher)와 계정 자격증명은 보존한다.
SectionEnd
