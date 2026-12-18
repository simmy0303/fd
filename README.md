# Liquid vs. fixed-deposit planner (.NET 8 + React)

> **Setup:** see [SETUP.md](SETUP.md) for install, setup and run steps.

An evaluated decision system that advises a banking customer how much to keep liquid and how much to put into
fixed deposits (FDs), and over which maturities. **.NET owns balances, booking and maturity payouts.** The planner
only advises, and money moves only through a server-priced quote followed by explicit customer confirmation.
It runs in two modes:
- **Live** (default): a working bank. People open their own account (registration), sign in over HTTPS, reset a
  forgotten password by e-mailed link and change it; the business date is today's date in India and end-of-day
  processing follows the calendar; TDS is deducted from FD interest; the app connects to SQL Server as a
  least-privilege login; the first admin comes from configuration. No demo data.
- **Demo** (`--Bank:Mode=demo`): fictional customers on synthetic history, published demo sign-ins and a simulated
  business date an admin can move, for the walkthrough and `scripts/demo.sh`.

Customers can only reach their own accounts; admins see every customer, every FD, the total-deposits report and the
TDS register, publish rates and run end-of-day processing.

It covers the portal brief end to end: savings dashboard with cash deposit/withdrawal, FD opening with maturity
calculation and premature-withdrawal penalty, a scheduled end-of-day job that pays maturities and accrues/credits savings
interest, an admin panel, SQL Server schema (EF Core migrations) plus the three SQL queries, xUnit tests, an
architecture note ([docs/ARCHITECTURE.md](docs/ARCHITECTURE.md)) and a scripted demo.

The planner's model and evaluation are built on **synthetic** data (seeded simulator, described below); every evaluation
result in this README is a statement about that simulation, not about real customers.

```
backend/
  src/Planner.Core     planner: recurring detection, scenario engine, ladder optimiser, explanations,
                       baseline + fallback rules, synthetic data generator, shared FD interest maths
  src/Planner.Eval     reproducible evaluation: fits priors, calibrates, scores forecasts & decisions
  src/Bank.Api         ASP.NET Core minimal API: Identity sign-in, EF Core 8 on SQL Server (Migrations/), quote → confirm
                       booking, cash in/out, premature withdrawal, end-of-day job, admin reports, rate card, /plan
  tests/Planner.Tests  45 xUnit tests: planner, SQL Server transactions/rollback/concurrency, interest, SQL reports, HTTP
frontend/              Vite + React + TypeScript UI (served by Bank.Api from frontend/dist)
model/priors.json      the fitted "model" loaded for local inference (written by Planner.Eval)
eval/                  results.json + RESULTS.md (full tables)
sql/                   schema.sql (generated from the migrations) + the three report/accrual queries the API runs
docker-compose.yml     local SQL Server 2022 (official Microsoft image)
docs/ARCHITECTURE.md   components, data model, transactions, scheduled job, security
docs/DESIGN.md         planner: approaches considered, choice, data split
scripts/db-setup.sh    live-mode database setup: migrations as owner + least-privilege login fdp_app
scripts/db-backup.sh   verified, compressed full backup to data/backups (keeps 14); db-restore.sh restores one
Dockerfile             production image (UI + API, health check); docker-compose.yml runs it with --profile app
.github/workflows/ci.yml  CI: tests on SQL Server 2022, frontend lint/build, image build
scripts/demo.sh        repeatable, authenticated API demo (scripts/show_plan.py pretty-prints plans)
```

## Start it on an M1/M2/M3 Mac

Prerequisites (once):
- **.NET 8 SDK for macOS Arm64**, from https://dotnet.microsoft.com/download/dotnet/8.0 ("macOS Arm64 installer"), or
  without admin rights: `curl -fsSL https://dot.net/v1/dotnet-install.sh | bash -s -- --channel 8.0` (installs to
  `~/.dotnet`; add it to `PATH`). Check `dotnet --version` prints `8.0.x`.
- **Docker** for SQL Server: Docker Desktop, or `brew install colima docker docker-compose` then
  `colima start --vz-rosetta --memory 6`. Microsoft publishes SQL Server for amd64 only; Apple Silicon runs it under Rosetta.
- **Node 20+**, e.g. `brew install node`.
- **Python 3** (only for `scripts/demo.sh` output). It comes with the Xcode command line tools: `xcode-select --install`.
- NuGet packages (EF Core 8.0.34, Identity, xUnit) restore from nuget.org; `dotnet-ef` is a local tool (`.config/dotnet-tools.json`).

```bash
cd fd-planner

# 0. SQL Server 2022 in Docker. Pick a local sa password first (8+ chars, upper, lower, digit, symbol).
cp .env.example .env            # then edit MSSQL_SA_PASSWORD in .env
docker compose up -d            # wait until `docker compose ps` shows "healthy" (~20 s)

# 1. Backend tests (45, xUnit, against the real SQL Server; each test uses its own throw-away database)
dotnet test backend/tests/Planner.Tests -c Release

# 2. Frontend lint + build (the API serves frontend/dist)
(cd frontend && npm ci && npm run lint && npm run build)
```

**Live mode (the real bank)**

```bash
# 3. Database setup as the owner (repeat after upgrades): generates FDP_APP_PASSWORD and Bank__AdminPassword into .env
#    if missing, applies the EF Core migrations to "fdplanner", creates login fdp_app (read/write data, no DDL).
./scripts/db-setup.sh

# 4. Trust the ASP.NET Core development certificate once (asks for your macOS password), then start over HTTPS.
dotnet dev-certs https --trust
dotnet run --project backend/src/Bank.Api -c Release --urls "https://127.0.0.1:5443;http://127.0.0.1:5080"
open https://127.0.0.1:5443    # http:// redirects to https://; "Open an account" to register; admin = user "admin"
```

The admin password is `Bank__AdminPassword` in your `.env` (change it after first sign-in with **Change password**).
Password-reset e-mails go to `data/mail/*.eml` until you set `Email__Smtp__Host` and friends (see `.env.example`);
`Email__PublicBaseUrl` sets the host used in reset links. In production run with `ASPNETCORE_ENVIRONMENT=Production`
(adds HSTS), a real certificate (`Kestrel__Certificates__Default__Path`), and secrets from the environment or a secret
store rather than `.env`.

