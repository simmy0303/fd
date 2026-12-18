# Architecture note: Digital Savings & Fixed Deposit Portal

Two modes: **live** (default; registration, calendar business date, TDS, least-privilege DB login, HTTPS) and
**demo** (`Bank:Mode=demo`; synthetic customers and a movable date). The planner's model is fitted on synthetic data.

## Components

```
Browser (React + TypeScript, Vite build in frontend/dist)
   │  same-origin fetch, HttpOnly SameSite=Strict cookie
   ▼
Bank.Api (ASP.NET Core 8 minimal API, Kestrel)
   ├─ ASP.NET Core Identity ─────────────── sign-in (+ authenticator 2FA), registration, e-mail confirmation,
   │                                        reset/change password, roles, claims, lockout
   ├─ AuditLog ──────────────────────────── AuditEvents: sign-ins, security changes, every state-changing request
   ├─ NotificationSender (hosted) ──────── e-mails the Notifications outbox written inside money transactions
   ├─ SmtpEmailSender ───────────────────── reset links over SMTP (or .eml pickup folder without a server)
   ├─ Endpoints: customer (own id only) / admin / any signed-in user
   ├─ BankService ───────────────────────── every money movement = one SQL Server transaction
   ├─ EndOfDayJob (hosted service) ──────── maturities + savings interest, scheduled + on demand
   ├─ Planner.Core (library) ────────────── advisory FD plan; never moves money
   └─ EF Core 8 (SqlServer provider) ─────► SQL Server 2022 (docker-compose.yml), as login fdp_app (read/write, no DDL)
                                             schema = EF Core migrations; sql/*.sql run as written
```

- **Bank.Api** owns balances, bookings and payouts. **Planner.Core** only returns advice; booking always goes through a
  server-priced quote and an explicit `confirm:true`.
- **EF Core** maps the entities in `BankDb.cs`. The schema is created and upgraded by migrations
  (`Migrations/…_InitialCreate.cs`), applied at startup with `Database.Migrate()`. `sql/schema.sql` is the generated
  idempotent script of the same migrations, for review or manual deployment.
- **Identity** uses the same `BankDbContext` (`IdentityDbContext<AppUser>`), so users, roles and claims live in the
  same database as the ledger.

## Brief → implementation

| Brief item | Where |
|---|---|
| Customer login | Identity `PasswordSignInAsync`, cookie auth (Secure in live), lockout after 5 failures, per-IP rate limit; registration, password reset by e-mail, change password (`Accounts.cs`) |
| Savings dashboard (balance, recent transactions) | `GET /api/customers/{id}`; `Account` panel in `components.tsx` |
| Deposit/withdraw with balance checks and logging | `BankService.DepositCash` / `WithdrawCash`: conditional `UPDATE … WHERE SavingsBalance >= @amount`, one `LedgerEntries` row each |
| Open FD (amount, tenure, rate) | quote → confirm (`CreateQuote`, `Confirm`); rate from the versioned rate card |
| Maturity date calculation | `FdMath.MaturityDate` (start + tenor months); stored on `Deposits` |
| Premature-withdrawal penalty | `PreviewBreak` / `BreakDeposit`: simple interest at (rate − penalty) for days held, less TDS |
| Tax on FD interest | `ComputeTds` / `DeductTds`: FY threshold (₹50,000; ₹1,00,000 senior), 10% / 20% without PAN, Form 15G/15H; `TdsRecords` |
| Scheduled job to accrue/apply interest | `EndOfDayJob` (`BackgroundService`, `PeriodicTimer`) + manual trigger `POST /api/admin/jobs/end-of-day` |
| Admin: all customers, all active FDs, total deposits report | `GET /api/admin/customers`, `/deposits?status=Active`, `/report`; `admin.tsx` |
| SQL: FD maturity value | `sql/fd_maturity_value.sql` |
| SQL: interest accrual | `sql/interest_accrual.sql` (run by the job) |
| SQL: customer-wise deposit summary | `sql/customer_deposit_summary.sql` |
| SQL Server schema | EF Core migration + `sql/schema.sql` |
| Unit tests | `backend/tests/Planner.Tests` (xUnit, 37 tests, real SQL Server) |
| Demo | `scripts/demo.sh`, UI walkthrough in the README |

## Data model

```
Customers 1─* LedgerEntries *─0..1 Deposits *─1 Customers
Customers 1─* Quotes 1─* QuoteLegs          Deposits.(QuoteId, QuoteLeg) unique
Customers 1─* SavingsAccruals (PK CustomerId, AccrualDate)
Customers 1─* InterestCredits (PK CustomerId, PeriodStart) ─1 LedgerEntries
RateCards 1─* RateProducts (PK Version, Code)
BankSettings (exactly one row, CHECK Id = 1)      JobRuns (audit)      AspNetUsers/Roles/UserClaims (Identity)
```

