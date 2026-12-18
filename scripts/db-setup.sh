#!/usr/bin/env bash
# One-time (and after every upgrade) database setup for live mode, run as the database owner:
#   1. generates local secrets into .env if missing (app login password, first admin password)
#   2. applies the EF Core migrations to database "fdplanner" as sa (the owner)
#   3. creates/updates the least-privilege SQL login fdp_app (read + write data, no DDL) the app runs as
# Usage: scripts/db-setup.sh [database]   (default fdplanner; the demo uses fdplanner_demo and needs no setup)
set -euo pipefail
cd "$(dirname "$0")/.."
DB="${1:-fdplanner}"
CONTAINER="${MSSQL_CONTAINER:-fd-planner-sqlserver-1}"
[ -f .env ] || { echo "Create .env first: cp .env.example .env (and set MSSQL_SA_PASSWORD)"; exit 1; }
gen() { printf 'Fdp-%sA9' "$(openssl rand -hex 16)"; }   # meets SQL Server complexity: upper, lower, digit, symbol
grep -q '^FDP_APP_PASSWORD=' .env || { echo "FDP_APP_PASSWORD=$(gen)" >> .env; echo "• generated FDP_APP_PASSWORD in .env"; }
grep -q '^Bank__AdminPassword=' .env || { echo "Bank__AdminPassword=$(openssl rand -base64 18 | tr -d '/+=')" >> .env; echo "• generated Bank__AdminPassword in .env (first admin: user 'admin')"; }
set -a; . ./.env; set +a

export PATH="$HOME/.dotnet:$PATH" DOTNET_CLI_TELEMETRY_OPTOUT=1
OWNER="Server=${MSSQL_HOST:-127.0.0.1,1433};Database=$DB;User Id=sa;Password=$MSSQL_SA_PASSWORD;TrustServerCertificate=True;Encrypt=True"
echo "• applying EF Core migrations to $DB as the owner"
(cd backend && dotnet tool restore >/dev/null && dotnet tool run dotnet-ef database update --project src/Bank.Api --connection "$OWNER" 2>&1 | grep -E 'Done|Applying|No migrations|error' || true)

echo "• creating least-privilege login fdp_app on $DB"
docker exec -i -e SQLCMDPASSWORD="$MSSQL_SA_PASSWORD" "$CONTAINER" /opt/mssql-tools18/bin/sqlcmd -C -S localhost -U sa -b -h -1 <<SQL
SET NOCOUNT ON;
IF SUSER_ID('fdp_app') IS NULL CREATE LOGIN fdp_app WITH PASSWORD = '$FDP_APP_PASSWORD', CHECK_POLICY = ON;
ELSE ALTER LOGIN fdp_app WITH PASSWORD = '$FDP_APP_PASSWORD';
GO
USE [$DB];
IF USER_ID('fdp_app') IS NULL CREATE USER fdp_app FOR LOGIN fdp_app;
ALTER ROLE db_datareader ADD MEMBER fdp_app;
ALTER ROLE db_datawriter ADD MEMBER fdp_app;
SELECT CAST('fdp_app roles: ' + STRING_AGG(r.name, ', ') AS nvarchar(120)) FROM sys.database_role_members m
  JOIN sys.database_principals r ON r.principal_id = m.role_principal_id
  JOIN sys.database_principals u ON u.principal_id = m.member_principal_id WHERE u.name = 'fdp_app';
GO
SQL
echo "Done. Start the bank (live mode, https):"
echo "  dotnet run --project backend/src/Bank.Api -c Release --urls 'https://127.0.0.1:5443;http://127.0.0.1:5080'"
