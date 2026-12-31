<#
  릴리스 전 전체 시험 — 실제 Windows 11 에서(릴리스 전 시험용 VM. 개발 PC 에서 돌려도 된다).
  GitHub Actions 는 컴파일만 확인한다. 여기서는 설치·업데이트·제거, 진짜 Claude Code 와의 호환, 모든 화면·언어를 확인한다.

    powershell -ExecutionPolicy Bypass -File ci\vm-test.ps1 -Version 0.18.0 [-Out C:\ci\out] [-SkipUpgrade] [-Installer <Setup.exe>] [-Previous <Setup.exe>]

  -Installer: 이미 만들어 둔 설치 파일로 4~6단계만 돈다(1~3단계는 건너뛴다). SDK·Claude Code 가 없는 깨끗한 Windows
  (Windows Sandbox 등)에서 설치·업데이트·화면·제거를 확인할 때 쓴다 — 개발 PC 의 설치본을 건드리지 않는다.
  -Previous: 이전 릴리스의 설치 파일을 내려받는 대신 이 파일을 쓴다(Sandbox 는 켜진 직후 네트워크가 아직 안 될 수 있다).

  단계(하나라도 실패하면 종료 코드 1):
    1. claude      Claude Code 를 최신으로 올리고 버전을 남긴다(CAS_CLAUDE_EXE 로 2단계에 넘긴다)
    2. unit        dotnet test — 전환·API 키·자격증명 읽기 + 진짜 claude 가 앱이 바꾼 파일을 읽는지(ClaudeCliCompatTests)
    3. installer   build-installer.ps1 -Version 으로 서명 없는 설치 파일을 만든다
    4. upgrade     GitHub 최신 릴리스를 조용히 설치 → 새 설치 파일로 덮어 설치 → 버전·locale·등록 정보 확인
    5. screens     설치된 exe 로 모든 화면(--page) x 한국어·영어, 기본 화면 x 14개 언어를 PNG 로(예시 계정, 임시 홈)
                   + 대화 창(앱 안 탭)에 cmd 를 띄워 터미널이 그린 글자까지 확인
    6. uninstall   조용히 제거 → 파일·등록 정보가 남지 않았는지
    7. custom folder  다른 파일이 든 폴더를 설치 폴더로 주면(/D=) 그 안에 앱 폴더를 만들고, 제거해도 원래 파일이 남는지

  결과: <Out>\result.json (단계별 ok·초·메모), <Out>\screens\*.png, <Out>\*.log
  이 스크립트는 사용자의 실제 ~/.claude 를 건드리지 않는다(시험은 임시 폴더, 설치·제거는 이 PC 의 현재 사용자에).
#>
param(
  [Parameter(Mandatory)][string]$Version,
  [string]$Out = (Join-Path $env:TEMP 'cas-vm-test'),
  [switch]$SkipUpgrade,
  [string]$Installer,
  [string]$Previous
)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
$env:DOTNET_CLI_UI_LANGUAGE = 'en'
$env:DOTNET_NOLOGO = '1'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:Path = [Environment]::GetEnvironmentVariable('Path', 'Machine') + ';' + [Environment]::GetEnvironmentVariable('Path', 'User')

$root = Split-Path -Parent $PSScriptRoot
$Version = $Version.TrimStart('v', 'V')
if (Test-Path $Out) { Remove-Item -Recurse -Force $Out }
New-Item -ItemType Directory -Force $Out, "$Out\screens" | Out-Null

$results = [ordered]@{ version = $Version; started = (Get-Date).ToString('o'); steps = [ordered]@{} }
$failed = $false

function Step([string]$name, [scriptblock]$body) {
  $sw = [Diagnostics.Stopwatch]::StartNew()
  $note = ''
  $ok = $true
  # Windows PowerShell 5.1 turns any stderr line of a native command (dotnet's first-run banner, git progress) into an
  # error record; with 'Stop' that ends the step although the command succeeded. Steps judge native commands by
  # $LASTEXITCODE instead.
  $ErrorActionPreference = 'Continue'
  try { $note = & $body | Out-String } catch { $ok = $false; $note = $_.Exception.Message + "`n" + $_.ScriptStackTrace }
  $script:results.steps[$name] = [ordered]@{ ok = $ok; seconds = [int]$sw.Elapsed.TotalSeconds; note = $note.Trim() }
  if (-not $ok) { $script:failed = $true }
  Write-Host ("[{0}] {1} ({2}s)" -f ($(if ($ok) { 'PASS' } else { 'FAIL' }), $name, [int]$sw.Elapsed.TotalSeconds))
  if (-not $ok) { Write-Host $note }
}

