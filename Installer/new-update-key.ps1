<#
  자동 업데이트 서명 키를 만든다(ECDSA P-256).

    공개키  → Installer\update-keys\<이름>.pub  (저장소에 넣는다. 앱에 들어가 서명을 확인한다)
    개인키  → GitHub Actions 시크릿 UPDATE_SIGNING_KEY  (release 워크플로만 쓴다)

  개인키는 이 스크립트의 메모리에서 곧바로 시크릿으로 간다 — 화면·파일·명령줄 기록에 남기지 않는다(임시 파일도 쓰지 않는다).
  시크릿은 다시 꺼내 볼 수 없다. 잃어버리면(시크릿을 지우면) 이 키로 서명한 업데이트를 더는 만들 수 없으니:
    -ReserveKeyFile <경로>  예비 키를 하나 더 만들어 그 공개키도 앱에 넣고, 개인키는 암호를 건 파일로 그 경로에 둔다(저장소 밖의
                            안전한 곳에). 주 키를 잃었을 때 예비 키로 서명해 이어 갈 수 있다. 암호는 물어본다.

    -PromoteReserve <경로>  (주 키를 잃었을 때) 예비 키 파일을 암호로 풀어 그 개인키를 시크릿에 올린다. 그 뒤의 릴리스는 예비 키로
                            서명된다 — 앱에는 예비 공개키가 이미 들어 있으므로 사용자들은 그대로 업데이트를 받는다. 새 키는 만들지 않는다.

  키를 바꿀 때: 지금 쓰는 시크릿을 덮어쓰면 이미 깔린 앱이 다음 업데이트를 거절하고, 옛 키는 다시 꺼낼 수 없다. 그래서 새 키는 다른 이름의
  시크릿에 올린다: ① -Name 과 -SecretName 을 달리해 만들고 ② 공개키를 더한 버전을 **예전 키로 서명해** 먼저 내보낸 다음 ③ release.yml 의
  서명 단계가 새 시크릿을 쓰게 바꾼다. (공개키가 이미 있는데 쓰는 중인 시크릿에 올리려 하면 이 스크립트가 멈춘다.)
  gh CLI 로그인 필요(저장소 시크릿을 쓸 수 있는 권한).

    powershell -File Installer\new-update-key.ps1 [-Name 2026] [-ReserveKeyFile D:\safe\cas-update-reserve.key]
    powershell -File Installer\new-update-key.ps1 -Name 2028 -SecretName UPDATE_SIGNING_KEY_2028
    powershell -File Installer\new-update-key.ps1 -PromoteReserve D:\safe\cas-update-reserve.key
