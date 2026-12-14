<#
  CREO SPACE: one-time setup of the server on this Windows PC (Docker Desktop; public address added later with configure.ps1).
  Run from the project folder in PowerShell:   powershell -ExecutionPolicy Bypass -File deploy\windows\setup.ps1
  Safe to run again: it keeps an existing .env and just (re)starts the server.
#>
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..\..')
Set-Location $root

function Step($t) { Write-Host "`n== $t" -ForegroundColor Cyan }
function NewSecret([int]$bytes) {
  $b = New-Object byte[] $bytes
  [System.Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($b)
  return ([Convert]::ToBase64String($b) -replace '[+/=]', '')
}

Step 'Checking Docker Desktop'
try { docker version --format '{{.Server.Version}}' | Out-Null } catch {
  throw 'Docker Desktop is not running. Install it from https://www.docker.com/products/docker-desktop/, start it, wait for "Engine running", then run this again.'
}
Write-Host 'Docker is running.'

Step 'Settings (.env)'
if (Test-Path .env) {
  Write-Host '.env already exists; keeping it. Edit it in Notepad if you need to change something.'
} else {
  # The public address (ngrok, runbook step 6) and GitHub settings come later, with deploy\windows\configure.ps1.
  $envText = Get-Content .env.example -Raw
  $envText = $envText -replace '(?m)^POSTGRES_PASSWORD=.*$', "POSTGRES_PASSWORD=$(NewSecret 24)"
  $envText = $envText -replace '(?m)^JWT_SIGNING_KEY=.*$', "JWT_SIGNING_KEY=$(NewSecret 48)"
  # UTF-8 without BOM, LF line endings: what Docker Compose expects.
  [System.IO.File]::WriteAllText((Join-Path $root '.env'), ($envText -replace "`r`n", "`n"), (New-Object System.Text.UTF8Encoding $false))
  Write-Host '.env created with fresh random database password and signing key. Back it up somewhere safe (it is not in Git).'
}

Step 'Building and starting the server (first time takes a few minutes)'
docker compose up -d --build
if ($LASTEXITCODE -ne 0) { throw 'docker compose failed. Scroll up for the error.' }

Step 'Waiting for the API'
$ok = $false
for ($i = 0; $i -lt 60 -and -not $ok; $i++) {
  try { $ok = (Invoke-WebRequest -UseBasicParsing http://127.0.0.1:8080/health -TimeoutSec 5).Content -match 'Healthy' } catch { Start-Sleep 3 }
}
if (-not $ok) { docker compose logs --tail 60 api; throw 'The API did not become healthy. See the log above.' }
Write-Host 'API is healthy on this PC.'

$public = ((Get-Content .env) | Where-Object { $_ -like 'APP_PUBLIC_URL=*' }) -replace '^APP_PUBLIC_URL=', ''
if ($public -like 'http://localhost*') { Write-Host 'No public address yet (that comes in runbook step 6).' } else {
try {
  $r = Invoke-WebRequest -UseBasicParsing "$public/health" -TimeoutSec 15
  Write-Host "Reachable from the internet: $public" -ForegroundColor Green
} catch {
  Write-Warning "Not reachable at $public yet. Check: docker compose logs ngrok  (see docs\LAUNCH-RUNBOOK.md, steps 6-7)"
}
}

Step 'Keep this PC awake (a sleeping PC means the app is offline)'
if ((Read-Host 'Stop this PC from sleeping while plugged in? (y/n)') -eq 'y') {
  powercfg /change standby-timeout-ac 0
  powercfg /change hibernate-timeout-ac 0
  # Closing the lid does nothing while on power (instead of sleeping).
  powercfg /setacvalueindex SCHEME_CURRENT SUB_BUTTONS LIDACTION 0
  powercfg /setactive SCHEME_CURRENT
  Write-Host 'Done: no sleep, no hibernate, and closing the lid does nothing while plugged in.'
}

Step 'Nightly backup'
if ((Read-Host 'Back up the database and files every night at 2:30 AM? (y/n)') -eq 'y') {
  $action = New-ScheduledTaskAction -Execute 'powershell.exe' -Argument "-NoProfile -ExecutionPolicy Bypass -File `"$root\deploy\windows\backup.ps1`"" -WorkingDirectory $root
  $trigger = New-ScheduledTaskTrigger -Daily -At 2:30am
  Register-ScheduledTask -TaskName 'CREO SPACE backup' -Action $action -Trigger $trigger -Description 'Nightly CREO SPACE backup' -Force | Out-Null
  Write-Host "Scheduled. Backups go to $root\deploy\backups. Copy that folder to Google Drive / OneDrive / a USB drive regularly."
}

Write-Host "`nAll set. Open $public/health in a browser to double-check, then continue with docs\LAUNCH-RUNBOOK.md (step 5)." -ForegroundColor Green
Write-Host 'Remember in Docker Desktop: Settings > General > "Start Docker Desktop when you sign in" = on.'