Integrity rules enforced by the database, not only by code:
- `CHECK (SavingsBalance >= 0)` on `Customers`.
- `UX_LedgerEntries_OneBooking`: one `fd_booking` entry per deposit.
- `UX_LedgerEntries_OnePayout`: one `fd_maturity` **or** `fd_premature` entry per deposit.
- Primary keys on `SavingsAccruals` and `InterestCredits`: a day is accrued once, a month is credited once.
- `CHECK` on `LedgerEntries.EntryType` and `Quotes.Status`; foreign keys are `RESTRICT` (no cascading deletes of ledger history).

## Transactions and concurrency

`BankService.Write` opens a transaction, takes `SELECT … WITH (UPDLOCK, HOLDLOCK)` on the `BankSettings` row, runs the
operation, saves, then commits. Writers are therefore serialised across threads and across server processes; readers
are not blocked for long. Debits are conditional updates, so even without the lock a balance could not go negative.
Cash movements accept a client `requestId` (unique per customer by `UX_LedgerEntries_RequestId`): a retry
returns the original result with `replayed: true` instead of moving money twice. Any exception (including an injected fault just before COMMIT, used by tests and the demo) rolls everything back and
the API answers 503 with nothing changed. Repeated confirmations return the original booking without writing.

## End-of-day processing

Business date: live, today's date in Asia/Kolkata (a write or clock read on a new day first runs end-of-day for the
days passed, in the same transaction); demo, simulated from 5 Jan 2026 and moved by an admin. One run, in one transaction:

1. **Maturities.** Every `Active` deposit with `MaturityDate <= business date` becomes `Matured`, its maturity amount is
   credited, and a `fd_maturity` ledger entry is dated on the maturity date; TDS, if due, is a separate `tds` debit.
   A renew instruction then books a new deposit from the maturity date (debit + `fd_booking` entry), repeated until
   nothing is due; an alert is queued for each.
2. **Daily savings accrual** for each day after `BankSettings.LastAccrualDate`, month by month, with
   `sql/interest_accrual.sql`: closing balance that day (current balance minus later entries) × savings rate of the
   rate card in force that day / 365, 6 decimals.
3. **Monthly credit.** When the loop reaches the 1st of a month, the previous month's accruals are summed, rounded to the
   paisa, credited as a `savings_interest` ledger entry dated the 1st, and recorded in `InterestCredits`. This happens
   before the new month is accrued, so credited interest earns interest.
4. A `JobRuns` row records trigger, business date, maturities paid, accrual rows and credits.

Triggers: the hosted service (startup, then every `EndOfDay:IntervalMinutes`), every clock advance, `POST /api/admin/settle`
and `POST /api/admin/jobs/end-of-day`. Re-running is a no-op.

## Security

- Passwords: Identity PBKDF2 hashes (`AspNetUsers.PasswordHash`); demo passwords are documented and fictional.
- Lockout: 5 failed attempts → 5 minutes (HTTP 423). Login rate limit: 20 per minute per IP (HTTP 429).
- Cookie: HttpOnly, `SameSite=Strict` (CSRF), 8 h sliding, `Secure` in live mode.
- Authorisation: `customer` policy + endpoint filter (route id must equal the `customer_id` claim); `admin` policy for `/api/admin/*`.
- SQL: EF Core parameterises all queries; the three raw `.sql` files take only typed `SqlParameter`s.
- Database: the app runs as `fdp_app` (`db_datareader` + `db_datawriter`); migrations run as the owner in
  `scripts/db-setup.sh`. Demo mode and tests use `sa` on the local container to create throw-away databases.
- Secrets: environment variables; a git-ignored `.env` fills in unset ones locally (`sa`, `fdp_app`, first-admin password,
  SMTP). Production: environment or a secret store. Data-protection keys persist in `data/keys`.
- Two-step sign-in: optional TOTP authenticator + 10 one-time recovery codes; security-stamp check every minute ends
  other sessions after a password or 2FA change.
- Audit: append-only `AuditEvents` written by an endpoint filter on the customer and admin groups (non-GET, planner
  excluded) and by the auth endpoints; an audit write failure is logged and never fails the request.
- HTTPS: required in live mode (Secure cookie, redirect, HSTS outside Development). Registration and reset endpoints
  share the login rate limit; reset replies never reveal whether an e-mail has an account.

## Running and testing

See the README ("Start it on an M1/M2/M3 Mac"). `dotnet test` runs 45 xUnit tests (incl. certificate, account closure, new-address alert via trusted proxy, readiness, TDS, live clock, registration, password reset, 2FA, audit, CSV, renewals, nominee, alert outbox under concurrency, admin block, headers): planner, bank transactions,
rollback, concurrency, cash, premature withdrawal, interest accrual, SQL reports, and HTTP (Identity, access control,
lockout, an end-to-end flow). Bank and HTTP tests each create a throw-away database on the real SQL Server and drop it.
