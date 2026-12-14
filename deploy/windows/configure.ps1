<#
  Change server settings in .env and restart what's needed. Pass only what you want to change, e.g.
    powershell -ExecutionPolicy Bypass -File deploy\windows\configure.ps1 -NgrokAuthToken 2abc... -PublicUrl https://your-name.ngrok-free.app
    powershell -ExecutionPolicy Bypass -File deploy\windows\configure.ps1 -TailscaleAuthKey tskey-auth-...   (Appendix A only)
    powershell -ExecutionPolicy Bypass -File deploy\windows\configure.ps1 -TunnelToken eyJh...                (Appendix B only)
    powershell -ExecutionPolicy Bypass -File deploy\windows\configure.ps1 -GitHubRepo owner/name -GitHubToken github_pat_...
    powershell -ExecutionPolicy Bypass -File deploy\windows\configure.ps1 -SmtpHost smtp.gmail.com -SmtpUser you@gmail.com -SmtpPassword "app password" -SmtpFrom "CREO SPACE <you@gmail.com>"
#>
param([string]$NgrokAuthToken, [string]$TailscaleAuthKey, [string]$TunnelToken, [string]$PublicUrl, [string]$GitHubRepo, [string]$GitHubToken,
      [string]$SmtpHost, [string]$SmtpUser, [string]$SmtpPassword, [string]$SmtpFrom)
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..\..')
Set-Location $root
if (-not (Test-Path .env)) { throw 'No .env yet. Run deploy\windows\setup.ps1 first.' }
$text = [System.IO.File]::ReadAllText((Join-Path $root '.env'))

function Set-Key([string]$key, [string]$value) {
  $safe = $value.Replace('$', '$$')   # -replace treats $ in the replacement specially
  if ($script:text -match "(?m)^$key=") { $script:text = $script:text -replace "(?m)^$key=.*$", "$key=$safe" }
  else { $script:text = $script:text.TrimEnd("`n") + "`n$key=$value`n" }
  Write-Host "  $key updated"
}
if ($PSBoundParameters.ContainsKey('NgrokAuthToken')) {
  Set-Key 'NGROK_AUTHTOKEN' $NgrokAuthToken.Trim(); Set-Key 'COMPOSE_PROFILES' ($(if ($NgrokAuthToken) { 'ngrok' } else { '' }))
}
if ($PSBoundParameters.ContainsKey('TailscaleAuthKey')) {
  if ($TailscaleAuthKey -and $TailscaleAuthKey -notlike 'tskey-*') { throw 'That does not look like a Tailscale auth key (it starts with tskey-).' }
  Set-Key 'TAILSCALE_AUTHKEY' $TailscaleAuthKey.Trim(); Set-Key 'COMPOSE_PROFILES' ($(if ($TailscaleAuthKey) { 'funnel' } else { '' }))
}
if ($PSBoundParameters.ContainsKey('TunnelToken')) { Set-Key 'CLOUDFLARE_TUNNEL_TOKEN' $TunnelToken.Trim(); Set-Key 'COMPOSE_PROFILES' ($(if ($TunnelToken) { 'tunnel' } else { '' })) }
if ($PublicUrl) {
  if ($PublicUrl -notmatch '^https://') { throw 'The public URL must start with https://' }
  Set-Key 'APP_PUBLIC_URL' $PublicUrl.TrimEnd('/')
}
if ($PSBoundParameters.ContainsKey('GitHubRepo')) { Set-Key 'UPDATES_GITHUB_REPO' $GitHubRepo.Trim() }
if ($PSBoundParameters.ContainsKey('GitHubToken')) { Set-Key 'UPDATES_GITHUB_TOKEN' $GitHubToken.Trim() }
if ($SmtpHost) { Set-Key 'SMTP_HOST' $SmtpHost }
if ($SmtpUser) { Set-Key 'SMTP_USER' $SmtpUser }
if ($SmtpPassword) { Set-Key 'SMTP_PASSWORD' $SmtpPassword }
if ($SmtpFrom) { Set-Key 'SMTP_FROM' $SmtpFrom }

[System.IO.File]::WriteAllText((Join-Path $root '.env'), ($text -replace "`r`n", "`n"), (New-Object System.Text.UTF8Encoding $false))
Write-Host 'Applying...'
docker compose up -d --remove-orphans
if ($LASTEXITCODE -ne 0) { throw 'docker compose failed; see above.' }
docker compose ps
if ($script:text -match '(?m)^COMPOSE_PROFILES=ngrok') {
  if ($script:text -notmatch '(?m)^APP_PUBLIC_URL=https://') { Write-Warning 'ngrok needs the address too: add -PublicUrl https://<your dev domain> (runbook step 6).' }
  Start-Sleep 8
  Write-Host "`nngrok:" -ForegroundColor Cyan
  docker compose logs --tail 15 ngrok
}
if ($script:text -match '(?m)^COMPOSE_PROFILES=funnel') {
  Start-Sleep 8
  Write-Host "`nTailscale Funnel status:" -ForegroundColor Cyan
  docker compose exec funnel tailscale funnel status
}
