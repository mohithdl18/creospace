#!/usr/bin/env bash
# Restore a backup made by backup.sh:  deploy/restore.sh deploy/backups/db-XXXX.dump [deploy/backups/files-XXXX.tar.gz]
set -euo pipefail
source .env
DUMP=${1:?Usage: restore.sh <db.dump> [files.tar.gz]}
FILES=${2:-}
[ -f "$DUMP" ] || { echo "No such file: $DUMP"; exit 1; }
[ -z "$FILES" ] || [ -f "$FILES" ] || { echo "No such file: $FILES"; exit 1; }
read -r -p "This REPLACES the current database${FILES:+ and uploaded files}. Type RESTORE to continue: " ok
[ "$ok" = "RESTORE" ] || { echo "Aborted."; exit 1; }

docker compose stop api
docker compose exec -T db pg_restore -U "${POSTGRES_USER:-creospace}" -d "${POSTGRES_DB:-creospace}" --clean --if-exists --no-owner --single-transaction < "$DUMP"
if [ -n "$FILES" ]; then
  # A one-off api container mounts the same volumes; replace their contents with the archive.
  docker compose run --rm --no-deps -T --entrypoint sh api -c 'rm -rf /data/files/* /data/keys/* && tar xzf - -C /data' < "$FILES"
fi
docker compose start api
echo "Restore complete. Sign in and spot-check a project, a task's attachments and the audit log."
