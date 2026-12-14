#!/usr/bin/env bash
# Nightly backup: database dump + uploaded files + data-protection keys. Run from the repository root
# (cron example in HANDOVER.md). Copy deploy/backups off the server (rclone / S3 / another machine) for disaster recovery.
set -euo pipefail
source .env
STAMP=$(date +%Y%m%d-%H%M%S)
OUT=deploy/backups
mkdir -p "$OUT"

docker compose exec -T db pg_dump -U "${POSTGRES_USER:-creospace}" -d "${POSTGRES_DB:-creospace}" -Fc > "$OUT/db-$STAMP.dump"
# Through the api container, so it works whatever Docker named the volumes.
docker compose exec -T api tar czf - -C /data files keys > "$OUT/files-$STAMP.tar.gz"

# Sanity checks: a backup you can't read is not a backup.
docker compose exec -T db pg_restore --list < "$OUT/db-$STAMP.dump" > /dev/null
tar tzf "$OUT/files-$STAMP.tar.gz" > /dev/null

find "$OUT" -type f -mtime +14 -delete   # keep 14 days locally
echo "Backup written: $OUT/db-$STAMP.dump ($(du -h "$OUT/db-$STAMP.dump" | cut -f1)), $OUT/files-$STAMP.tar.gz ($(du -h "$OUT/files-$STAMP.tar.gz" | cut -f1))"
