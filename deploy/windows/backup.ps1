<#
  CREO SPACE backup (Windows): database dump + uploaded files + keys into deploy\backups.
  Keeps 14 days. Copy deploy\backups somewhere else (cloud drive / USB) for real protection.
#>
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..\..')
Set-Location $root
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
New-Item -ItemType Directory -Force deploy\backups | Out-Null
$db = 'creospace'; $user = 'creospace'
foreach ($line in Get-Content .env) {
  if ($line -like 'POSTGRES_DB=*') { $db = $line.Substring(12) }
  if ($line -like 'POSTGRES_USER=*') { $user = $line.Substring(14) }
}

# Written inside the containers to the shared deploy\backups folder: no binary data passes through PowerShell.
docker compose exec -T db pg_dump -U $user -d $db -Fc -f "/backups/db-$stamp.dump"
if ($LASTEXITCODE -ne 0) { throw 'Database dump failed.' }
docker compose exec -T api tar czf "/tmp/files-$stamp.tar.gz" -C /data files keys
docker compose cp "api:/tmp/files-$stamp.tar.gz" "deploy\backups\files-$stamp.tar.gz"
docker compose exec -T api rm -f "/tmp/files-$stamp.tar.gz"

# A backup you can't read is not a backup.
docker compose exec -T db pg_restore --list "/backups/db-$stamp.dump" | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'The new database backup could not be read.' }

Get-ChildItem deploy\backups -File | Where-Object { $_.LastWriteTime -lt (Get-Date).AddDays(-14) } | Remove-Item
"$(Get-Date -Format s) backup ok: db-$stamp.dump, files-$stamp.tar.gz" | Add-Content deploy\backups\backup.log
Write-Host "Backup written: deploy\backups\db-$stamp.dump and files-$stamp.tar.gz"