$instDir = Join-Path $env:LOCALAPPDATA 'Programs\Claude Account Switcher'
$instExe = Join-Path $instDir 'Claude-Account-Switcher.exe'
$uninstKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\Claude Account Switcher'
$localeCount = (Get-ChildItem "$root\Localization\*.json").Count

function Stop-App { Get-Process Claude-Account-Switcher -ErrorAction SilentlyContinue | Stop-Process -Force; Start-Sleep 1 }
# Start-Process -Wait 는 자식 프로세스까지 기다린다 — 설치가 띄운 앱 때문에 끝나지 않으므로 그 프로세스만 기다린다.
function Wait-Exit([string]$exe, [string[]]$argv, [int]$seconds = 300) {
  $p = Start-Process $exe -ArgumentList $argv -PassThru
  $null = $p.Handle  # keeps ExitCode readable after exit
  if (-not $p.WaitForExit($seconds * 1000)) { $p | Stop-Process -Force; throw "$([IO.Path]::GetFileName($exe)) did not finish in ${seconds}s" }
  $p
}
function Run-Setup([string]$exe, [string[]]$extra = @()) {
  $p = Wait-Exit $exe (@('/S') + $extra)
  if ($p.ExitCode -ne 0) { throw "$([IO.Path]::GetFileName($exe)) exit $($p.ExitCode)" }
  Start-Sleep 2
  Stop-App  # 설치가 끝나면 앱을 띄울 수 있다 — 다음 단계와 겹치지 않게 끈다
}

# 명령 하나를 로그인해 있는 화면에서 보통 권한으로 돌리고(예약 작업) 그 종료 코드를 돌려준다.
function Invoke-OnDesktop([string]$command, [int]$minutes = 20) {
  for ($i = 0; $i -lt 30 -and -not (Get-Process explorer -ErrorAction SilentlyContinue); $i++) { Start-Sleep 5 }
  if (-not (Get-Process explorer -ErrorAction SilentlyContinue)) { throw 'nobody is logged on to the desktop' }
  $script = "$Out\on-desktop.ps1"; $exit = "$Out\on-desktop.exit"
  Remove-Item $exit -ErrorAction SilentlyContinue
  # 예약 작업은 이 창의 환경 변수를 물려받지 않는다
  $vars = 'Path', 'CAS_CLAUDE_EXE', 'DOTNET_CLI_UI_LANGUAGE', 'DOTNET_NOLOGO', 'DOTNET_CLI_TELEMETRY_OPTOUT' | ForEach-Object {
    "`$env:$_ = '$([Environment]::GetEnvironmentVariable($_).Replace("'", "''"))'" }
  ($vars + "Set-Location '$root'" + $command + "Set-Content '$exit' `$LASTEXITCODE") | Set-Content -Encoding UTF8 $script
  $name = 'cas-vm-test'
  $action = New-ScheduledTaskAction -Execute powershell.exe -Argument "-NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File `"$script`""
  $principal = New-ScheduledTaskPrincipal -UserId $env:USERNAME -LogonType Interactive -RunLevel Limited
  Register-ScheduledTask $name -Action $action -Principal $principal -Settings (New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries) -Force -ErrorAction Stop | Out-Null
  try {
    Start-ScheduledTask $name -ErrorAction Stop
    for ($i = 0; $i -lt $minutes * 30 -and -not (Test-Path $exit); $i++) { Start-Sleep 2 }
    if (-not (Test-Path $exit)) { throw "the desktop run did not finish in $minutes minutes" }
    Start-Sleep 1
    [int](Get-Content $exit)
  }
  finally {
    Stop-ScheduledTask $name -ErrorAction SilentlyContinue
    Unregister-ScheduledTask $name -Confirm:$false
    Remove-Item $script, $exit -ErrorAction SilentlyContinue
  }
}

$setup = $null
if (-not $Installer) {
Step 'claude' {
  $claude = Join-Path $env:USERPROFILE '.local\bin\claude.exe'
  if (-not (Test-Path $claude)) { Invoke-RestMethod https://claude.ai/install.ps1 | Invoke-Expression }
  & $claude update *> "$Out\claude-update.log"
  $v = (& $claude --version).Trim()
  $script:results.claudeVersion = $v
  $env:CAS_CLAUDE_EXE = $claude
  $v
}

Step 'unit' {
  $test = "dotnet test '$root\tests\Claude-Account-Switcher.Tests' --nologo --logger 'console;verbosity=normal' *> '$Out\unit.log'"
  if ((Get-Process -Id $PID).SessionId -ne 0) {
    Invoke-Expression $test
    $code = $LASTEXITCODE
  }
  # ssh 로 들어온 세션(0)에는 화면이 없고 관리자의 백업 권한이 켜져 있다: 다이얼로그가 떠도 그 아래 창이 꺼지지 않고, 읽지 못하게 막은
  # 폴더도 읽힌다. 앱은 그런 곳에서 돌지 않으므로 로그인해 있는 화면에서 보통 권한으로 돌린다.
  else { $code = Invoke-OnDesktop $test }
  $summary = Select-String -Path "$Out\unit.log" -Pattern '^\s*(Total tests|Passed|Failed|Skipped):' | ForEach-Object { $_.Line.Trim() }
  if ($code -ne 0) { throw "dotnet test failed`n$($summary -join "`n")`n$((Select-String -Path "$Out\unit.log" -Pattern '^\s*Failed ' | Select-Object -First 10 | ForEach-Object Line) -join "`n")" }
  $summary -join "`n"
}

