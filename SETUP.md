# Install, set up and run

Digital Savings & Fixed Deposit Portal: ASP.NET Core 8 Web API + React (TypeScript) + SQL Server 2022.
This file is the short path from a fresh copy to a running bank. `README.md` has the full detail.

> **Secrets:** `.env` and `data/` are git-ignored and never committed: every installation creates its own.

## 1. Install the prerequisites (once)

| Tool | Version | How |
|---|---|---|
| .NET SDK | 8.0.x | https://dotnet.microsoft.com/download/dotnet/8.0, or `curl -fsSL https://dot.net/v1/dotnet-install.sh \| bash -s -- --channel 8.0` (then add `~/.dotnet` to `PATH`) |
| Docker | any recent | Docker Desktop, or on a Mac `brew install colima docker docker-compose` then `colima start --vz-rosetta --memory 6` |
| Node.js | 20+ | `brew install node` or https://nodejs.org |
| Python 3 | any | only for `scripts/demo.sh` (macOS: `xcode-select --install`) |

Check: `dotnet --version` prints `8.0.x`, `node --version` prints `v20` or later, `docker ps` works.

On Apple Silicon, SQL Server runs under Rosetta (Microsoft publishes it for amd64 only); the `--vz-rosetta` flag
above handles that.

## 2. Get the code and configure

```bash
git clone https://github.com/simmy0303/fd.git fd-planner && cd fd-planner
cp .env.example .env
```

Edit `.env` and set `MSSQL_SA_PASSWORD` to a strong local value (8+ characters with upper case, lower case, a digit
and a symbol). `.env` holds local secrets: never share or commit it.

## 3. Start SQL Server

```bash
docker compose up -d
docker compose ps        # wait until the sqlserver service shows "healthy" (about 20 s)
```

## 4. Install dependencies and build

```bash
dotnet tool restore                                   # dotnet-ef (local tool)
dotnet build backend/src/Bank.Api -c Release          # restores NuGet packages and builds the API
(cd frontend && npm ci && npm run lint && npm run build)   # the API serves frontend/dist
```

## 5. Run the tests (optional, recommended)

```bash
dotnet test backend/tests/Planner.Tests -c Release    # 45 xUnit tests; each uses its own throw-away database
```

## 6. Run it

### Option A: live mode (the real bank, empty to start)

```bash
./scripts/db-setup.sh              # applies migrations to "fdplanner", creates login fdp_app,
                                   # writes FDP_APP_PASSWORD and Bank__AdminPassword into .env if missing
dotnet dev-certs https --trust     # once; trusts the local HTTPS development certificate
dotnet run --project backend/src/Bank.Api -c Release --urls "https://127.0.0.1:5443;http://127.0.0.1:5080"
```

Open https://127.0.0.1:5443.
- Customers: **Open an account** to register, then sign in.
- Admin: user `admin`, password = `Bank__AdminPassword` in `.env`. In live mode an admin must turn on two-step
  sign-in (Security tab, scan the QR code with an authenticator app) before the admin screens open.
- E-mails (confirmation, password reset, alerts) are written to `data/mail/*.eml` until SMTP is configured in `.env`.
- Sessions sign out after 15 minutes without activity.

### Option B: demo mode (sample customers, movable business date)

```bash
dotnet run --project backend/src/Bank.Api -c Release --urls http://127.0.0.1:5090 --Bank:Mode=demo
```

Open http://127.0.0.1:5090. Demo sign-ins (fictional): `asha` / `asha-demo-2026`, `meera` / `meera-demo-2026`,
`ravi` / `ravi-demo-2026`, admin `admin` / `admin-demo-2026`. Demo mode uses its own database, `fdplanner_demo`.

Scripted walkthrough, in a second terminal while demo mode runs:

```bash
./scripts/demo.sh http://127.0.0.1:5090    # ends with "Demo complete." (23 checks)
```

### Option C: everything in containers

After step 6A's `./scripts/db-setup.sh`:

```bash
mkdir -p data/certs
dotnet dev-certs https -ep data/certs/bank.pfx -p "<choose a password>"
# put the same password in .env as CERT_PASSWORD
docker compose --profile app up -d --build
docker compose --profile app ps            # bank service shows "healthy"
```

Open https://localhost:8443.

## 7. Everyday commands

| Task | Command |
|---|---|
| Stop the app | `Ctrl+C` in its terminal |
| Stop SQL Server | `docker compose stop` |
| Health check | `curl http://127.0.0.1:5080/api/health/ready` (200 = ready, 503 lists problems) |
| Back up the database | `./scripts/db-backup.sh` (copies to `data/backups/`, keeps 14) |
| Restore a backup | `./scripts/db-restore.sh <file> [database]` |
| Apply new migrations | `./scripts/db-setup.sh` |
| Wipe all local data | `docker compose down -v` (deletes the SQL Server volume: irreversible) |

## 8. Troubleshooting

- **Login failed for user 'sa'**: `MSSQL_SA_PASSWORD` in `.env` doesn't match the one the container was first created
  with. Either use the original value, or `docker compose down -v` (deletes all data) and start again.
- **Browser warns about the certificate**: run `dotnet dev-certs https --trust` and restart the browser.
- **Port in use**: change the `--urls` ports in the run command.
- **Admin screens say "Bank staff must use two-step sign-in"**: expected in live mode; set it up on the Security tab.
- **`dotnet` not found**: add `~/.dotnet` to `PATH` (`export PATH="$HOME/.dotnet:$PATH"`).

## Where things are

- `backend/src/Bank.Api` Web API (EF Core migrations in `Migrations/`)
- `backend/tests/Planner.Tests` unit and integration tests
- `frontend/` React + TypeScript UI
- `sql/` schema script and the FD maturity, interest accrual and customer deposit summary queries
- `docs/ARCHITECTURE.md` architecture note
