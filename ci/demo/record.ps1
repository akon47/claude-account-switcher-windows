<#
README 의 그림과 움직이는 그림을 다시 찍는다(예시 계정 — 실제 계정·이메일은 나오지 않고 서버에 묻지 않는다).

  powershell ci\demo\record.ps1            # docs\images 에 쓴다
  powershell ci\demo\record.ps1 -Out <폴더>

찍는 것: chat-demo(.ko).gif · chat-window.png  — 예시 계정의 탭 셋에서 진짜 claude 가 로컬 응답 서버(server.cs)와 대화한다
         mini-window(.ko).gif · mini-window.png — 작은 창의 상태 넷
         work-panel(.ko).png           — 작업 패널: claude 가 고친 것을 보는 모습(예시 저장소를 만들어서)
         main-window(-light) · tray-menu · settings · api-key-account · usage-history .png, social-preview.png
explorer-context-menu.png 만 탐색기의 실제 화면이라 손으로 찍는다.

필요한 것: .NET 10 SDK, 이 PC 에 깔린 Claude Code. 3분쯤 걸린다. 창은 화면 밖에 뜨지만 작은 창만은 화면 왼쪽 위에 잠깐씩 보인다
(화면을 그대로 떠야 유리 배경이 찍힌다 — 화면을 쓰는 중이면 -KeepMini 로 그것만 건너뛴다).
#>
param([string]$Out = (Join-Path $PSScriptRoot '..\..\docs\images'), [int]$Port = 8765, [string]$Drive = 'W', [switch]$KeepMini)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$Out = (New-Item -ItemType Directory -Force $Out).FullName

$dotnet = (Get-Command dotnet -ErrorAction SilentlyContinue).Source
if (-not $dotnet) { $dotnet = "$env:LOCALAPPDATA\Microsoft\dotnet\dotnet.exe"; $env:DOTNET_ROOT = Split-Path $dotnet }
$env:DOTNET_NOLOGO = '1'
# 이 스크립트를 claude 안에서 돌려도 탭의 claude 가 그 환경을 물려받지 않게 한다.
Get-ChildItem Env: | Where-Object { $_.Name -like 'CLAUDE*' -or $_.Name -like 'ANTHROPIC*' } | ForEach-Object { Remove-Item "Env:\$($_.Name)" }

