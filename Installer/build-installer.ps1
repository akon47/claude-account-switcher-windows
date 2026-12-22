<#
  Claude Account Switcher 인스톨러 빌드
  1) 자기완결(self-contained)로 publish — 단일 exe 로 묶지 않고 폴더째 둔다(아래 설명)
  1b) 터미널 호스트(TerminalHost\)를 NativeAOT 로 publish 해 publish\terminal-host\ 에 둔다
  2) build-package.ps1 로 Windows 11 새 우클릭 메뉴용 스파스 패키지(셸 확장 DLL + 서명된 .msix)를 publish\shell\ 에 생성
     (서명 인증서의 개인 키가 없으면 건너뜀)
  3) NSIS(makensis)로 Setup.nsi 컴파일 → dist\Claude-Account-Switcher-Setup_v<버전>-x64.exe

  -Version 0.2.0  으로 버전을 주입할 수 있다(CI에서 태그 기반으로 전달). 생략 시 csproj 의 <Version> 사용.
  -OutRoot <폴더>  publish\ 와 dist\ 를 저장소가 아니라 그 폴더 아래에 만든다(쓰고 있는 빌드를 건드리지 않고 시험용 설치 파일을 만들 때).
  -UpdateTestKey <공개키 파일>  시험 키로 서명한 업데이트도 받아들이는 설치 파일을 만든다(업데이트 흐름을 끝까지 시험할 때만. 배포 금지).
#>
#Requires -Version 5
param([string]$Version, [string]$OutRoot, [string]$UpdateTestKey)
$ErrorActionPreference = 'Stop'

$root       = Split-Path -Parent $PSScriptRoot          # 저장소 루트
$proj       = Join-Path $root 'Claude-Account-Switcher.csproj'
$outRoot    = if ($OutRoot) { (New-Item -ItemType Directory -Force $OutRoot).FullName } else { $root }
$publishDir = Join-Path $outRoot 'publish\win-x64'
$distDir    = Join-Path $outRoot 'dist'
$nsi        = Join-Path $PSScriptRoot 'Setup.nsi'

# 단일 exe(압축)로 묶지 않는다. 어차피 설치 프로그램이 풀어 놓는 앱이라 묶어서 얻는 것이 없고, 재 보니(0.17.0, 같은 PC)
# 폴더째 두는 쪽이 켜지는 시간 394ms → 271ms(탐색기 메뉴를 누를 때마다 드는 시간), 설치 파일 57MB → 44MB 였다
# (묶으면 켤 때마다 압축을 풀고, 네이티브 DLL 은 임시 폴더에 풀려 나온다. 설치 파일은 통째로 한 번에 압축하는 쪽이 더 작다).
Write-Host '== [1/4] publish (self-contained) ==' -ForegroundColor Cyan
if (Test-Path $publishDir) { Remove-Item -Recurse -Force $publishDir }
$pubArgs = @(
  'publish', $proj,
  '-c', 'Release',
  '-r', 'win-x64',
  '--self-contained', 'true',
  '-p:DebugType=none',
  '-p:DebugSymbols=false',
  '-o', $publishDir
)
if ($Version) {
  $v = $Version.TrimStart('v', 'V')
  $pubArgs += "-p:Version=$v"
  Write-Host "   injected version = $v"
}
if ($UpdateTestKey) {
  $pubArgs += "-p:UpdateTestKey=$((Resolve-Path $UpdateTestKey).Path)"
  Write-Host "   TEST BUILD: also trusts update key $UpdateTestKey" -ForegroundColor Yellow
}
& dotnet @pubArgs
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish 실패' }

# exe 에서 파일 버전 읽기
$exe = Join-Path $publishDir 'Claude-Account-Switcher.exe'
if (-not (Test-Path $exe)) { throw "publish 결과 exe 없음: $exe" }
$ver = (Get-Item $exe).VersionInfo.FileVersion       # 4자리(예: 0.2.0.0) — VIProductVersion 용
if ([string]::IsNullOrWhiteSpace($ver)) { $ver = '0.1.0.0' }
# 파일 이름용 3자리 버전(예: 0.2.0). -Version 이 있으면 그 값을, 없으면 4자리에서 앞 3개를 쓴다.
$setupVer = if ($Version) { $Version.TrimStart('v', 'V') } else { ($ver -split '\.')[0..2] -join '.' }
Write-Host "   version = $ver  (setup name = v$setupVer)"

