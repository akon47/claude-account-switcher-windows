<#
  자동 업데이트용 서명: 설치 파일의 설명서(update.json)를 만들고 서명(update.json.sig)한다. release 워크플로가 부른다.

    update.json      {"app","version","file","size","sha256"} — 앱은 서명을 확인한 뒤 이 값만 믿는다(Services/UpdateVerifier.cs)
    update.json.sig  update.json 의 바이트에 대한 ECDSA P-256 / SHA-256 서명(r 과 s 를 이은 64바이트의 Base64)

  개인키는 환경 변수(기본 UPDATE_SIGNING_KEY, PKCS#8 의 Base64)로만 받는다 — 파일·명령줄·화면에 남기지 않는다.
  서명한 뒤 앱에 넣는 공개키(Installer\update-keys\*.pub)로 다시 확인한다: 어느 것과도 맞지 않으면(시크릿의 키가 앱이 아는 키가
  아니면) 실패한다 — 그런 릴리스가 나가면 아무도 업데이트하지 못한다.

    powershell -File Installer\sign-update.ps1 -Installer dist\Claude-Account-Switcher-Setup_v0.19.0-x64.exe -Version 0.19.0
#>
#Requires -Version 5
param(
  [Parameter(Mandatory)][string]$Installer,
  [Parameter(Mandatory)][string]$Version,
  [string]$OutDir,
  [string]$KeyVariable = 'UPDATE_SIGNING_KEY',
  [string]$KeysDir = (Join-Path $PSScriptRoot 'update-keys'),
  [string]$AppId = 'akon47.ClaudeAccountSwitcher'
)
$ErrorActionPreference = 'Stop'

$file = Get-Item $Installer
if (-not $OutDir) { $OutDir = $file.DirectoryName }
$version = $Version.TrimStart('v', 'V')
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw "버전은 X.Y.Z 꼴이어야 합니다: $Version" }

$encoded = [Environment]::GetEnvironmentVariable($KeyVariable)
if ([string]::IsNullOrWhiteSpace($encoded)) { throw "서명 키가 없습니다(환경 변수 $KeyVariable). 서명 없는 릴리스는 내보내지 않습니다." }

$sha = [BitConverter]::ToString([Security.Cryptography.SHA256]::Create().ComputeHash([IO.File]::ReadAllBytes($file.FullName))).Replace('-', '').ToLowerInvariant()
# 값에 따옴표·역슬래시가 들 일이 없는 것들이라(식별자·버전·정해진 꼴의 파일 이름·숫자·16진수) 직접 적는다 — 바이트가 곧 서명 대상이다.
if ($file.Name -notmatch '^[A-Za-z0-9._-]+$' -or $AppId -notmatch '^[A-Za-z0-9._-]+$') { throw '파일 이름·앱 식별자에 쓸 수 없는 문자가 있습니다.' }
$json = '{"app":"' + $AppId + '","version":"' + $version + '","file":"' + $file.Name + '","size":' + $file.Length + ',"sha256":"' + $sha + '"}'
$bytes = [Text.Encoding]::UTF8.GetBytes($json)

# 시크릿 앞뒤에 BOM·줄바꿈이 묻어 올라간 경우에도 읽히게 다듬는다.
$stray = [char[]]@([char]0xFEFF, ' ', "`r", "`n")
$private = [Convert]::FromBase64String($encoded.Trim($stray))
try {
  $key = [Security.Cryptography.CngKey]::Import($private, [Security.Cryptography.CngKeyBlobFormat]::Pkcs8PrivateBlob)
  $signer = New-Object Security.Cryptography.ECDsaCng $key
  $signer.HashAlgorithm = [Security.Cryptography.CngAlgorithm]::Sha256
  $signature = $signer.SignData($bytes)
}
finally {
  [Array]::Clear($private, 0, $private.Length)
  if ($signer) { $signer.Dispose() }
  if ($key) { $key.Dispose() }
}

# 앱이 아는 공개키로 다시 확인한다. 공개키 파일은 SubjectPublicKeyInfo 의 Base64 — 끝의 64바이트가 X 와 Y 다.
function Test-Signature([byte[]]$data, [byte[]]$sig, [string]$publicKeyFile) {
  $text = (Get-Content $publicKeyFile | Where-Object { $_.Trim() -and $_.Trim()[0] -ne '#' -and $_.Trim()[0] -ne '-' }) -join ''
  $spki = [Convert]::FromBase64String($text)
  if ($spki.Length -ne 91) { throw "P-256 공개키가 아닙니다: $publicKeyFile" }
  $blob = New-Object byte[] 72
  [BitConverter]::GetBytes([uint32]0x31534345).CopyTo($blob, 0)   # 'ECS1'
  [BitConverter]::GetBytes([uint32]32).CopyTo($blob, 4)
  [Array]::Copy($spki, 27, $blob, 8, 64)
  $public = [Security.Cryptography.CngKey]::Import($blob, [Security.Cryptography.CngKeyBlobFormat]::EccPublicBlob)
  $verifier = New-Object Security.Cryptography.ECDsaCng $public
  $verifier.HashAlgorithm = [Security.Cryptography.CngAlgorithm]::Sha256
  try { return $verifier.VerifyData($data, $sig) } finally { $verifier.Dispose(); $public.Dispose() }
}
$keys = @(Get-ChildItem $KeysDir -Filter *.pub -ErrorAction SilentlyContinue)
if (-not $keys) { throw "앱에 넣는 공개키가 없습니다: $KeysDir\*.pub" }
$matched = $keys | Where-Object { Test-Signature $bytes $signature $_.FullName } | Select-Object -First 1
if (-not $matched) { throw "서명이 앱에 든 어느 공개키와도 맞지 않습니다($($keys.Name -join ', ')) — 이 서명으로 내보내면 아무도 업데이트하지 못합니다." }

New-Item -ItemType Directory -Force $OutDir | Out-Null
[IO.File]::WriteAllBytes((Join-Path $OutDir 'update.json'), $bytes)
[IO.File]::WriteAllText((Join-Path $OutDir 'update.json.sig'), [Convert]::ToBase64String($signature), (New-Object Text.ASCIIEncoding))
Write-Host "update.json      $json"
Write-Host "update.json.sig  서명 확인: $($matched.Name)" -ForegroundColor Green