$work = Join-Path ([IO.Path]::GetTempPath()) "cas-demo-$PID"
New-Item -ItemType Directory -Force "$work\folder\shop-web" | Out-Null
if (Test-Path "${Drive}:\") { throw "${Drive}: 드라이브를 이미 쓰고 있습니다. -Drive 로 다른 글자를 주세요." }

Write-Host '빌드…'
& $dotnet build "$repo\Claude-Account-Switcher.csproj" -c Debug --nologo -v q | Out-Null
if ($LASTEXITCODE -ne 0) { throw '앱 빌드 실패' }
foreach ($tool in 'server', 'record') {
  & $dotnet build "$PSScriptRoot\$tool.cs" -o "$work\$tool" --nologo -v q | Out-Null
  if ($LASTEXITCODE -ne 0) { throw "$tool 빌드 실패" }
}
$exe = "$repo\bin\Debug\net10.0-windows\Claude-Account-Switcher.exe"
$record = "$work\record\record.exe"

function Shot([string]$png, [string]$options) {
  $p = Start-Process $exe -ArgumentList "--screenshot `"$png`" $options --demo" -PassThru
  if (-not $p.WaitForExit(60000)) { Stop-Process -Id $p.Id -Force; throw "시간 초과: $options" }
  if (-not (Test-Path $png)) { throw "찍히지 않았습니다: $options" }
}

# 폴더에 사용자 이름이 보이지 않게 드라이브 글자로 연다.
subst "${Drive}:" "$work\folder"
$server = Start-Process "$work\server\server.exe" -ArgumentList $Port -WindowStyle Hidden -PassThru
try {
  Start-Sleep 2

  # ── 대화 창: 탭 셋에 차례로 묻고 답이 흘러나오는 모습 ──────────────────────────────────────────────
  $asks = @{
    'en-US' = '+~After signing in I land on the home page. Fix the login redirect\r\p+@2:~Why is checkout slow?\r\p@3:~Draft the release notes for this week\r\p\p\p\p\p'
    'ko-KR' = '+~로그인하면 홈으로 가 버려요. 로그인 리다이렉트를 고쳐 주세요\r\p+@2:~결제 페이지가 왜 느린가요?\r\p@3:~이번 주 릴리스 노트 초안을 써 주세요\r\p\p\p\p\p'
  }
  foreach ($lang in 'en-US', 'ko-KR') {
    Write-Host "대화 창 ($lang)…"
    $env:LC_ALL = $env:LANG = $lang.Replace('-', '_') + '.UTF-8' # claude 가 적는 시각의 꼴
    $frames = "$work\chat-$lang"
    $p = Start-Process $exe -PassThru -ArgumentList "--screenshot `"$work\chat-$lang.png`" --page terminal --theme dark --demo --demo-api http://127.0.0.1:$Port --dir ${Drive}:\shop-web --lang $lang --tabs 3 --split grid --offscreen --wait 9000 --type `"$($asks[$lang])`""
    $capture = Start-Process $record -ArgumentList "capture $($p.Id) `"$frames`" 70000 60" -WindowStyle Hidden -PassThru
    if (-not $p.WaitForExit(120000)) { Stop-Process -Id $p.Id -Force; throw '시간 초과: 대화 창' }
    if (-not $capture.WaitForExit(20000)) { Stop-Process -Id $capture.Id -Force }

    # 쓸 구간: 입력을 시작하기 조금 전(그 앞은 claude 가 켜지는 동안)부터, 창이 닫히며 찍힌 마지막 빈 화면 앞까지.
    $at = @(Get-ChildItem $frames -Filter *.png | ForEach-Object { [int]$_.BaseName })
    $start = 0
    for ($i = 1; $i -lt $at.Count - 1; $i++) { if ($at[$i] - $at[$i - 1] -gt 3000) { $start = $at[$i] - 700; break } }
    $suffix = if ($lang -eq 'en-US') { '' } else { '.ko' }
    & $record gif "$Out\chat-demo$suffix.gif" $frames --from $start --to ($at[-1] - 1) --hold 4500
    if ($lang -eq 'en-US') { Copy-Item (Join-Path $frames ('{0:000000}.png' -f $at[-2])) "$Out\chat-window.png" -Force }
  }

  # ── 작업 패널: 같은 폴더를 저장소로 만들고, claude 가 말한 것과 같은 변경을 넣어 둔다 ──────────────────────
  $git = (Get-Command git -ErrorAction SilentlyContinue).Source
  if (-not $git) { $git = 'C:\Program Files\Git\cmd\git.exe' }
  $repoDir = "${Drive}:\shop-web"
  function Lines([string]$file, [string[]]$text) {
    New-Item -ItemType Directory -Force (Split-Path "$repoDir\$file") | Out-Null
    [IO.File]::WriteAllText("$repoDir\$file", ($text -join "`n") + "`n")
  }
  function Git { $ErrorActionPreference = 'Continue'; & $git -C $repoDir -c user.name=Alex -c user.email=alex@example.com -c core.autocrlf=false @args 2>&1 | Out-Null }
  $head = "import { session } from './session';", '', 'export async function signIn(user: User, url: URL) {'
  $tail = '  await session.start(user);', "  return redirect(returnTo ?? '/');", '}'
  $read = "  const returnTo = url.searchParams.get('returnTo');"
  Lines 'src/auth/redirect.ts' ($head + '  session.reset();' + $read + $tail)
  Lines 'src/auth/session.ts' "export const session = createSession();"
  Git init -b main
  Git add -A
  Git commit -m 'Add sign-in'
  Git switch -c fix-login-redirect
  Lines 'src/auth/redirect.ts' ($head + $read + '  session.reset();' + $tail)
  Lines 'tests/redirect.test.ts' "test('returns to the page you came from', async () => {", "  const page = await signIn(alex, '/login?returnTo=/cart');", "  expect(page.path).toBe('/cart');", '});'
  foreach ($lang in 'en-US', 'ko-KR') {
    Write-Host "작업 패널 ($lang)…"
    $env:LC_ALL = $env:LANG = $lang.Replace('-', '_') + '.UTF-8'
    $ask = $asks[$lang].Split('@')[0].TrimEnd('+') + '\p\p\p\p'
    $suffix = if ($lang -eq 'en-US') { '' } else { '.ko' }
    Shot "$Out\work-panel$suffix.png" "--page terminal --theme dark --demo-api http://127.0.0.1:$Port --dir $repoDir --lang $lang --tabs 3 --panel changes --offscreen --wait 9000 --tabstate `"2:waiting;3:done`" --type `"$ask`""
  }

  # ── 작은 창: 일하는 중 → 답을 기다림 → 펼친 목록 → 끝남 ────────────────────────────────────────────
  $states = @(@('working', '--state working', 2200), @('waiting', '--state waiting', 2600), @('expand', '--state mixed --expand', 3600), @('done', '--state done', 2400))
  foreach ($lang in @(if (-not $KeepMini) { 'en-US', 'ko-KR' })) {
    Write-Host "작은 창 ($lang)…"
    $frames = (New-Item -ItemType Directory -Force "$work\pill-$lang").FullName
    $list = foreach ($s in $states) {
      Shot "$frames\$($s[0]).png" "--page pill $($s[1]) --corner tl --theme dark --area 496x212 --lang $lang"
      "$($s[0]).png $($s[2])"
    }
    [IO.File]::WriteAllLines("$frames\list.txt", [string[]]$list)
    $suffix = if ($lang -eq 'en-US') { '' } else { '.ko' }
    & $record gif "$Out\mini-window$suffix.gif" "$frames\list.txt"
    if ($lang -eq 'en-US') { Copy-Item "$frames\expand.png" "$Out\mini-window.png" -Force }
  }

  # ── 정지 그림 ─────────────────────────────────────────────────────────────────────────────────────
  Write-Host '정지 그림…'
  $pages = [ordered]@{
    'main-window' = '--page main --theme dark'; 'main-window-light' = '--page main --theme light'; 'tray-menu' = '--page tray --theme dark'
    'settings' = '--page settings --theme dark'; 'api-key-account' = '--page apikey --theme dark'; 'usage-history' = '--page usage --theme dark'
  }
  foreach ($name in $pages.Keys) { Shot "$Out\$name.png" "$($pages[$name]) --offscreen --lang en-US" }
}
finally {
  if (-not $server.HasExited) { Stop-Process -Id $server.Id -Force }
  subst "${Drive}:" /D | Out-Null
}