# 터미널 호스트(앱 안 탭의 가상 콘솔을 쥐고 앱 밖에서 도는 작은 exe): NativeAOT 로 따로 publish 해 terminal-host\ 에 둔다.
# 앱은 이 파일을 설치 폴더 밖으로 복사해 띄운다(업데이트 중에도 대화가 살아 있게). NativeAOT 링크에는 VS C++ 빌드 도구가 필요하다.
Write-Host '   terminal host (NativeAOT)'
$vsInstaller = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer"   # 링커가 vswhere.exe 를 PATH 에서 찾는다
if ((Test-Path $vsInstaller) -and ($env:PATH -notlike "*$vsInstaller*")) { $env:PATH += ";$vsInstaller" }
$hostArgs = @('publish', (Join-Path $root 'TerminalHost\TerminalHost.csproj'), '-c', 'Release', '-r', 'win-x64',
              '-p:DebugType=none', '-p:DebugSymbols=false', '-o', (Join-Path $publishDir 'terminal-host'), '--nologo', '-v', 'q')
if ($Version) { $hostArgs += "-p:Version=$($Version.TrimStart('v', 'V'))" }
& dotnet @hostArgs
if ($LASTEXITCODE -ne 0) { throw '터미널 호스트 publish 실패' }
Get-ChildItem (Join-Path $publishDir 'terminal-host') -Filter *.pdb -ErrorAction SilentlyContinue | Remove-Item -Force

Write-Host '== [2/4] 스파스 패키지 (Windows 11 새 우클릭 메뉴) ==' -ForegroundColor Cyan
# 서명 키가 없으면 build-package.ps1 이 경고만 남기고 건너뛴다 → 인스톨러는 새 메뉴 옵션 없이 만들어진다.
& (Join-Path $PSScriptRoot 'build-package.ps1') -PublishDir $publishDir -Version $ver
$nsisDefines = @()
if (Test-Path (Join-Path $publishDir 'shell\Claude-Account-Switcher.msix')) {
  # 제거 프로그램이 신뢰 저장소에서 지울 인증서 지문.
  $thumb = (New-Object System.Security.Cryptography.X509Certificates.X509Certificate2 (Join-Path $PSScriptRoot 'Package\signing.cer')).Thumbprint
  $nsisDefines += "/DCERT_THUMBPRINT=$thumb"
}

Write-Host '== [3/4] makensis 탐색 ==' -ForegroundColor Cyan
$makensis = (Get-Command makensis.exe -ErrorAction SilentlyContinue).Source
if (-not $makensis) {
  foreach ($p in @("${env:ProgramFiles(x86)}\NSIS\makensis.exe", "$env:ProgramFiles\NSIS\makensis.exe")) {
    if (Test-Path $p) { $makensis = $p; break }
  }
}
if (-not $makensis) { throw 'makensis.exe 를 찾지 못했습니다. NSIS 설치가 필요합니다.' }
Write-Host "   makensis = $makensis"

New-Item -ItemType Directory -Force $distDir | Out-Null
Get-ChildItem $distDir -Filter *.exe -ErrorAction SilentlyContinue | Remove-Item -Force

Write-Host '== [4/4] makensis 컴파일 ==' -ForegroundColor Cyan
& $makensis "/DPRODUCT_VERSION=$ver" "/DSETUP_VERSION=$setupVer" "/DPUBLISH_DIR=$publishDir" "/DOUT_DIR=$distDir" @nsisDefines $nsi
if ($LASTEXITCODE -ne 0) { throw 'makensis 컴파일 실패' }

$out = Join-Path $distDir "Claude-Account-Switcher-Setup_v$setupVer-x64.exe"
Write-Host ""
Write-Host "완료: $out" -ForegroundColor Green
if (Test-Path $out) {
  $mb = [math]::Round((Get-Item $out).Length / 1MB, 1)
  Write-Host "크기: $mb MB"
}