**Backups.** `./scripts/db-backup.sh` makes a compressed full backup with checksums, verifies it, copies it to
`data/backups/` (mode 600) and keeps the newest 14; schedule it daily. `./scripts/db-restore.sh <file> [database]`
restores one (asks you to type the database name before replacing an existing one) and re-links `fdp_app`. Rehearse
by restoring into a new name, e.g. `fdplanner_restore_check`.

**CI.** `.github/workflows/ci.yml` runs the 45 tests against a SQL Server 2022 service container, lints and builds
the frontend, and builds the image, on pushes to `main` and on pull requests.

**Run in containers.** After `scripts/db-setup.sh`, put a certificate at `data/certs/bank.pfx` and its password in
`.env` as `CERT_PASSWORD` (locally: `dotnet dev-certs https -ep data/certs/bank.pfx -p <password>`), then
`docker compose --profile app up -d --build` and open https://localhost:8443. HSTS is not sent to `localhost`/`127.0.0.1` (ASP.NET Core excludes them); it is on for real host names. Alert and reset e-mails land in the container's `/srv/data/mail` until SMTP is set. The image runs as a non-root user in
Production (HSTS on), connects as `fdp_app`, and keeps keys and mail in the `bank-data` volume.

**Demo mode (synthetic customers, movable date)**

```bash
LEDGER_FAULT_SENTINEL="$PWD/data/FAIL_WRITES" \
  dotnet run --project backend/src/Bank.Api -c Release --urls http://127.0.0.1:5090 --Bank:Mode=demo
./scripts/demo.sh http://127.0.0.1:5090   # second terminal; ends with "Demo complete." (23 ✓, 0 ✗)
open http://127.0.0.1:5090
```

Demo mode uses its own database, `fdplanner_demo`, created on first start as `sa` (local only), seeded with the demo
customers and sign-ins. `LEDGER_FAULT_SENTINEL` is optional and only for the demo: while the named file exists, every
write fails just before COMMIT, which lets `demo.sh` show the rollback.

Configuration (environment, `.env`, or `--Key=value`): `Bank:Mode` (live|demo), `Bank:Database`, `Bank:RequireHttps`
(default on in live), `Bank:Registration`, `Bank:AdminUser`/`Bank:AdminPassword`/`Bank:AdminEmail`, `Tax:*` (TDS rates
and thresholds), `Email:*`, `EndOfDay:IntervalMinutes`, `ConnectionStrings:Bank` (any SQL Server).

Optional, to reproduce the evaluation (~100 s; `--quick` runs a small version in ~20 s). It rewrites `model/priors.json`
and `eval/*` with the same numbers:

```bash
dotnet run --project backend/src/Planner.Eval -c Release -- --out eval --model model/priors.json
```

Schema changes: edit `BankDb.cs`, then `dotnet tool run dotnet-ef migrations add <Name> --project backend/src/Bank.Api`
and regenerate `sql/schema.sql` with `dotnet tool run dotnet-ef migrations script --idempotent -o sql/schema.sql --project backend/src/Bank.Api`.

### 90-second walkthrough (UI)

1. Sign in as **`asha`**. Set *Maximum lock-up* to 24 months, add *School admission ₹3,00,000 on 1 Aug 2026*, then click
   **Recompute plan**. "What changed and why" explains the new ladder: ₹2,13,000 FD-6M maturing on 5 Jul (before the
   fee) + ₹1,07,000 FD-24M. The risk panel shows the requested 5% next to the plan's and all-liquid's *estimated* risk.
2. Click **Book this plan (2 deposits, one confirmation)** → **Get quote**. The bank prices both deposits. Tick the one
   consent box → **Confirm all 2 deposits**. Both FDs appear, with one ₹3,20,000 debit.
3. Sign out, then sign in as **`admin`**. Change a rate and **Publish new rate card** (v2). Earlier cards stay listed;
   **Advance 6 months** pays FD-6M out once, on its original 6.40%.
4. Sign in as **`ravi`**: keep everything liquid, with the raised *effective search limit* explained. Sign in as **`meera`**:
   the sparse-history fallback, labelled as a separate rule. The **Evaluation** tab compares requested tolerance with
   observed shortfalls (2% vs 5%).
5. As **`asha`**, use **Deposit or withdraw cash** (a withdrawal above the balance is refused), and **Withdraw early…** on
   an active FD: the dialog shows days held, the penalised rate, the payout and the interest given up, and needs a tick
   before **Confirm early withdrawal**.
6. As **`admin`**: **Customers & total deposits** (customer-wise summary), **Fixed deposits** (filter by status; maturity
   value computed in SQL next to the booked value) and **End-of-day runs** (scheduled, manual and clock-advance runs).

### Demo sign-ins (fictional, demo mode only)

| Username | Password | Role |
|---|---|---|
| `asha` | `asha-demo-2026` | customer: salaried, steady surplus (ladder + school-fee demo) |
| `ravi` | `ravi-demo-2026` | customer: freelancer with a thin cushion (keep-liquid case) |
| `meera` | `meera-demo-2026` | customer: 45 days of history (sparse-history fallback) |
| `admin` | `admin-demo-2026` | admin: rate card, business date, settlement, demo reset |

These are fictional demo credentials, published on purpose. They are created once as ASP.NET Core Identity users in
SQL Server (`AspNetUsers`, `AspNetRoles`, `AspNetUserClaims`); only PBKDF2 hashes are stored. The SQL Server `sa`
password is a local value in your git-ignored `.env`. There are no other secrets in the repo.

Seeds are fixed. Two full runs produced identical `eval/RESULTS.md`. The committed `eval/` and `model/` artifacts come from that verified run. The later banking, storage, auth and UI changes (including plan booking) don't touch forecasting or optimisation, so the evaluation was not rerun. The test `Planner regression: Asha demo plans match the published README numbers` guards that.

## Banking side: access control, persistence, money movements

More detail, including the data model, in [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md).