#>
#Requires -Version 5
param(
  [string]$Name = (Get-Date -Format 'yyyy'),
  [string]$ReserveKeyFile,
  [string]$PromoteReserve,
  # 암호를 묻지 않고 받는다(다른 스크립트에서 SecureString 으로 넘길 때). 주지 않으면 물어본다.
  [Security.SecureString]$ReservePassword,
  [string]$SecretName = 'UPDATE_SIGNING_KEY',
  [string]$Repository = 'akon47/claude-account-switcher-windows'
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Security

if (-not (Get-Command gh -ErrorAction SilentlyContinue)) { throw 'gh CLI 가 필요합니다.' }
$toText = { param($s) [Runtime.InteropServices.Marshal]::PtrToStringBSTR([Runtime.InteropServices.Marshal]::SecureStringToBSTR($s)) }

# 개인키(PKCS#8)를 gh 의 표준 입력으로 바로 보낸다(파일을 거치지 않는다). 바이트를 그대로 써서 BOM 이 붙지 않게 한다.
function Send-Secret([byte[]]$private) {
  $encoded = [Text.Encoding]::ASCII.GetBytes([Convert]::ToBase64String($private))
  try {
    $info = New-Object Diagnostics.ProcessStartInfo 'gh', "secret set $SecretName --repo $Repository"
    $info.UseShellExecute = $false; $info.RedirectStandardInput = $true; $info.RedirectStandardError = $true; $info.RedirectStandardOutput = $true; $info.CreateNoWindow = $true
    $gh = [Diagnostics.Process]::Start($info)
    $gh.StandardInput.BaseStream.Write($encoded, 0, $encoded.Length); $gh.StandardInput.Close()
    $err = $gh.StandardError.ReadToEnd(); $gh.WaitForExit()
    if ($gh.ExitCode -ne 0) { throw "gh secret set $SecretName 실패: $err" }
  }
  finally { [Array]::Clear($encoded, 0, $encoded.Length) }
}

# 예비 키 파일: 'CASK1' + salt(16) + iv(16) + mac(32) + 암호문. 암호로 만든 키(PBKDF2-SHA256, 20만 번)로 AES-256-CBC + HMAC-SHA256.
function Get-FileKeys([string]$password, [byte[]]$salt) {
  $derive = New-Object Security.Cryptography.Rfc2898DeriveBytes($password, $salt, 200000, [Security.Cryptography.HashAlgorithmName]::SHA256)
  return @{ Enc = $derive.GetBytes(32); Mac = $derive.GetBytes(32) }
}

if ($PromoteReserve) {
  $all = [IO.File]::ReadAllBytes((Resolve-Path $PromoteReserve).Path)
  if ($all.Length -lt 101 -or [Text.Encoding]::ASCII.GetString($all, 0, 5) -ne 'CASK1') { throw '예비 키 파일이 아닙니다.' }
  if (-not $ReservePassword) { $ReservePassword = Read-Host '예비 키 파일의 암호' -AsSecureString }
  $salt = $all[5..20]; $iv = $all[21..36]; $mac = $all[37..68]; $cipher = $all[69..($all.Length - 1)]
  $keys = Get-FileKeys (& $toText $ReservePassword) ([byte[]]$salt)
  $expected = (New-Object Security.Cryptography.HMACSHA256 (, [byte[]]$keys.Mac)).ComputeHash([byte[]]($salt + $iv + $cipher))
  if ([Convert]::ToBase64String($expected) -cne [Convert]::ToBase64String([byte[]]$mac)) { throw '암호가 틀렸거나 파일이 손상됐습니다.' }
  $aes = [Security.Cryptography.Aes]::Create(); $aes.Key = $keys.Enc; $aes.IV = [byte[]]$iv
  $private = $aes.CreateDecryptor().TransformFinalBlock([byte[]]$cipher, 0, $cipher.Length)
  try { Send-Secret $private } finally { [Array]::Clear($private, 0, $private.Length) }
  Write-Host "예비 키를 GitHub 시크릿 $SecretName ($Repository) 에 올렸습니다. 다음 릴리스부터 예비 키로 서명됩니다." -ForegroundColor Green
  return
}

$keysDir = Join-Path $PSScriptRoot 'update-keys'
New-Item -ItemType Directory -Force $keysDir | Out-Null
if ($Name -notmatch '^[A-Za-z0-9_-]+$') { throw '이름에는 영문·숫자·-·_ 만 쓸 수 있습니다.' }
$publicFile = Join-Path $keysDir "$Name.pub"
if (Test-Path $publicFile) { throw "이미 있습니다: $publicFile  (다른 -Name 을 주세요. 있는 키를 덮어쓰지 않습니다.)" }
# 이미 깔린 앱은 저장소에 있는 공개키만 안다 — 그 짝인 시크릿을 새 키로 덮어쓰면 자동 업데이트가 끊긴다.
if ($SecretName -eq 'UPDATE_SIGNING_KEY' -and (Get-ChildItem $keysDir -Filter *.pub)) {
  throw "쓰고 있는 키가 있습니다. 시크릿 $SecretName 을 덮어쓰면 이미 깔린 앱이 업데이트를 받지 못합니다. -SecretName 을 달리해 만드세요(머리말의 `"키를 바꿀 때`")."
}
# .NET 은 프로세스의 현재 폴더를, PowerShell 은 자기 현재 위치를 본다 — 상대 경로는 PowerShell 쪽으로 풀어 둔다.
if ($ReserveKeyFile) { $ReserveKeyFile = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($ReserveKeyFile) }
if ($ReserveKeyFile -and (Test-Path -LiteralPath $ReserveKeyFile)) { throw "이미 있습니다: $ReserveKeyFile" }

# 예비 키의 암호는 아무것도 만들기 전에 받는다 — 주 키를 등록한 뒤에 암호에서 멈추면 반쯤 된 상태가 남는다.
if ($ReserveKeyFile -and -not $ReservePassword) {
  $ReservePassword = Read-Host '예비 키 파일에 걸 암호(8자 이상)' -AsSecureString
  $again = Read-Host '한 번 더' -AsSecureString
  if ((& $toText $ReservePassword) -cne (& $toText $again)) { throw '암호가 서로 다릅니다. 아무것도 만들지 않았습니다.' }
}
if ($ReserveKeyFile -and (& $toText $ReservePassword).Length -lt 8) { throw '암호가 8자보다 짧습니다. 아무것도 만들지 않았습니다.' }

# 새 P-256 키. 개인키를 꺼낼 수 있어야 시크릿으로 보낼 수 있다(이 프로세스 안에서만 존재한다 — 키 저장소에 남기지 않는다).
# 이름을 $null 로 주면 PowerShell 이 빈 문자열로 바꿔 넘겨서 키가 이 PC 의 키 저장소에 (이름 없는 키로) 남는다 — 실제로 그랬다.
# [NullString]::Value 라야 이름 없는(프로세스가 끝나면 사라지는) 키가 된다. 만든 뒤 IsEphemeral 로 확인한다.
function New-KeyPair {
  $params = New-Object Security.Cryptography.CngKeyCreationParameters
  $params.ExportPolicy = [Security.Cryptography.CngExportPolicies]::AllowPlaintextExport
  $key = [Security.Cryptography.CngKey]::Create([Security.Cryptography.CngAlgorithm]::ECDsaP256, [NullString]::Value, $params)
  if (-not $key.IsEphemeral) { $key.Delete(); throw '키가 키 저장소에 남으려 했습니다 — 중단합니다.' }
  try {
    $blob = $key.Export([Security.Cryptography.CngKeyBlobFormat]::EccPublicBlob)   # 'ECS1' + 길이 + X + Y
    # SubjectPublicKeyInfo(P-256): 정해진 머리 26바이트 + 0x04 + X + Y
    $spki = [byte[]](0x30,0x59,0x30,0x13,0x06,0x07,0x2A,0x86,0x48,0xCE,0x3D,0x02,0x01,0x06,0x08,0x2A,0x86,0x48,0xCE,0x3D,0x03,0x01,0x07,0x03,0x42,0x00,0x04) + $blob[8..71]
    return @{ Public = [byte[]]$spki; Private = $key.Export([Security.Cryptography.CngKeyBlobFormat]::Pkcs8PrivateBlob) }
  }
  finally { $key.Dispose() }
}
function Write-PublicKey([byte[]]$spki, [string]$path, [string]$note) {
  $print = [BitConverter]::ToString([Security.Cryptography.SHA256]::Create().ComputeHash($spki)).Replace('-', '').Substring(0, 16).ToLowerInvariant()
  $lines = @("# Claude Account Switcher update signing key (ECDSA P-256, SubjectPublicKeyInfo, Base64)", "# $note  created $(Get-Date -Format 'yyyy-MM-dd')  fingerprint $print", [Convert]::ToBase64String($spki))
  [IO.File]::WriteAllLines($path, $lines, (New-Object Text.UTF8Encoding $false))
  return $print
}

$main = New-KeyPair
try {
  Send-Secret $main.Private
  $print = Write-PublicKey $main.Public $publicFile 'primary (private key: GitHub Actions secret)'
  Write-Host "공개키: $publicFile  (지문 $print)" -ForegroundColor Green
  Write-Host "개인키: GitHub 시크릿 $SecretName ($Repository) 에 등록했습니다. 이 PC 에는 남지 않습니다." -ForegroundColor Green
}
finally { [Array]::Clear($main.Private, 0, $main.Private.Length) }

if ($ReserveKeyFile) {
  $reserve = New-KeyPair
  try {
    $salt = New-Object byte[] 16; $iv = New-Object byte[] 16
    $rng = [Security.Cryptography.RandomNumberGenerator]::Create(); $rng.GetBytes($salt); $rng.GetBytes($iv)
    $keys = Get-FileKeys (& $toText $ReservePassword) $salt
    $aes = [Security.Cryptography.Aes]::Create(); $aes.Key = $keys.Enc; $aes.IV = $iv
    $cipher = $aes.CreateEncryptor().TransformFinalBlock($reserve.Private, 0, $reserve.Private.Length)
    $mac = (New-Object Security.Cryptography.HMACSHA256 (, [byte[]]$keys.Mac)).ComputeHash([byte[]]($salt + $iv + $cipher))
    [IO.File]::WriteAllBytes($ReserveKeyFile, [byte[]]([Text.Encoding]::ASCII.GetBytes('CASK1') + $salt + $iv + $mac + $cipher))
    $reservePublic = Join-Path $keysDir "$Name-reserve.pub"
    $print = Write-PublicKey $reserve.Public $reservePublic 'reserve (private key: offline, password-protected file)'
    Write-Host "예비 공개키: $reservePublic  (지문 $print)" -ForegroundColor Green
    Write-Host "예비 개인키: $ReserveKeyFile  (암호로 잠긴 파일 — 저장소 밖 안전한 곳에 두고, 암호는 따로 보관하세요)" -ForegroundColor Yellow
  }
  finally { [Array]::Clear($reserve.Private, 0, $reserve.Private.Length) }
}
Write-Host ''
Write-Host '다음: 공개키 파일을 커밋하세요. 그 커밋부터 만든 앱이 이 키로 서명한 업데이트만 받아들입니다.'
