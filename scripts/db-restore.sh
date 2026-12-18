#!/usr/bin/env bash
# Restores a backup made by db-backup.sh into a database, then re-links the app login (fdp_app) to it.
# Usage: scripts/db-restore.sh data/backups/<file>.bak [database]
# Restoring over an existing database REPLACES it: stop the bank first. Restoring to a new name is a safe rehearsal.
set -euo pipefail
cd "$(dirname "$0")/.."
SRC="${1:?usage: scripts/db-restore.sh <backup.bak> [database]}"; DB="${2:-fdplanner}"
CONTAINER="${MSSQL_CONTAINER:-fd-planner-sqlserver-1}"
set -a; . ./.env; set +a
sql() { docker exec -i -e SQLCMDPASSWORD="$MSSQL_SA_PASSWORD" "$CONTAINER" /opt/mssql-tools18/bin/sqlcmd -C -S localhost -U sa -b -h -1 -W "$@"; }
EXISTS="$(sql -Q "SET NOCOUNT ON; SELECT COUNT(*) FROM sys.databases WHERE name = N'$DB'" | tr -d '[:space:]')"
if [ "$EXISTS" != "0" ] && [ "${FORCE:-}" != "1" ]; then
  read -r -p "Database $DB exists and will be REPLACED by $SRC. Type the database name to continue: " ans
  [ "$ans" = "$DB" ] || { echo "Cancelled."; exit 1; }
fi
IN="/var/opt/mssql/backup/restore-$$.bak"
docker exec "$CONTAINER" mkdir -p /var/opt/mssql/backup
docker cp "$SRC" "$CONTAINER:$IN" >/dev/null
docker exec -u 0 "$CONTAINER" chown mssql "$IN"
# Logical file names from the backup, moved to files named after the target database.
read -r DATA LOG < <(sql -Q "SET NOCOUNT ON; DECLARE @f TABLE (LogicalName nvarchar(128), PhysicalName nvarchar(260), Type char(1), FileGroupName nvarchar(128), Size numeric(20,0), MaxSize numeric(20,0), FileId bigint, CreateLSN numeric(25,0), DropLSN numeric(25,0), UniqueId uniqueidentifier, ReadOnlyLSN numeric(25,0), ReadWriteLSN numeric(25,0), BackupSizeInBytes bigint, SourceBlockSize int, FileGroupId int, LogGroupGUID uniqueidentifier, DifferentialBaseLSN numeric(25,0), DifferentialBaseGUID uniqueidentifier, IsReadOnly bit, IsPresent bit, TDEThumbprint varbinary(32), SnapshotUrl nvarchar(360)); INSERT @f EXEC('RESTORE FILELISTONLY FROM DISK = N''$IN'''); SELECT MAX(CASE WHEN Type='D' THEN LogicalName END) + ' ' + MAX(CASE WHEN Type='L' THEN LogicalName END) FROM @f")
echo "• restoring into $DB"
sql -Q "SET NOCOUNT ON; IF DB_ID(N'$DB') IS NOT NULL ALTER DATABASE [$DB] SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
RESTORE DATABASE [$DB] FROM DISK = N'$IN' WITH CHECKSUM, REPLACE, RECOVERY,
  MOVE N'$DATA' TO N'/var/opt/mssql/data/$DB.mdf', MOVE N'$LOG' TO N'/var/opt/mssql/data/${DB}_log.ldf';
ALTER DATABASE [$DB] SET MULTI_USER;" >/dev/null
sql -Q "SET NOCOUNT ON; USE [$DB]; IF USER_ID('fdp_app') IS NOT NULL AND SUSER_ID('fdp_app') IS NOT NULL ALTER USER fdp_app WITH LOGIN = fdp_app;" >/dev/null
docker exec "$CONTAINER" rm -f "$IN"
echo "Restored $SRC into $DB: $(sql -Q "SET NOCOUNT ON; USE [$DB]; SELECT CAST(COUNT(*) AS varchar) + ' customers, ' + (SELECT CAST(COUNT(*) AS varchar) FROM Deposits) + ' deposits' FROM Customers" | grep -v "Changed database" | tr -s ' ')"