**Accounts (live mode).** *Open an account* creates an Identity user (unique username and e-mail, password of at least 12
characters, length over composition rules per NIST SP 800-63B) and a savings customer `C000001…` with a zero balance;
date of birth is required (18+), PAN optional. *Forgot your password?* always answers the same, so it never reveals
which e-mails have accounts; the e-mailed link carries an Identity reset token valid for one day and works once.
Signed-in users can change their password. A welcome e-mail carries an e-mail confirmation link (the Security tab can
resend it). **Two-step sign-in** (Security tab): an authenticator app (RFC 6238 TOTP, any standard app) adds a 6-digit
code to every sign-in; turning it on shows 10 single-use recovery codes; turning it off needs the password. Changing
the password or 2FA signs out other sessions within a minute and cancels earlier e-mailed links (security stamp).

**Audit log.** Every sign-in (success, failure, lockout, 2FA step), account and security change, and every customer or
admin request that changes something (cash, quotes, bookings, early withdrawals, profile, rates, end-of-day) is written
to `AuditEvents` with user, IP, route, target and outcome, including refused requests. Customers see their own recent
activity on the Security tab; admins search all of it on the **Audit log** tab (`GET /api/admin/audit?actor=`).

**Maturity instructions.** Each active FD has an instruction, changeable until maturity: *pay out* (default),
*renew principal* (interest to savings) or *renew all*. At settlement the bank pays the maturity amount less TDS, then
renews on the same product at the rate card in force, starting on the maturity date, as a new deposit linked both ways
(`RenewedFrom`/`RenewedTo`) with its own booking entry; a long catch-up renews repeatedly. If the product is withdrawn or
the amount is out of range, the money stays in savings and the alert says why.

**Nominee.** One nominee per customer (name, relationship, date of birth; a guardian when the nominee is under 18),
added, changed or cancelled on the account panel and shown to admins.

**Transaction alerts.** Cash in/out, FD bookings, maturities and renewals, early withdrawals and nominee changes write an
alert row in the same transaction as the movement (transactional outbox, `Notifications`). A background sender
e-mails pending alerts every 15 s to the address on the customer's sign-in, claiming rows with `UPDLOCK, READPAST`
so several app instances never send one twice; failures retry up to 5 times. Customers without an address are
marked skipped.

**Admin access control.** *Manage…* on a customer shows sign-in, e-mail and 2FA status, KYC and nominee, and can
**block sign-in** (reason required, recorded in the audit log; ends open sessions within a minute) or restore it.
A blocked customer sees "blocked by the bank", not the lockout message. Their money is untouched.

**Hardening.** Every response carries a Content-Security-Policy (`default-src 'self'`, `frame-ancestors 'none'`),
`X-Frame-Options: DENY`, `nosniff`, `Referrer-Policy: no-referrer` (keeps tokens in e-mailed links out of Referer)
and a Permissions-Policy; API responses are `Cache-Control: no-store`; request bodies over 64 KB get 413; the Server
header is off. Behind a proxy set `Bank:TrustedProxies` so client IPs (rate limits, audit) and https come from
X-Forwarded-*.

**Interest and TDS certificate.** *Interest certificate* on the tax panel opens a printable page for a financial
year: FD interest paid per deposit with TDS, savings interest credited, totals, full PAN, section reference. Save it as
PDF from the browser (`GET /api/customers/{id}/certificate?fy=2026`).

**Session limits.** Live sessions end after 15 minutes without keyboard or pointer input (`Bank:SessionIdleMinutes`),
with a one-minute warning and *Stay signed in*; the server cookie also expires after 15 idle minutes and every session
ends after 12 hours. Idle is measured in the browser because background refreshes would otherwise keep a session alive.

**Staff two-step sign-in.** In live mode admin endpoints answer 403 (`admin_2fa_required`) until the admin turns on
two-step sign-in on the Security tab (`Bank:RequireAdminTwoFactor`, on by default in live, off in demo). The setup shows
a QR code for the authenticator app, as well as the key.

**Sessions.** A sign-in from an address not used for a successful sign-in in the last 180 days e-mails the customer
(through the alert outbox). *Sign out everywhere else* on the Security tab ends every other session within a minute.

**Closing an account.** Security tab → *Close my account*: password and an explicit tick, and only with a zero balance
and no active FD, so no money is stranded. Records are kept; sign-in is blocked with a "closed" message and an admin
cannot restore it. The customer gets a closure e-mail.

**Operations.** `GET /api/health/ready` returns 200 only when the database is reachable, the schema is current and
(live) end-of-day ran in the last 26 hours, else 503 with reasons; health paths answer on http for load-balancer
probes. The image's Docker HEALTHCHECK uses it. Signed-in API use is limited to 300 requests a minute per user.

**Statement download.** *Download statement* on the account gives the last 90 days as CSV (*Other dates…* or `?from=&to=` for any
period) with the balance after each line; text cells are quoted and formula-like values are defused (CSV injection).

Data-protection keys persist in `data/keys`, so cookies and links survive restarts. HTTPS is required in live mode (`Secure` cookie, http→https redirect, HSTS in Production).

**Database login.** `scripts/db-setup.sh` applies migrations as the owner and creates `fdp_app` with only
`db_datareader` + `db_datawriter`; the app runs as `fdp_app` (health logs show the login) and checks at startup that no
migrations are pending instead of applying them.

**Business date.** Live: today's date in Asia/Kolkata. The first write or clock read on a new day runs end-of-day for
the days passed in the same transaction (maturities, daily accrual, monthly credit), and the hourly job does the same;
it cannot be moved by hand (409). Demo: simulated, starts 5 Jan 2026, moved by the admin.

**TDS on FD interest** (Income-tax Act 2025 s.393(1), formerly s.194A, thresholds in force since 1 Apr 2025): when FD
interest is paid (maturity or early withdrawal) the bank adds it to the customer's FD interest for that financial
year (April–March). Within ₹50,000 (₹1,00,000 if the customer is 60+ in that year) nothing is deducted; above it, 10% of
the year's interest (20% without a PAN) less TDS already deducted, rounded to the rupee. A Form 15G/15H declaration for
the year stops deduction. The payout is credited gross and TDS is a separate `tds` ledger debit; every payment is in
`TdsRecords` (customer tax summary, admin TDS register). Savings-account interest has no TDS. Rates and thresholds are
configuration (`Tax:*`), not code.