Step 'installer' {
  powershell -NoProfile -ExecutionPolicy Bypass -File "$root\Installer\build-installer.ps1" -Version $Version *> "$Out\installer.log"
  if ($LASTEXITCODE -ne 0) { throw 'build-installer.ps1 failed (installer.log)' }
  $script:setup = Get-ChildItem "$root\dist\*Setup_v$Version-x64.exe" | Select-Object -First 1
  if (-not $script:setup) { throw 'no Setup exe in dist' }
  "$($script:setup.Name) $([int]($script:setup.Length / 1MB)) MB"
}
}
else {
  $setup = Get-Item $Installer
  $results.steps['prebuilt'] = [ordered]@{ ok = $true; seconds = 0; note = "$($setup.Name) $([int]($setup.Length / 1MB)) MB (claude/unit/installer skipped)" }
}

Step 'upgrade' {
  if (-not $setup) { throw 'no installer' }
  Stop-App
  $notes = @()
  if (-not $SkipUpgrade) {
    if ($Previous) { $old = $Previous; $tag = [IO.Path]::GetFileName($Previous) }
    else {
      $rel = Invoke-RestMethod https://api.github.com/repos/akon47/claude-account-switcher-windows/releases/latest
      $asset = $rel.assets | Where-Object name -like '*Setup*.exe' | Select-Object -First 1
      $old = Join-Path $Out $asset.name
      Invoke-WebRequest -UseBasicParsing $asset.browser_download_url -OutFile $old
      $tag = $rel.tag_name
    }
    Run-Setup $old
    $notes += "installed previous ${tag}: $((Get-Item $instExe).VersionInfo.ProductVersion)"
  }
  Run-Setup $setup.FullName @('/UPDATE')
  $fv = (Get-Item $instExe).VersionInfo
  if ($fv.FileVersion -notlike "$Version*") { throw "installed FileVersion $($fv.FileVersion), expected $Version" }
  $reg = Get-ItemProperty $uninstKey
  if ($reg.DisplayVersion -notlike "$Version*") { throw "uninstall DisplayVersion $($reg.DisplayVersion)" }
  $loc = (Get-ChildItem "$instDir\locale\*.json").Count
  if ($loc -ne $localeCount) { throw "locale files $loc, expected $localeCount" }
  $notes += "installed $Version, $loc locales"
  $notes -join "`n"
}

