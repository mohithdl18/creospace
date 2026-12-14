<#
  Creates the Android signing key ONCE (uses Docker, so no Java install needed) and prints the four GitHub secrets.
    powershell -ExecutionPolicy Bypass -File deploy\windows\new-android-key.ps1
  KEEP the generated files safe (password manager + a backup drive). If the key is lost, installed apps can't be
  updated any more: everyone would have to uninstall and install again.
#>
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..\..')
$out = Join-Path $root 'secrets\android'
if (Test-Path (Join-Path $out 'creospace.keystore')) { throw "A key already exists in $out. Reuse it; don't make a new one." }
New-Item -ItemType Directory -Force $out | Out-Null

function NewPass { $b = New-Object byte[] 24; [System.Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($b); ([Convert]::ToBase64String($b) -replace '[+/=]', '') }
$pass = NewPass
$alias = 'creospace'

docker run --rm -v "${out}:/out" eclipse-temurin:17-jdk keytool -genkeypair -v `
  -keystore /out/creospace.keystore -storetype PKCS12 -alias $alias -keyalg RSA -keysize 4096 -validity 10000 `
  -storepass $pass -keypass $pass -dname "CN=CREO SPACE, O=Creo Creators, L=Bengaluru, C=IN"
if ($LASTEXITCODE -ne 0) { throw 'keytool failed. Is Docker Desktop running?' }

$b64 = [Convert]::ToBase64String([IO.File]::ReadAllBytes((Join-Path $out 'creospace.keystore')))
$text = @"
Add these in GitHub: your repository > Settings > Secrets and variables > Actions > New repository secret

ANDROID_KEYSTORE_BASE64   = (the long text in keystore-base64.txt)
ANDROID_KEYSTORE_PASSWORD = $pass
ANDROID_KEY_ALIAS         = $alias
ANDROID_KEY_PASSWORD      = $pass

Keep this folder safe and private. It is in secrets\, which Git ignores.
"@
Set-Content (Join-Path $out 'keystore-base64.txt') $b64 -NoNewline
Set-Content (Join-Path $out 'github-secrets.txt') $text
Write-Host $text
Write-Host "Files: $out" -ForegroundColor Green