**Access control** uses ASP.NET Core Identity (EF Core stores in SQL Server) with its cookie. The cookie is HttpOnly
with `SameSite=Strict`, which is the CSRF mitigation since the UI and API share one origin. API calls get 401/403
instead of redirects. Five wrong passwords lock an account for 5 minutes (HTTP 423), and sign-in is rate-limited per
IP (20/minute, HTTP 429).
- `customer` policy: every `/api/customers/{id}/…` route passes through an endpoint filter that compares `{id}` with the
  signed-in user's `customer_id` claim. Anything else gets 403.
- `admin` policy: every `/api/admin/…` route (customers, deposits, report, jobs, rates, clock, reset). Admins cannot
  call customer routes.
- Tested over real HTTP (Kestrel on a random port, real SQL Server): signed-out requests get 401, Asha gets 403 on all
  of Ravi's resources, customers get 403 on every admin endpoint, admin gets 403 on customer routes, lockout works, and
  requests after sign-out get 401.

**Persistence: SQL Server 2022 through EF Core 8** (`Microsoft.EntityFrameworkCore.SqlServer` 8.0.34). The schema is
the migrations in `backend/src/Bank.Api/Migrations` (`InitialCreate`, `CashRequestId`, `LiveBanking`), applied by `scripts/db-setup.sh` in live mode and at startup in demo mode;
[`sql/schema.sql`](sql/schema.sql) is the same schema as an idempotent script. Money is `decimal(18,2)`, rates
`decimal(9,6)`.

| Table | Holds |
|---|---|
| `Customers` | profile + savings balance (`CHECK (SavingsBalance >= 0)`), opened-on, date of birth, PAN (unique), Form 15G/15H year |
| `TdsRecords` | one row per FD interest payment: financial year, interest, rate, TDS, basis (unique per deposit) |
| `LedgerEntries` | every statement line, typed `activity` / `cash_deposit` / `cash_withdrawal` / `fd_booking` / `fd_maturity` / `fd_premature` / `savings_interest` / `tds`; filtered unique indexes allow one booking entry and **one payout per deposit** (maturity or early, never both) |
| `Deposits` | contractual terms copied at booking (rate, interest, maturity amount, rate-card version), status `Active` / `Matured` / `Closed`, payout date and amount |
| `Quotes`, `QuoteLegs` | server-priced quotes, status `open` / `booked` / `invalidated`, expiry; they survive restarts |
| `RateCards`, `RateProducts` | every published rate-card version (FD rates, savings rate, premature penalty) |
| `SavingsAccruals` | one row per customer per day: closing balance, rate, interest (6 dp) |
| `InterestCredits` | one row per customer per month credited (primary key forbids a second credit) |
| `JobRuns` | audit of every end-of-day run |
| `BankSettings` | single row: business date, deposit counter, current rate card, last accrual date |
| `AspNet*` | Identity users, roles, claims |

- **Initialisation is reproducible.** A new database is seeded from the deterministic generator (`DemoSeed`), and two
  fresh databases export identically (tested).
- **One transaction per money movement.** Every write opens a transaction and first takes `UPDLOCK, HOLDLOCK` on the
  single `BankSettings` row, which serialises writers across threads and server processes without deadlocks.
  - Booking = conditional debit (`UPDATE … WHERE SavingsBalance >= @total`) + one deposit and one ledger entry per leg + quote marked booked.
  - Cash withdrawal = conditional debit + ledger entry; deposit = credit + ledger entry.
  - Early withdrawal = status `Closed` + payout ledger entry + credit.
  - End-of-day = maturities paid + daily accrual + monthly credits + job-run row.
  - Rate publish = new card + withdrawal of affected open quotes.
- **Rollback.** Any error, or the injected fault just before COMMIT, rolls the whole operation back. The API returns
  503 and nothing changes (tested for booking, payout, cash, early withdrawal, end-of-day, publish).
- **Concurrency.** Eight parallel ₹3L bookings against ₹7.8L from two service instances: exactly two succeed. Twelve
  parallel ₹1L withdrawals: exactly seven succeed. The unique index rejects a second payout even from raw SQL, and the
  CHECK rejects a negative balance (tested).

**Savings: cash deposit and withdrawal.** `POST …/cash/deposit` and `…/cash/withdraw` take `{amount, description?, requestId?}`
(positive, at most 2 decimals, at most ₹10,00,000). A withdrawal above the balance is refused with 409; each movement is
one ledger entry dated the business date.

**Fixed deposits: maturity and premature withdrawal.** Maturity date = start + tenor months; interest is simple below
6 months and compounded quarterly from 6 months (`FdMath`, shared with the planner). Breaking early pays simple interest
at *(deposit rate − penalty)* for the days held, floored at zero; the penalty (1.00% on rate card v1) comes from the
rate card the deposit was booked on. `GET …/deposits/{fdId}/break` prices it; `POST` with `{confirm:true, expectedPayout}`
pays it, and refuses with 409 if the amount changed (for example the business date moved). On the maturity date itself
early withdrawal is refused: end-of-day pays the full amount.

**Scheduled processing: end-of-day job.** `EndOfDayJob` is an ASP.NET Core hosted service. It runs at startup and then
every `EndOfDay:IntervalMinutes` (default 60), after each business-date change, and on demand (`POST /api/admin/jobs/end-of-day`). Each run, in one transaction:
1. pays every active deposit whose maturity date has passed (dated on the maturity date);
2. accrues savings interest for every day since the last run with [`sql/interest_accrual.sql`](sql/interest_accrual.sql):
   closing balance of that day × savings rate in force that day / 365, kept to 6 decimals;
3. credits each completed month on the 1st of the next month (rounded to the paisa), before accruing that month's days,
   so the credit earns interest from then on.

Runs are idempotent (re-running adds nothing) and recorded in `JobRuns`. The business date is simulated (5 Jan 2026 at
seed) and moves only when an admin advances it; the scheduled run catches up whatever is due.