Step 'screens' {
  if (-not (Test-Path $instExe)) { throw 'not installed' }
  $tmp = Join-Path $Out 'screen-home'
  New-Item -ItemType Directory -Force "$tmp\h", "$tmp\d" | Out-Null
  $pages = 'main', 'settings', 'sessions', 'rowmenu', 'tray', 'keepalive', 'skip', 'confirm', 'input', 'update', 'apikey', 'usage', 'approval'
  $langs = (Get-ChildItem "$instDir\locale\*.json" | ForEach-Object BaseName)
  $jobs = @()
  foreach ($pg in $pages) { foreach ($l in 'ko-KR', 'en-US') { $jobs += , @($pg, $l) } }
  foreach ($l in $langs) { if ($l -notin 'ko-KR', 'en-US') { $jobs += , @('main', $l); $jobs += , @('settings', $l) } }
  $bad = @()
  foreach ($j in $jobs) {
    $png = Join-Path "$Out\screens" "$($j[1])-$($j[0]).png"
    $p = Wait-Exit $instExe @('--screenshot', "`"$png`"", '--page', $j[0], '--lang', $j[1], '--demo', '--home', "`"$tmp\h`"", '--data', "`"$tmp\d`"") 60
    if ($p.ExitCode -ne 0 -or -not (Test-Path $png) -or (Get-Item $png).Length -lt 2000) { $bad += "$($j[1])/$($j[0]) exit=$($p.ExitCode)" }
  }
  # 대화 창(앱 안 탭): 가상 콘솔에 cmd 를 띄우고, 터미널이 그린 글자를 읽어 온다. 설치된 폴더에서 네이티브 터미널 DLL 이 실제로
  # 올라오고 그려지는지 여기서 드러난다(화면이 비거나 DLL 을 못 찾으면 .screen.txt 에 표식이 없다).
  foreach ($l in 'ko-KR', 'en-US') {
    $png = Join-Path "$Out\screens" "$l-terminal.png"
    $p = Wait-Exit $instExe @('--screenshot', "`"$png`"", '--page', 'terminal', '--lang', $l, '--demo', '--tabs', '3', '--run', '"echo cas-terminal-ok"', '--wait', '3000') 60
    $text = if (Test-Path "$png.screen.txt") { Get-Content "$png.screen.txt" -Raw } else { '' }
    if ($p.ExitCode -ne 0 -or -not (Test-Path $png) -or $text -notmatch 'cas-terminal-ok') { $bad += "$l/terminal exit=$($p.ExitCode)" }
    # 커서 자리(한글 조합 글자를 그릴 곳)도 읽혀야 한다 — Windows 11 21H2 에서는 0.23.1 까지 읽지 못했다.
    if ((Get-Content "$png.state.txt" -Raw -ErrorAction SilentlyContinue) -notmatch 'cursor=\d') { $bad += "$l/terminal cursor not read" }
  }
  # 화면의 경로에 마우스를 올리고 누르기: 앱이 터미널의 글자를 읽어 폴더를 찾아야 한다(실제로 열지는 않고 .paths.txt 에 적는다).
  $png = Join-Path "$Out\screens" 'ko-KR-terminal-path.png'
  $p = Wait-Exit $instExe @('--screenshot', "`"$png`"", '--page', 'terminal', '--lang', 'ko-KR', '--demo', '--run', '"echo C:\Windows\System32"', '--clickpath', '"C:\Windows\System32"', '--wait', '3000') 60
  $paths = if (Test-Path "$png.paths.txt") { Get-Content "$png.paths.txt" -Raw } else { '' }
  if ($p.ExitCode -ne 0 -or $paths -notmatch 'hand cursor=True' -or $paths -notmatch 'open C:\\Windows\\System32') { $bad += "terminal path exit=$($p.ExitCode) [$(($paths -replace '\s+', ' ').Trim())]" }
  # 한글 조합 글자의 밑줄: claude 가 입력 자리에 흐린 추천 글을 띄워 둔 화면(커서가 한글 위에 있다)에서도 한 글자는 두 칸이어야 한다 —
  # 0.23.2 까지는 커서 칸을 세 칸으로 읽어 여섯 칸짜리 밑줄이 그려졌다. 입력기 없이 조합 표시만 띄워 그 폭을 잰다.
  $png = Join-Path "$Out\screens" 'ko-KR-terminal-compose.png'
  $p = Wait-Exit $instExe @('--screenshot', "`"$png`"", '--page', 'terminal', '--lang', 'ko-KR', '--demo', '--run', "`"$root\ci\fixtures\ghost-suggestion.cmd`"", '--compose', ([string][char]0x3147), '--wait', '3000') 60
  $state = if (Test-Path "$png.state.txt") { Get-Content "$png.state.txt" -Raw } else { '' }
  if ($p.ExitCode -ne 0 -or $state -notmatch 'composing=\S+ cells=2 ') { $bad += "composing underline exit=$($p.ExitCode) [$(($state -split "`r?`n" | Select-String 'composing=|cursor=') -join ' ')]" }
  # 떼어 낸 창을 X 로 닫기: 탭이 대화 창으로 돌아오고 창이 닫혀야 한다(0.21.0 까지는 여기서 예외가 났다 — 창의 닫기 처리는
  # 앱에 있어 단위 시험으로는 못 잡는다).
  $png = Join-Path "$Out\screens" 'ko-KR-terminal-detach-close.png'
  $p = Wait-Exit $instExe @('--screenshot', "`"$png`"", '--page', 'terminal', '--lang', 'ko-KR', '--demo', '--tabs', '2', '--split', 'detach+close', '--run', '"echo cas-terminal-ok"', '--wait', '3000') 60
  $state = if (Test-Path "$png.state.txt") { Get-Content "$png.state.txt" -Raw } else { '' }
  if ($p.ExitCode -ne 0 -or $state -notmatch 'open=1 tabsInMain=2') { $bad += "detached window close exit=$($p.ExitCode)" }
  # 터미널 호스트(앱이 꺼져도 탭의 대화를 살려 두는 exe)가 설치 폴더에 들어 있어야 한다 — 없으면 탭이 앱과 함께 꺼진다.
  if (-not (Test-Path "$instDir\terminal-host\Claude-Account-Switcher.TerminalHost.exe")) { $bad += 'terminal host exe missing' }
  if ($bad) { throw "screens failed: $($bad -join ', ')" }
  "$($jobs.Count + 5) screens"
}

Step 'uninstall' {
  Stop-App
  $u = Join-Path $instDir 'uninst.exe'
  if (-not (Test-Path $u)) { throw 'uninst.exe missing' }
  $p = Wait-Exit $u @('/S', "_?=$instDir")
  if ($p.ExitCode -ne 0) { throw "uninst exit $($p.ExitCode)" }
  Remove-Item $u -Force -ErrorAction SilentlyContinue  # _?= 로 돌리면 uninst.exe 자신은 남는다
  Start-Sleep 2
  $left = @()
  if (Test-Path $instExe) { $left += 'exe' }
  if (Test-Path $uninstKey) { $left += 'uninstall key' }
  if ($left) { throw "left behind: $($left -join ', ')" }
  'clean'
}

# 설치 폴더를 직접 준 경우(/D= — winget 의 --location): 다른 파일이 든 폴더면 그 안에 앱 폴더를 만들어야 하고, 설치·제거가 원래 있던
# 파일을 건드리면 안 된다(Setup.nsi 의 GuardInstallDir — 없으면 제거할 때 고른 폴더가 통째로 지워진다).
Step 'custom folder' {
  Stop-App
  $busy = Join-Path $Out 'busy folder'
  New-Item -ItemType Directory -Force (Join-Path $busy 'sub') | Out-Null
  Set-Content (Join-Path $busy 'keep.txt') 'mine'
  Set-Content (Join-Path $busy 'sub\keep.txt') 'mine'
  Run-Setup $setup.FullName @("/D=$busy")
  $nested = Join-Path $busy 'Claude Account Switcher'
  if (Test-Path (Join-Path $busy 'Claude-Account-Switcher.exe')) { throw 'installed straight into a folder that holds other files' }
  if (-not (Test-Path (Join-Path $nested 'Claude-Account-Switcher.exe'))) { throw "not installed in $nested" }
  if ((Get-ItemProperty $uninstKey).InstallLocation -ne $nested) { throw "InstallLocation $((Get-ItemProperty $uninstKey).InstallLocation)" }
  $p = Wait-Exit (Join-Path $nested 'uninst.exe') @('/S', "_?=$nested")
  if ($p.ExitCode -ne 0) { throw "uninst exit $($p.ExitCode)" }
  Start-Sleep 2
  foreach ($kept in 'keep.txt', 'sub\keep.txt') {
    if (-not (Test-Path (Join-Path $busy $kept))) { throw "install or uninstall removed $kept" }
  }
  if (Test-Path (Join-Path $nested 'Claude-Account-Switcher.exe')) { throw 'app left behind' }
  if (Test-Path $uninstKey) { throw 'uninstall key left behind' }
  'kept the folder''s own files'
}

# 앱이 죽었으면(종료 코드 -1073741819 등) Windows 가 남긴 기록에서 어디서 죽었는지(예외 · 스택 · 모듈)를 결과에 담는다.
$crashes = Get-WinEvent -FilterHashtable @{ LogName = 'Application'; ProviderName = '.NET Runtime', 'Application Error'; StartTime = [datetime]$results.started } -ErrorAction SilentlyContinue |
  Where-Object Message -like '*Claude-Account-Switcher*' | Sort-Object TimeCreated
if ($crashes) { $crashes | ForEach-Object { "== $($_.TimeCreated.ToString('o')) $($_.ProviderName) $($_.Id)`r`n$($_.Message)`r`n" } | Set-Content -Encoding UTF8 "$Out\crashes.log" }

$results.finished = (Get-Date).ToString('o')
$results.ok = -not $failed
$results | ConvertTo-Json -Depth 5 | Set-Content -Encoding UTF8 "$Out\result.json"
Write-Host ("RESULT: {0}" -f ($(if ($failed) { 'FAIL' } else { 'PASS' })))
exit ([int]$failed)
