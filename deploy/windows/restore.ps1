<#
  CREO SPACE restore (Windows). Both files must be in deploy\backups.
    powershell -ExecutionPolicy Bypass -File deploy\windows\restore.ps1 db-XXXX.dump [files-XXXX.tar.gz]
#>
param([Parameter(Mandatory)][string]$DbDump, [string]$FilesArchive)
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..\..')
Set-Location $root
$DbDump = Split-Path $DbDump -Leaf
if (-not (Test-Path "deploy\backups\$DbDump")) { throw "Not found: deploy\backups\$DbDump" }
if ($FilesArchive) { $FilesArchive = Split-Path $FilesArchive -Leaf; if (-not (Test-Path "deploy\backups\$FilesArchive")) { throw "Not found: deploy\backups\$FilesArchive" } }
$db = 'creospace'; $user = 'creospace'
foreach ($line in Get-Content .env) {
  if ($line -like 'POSTGRES_DB=*') { $db = $line.Substring(12) }
  if ($line -like 'POSTGRES_USER=*') { $user = $line.Substring(14) }
}
if ((Read-Host 'This REPLACES the current database (and files, if given). Type RESTORE to continue') -ne 'RESTORE') { Write-Host 'Aborted.'; exit 1 }

docker compose stop api
docker compose exec -T db pg_restore -U $user -d $db --clean --if-exists --no-owner --single-transaction "/backups/$DbDump"
if ($LASTEXITCODE -ne 0) { docker compose start api; throw 'Database restore failed; the previous data is unchanged (single transaction).' }
if ($FilesArchive) {
  docker compose run --rm --no-deps -T -v "${root}\deploy\backups:/backups:ro" --entrypoint sh api -c "rm -rf /data/files/* /data/keys/* && tar xzf /backups/$FilesArchive -C /data"
}
docker compose start api
Write-Host 'Restore complete. Sign in and spot-check a project, a task attachment and the audit log.'