**Admin panel and SQL.** The report endpoints run the `.sql` files in `sql/` as written (embedded into the API at build):
- [`fd_maturity_value.sql`](sql/fd_maturity_value.sql): per deposit, maturity value recomputed in SQL (same convention
  as the booking engine; tested equal to the booked value for 3M/6M/12M/24M), days held, interest accrued to date.
- [`customer_deposit_summary.sql`](sql/customer_deposit_summary.sql): customer-wise savings, active FD count, principal,
  maturity value, accrued FD interest, savings interest credited, total deposits, last activity (joins + aggregations).
- [`interest_accrual.sql`](sql/interest_accrual.sql): the daily accrual above (recursive date CTE, `CROSS APPLY` for
  closing balance and rate in force).

`GET /api/admin/report` adds bank-wide totals and active FDs by product; `GET /api/admin/customers` and
`GET /api/admin/deposits?status=` list all customers and all deposits.

**Improvement shipped from the audit: book the recommended plan in one confirmation.** The audit found that the AI's
recommendation couldn't be executed as recommended. A ladder had to be booked one deposit at a time, and after the
first deposit the page re-planned and the second deposit changed (₹1,07,000 → ₹1,12,000), so a half-booked ladder was
possible. Separately, a plan computed before a rate change booked silently at the new rate. Now:
- **Book this plan** prices every deposit of the preferred (or alternative) plan in one quote (`POST …/deposits/quote-plan`).
- One consent books them all in one transaction, or none.
- The quote carries the rate-card version the plan was computed on. If rates changed since, the bank refuses with 409 and
  the dialog offers **Recompute plan with current rates**. This applies to single-deposit booking from a plan too.
- After booking the whole school-fee ladder, the re-plan correctly says to keep the remaining ₹4,60,000 liquid.
- Verified by tests (all-or-nothing with an injected failure, a stale plan refused, one bad leg refuses the whole quote),
  by `demo.sh` step 5, and in the browser.

![Book a whole plan in one confirmation](docs/screenshots/book-plan.png)

**Rates** are a versioned rate card kept in the ledger and edited on the admin screen. Publishing a new version:
- applies to new quotes and new plans;
- withdraws unconfirmed quotes that contain a changed product (confirming one returns 409, and confirmation also
  re-checks the live rate);
- refuses quotes made from a plan computed on an older card (409, "recompute the plan");
- keeps the history of earlier cards;
- leaves booked deposits on their stored terms (rate, interest, maturity amount, rate-card version).

## The approach (and the alternatives)

Full comparison in [docs/DESIGN.md](docs/DESIGN.md). Briefly:

| | Decision quality | Evaluation | Explainability | Data fit | Cost |
|---|---|---|---|---|---|
| **A. Reserve rule** on a point forecast (keep buffer + k × monthly spend, rest in one longest FD) | Ignores timing and volatility | Trivial | Very high | Any history | Hours |
| **B. Learned quantile forecaster** + per-horizon rung sizing | Good marginal forecasts, but per-horizon quantiles don't give the probability of dipping *at any point* over a 24-month lock-up | Needs a separate simulator anyway | Low | Needs long history + a GBM library (unavailable offline) | Days |
| **C. Scenario-ladder planner (chosen, originated)** | Optimises interest against path-level liquidity risk over the whole lock-up period | Same paths give forecast intervals *and* decision risk | High: every constraint is a number the planner computed | 3+ months of history, with population shrinkage; transparent fallback below 90 days | ~1 day |

**What C does:**