# ── 링크 미리보기 그림(저장소 설정의 Social preview 에 올린다): 이름 · 한 줄 소개 · 대화 창 ────────────────
Add-Type -AssemblyName PresentationCore, PresentationFramework, WindowsBase
function Img([string]$p) { $b = New-Object Windows.Media.Imaging.BitmapImage; $b.BeginInit(); $b.CacheOption = 'OnLoad'; $b.UriSource = [Uri]$p; $b.EndInit(); $b.Freeze(); $b }
function Brush([string]$c) { $b = New-Object Windows.Media.SolidColorBrush ([Windows.Media.ColorConverter]::ConvertFromString($c)); $b.Freeze(); $b }
function Text([string]$s, [double]$size, [string]$color, [string]$weight = 'Normal', [string]$font = 'Segoe UI') {
  New-Object Windows.Media.FormattedText $s, ([Globalization.CultureInfo]::InvariantCulture), 'LeftToRight', (New-Object Windows.Media.Typeface (New-Object Windows.Media.FontFamily $font), 'Normal', $weight, 'Normal'), $size, (Brush $color), 1.0
}
$W = 1280; $H = 640
$v = New-Object Windows.Media.DrawingVisual; $d = $v.RenderOpen()
$d.DrawRectangle((Brush '#1B1B1D'), $null, (New-Object Windows.Rect 0, 0, $W, $H))
foreach ($g in @(@('#55D97757', 1150, 40, 620), @('#330078D4', 120, 660, 520))) {
  $glow = New-Object Windows.Media.RadialGradientBrush ([Windows.Media.ColorConverter]::ConvertFromString($g[0])), ([Windows.Media.Colors]::Transparent)
  $d.DrawEllipse($glow, $null, (New-Object Windows.Point $g[1], $g[2]), $g[3], $g[3])
}
$shot = Img "$Out\chat-window.png"
$sw = 760; $sh = $sw * $shot.PixelHeight / $shot.PixelWidth; $sx = 600; $sy = 150
$frame = New-Object Windows.Rect $sx, $sy, $sw, $sh
$d.DrawRoundedRectangle((Brush '#66000000'), $null, (New-Object Windows.Rect ($sx - 6), ($sy + 10), ($sw + 12), ($sh + 12)), 18, 18)
$d.PushClip((New-Object Windows.Media.RectangleGeometry $frame, 12, 12)); $d.DrawImage($shot, $frame); $d.Pop()
$d.DrawRoundedRectangle($null, (New-Object Windows.Media.Pen (Brush '#33FFFFFF'), 1), $frame, 12, 12)
$d.DrawImage((Img "$repo\Resources\app.png"), (New-Object Windows.Rect 72, 150, 92, 92))
$d.DrawText((Text 'Claude Account' 58 '#FFFFFF' 'SemiBold'), (New-Object Windows.Point 70, 262))
$d.DrawText((Text 'Switcher' 58 '#FFFFFF' 'SemiBold'), (New-Object Windows.Point 70, 330))
$line = Text "All your Claude Code accounts`nand chats in one Windows app." 25 '#B8B8BD'; $line.LineHeight = 35
$d.DrawText($line, (New-Object Windows.Point 73, 418))
$cmd = Text 'winget install akon47.ClaudeAccountSwitcher' 17 '#E6E6E8' 'Normal' 'Cascadia Mono, Consolas'
$d.DrawRoundedRectangle((Brush '#2A2A2D'), (New-Object Windows.Media.Pen (Brush '#3A3A3E'), 1), (New-Object Windows.Rect 72, 512, ($cmd.Width + 32), 42), 8, 8)
$d.DrawText($cmd, (New-Object Windows.Point 88, 522))
$d.Close()
$bitmap = New-Object Windows.Media.Imaging.RenderTargetBitmap $W, $H, 96, 96, ([Windows.Media.PixelFormats]::Pbgra32); $bitmap.Render($v)
$png = New-Object Windows.Media.Imaging.PngBitmapEncoder; $png.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
$file = [IO.File]::Create("$Out\social-preview.png"); $png.Save($file); $file.Close()

Write-Host "끝: $Out"
