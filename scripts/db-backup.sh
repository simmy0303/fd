#!/usr/bin/env bash
# Full backup of the bank database, verified, copied out of the container to data/backups/, keeping the newest $KEEP.
# Usage: scripts/db-backup.sh [database]     (default fdplanner). Schedule it daily (cron/launchd) for a real install.
set -euo pipefail
cd "$(dirname "$0")/.."
DB="${1:-fdplanner}"; KEEP="${KEEP:-14}"
CONTAINER="${MSSQL_CONTAINER:-fd-planner-sqlserver-1}"
set -a; . ./.env; set +a
STAMP="$(date -u +%Y%m%dT%H%M%SZ)"; FILE="$DB-$STAMP.bak"; IN="/var/opt/mssql/backup/$FILE"
sql() { docker exec -i -e SQLCMDPASSWORD="$MSSQL_SA_PASSWORD" "$CONTAINER" /opt/mssql-tools18/bin/sqlcmd -C -S localhost -U sa -b -h -1 "$@"; }
docker exec "$CONTAINER" mkdir -p /var/opt/mssql/backup
echo "• backing up $DB"
sql -Q "SET NOCOUNT ON; BACKUP DATABASE [$DB] TO DISK = N'$IN' WITH CHECKSUM, COMPRESSION, INIT, NAME = N'$DB full $STAMP'" >/dev/null
echo "• verifying"
sql -Q "RESTORE VERIFYONLY FROM DISK = N'$IN' WITH CHECKSUM" | grep -i 'valid'
mkdir -p data/backups
docker cp "$CONTAINER:$IN" "data/backups/$FILE" >/dev/null
docker exec "$CONTAINER" rm -f "$IN"
chmod 600 "data/backups/$FILE"
ls -1t data/backups/"$DB"-*.bak | tail -n +"$((KEEP + 1))" | xargs -r rm -f
echo "Backup: data/backups/$FILE ($(du -h "data/backups/$FILE" | cut -f1)); keeping the newest $KEEP."