1. **Separate known from uncertain.** Recurring flows (salary, rent, EMI, SIP, bills, annual premiums, half-yearly fees)
   are detected from history (regular interval, stable amount, still active, with a learned "paid on the previous
   business day" convention) and projected deterministically. Customer-declared future expenses and already-booked
   deposits returning to savings are also deterministic.
2. **Simulate the uncertain part over the whole lock-up period.** 500 joint daily paths. The customer's own residual
   flows are resampled in 30-day blocks (recency-weighted, 35% chance of the same season last year) and shrunk toward
   population blocks when history is short. Large irregular expenses and salary/pension interruptions are explicit
   shock processes, with rates learned on the training population and shrunk toward the customer. A single dispersion
   multiplier is calibrated on a held-out window. **A 30-day forecast never justifies a 24-month lock.** The horizon is
   the customer's maximum lock-up, and everything beyond ~90 days rests on explicit, displayed assumptions
   (outflows +5%/yr, recurring flows continue, shock rates).
3. **Optimise.** Exhaustive search over single deposits, 2- and 3-rung ladders, and rungs aligned to mature before each
   declared expense, in ₹1,000 units. Objective: maximise expected gross interest (FD + savings interest on the liquid
   part). Constraints: `P(balance < buffer on any day) ≤ max(α, P_all-liquid)`, offer min/max per deposit,
   ≤ 3 deposits, tenor ≤ max lock-up, and a minimum worthwhile gain of ₹250. Segment-minimum scoring makes thousands of
   candidates × 500 paths take 25–150 ms.
4. **Explain with the planner's own numbers.** The binding constraint is found by scoring the *next* candidate the planner
   didn't pick (for example "₹10,000 more would raise dip risk to 5.2% vs your 5.0% limit"). The dipping paths are attributed to
   salary interruption, large unexpected expense or ordinary swings. The response also carries a credible alternative
   (the best plan that buys more interest with more risk), the rule-of-thumb baseline, all-liquid, and the
   interest-vs-risk frontier.

**Additional capability: dated obligations.** The customer declares a known future bill (school fees on 1 Aug). The
planner holds that money back and can put it in a rung that matures before the bill. *Customer outcome:* the bill is
covered, and the money earns FD interest until then instead of sitting idle (demo below).

**Early access:** deposits are treated as locked to maturity. Customers can withdraw early in the bank (1% rate
penalty, see above), but the plan never relies on it. The evaluation also reports what breaking deposits would have earned
("with recourse").

## Data and evaluation design

**Synthetic generator** (`Planner.Core/Synthetic/SyntheticGenerator.cs`, seeds 1 and 2): daily transactions for 5
personas (salaried, gig/freelancer, retiree, family with half-yearly school fees, young professional). It includes salary with April raises and
weekend shifts, rent, EMI, SIP, variable utilities, annual insurance, lognormal daily discretionary spend with weekend
and Oct–Nov festival effects and 6%/yr growth, travel lumps, Poisson emergencies (lognormal size around 1× income),
job loss (2–5 months), and gig dry spells. A per-customer spend multiplier of 0.8–1.3 means some customers live beyond
their means. A **shifted regime** (100 customers, never used for fitting) doubles shocks, triples job loss, raises
volatility 40% and steps spending up 25% from April 2024.

**Time split with embargo:** priors fitted on base customers' transactions before 2023-01-01 → dispersion calibrated on
decisions Jan–Jun 2023 whose 90-day targets end 2023-08-29 → embargo until 2023-12-31 → all tests from 2024-01-01.
Test-time history is everything before each decision date. A test checks that appending future transactions
doesn't change the advice.

**Decision evaluation:** 800 base and 400 shifted decisions (Jan/Jul 2024, Jan/Jul 2025), each with a random lock-up
of 6/12/24 months and a buffer of ½ month's outflow. 35% of decisions carry a declared obligation of 1–2.5 months'
outflow that also really happens. Each plan is replayed on the customer's **realised** future over the whole lock-up.

## Results (full tables: [eval/RESULTS.md](eval/RESULTS.md))

### Forecasts: the scenario model clearly beats the historical baseline

Net cash flow over the next H days. Baseline = mean and empirical quantiles of the past year's H-day windows.

| Set, horizon | Method | MAE | 90% interval coverage | Pinball |
|---|---|---|---|---|
| base, 30d | historical baseline | ₹58,287 | 59.5% | ₹19,148 |
| base, 30d | **scenario (calibrated)** | **₹27,851** | **87.7%** | **₹9,256** |
| base, 90d | historical baseline | ₹68,716 | 63.0% | ₹19,846 |
| base, 90d | **scenario (calibrated)** | **₹43,357** | **92.6%** | **₹12,513** |
| shifted, 90d | historical baseline | ₹89,704 | 68.6% | ₹26,318 |
| shifted, 90d | **scenario (calibrated)** | **₹70,036** | **89.0%** | **₹19,604** |

- Calibration (s = 1.5) moved 90-day coverage from 87.1% to 92.6%, slightly over target, at a small cost in MAE and
  pinball (₹12,294 → ₹12,513). Shock scenarios are what make the tails honest: without them, 90-day coverage is 84%
  on base and 74% on shifted.
- **Where it loses:** for gig workers the scenario median's relative MAE (106%) is worse than the baseline's (98%), although
  coverage is far better (93% vs 72%).

### Decisions: a visible frontier, not a free lunch

Gross interest over the lock-up period and the share of decisions whose balance actually dipped below the buffer
(deposits held to maturity).

| base (n = 800) | Mean interest | Shortfall | Excess over all-liquid |
|---|---|---|---|
| all liquid | ₹26,736 | 5.5% | — |
| rule: 6-month reserve + 1 FD | ₹41,541 | 5.6% | 0.1% |
| rule: 3-month reserve + 1 FD (**decision baseline**) | ₹45,046 | 6.5% | 1.0% |
| planner α = 1% | ₹45,775 | 6.3% | 0.8% |
| planner α = 2% | ₹46,785 | 6.8% | 1.3% |
| planner α = 5% (default) | ₹48,202 | 8.3% | 2.8% |
| planner α = 10% | ₹49,325 | 9.9% | 4.4% |

| shifted (n = 400) | Mean interest | Shortfall | Excess |
|---|---|---|---|
| all liquid | ₹20,773 | 18.0% | — |
| rule: 6-month reserve | ₹30,772 | 19.0% | 1.0% |
| rule: 3-month reserve | ₹34,259 | 22.3% | 4.3% |
| planner α = 1% | ₹33,876 | 20.8% | 2.8% |
| planner α = 5% | ₹36,256 | 23.5% | 5.5% |

**On synthetic data, the planner's ₹3,155 interest uplift at the 5% setting came with more normal-regime shortfalls:
8.3% of decisions vs 6.5% for the 3-month rule.** Paired against that rule, planner α = 5% earns +₹3,155 per decision on
base (bootstrap 95% CI ₹2,696–₹3,647) and +₹1,997 (₹1,357–₹2,595) on shifted. On base, 15 decisions fell short only
under the planner vs 1 only under the rule; on shifted, 10 vs 5. Severity when a shortfall happens is similar or lower
for the planner (₹3.9L vs ₹4.6L mean worst deficit on base).

*About that interval:* it applies only to this one comparison (5% setting minus the 3-month rule, interest only). The
bootstrap resamples individual decisions, but each customer contributes up to four decisions (different dates), so
the resampled units are not independent. A customer-level (cluster) bootstrap would likely give a wider interval.

**Requested tolerance ≠ observed shortfall.** The setting caps the *simulated* chance of dipping below the buffer. It is
not a guarantee, and the planner raises its effective search limit when staying liquid is already riskier than requested.
Observed rates on normal-regime decisions: 1% → 6.3%, 2% → 6.8%, 5% → 8.3%, 10% → 9.9% (all-liquid: 5.5%). The 2% setting
earned ₹46,785 vs ₹48,202 at 5%. The demo keeps 5% as the default so the published numbers stay reproducible. The UI
offers 2% and shows this table in the Evaluation tab.

### What the evidence supports

- **The forecast is substantially better** than the historical baseline on both regimes: about half the error and near-nominal
  coverage.
- **At matched risk, the decision advantage is small.** Planner α = 1% vs the 3-month rule: +₹729 interest at −0.2 pt
  shortfall on base (within noise), and −₹383 at −1.5 pt on shifted. The **simplest rule, a 6-month reserve, is the safest
  way to lock money in both regimes**, and the planner doesn't beat it on safety.
- **The planner's own risk numbers are roughly honest**, which the rule cannot offer. On base it predicted 10.5% and 8.3%
  happened (conservative). On shifted it predicted 22.3% and 23.5% happened. It is under-confident on 24-month base
  decisions (17.2% predicted vs 9.5% realised) and over-confident on 12-month shifted decisions (21.8% vs 27.5%).
- **Declaring obligations matters:** on decisions with a real upcoming bill, telling the planner about it cut
  shortfalls from 13.1% to 10.3% (base) and from 34.1% to 26.5% (shifted).
- **Shock scenarios are the most important component.** Removing them raises shortfall from 8.3% to 14.3% (base) and
  from 23.5% to 35.0% (shifted).
- **Ladders add interest, not safety.** Allowing ladders vs one deposit: +₹2,871 interest at +0.7 pt shortfall (base).
- **Negative results kept:** obligation-*aligned* rungs added nothing measurable beyond the scenario-aware search
  (±₹100). A year-over-year **drift guard** for regime shifts made forecasts worse (90-day MAE ₹43k → ₹47k), so it ships
  disabled and is reported as rejected.
- **Sparse-history fallback** (60 days of history, n = 100): the rule locks less (₹41,966 interest) with the same
  shortfall as all-liquid (5.0%). Forcing the planner earns ₹50,763 at 6.0%. The fallback is deliberately conservative,
  and this sample is too small to justify loosening it.

**What it does not support:** any claim about real customers, real rates or real spending behaviour. The planner is
tuned to a simulator written by the same author, so the base-regime numbers are an optimistic case. The shifted
regime is the more honest stress test.

## Demo (repeatable, authenticated)

`./scripts/demo.sh` signs in as `admin`, `asha`, `ravi` and `meera`, resets the seeded ledger (business date 5 Jan 2026,
rate card v1) and runs the steps below. Plan numbers come from the committed `model/priors.json`, and a test pins them.

1. **Access control:** signed-out → 401; Asha → Ravi's account or plan → 403; Asha → publish rates or advance clock → 403.
2. **Asha** (₹7.8L savings, 24-month max lock-up): *₹3,50,000 in FD-24M*. Binding constraint: "₹10,000 more would
   raise dip risk to 5.8% vs your 5.0% limit … 59% of dipping paths involve a salary interruption".
3. **The recommendation changes:** she adds *School admission ₹3,00,000 on 1 Aug 2026*. The plan becomes
   **₹2,13,000 FD-6M (matures 5 Jul 2026, before the fee) + ₹1,07,000 FD-24M**, and the explanation says why. Raising her
   buffer to ₹1,50,000 lowers the lock to ₹2,50,000.
4. **Ravi:** **keep everything liquid**. Requested tolerance 5%, but staying liquid already has an estimated 22.0% risk,
   so the effective search limit is 22.0% and no deposit fits under it. **Meera:** the **separate sparse-history rule**
   (₹2,34,000 FD-6M); the tolerance isn't applied and risk isn't estimated.
5. **Plan booking in one confirmation:** Asha's school-fee plan (₹2,13,000 FD-6M + ₹1,07,000 FD-24M) is quoted as one
   plan → `confirm:false` refused (400) → **forced write failure** (sentinel file) → HTTP 503, balance still ₹7,80,000,
   neither deposit created → retry books FD00001 + FD00002 with a single ₹3,20,000 debit; a repeat confirmation
   returns the same two deposits.
6. **Rates:** Asha holds an open FD-6M quote; admin publishes FD-6M at 7.00% → rate card v2, 1 open quote withdrawn; the
   old quote now returns 409; booking from the plan computed on v1 is refused (409, recompute); a new quote is at 7.00%;
   FD00001 still shows 6.40% (card v1) and pays ₹2,19,870.53.
7. **Settlement:** admin advances 182 days → FD00001 pays ₹2,19,870.53 on its original terms; `settle` again pays
   nothing; Asha's statement has exactly one maturity credit; FD00002 stays active until 2028.
8. **Savings cash:** deposit ₹25,000 and withdraw ₹10,000 (balance moves by exactly +₹15,000); a withdrawal above the
   balance → 409.
9. **Premature withdrawal:** FD00002 (FD-24M) after 182 days: 6.10% instead of 7.10% → pays ₹1,10,254.56 and gives up
   ₹12,917.63 of interest; `confirm:false` → 400; a second attempt → 409.
10. **Admin:** run end-of-day (already up to date, nothing new), list job runs (the 182-day advance paid 1 maturity,
    wrote 546 accrual rows and 18 monthly interest credits), the total-deposits report, and the SQL maturity value of
    the closed FD equals its booked value.
11. Sign out → 401.

The UI covers the same flows. It has a sign-in screen. The customer view shows preferred vs alternative side by side,
the comparison with the rule and with keeping everything liquid, a risk panel, the interest-vs-risk chart, "What changed
and why" after each recompute, and **Book this plan** (whole plan, one consent) or *Only this…* (one deposit). The customer view also has cash deposit/withdrawal and **Withdraw early…** per active FD. The admin view covers
the customer-wise and total-deposits report, all FDs, end-of-day runs, rates, business date and reset. The risk panel shows requested tolerance, the recommended plan's estimated risk and the all-liquid
estimated risk as separate values. It also shows the effective search limit, with the reason, whenever that differs
from the request. The sparse-history fallback is labelled as a separate rule.

![Recompute after adding the school fee](docs/screenshots/challenge-recompute.png)

Other screens: [stale plan refused after a rate change](docs/screenshots/stale-plan.png) · [sign-in](docs/screenshots/sign-in.png) · [effective limit differs from request (Ravi)](docs/screenshots/all-liquid.png) ·
[sparse-history fallback](docs/screenshots/fallback.png) · [admin rate card](docs/screenshots/admin-rates.png) ·
[evaluation tab](docs/screenshots/evaluation-tab.png)

## API

| Method | Path | Access | Notes |
|---|---|---|---|
| GET | `/api/health`, `/api/mode` | public | liveness + storage engine/version; mode, whether registration is open |
| POST | `/api/auth/register` | public (live) | `{username, email, displayName, password, dateOfBirth, pan?}` → 201, signed in |
| POST | `/api/auth/forgot-password`, `/api/auth/reset-password` | public | `{email}` → 202 always; `{email, token, newPassword}` |
| POST | `/api/auth/change-password` | signed in | `{currentPassword, newPassword}` |
| POST | `/api/auth/login/2fa` | after password | `{code}` or `{recoveryCode}`; `/api/auth/login` answers `{twoFactorRequired:true}` when 2FA is on |
| POST | `/api/auth/2fa/setup`, `/enable`, `/disable`, `/recovery-codes` | signed in | authenticator key + otpauth URI; `{code}` → 10 recovery codes; `{password}` |
| POST | `/api/auth/confirm-email`, `/api/auth/resend-confirmation` | public / signed in | `{userId, token}` from the e-mailed link |
| GET | `/api/auth/activity` · `/api/admin/audit?actor=&take=` | signed in · admin | own recent security activity · full audit log |
| GET | `/api/customers/{id}/statement.csv?from&to` | owner only | CSV statement with running balance |
| PUT | `/api/customers/{id}/deposits/{fdId}/instruction` | owner only | `{instruction: payout|renew-principal|renew-all}` |
| GET | `/api/customers/{id}/certificate?fy=` | owner only | printable interest and TDS certificate (HTML) |
| POST | `/api/customers/{id}/close` | owner only | `{confirm:true, password}`; 409 with a balance or an active FD |
| POST | `/api/auth/sign-out-everywhere` | signed in | ends other sessions (security stamp) |
| GET | `/api/health/ready` | public | readiness: 200 or 503 with `problems` |
| PUT | `/api/customers/{id}/nominee` | owner only | `{name, relation, dateOfBirth, guardian?}`; empty name cancels |
| GET/POST | `/api/admin/customers/{id}/account`, `/api/admin/customers/{id}/block` | admin | sign-in, KYC, nominee · `{blocked, reason}` |
| GET/PUT | `/api/customers/{id}/profile` | owner only | KYC for TDS: `{pan?, dateOfBirth?, declaration15GH?}` (PAN shown masked) |
| GET | `/api/customers/{id}/tax?fy=` | owner only | FY FD interest paid, TDS deducted, threshold and rate in force |
| POST | `/api/auth/login`, `/api/auth/logout` · GET `/api/auth/me` | public / signed in | cookie sign-in |
| GET | `/api/clock`, `/api/offers`, `/api/evaluation` | any signed-in user | current rate card, eval results |
| GET | `/api/customers/{id}`, `/statement?from&to`, `/deposits` | owner only | balance, recent transactions, interest accrued this month, statement, FD portfolio |
| POST | `/api/customers/{id}/cash/deposit`, `/cash/withdraw` | owner only | `{amount, description?, requestId?}` → `{amount, balanceAfter, replayed}`; 409 if the balance is too low or the requestId was used for a different movement |
| GET/POST | `/api/customers/{id}/deposits/{fdId}/break` | owner only | GET: early-withdrawal price. POST `{confirm:true, expectedPayout}` → `{deposit, payout, balanceAfter}`; 409 if the price changed or the deposit is not active |
| POST | `/api/customers/{id}/plan` | owner only | `{maxLockMonths, minBuffer?, riskTolerance, extraExpenses:[{date,amount,label}]}` → advisory plan |
| POST | `/api/customers/{id}/deposits/quote` | owner only | `{productCode, amount, planRateCardVersion?}` → server-priced one-leg quote (15-min expiry, persisted) |
| POST | `/api/customers/{id}/deposits/quote-plan` | owner only | `{legs:[{productCode, amount}], planRateCardVersion}` → one quote for a whole plan; 409 if rates changed since the plan |
| POST | `/api/customers/{id}/deposits/confirm` | owner only | `{quoteId, confirm:true}` → `{deposits, totalDebited, balanceAfter}`. One transaction for all legs, idempotent per quote; 409 if expired, the business date changed or rates were republished; 503 if the write fails (nothing changed) |
| GET/POST | `/api/admin/rates` | admin | view card + history / publish `{changes:[{productCode, annualRate}], savingsRate?}` |
| GET | `/api/admin/customers`, `/api/admin/deposits?status=`, `/api/admin/report` | admin | customer-wise summary, all FDs with SQL valuation, totals + by product |
| GET/POST | `/api/admin/jobs`, `/api/admin/jobs/end-of-day` | admin | end-of-day run history / run it now |
| GET | `/api/admin/tds?fy=` | admin | TDS register for a financial year |
| POST | `/api/admin/clock/advance`, `/api/admin/settle`, `/api/admin/demo/reset` | admin | demo mode only for advance/reset (409 in live); `settle` = end-of-day now; idempotent |

The initial FD rate card (v1) is synthetic: 3M 5.75%, 6M 6.40%, 12M 6.90%, 24M 7.10%; ₹10,000–₹10,00,000 per deposit; savings 2.75%.
Interest is simple below 6 months and compounded quarterly from 6 months, with one implementation shared by planner,
evaluation and ledger (and mirrored in `sql/fd_maturity_value.sql`). Premature-withdrawal penalty: 1.00%.

## Known limitations

- The planner is trained and evaluated on synthetic data only. Rates, personas and shock processes are assumptions. New live customers get the sparse-history fallback rule until they have 90 days of transactions.
- Monte Carlo risk has about ±1 pt sampling error at 500 paths. Plans are deterministic per request (fixed seed).
- Path-level risk for horizons beyond the 90-day calibration window could not be calibrated without leakage. It is
  reported (risk calibration table) but not corrected.
- Demo authentication: fixed fictional accounts, no registration or password reset, and http on localhost (use https and `Secure` cookies in any real deployment).
- The business date is simulated and moved by an admin; the scheduled job catches up to it rather than following the wall clock.
- Cash deposit/withdrawal stands in for real payment rails (UPI/NEFT, branch cash): the bank trusts the request. Idempotency needs the client to send `requestId` (the UI does); a call without one is applied every time.
- E-mail confirmation is tracked and shown, not required to use the account. No KYC document checks; PAN is format-checked, not verified with the Income Tax Department. 
- TDS is deducted when FD interest is paid (maturity or early withdrawal), not accrued at each financial-year end for multi-year cumulative deposits; no Form 16A/26Q filing.
- The evaluation's bootstrap CI does not cluster by customer, so it is likely too narrow.
- Tax (TDS) is ignored.
