using System.Data;
using System.Reflection;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Planner.Core;

namespace Bank.Api;

// ------------------------------------------------------------------------------------------------ domain / API types

public sealed record LedgerTxn(DateOnly Date, decimal Amount, string Description, string Category);

/// <summary>Active until paid: Matured = paid at maturity, Closed = broken early with the premature-withdrawal penalty.</summary>
public enum DepositStatus { Active, Matured, Closed }

public sealed class Deposit
{
    public string Id { get; set; } = "";
    public string ProductCode { get; set; } = "";
    public int TenorMonths { get; set; }
    public decimal AnnualRate { get; set; }
    public decimal Principal { get; set; }
    public DateOnly StartDate { get; set; }
    public DateOnly MaturityDate { get; set; }
    public decimal Interest { get; set; }
    public decimal MaturityAmount { get; set; }
    public DepositStatus Status { get; set; }
    public DateOnly? PaidOutOn { get; set; }
    /// <summary>What was actually credited to savings (maturity amount, or the early-withdrawal payout).</summary>
    public decimal? PaidAmount { get; set; }
    /// <summary>Tax deducted at source from the interest when paid; savings received PaidAmount minus this.</summary>
    public decimal TdsDeducted { get; set; }
    public string MaturityInstruction { get; set; } = MaturityInstructions.Payout;
    public string? RenewedFrom { get; set; }
    public string? RenewedTo { get; set; }
    public string QuoteId { get; set; } = "";
    public int RateCardVersion { get; set; }
}

public sealed class Customer
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Profile { get; set; } = "";
    public string DemoNote { get; set; } = "";
    public decimal SavingsBalance { get; set; }
    public DateOnly? OpenedOn { get; set; }
    public DateOnly? DateOfBirth { get; set; }
    public string? Pan { get; set; }
    public int? TdsDeclarationFy { get; set; }
    public List<LedgerTxn> Transactions { get; set; } = new();
    public List<Deposit> Deposits { get; set; } = new();
}

public sealed class RateProduct
{
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public int TenorMonths { get; set; }
    public decimal AnnualRate { get; set; }
    public decimal MinAmount { get; set; }
    public decimal MaxAmount { get; set; }
}

/// <summary>A published, versioned rate card. Booked deposits keep their own terms; only future quotes use a new card.</summary>
public sealed class RateCard
{
    public int Version { get; set; }
    public DateOnly EffectiveFrom { get; set; }
    public string PublishedBy { get; set; } = "";
    public List<RateProduct> Products { get; set; } = new();
    public decimal SavingsRate { get; set; }
    public int MaxDepositsPerPlan { get; set; }
    public decimal PrematurePenaltyRate { get; set; }

    public OfferBook ToOfferBook() => new(
        Products.Select(p => new FdProduct(p.Code, p.Name, p.TenorMonths, (double)p.AnnualRate, (double)p.MinAmount, (double)p.MaxAmount)).ToList(),
        (double)SavingsRate, MaxDepositsPerPlan, (double)PrematurePenaltyRate);

    public static RateCard FromOfferBook(OfferBook o, int version, DateOnly from, string by) => new()
    {
        Version = version, EffectiveFrom = from, PublishedBy = by,
        Products = o.Products.Select(p => new RateProduct
        {
            Code = p.Code, Name = p.Name, TenorMonths = p.TenorMonths, AnnualRate = (decimal)p.AnnualRate,
            MinAmount = (decimal)p.MinAmount, MaxAmount = (decimal)p.MaxAmount,
        }).ToList(),
        SavingsRate = (decimal)o.SavingsRate, MaxDepositsPerPlan = o.MaxDepositsPerPlan, PrematurePenaltyRate = (decimal)o.PrematurePenaltyRate,
    };
}

/// <summary>Seed / export shape of the whole ledger.</summary>
public sealed class LedgerState
{
    public DateOnly Clock { get; set; }
    public List<Customer> Customers { get; set; } = new();
    public int NextDepositNumber { get; set; } = 1;
    public RateCard RateCard { get; set; } = new();
    public List<RateCard> RateHistory { get; set; } = new();
}

public sealed record LegRequest(string ProductCode, decimal Amount);
public sealed record QuoteLeg(int Leg, string ProductCode, string ProductName, int TenorMonths, decimal AnnualRate, decimal Amount,
                              DateOnly MaturityDate, decimal Interest, decimal MaturityAmount);
/// <summary>A server-priced offer for one deposit or a whole plan (several legs), confirmed all-or-nothing.</summary>
public sealed record Quote(
    string QuoteId, string CustomerId, DateOnly StartDate, DateTimeOffset ExpiresAt, int RateCardVersion, IReadOnlyList<QuoteLeg> Legs,
    decimal TotalAmount, decimal TotalInterest, decimal BalanceAfter, IReadOnlyList<string> Warnings, string Terms, string Status);
public sealed record Booking(string QuoteId, IReadOnlyList<Deposit> Deposits, decimal TotalDebited, decimal BalanceAfter);
public sealed record RateChange(string ProductCode, decimal AnnualRate);
public sealed record PublishResult(RateCard Card, IReadOnlyList<string> ChangedProducts, int InvalidatedQuotes);
public sealed record Payout(string CustomerId, Deposit Deposit);
public sealed record CashResult(string CustomerId, DateOnly Date, decimal Amount, decimal BalanceAfter, string Description)
{
    /// <summary>True when this answers a repeat of an earlier request (same requestId); no money moved this time.</summary>
    public bool Replayed { get; init; }
}
/// <summary>Server-priced early-withdrawal offer. Confirming must echo <see cref="Payout"/>, so a stale preview is never paid.</summary>
public sealed record BreakPreview(string DepositId, DateOnly AsOf, int DaysHeld, decimal Principal, decimal ContractRate, decimal PenaltyRate,
                                  decimal EffectiveRate, decimal Interest, decimal Payout, decimal InterestForgone, string Terms)
{
    /// <summary>Tax deducted at source from <see cref="Interest"/>; savings is credited Payout − Tds.</summary>
    public decimal Tds { get; init; }
    public decimal NetCredit => Payout - Tds;
    public string TdsBasis { get; init; } = "";
}
public sealed record BreakResult(Deposit Deposit, decimal Payout, decimal BalanceAfter)
{
    public decimal Tds { get; init; }
}
/// <summary>
/// TDS on FD interest paid by a bank (Income-tax Act 2025 s.393(1), formerly s.194A; thresholds from 1 Apr 2025):
/// no TDS while the customer's FD interest in the financial year stays within the threshold (₹50,000; ₹1,00,000 for
/// senior citizens), then 10% (20% without a PAN) on the year's interest; none with a Form 15G/15H declaration.
/// Savings-account interest is not subject to this TDS. Values are configurable (Tax section of appsettings.json).
/// </summary>
public sealed record TaxRules
{
    public decimal RateWithPan { get; init; } = 0.10m;
    public decimal RateWithoutPan { get; init; } = 0.20m;
    public decimal Threshold { get; init; } = 50_000m;
    public decimal SeniorThreshold { get; init; } = 1_00_000m;
    public int SeniorAge { get; init; } = 60;
}
/// <summary>Live: the business date is today's date in India and cannot be moved by hand. Demo: simulated, moved by an admin.</summary>
public sealed record BankOptions
{
    public bool LiveClock { get; init; }
    public TaxRules Tax { get; init; } = new();
}
public sealed record TdsComputation(int FinancialYear, decimal Interest, decimal Rate, decimal Tds, string Basis);
public sealed record TaxSummary(string CustomerId, int FinancialYear, string FinancialYearLabel, bool PanOnFile, bool Senior, bool Declaration15GH,
    decimal Threshold, decimal Rate, decimal FdInterestPaid, decimal TdsDeducted, IReadOnlyList<TdsRecordRow> Records);
public sealed record CustomerProfile(string Id, string Name, DateOnly? OpenedOn, DateOnly? DateOfBirth, string? PanMasked, bool Declaration15GH, int FinancialYear,
    Nominee? Nominee = null, DateOnly? ClosedOn = null);
public sealed record Nominee(string Name, string Relation, DateOnly DateOfBirth, string? Guardian);
public sealed record EndOfDayResult(DateOnly BusinessDate, string Trigger, IReadOnlyList<Payout> Payouts, int AccrualRows, int InterestCredits, decimal InterestCredited);

public sealed class BankException(string message, int status = 400) : Exception(message)
{
    public int Status { get; } = status;
}

/// <summary>Thrown by a fault point just before COMMIT (tests and the demo use it to prove rollback).</summary>
public sealed class InjectedFaultException(string point) : Exception($"Injected write failure at '{point}'.");

// ------------------------------------------------------------------------------------------------ the bank

/// <summary>
/// System of record on SQL Server through EF Core. Every operation that changes money or terms is one database
/// transaction that first takes an update lock on the single BankSettings row, so writers are serialised; a failure
/// anywhere (including an injected fault right before COMMIT) rolls the whole operation back. Conditional updates,
/// a CHECK on the balance and filtered unique indexes make double-debits and double-payouts impossible.
/// </summary>
public sealed class BankService
{
    public static readonly TimeSpan QuoteLifetime = TimeSpan.FromMinutes(15);
    public const decimal MaxCashTransaction = 10_00_000m;
    private readonly DbContextOptions<BankDbContext> _options;
    private readonly Func<DateTimeOffset> _now;
    private readonly BankOptions _opt;
    private static readonly TimeZoneInfo India = TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata");

    /// <summary>Fault injection: return true for a point name ("booking", "settlement", "publish", "reset", "cash", "break") to fail before COMMIT.</summary>
    public Func<string, bool>? FailBeforeCommit { get; set; }
    /// <summary>How this database was initialised: "seeded" or "existing".</summary>
    public string InitSource { get; }
    public string Database { get; }

    public BankService(string connectionString, Func<LedgerState> seed, Func<DateTimeOffset>? now = null, BankOptions? options = null)
    {
        _options = new DbContextOptionsBuilder<BankDbContext>().UseSqlServer(connectionString).Options;
        _now = now ?? (() => DateTimeOffset.UtcNow);
        _opt = options ?? new BankOptions();
        Database = new SqlConnectionStringBuilder(connectionString).InitialCatalog;
        using var db = NewDb();
        // Applies the EF Core migrations in Migrations/ only when some are pending, so the least-privilege runtime
        // login (no DDL rights) can start against an up-to-date database; scripts/db-setup.sh migrates as the owner.
        if (!db.Database.CanConnect() || db.Database.GetPendingMigrations().Any())
        {
            try { db.Database.Migrate(); }
            catch (SqlException e) when (e.Number is 262 or 229 or 2760 or 916 or 4060 or 18456)
            { throw new InvalidOperationException($"Database {Database} needs migrations this login cannot apply. Run scripts/db-setup.sh as the owner first. ({e.Message})", e); }
        }
        using var tx = db.Database.BeginTransaction(IsolationLevel.Serializable);
        if (db.Settings.Any()) { InitSource = "existing"; return; }
        Insert(db, seed());
        db.Settings.Single().InitSource = InitSource = "seeded";
        db.SaveChanges();
        tx.Commit();
    }

    public BankDbContext NewDb() => new(_options);

    private void Fault(string point)
    {
        if (FailBeforeCommit?.Invoke(point) == true) throw new InjectedFaultException(point);
    }

    /// <summary>Runs a write in one transaction; storage failures surface as 503 with nothing changed.</summary>
    private T Write<T>(string point, Func<BankDbContext, T> body, bool syncDate = true)
    {
        try
        {
            using var db = NewDb();
            using var tx = db.Database.BeginTransaction(IsolationLevel.ReadCommitted);
            // Serialise writers on one row (like SQLite's BEGIN IMMEDIATE): no deadlocks, no lost updates.
            db.Database.ExecuteSqlRaw("SELECT Id FROM BankSettings WITH (UPDLOCK, HOLDLOCK) WHERE Id = 1");
            // Live mode: a write on a new calendar day first runs end-of-day for the days passed, in this transaction.
            if (syncDate && AdvanceToToday(db)) EndOfDay(db, "date-rollover");
            var result = body(db);
            db.SaveChanges();
            Fault(point);
            tx.Commit();
            return result;
        }
        catch (BankException) { throw; }
        catch (Exception e) when (e is InjectedFaultException or SqlException or DbUpdateException or IOException)
        {
            throw new BankException($"The ledger could not be saved ({e.GetBaseException().Message}). Nothing was changed; please try again.", 503);
        }
    }

    public T ReadAudit<T>(Func<BankDbContext, T> body) => Read(body);

    private T Read<T>(Func<BankDbContext, T> body)
    {
        using var db = NewDb();
        db.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;
        return body(db);
    }

    private static BankSettings Settings(BankDbContext db) => db.Settings.Single();

    // ---------------------------------------------------------------- reads

    public bool LiveClock => _opt.LiveClock;
    public TaxRules Tax => _opt.Tax;
    /// <summary>Today's date in India (the bank's business calendar) according to this service's clock.</summary>
    public DateOnly Today => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(_now(), India).DateTime);

    /// <summary>The business date. In live mode a new calendar day triggers end-of-day processing first.</summary>
    public DateOnly Clock
    {
        get
        {
            var d = Read(db => Settings(db).BusinessDate);
            return LiveClock && d < Today ? RunEndOfDay("date-rollover").BusinessDate : d;
        }
    }

    private bool AdvanceToToday(BankDbContext db)
    {
        if (!LiveClock) return false;
        var s = Settings(db);
        if (s.BusinessDate >= Today) return false;
        s.BusinessDate = Today;
        db.SaveChanges();
        return true;
    }
    public RateCard Rates => Read(db => LoadCard(db, Settings(db).RateCardVersion));
    public OfferBook Offers => Rates.ToOfferBook();
    public List<RateCard> RateHistory() => Read(db =>
    {
        int cur = Settings(db).RateCardVersion;
        return db.RateCards.Where(r => r.Version != cur).OrderByDescending(r => r.Version).Select(r => r.Version).ToList().Select(v => LoadCard(db, v)).ToList();
    });
    public string? QuoteStatus(string quoteId) => Read(db => db.Quotes.Where(q => q.Id == quoteId).Select(q => q.Status).FirstOrDefault());
    public BankSettings SettingsSnapshot() => Read(Settings);

    public Customer Get(string id) => Read(db => LoadCustomer(db, id) ?? throw new BankException($"Unknown customer '{id}'.", 404));

    private static RateCard LoadCard(BankDbContext db, int version)
    {
        var r = db.RateCards.Include(x => x.Products).SingleOrDefault(x => x.Version == version) ?? throw new InvalidDataException($"Rate card v{version} missing.");
        return new RateCard
        {
            Version = r.Version, EffectiveFrom = r.EffectiveFrom, PublishedBy = r.PublishedBy, SavingsRate = r.SavingsRate,
            MaxDepositsPerPlan = r.MaxDepositsPerPlan, PrematurePenaltyRate = r.PrematurePenaltyRate,
            Products = r.Products.OrderBy(p => p.TenorMonths).Select(p => new RateProduct
            { Code = p.Code, Name = p.Name, TenorMonths = p.TenorMonths, AnnualRate = p.AnnualRate, MinAmount = p.MinAmount, MaxAmount = p.MaxAmount }).ToList(),
        };
    }

    public static Deposit ToDeposit(DepositRow d) => new()
    {
        Id = d.Id, ProductCode = d.ProductCode, TenorMonths = d.TenorMonths, AnnualRate = d.AnnualRate, Principal = d.Principal,
        StartDate = d.StartDate, MaturityDate = d.MaturityDate, Interest = d.Interest, MaturityAmount = d.MaturityAmount,
        Status = d.Status, PaidOutOn = d.PaidOutOn, PaidAmount = d.PaidAmount, TdsDeducted = d.TdsDeducted, QuoteId = d.QuoteId, RateCardVersion = d.RateCardVersion,
        MaturityInstruction = d.MaturityInstruction, RenewedFrom = d.RenewedFrom, RenewedTo = d.RenewedTo,
    };

    private static Customer? LoadCustomer(BankDbContext db, string id)
    {
        var c = db.Customers.AsNoTracking().SingleOrDefault(x => x.Id == id);
        if (c is null) return null;
        return new Customer
        {
            Id = c.Id, Name = c.Name, Profile = c.Profile, DemoNote = c.DemoNote, SavingsBalance = c.SavingsBalance,
            OpenedOn = c.OpenedOn, DateOfBirth = c.DateOfBirth, Pan = c.Pan, TdsDeclarationFy = c.TdsDeclarationFy,
            Transactions = db.LedgerEntries.AsNoTracking().Where(e => e.CustomerId == id).OrderBy(e => e.Id)
                             .Select(e => new LedgerTxn(e.Date, e.Amount, e.Description, e.Category)).ToList(),
            Deposits = db.Deposits.AsNoTracking().Where(d => d.CustomerId == id).OrderBy(d => d.Id).AsEnumerable().Select(ToDeposit).ToList(),
        };
    }

    /// <summary>The whole ledger (used by tests to prove "nothing changed").</summary>
    public LedgerState Export() => Read(db =>
    {
        var s = Settings(db);
        return new LedgerState
        {
            Clock = s.BusinessDate, NextDepositNumber = s.NextDepositNumber,
            Customers = db.Customers.OrderBy(c => c.Id).Select(c => c.Id).ToList().Select(i => LoadCustomer(db, i)!).ToList(),
            RateCard = LoadCard(db, s.RateCardVersion),
            RateHistory = db.RateCards.Where(r => r.Version != s.RateCardVersion).OrderBy(r => r.Version).Select(r => r.Version).ToList().Select(v => LoadCard(db, v)).ToList(),
        };
    });

    /// <summary>Planner input: the customer's own cash-flow history, excluding internal FD transfers.</summary>
    public List<Txn> PlannerHistory(Customer c) =>
        c.Transactions.Where(t => t.Category is not ("deposit" or "tax")).Select(t => new Txn(t.Date, (double)t.Amount, t.Description, t.Category)).ToList();

    /// <summary>Active deposits returning principal + interest to savings: known future inflows for the planner.</summary>
    public List<PlannedExpense> ActiveDepositInflows(Customer c) =>
        c.Deposits.Where(d => d.Status == DepositStatus.Active)
                  .Select(d => new PlannedExpense(d.MaturityDate, (double)d.MaturityAmount, $"{d.Id} matures")).ToList();

    // ---------------------------------------------------------------- seed / reset

    private void Insert(BankDbContext db, LedgerState s)
    {
        var settings = db.Settings.SingleOrDefault();
        if (settings is null) db.Settings.Add(settings = new BankSettings { Id = 1, InitialisedUtc = _now().UtcDateTime });
        settings.BusinessDate = s.Clock;
        settings.LastAccrualDate = s.Clock;
        settings.NextDepositNumber = s.NextDepositNumber;
        settings.RateCardVersion = s.RateCard.Version;
        foreach (var card in s.RateHistory.Append(s.RateCard)) db.RateCards.Add(ToRow(card));
        foreach (var c in s.Customers)
        {
            db.Customers.Add(new CustomerRow { Id = c.Id, Name = c.Name, Profile = c.Profile, DemoNote = c.DemoNote, SavingsBalance = c.SavingsBalance,
                                               OpenedOn = c.OpenedOn ?? c.Transactions.Select(t => (DateOnly?)t.Date).Min() ?? s.Clock });
            foreach (var t in c.Transactions)
                db.LedgerEntries.Add(new LedgerEntryRow { CustomerId = c.Id, Date = t.Date, Amount = t.Amount, Description = t.Description, Category = t.Category });
        }
        db.SaveChanges();
    }

    private static RateCardRow ToRow(RateCard card) => new()
    {
        Version = card.Version, EffectiveFrom = card.EffectiveFrom, PublishedBy = card.PublishedBy, SavingsRate = card.SavingsRate,
        MaxDepositsPerPlan = card.MaxDepositsPerPlan, PrematurePenaltyRate = card.PrematurePenaltyRate,
        Products = card.Products.Select(p => new RateProductRow
        { Version = card.Version, Code = p.Code, Name = p.Name, TenorMonths = p.TenorMonths, AnnualRate = p.AnnualRate, MinAmount = p.MinAmount, MaxAmount = p.MaxAmount }).ToList(),
    };

    public void Reset(LedgerState state)
    {
        if (LiveClock) throw new BankException("Resetting the ledger is only available in demo mode.", 409);
        ResetCore(state);
    }

    private void ResetCore(LedgerState state) => Write("reset", db =>
    {
        db.TdsRecords.ExecuteDelete();
        db.InterestCredits.ExecuteDelete();
        db.SavingsAccruals.ExecuteDelete();
        db.LedgerEntries.ExecuteDelete();
        db.Deposits.ExecuteDelete();
        db.QuoteLegs.ExecuteDelete();
        db.Quotes.ExecuteDelete();
        db.Customers.ExecuteDelete();
        db.RateProducts.ExecuteDelete();
        db.RateCards.ExecuteDelete();
        db.JobRuns.ExecuteDelete();
        Insert(db, state);
        return 0;
    });

    // ---------------------------------------------------------------- savings: cash deposit and withdrawal

    /// <summary>Credits cash to savings: one ledger entry and one balance update in one transaction.</summary>
    public CashResult DepositCash(string customerId, decimal amount, string? description, string? requestId = null) =>
        Cash(customerId, amount, description, requestId, credit: true);

    /// <summary>Withdraws from savings. The conditional update refuses anything above the balance, even under concurrency.</summary>
    public CashResult WithdrawCash(string customerId, decimal amount, string? description, string? requestId = null) =>
        Cash(customerId, amount, description, requestId, credit: false);

    /// <summary>
    /// With a <paramref name="requestId"/>, a repeat of the same request (a client retry after a timeout) returns the
    /// original result without moving money again; reusing the id for a different movement is refused (409).
    /// </summary>
    private CashResult Cash(string customerId, decimal amount, string? description, string? requestId, bool credit)
    {
        if (requestId != null && (requestId.Length is 0 or > 64 || !requestId.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_')))
            throw new BankException("requestId must be 1-64 characters: letters, digits, '-' or '_'.");
        if (amount <= 0) throw new BankException("Amount must be positive.");
        if (amount != Math.Round(amount, 2)) throw new BankException("Amount can have at most 2 decimals.");
        if (amount > MaxCashTransaction) throw new BankException($"At most {Fmt.Inr((double)MaxCashTransaction)} per transaction.");
        var text = string.IsNullOrWhiteSpace(description) ? (credit ? "Cash deposit" : "Cash withdrawal") : description.Trim();
        if (text.Length > 80) throw new BankException("Description is limited to 80 characters.");
        return Write("cash", db =>
        {
            if (!db.Customers.Any(c => c.Id == customerId)) throw new BankException($"Unknown customer '{customerId}'.", 404);
            var type = credit ? EntryTypes.CashDeposit : EntryTypes.CashWithdrawal;
            if (requestId != null)
            {
                var prior = db.LedgerEntries.AsNoTracking().SingleOrDefault(l => l.CustomerId == customerId && l.RequestId == requestId);
                if (prior != null)
                {
                    if (prior.EntryType != type || prior.Amount != (credit ? amount : -amount))
                        throw new BankException($"requestId '{requestId}' was already used for a different transaction.", 409);
                    var now = db.Customers.Where(c => c.Id == customerId).Select(c => c.SavingsBalance).Single();
                    return new CashResult(customerId, prior.Date, prior.Amount, now, text) { Replayed = true };
                }
            }
            var date = Settings(db).BusinessDate;
            int n = credit
                ? db.Customers.Where(c => c.Id == customerId).ExecuteUpdate(s => s.SetProperty(c => c.SavingsBalance, c => c.SavingsBalance + amount))
                : db.Customers.Where(c => c.Id == customerId && c.SavingsBalance >= amount).ExecuteUpdate(s => s.SetProperty(c => c.SavingsBalance, c => c.SavingsBalance - amount));
            if (n != 1)
            {
                var bal = db.Customers.Where(c => c.Id == customerId).Select(c => c.SavingsBalance).Single();
                throw new BankException($"Insufficient balance: {Fmt.Inr((double)bal)} available, {Fmt.Inr((double)amount)} requested.", 409);
            }
            db.LedgerEntries.Add(new LedgerEntryRow
            {
                CustomerId = customerId, Date = date, Amount = credit ? amount : -amount, Description = (credit ? "CASH DEPOSIT " : "CASH WITHDRAWAL ") + text,
                Category = credit ? "cash-in" : "cash-out", EntryType = type, RequestId = requestId,
            });
            db.SaveChanges();
            var after = db.Customers.Where(c => c.Id == customerId).Select(c => c.SavingsBalance).Single();
            Notify(db, customerId, type, credit ? $"{Inr(amount)} credited to account {customerId}" : $"{Inr(amount)} debited from account {customerId}",
                $"{(credit ? "Cash deposit" : "Cash withdrawal")} of {Inr(amount)} on {date:dd MMM yyyy} ({text}). Available balance: {Inr(after)}.\n\nIf you did not make this transaction, contact the bank at once.");
            db.SaveChanges();
            return new CashResult(customerId, date, credit ? amount : -amount, after, text);
        });
    }

    // ---------------------------------------------------------------- quotes

    /// <summary>
    /// Prices one deposit or a whole plan. If the caller says which rate-card version its plan was computed on and
    /// rates have changed since, the quote is refused so a stale recommendation is never booked at different rates.
    /// </summary>
    public Quote CreateQuote(string customerId, IReadOnlyList<LegRequest> legs, decimal? buffer = null, int? planRateCardVersion = null) => Write("quote", db =>
    {
        var cust = db.Customers.AsNoTracking().SingleOrDefault(c => c.Id == customerId) ?? throw new BankException($"Unknown customer '{customerId}'.", 404);
        decimal balance = cust.SavingsBalance;
        var settings = Settings(db);
        int version = settings.RateCardVersion;
        var card = LoadCard(db, version);
        if (planRateCardVersion is { } pv && pv != version)
            throw new BankException($"Rates have changed since this plan was computed (rate card v{pv} → v{version}). Recompute the plan before booking.", 409);
        if (legs.Count == 0) throw new BankException("Nothing to book.");
        if (legs.Count > card.MaxDepositsPerPlan) throw new BankException($"At most {card.MaxDepositsPerPlan} deposits per booking.");

        var start = settings.BusinessDate;
        var priced = new List<QuoteLeg>();
        foreach (var (l, i) in legs.Select((l, i) => (l, i)))
        {
            var p = card.Products.FirstOrDefault(x => x.Code == l.ProductCode) ?? throw new BankException($"Unknown product '{l.ProductCode}'.");
            if (l.Amount <= 0) throw new BankException("Amount must be positive.");
            if (l.Amount != Math.Round(l.Amount, 2)) throw new BankException("Amount can have at most 2 decimals.");
            if (l.Amount < p.MinAmount) throw new BankException($"Minimum for {p.Code} is {Fmt.Inr((double)p.MinAmount)}.");
            if (l.Amount > p.MaxAmount) throw new BankException($"Maximum for {p.Code} is {Fmt.Inr((double)p.MaxAmount)}.");
            var maturity = FdMath.MaturityDate(start, p.TenorMonths);
            var interest = (decimal)FdMath.Interest((double)l.Amount, (double)p.AnnualRate, p.TenorMonths, start);
            priced.Add(new QuoteLeg(i, p.Code, p.Name, p.TenorMonths, p.AnnualRate, l.Amount, maturity, interest, l.Amount + interest));
        }
        decimal total = priced.Sum(x => x.Amount);
        if (total > balance) throw new BankException($"Insufficient balance: {Fmt.Inr((double)balance)} available for {Fmt.Inr((double)total)}.");
        var after = balance - total;
        var warnings = new List<string>();
        if (buffer is { } b && after < b) warnings.Add($"Your savings balance after booking ({Fmt.Inr((double)after)}) would be below your chosen buffer of {Fmt.Inr((double)b)}.");
        string lockText = priced.Count == 1
            ? $"Funds are locked until {Fmt.Date(priced[0].MaturityDate)}."
            : "Each deposit is locked until its own maturity date: " + string.Join("; ", priced.Select(x => $"{x.ProductCode} until {Fmt.Date(x.MaturityDate)}")) + ".";
        string terms = $"Rate card v{version}. {lockText} Breaking early pays the deposit rate minus {Fmt.Pct((double)card.PrematurePenaltyRate, 1)} as simple interest for the time held. All deposits in this quote are booked together or not at all.";

        var q = new Quote("Q-" + Guid.NewGuid().ToString("N")[..12].ToUpperInvariant(), customerId, start, _now() + QuoteLifetime, version, priced,
            total, priced.Sum(x => x.Interest), after, warnings, terms, "open");
        db.Quotes.Add(new QuoteRow
        {
            Id = q.QuoteId, CustomerId = customerId, StartDate = start, ExpiresUtc = q.ExpiresAt.UtcDateTime, RateCardVersion = version, Status = "open",
            CreatedUtc = _now().UtcDateTime,
            Legs = priced.Select(l => new QuoteLegRow
            {
                QuoteId = q.QuoteId, Leg = l.Leg, ProductCode = l.ProductCode, ProductName = l.ProductName, TenorMonths = l.TenorMonths,
                AnnualRate = l.AnnualRate, Amount = l.Amount, Interest = l.Interest, MaturityDate = l.MaturityDate,
            }).ToList(),
        });
        return q;
    });

    public Quote CreateQuote(string customerId, string productCode, decimal amount, decimal? buffer = null, int? planRateCardVersion = null) =>
        CreateQuote(customerId, new[] { new LegRequest(productCode, amount) }, buffer, planRateCardVersion);

    // ---------------------------------------------------------------- booking

    /// <summary>
    /// Books every leg of a quote in one transaction: one conditional savings debit, one deposit and one ledger entry
    /// per leg, quote marked booked. Idempotent per quote; the conditional debit makes overspending impossible.
    /// </summary>
    public Booking Confirm(string customerId, string quoteId, bool explicitConfirmation)
    {
        if (!explicitConfirmation) throw new BankException("Booking requires explicit confirmation (confirm = true).");
        // A repeated confirmation is answered from the database without a write.
        if (Read(db => BookedAlready(db, customerId, quoteId)) is { } done) return done;
        return Write("booking", db =>
        {
            var q = db.Quotes.AsNoTracking().Include(x => x.Legs).SingleOrDefault(x => x.Id == quoteId && x.CustomerId == customerId)
                    ?? throw new BankException("Quote not found. Request a new quote.", 404);
            if (BookedAlready(db, customerId, quoteId) is { } existing) return existing;
            if (q.Status == "invalidated") throw new BankException("Rates changed since this quote, so it was withdrawn. Request a new quote.", 409);
            if (_now().UtcDateTime > q.ExpiresUtc) throw new BankException("Quote expired. Request a new quote.", 409);
            var settings = Settings(db);
            var clock = settings.BusinessDate;
            if (q.StartDate != clock) throw new BankException("The business date changed since this quote. Request a new quote.", 409);

            var legs = q.Legs.OrderBy(l => l.Leg).ToList();
            int current = settings.RateCardVersion;
            foreach (var l in legs)
            {
                var live = db.RateProducts.AsNoTracking().SingleOrDefault(p => p.Version == current && p.Code == l.ProductCode);
                if (live is null || live.AnnualRate != l.AnnualRate || live.TenorMonths != l.TenorMonths) throw new BankException("Rates changed since this quote. Request a new quote.", 409);
            }

            decimal total = legs.Sum(l => l.Amount);
            if (db.Customers.Where(c => c.Id == customerId && c.SavingsBalance >= total)
                  .ExecuteUpdate(s => s.SetProperty(c => c.SavingsBalance, c => c.SavingsBalance - total)) != 1)
                throw new BankException("Insufficient balance for this booking (the balance changed since the quote).", 409);
            var booked = new List<DepositRow>();
            foreach (var l in legs)
            {
                string id = $"FD{settings.NextDepositNumber++:00000}";
                var d = new DepositRow
                {
                    Id = id, CustomerId = customerId, ProductCode = l.ProductCode, TenorMonths = l.TenorMonths, AnnualRate = l.AnnualRate, Principal = l.Amount,
                    StartDate = clock, MaturityDate = l.MaturityDate, Interest = l.Interest, MaturityAmount = l.Amount + l.Interest, Status = DepositStatus.Active,
                    QuoteId = quoteId, QuoteLeg = l.Leg, RateCardVersion = q.RateCardVersion,
                };
                db.Deposits.Add(d);
                db.LedgerEntries.Add(new LedgerEntryRow
                {
                    CustomerId = customerId, Date = clock, Amount = -l.Amount, Description = $"FD BOOKED {id} {l.ProductCode}",
                    Category = "deposit", EntryType = EntryTypes.FdBooking, DepositId = id,
                });
                booked.Add(d);
            }
            db.SaveChanges();
            if (db.Quotes.Where(x => x.Id == quoteId && x.Status == "open").ExecuteUpdate(s => s.SetProperty(x => x.Status, "booked")) != 1)
                throw new BankException("Quote is no longer open.", 409);
            var balance = db.Customers.Where(c => c.Id == customerId).Select(c => c.SavingsBalance).Single();
            Notify(db, customerId, EntryTypes.FdBooking, booked.Count == 1 ? $"Fixed deposit {booked[0].Id} opened" : $"{booked.Count} fixed deposits opened",
                string.Join("\n", booked.Select(d => $"{d.Id} {d.ProductCode}: {Inr(d.Principal)} at {d.AnnualRate:P2} from {d.StartDate:dd MMM yyyy}, matures {d.MaturityDate:dd MMM yyyy} for {Inr(d.MaturityAmount)} (before TDS). At maturity: {InstructionText(d.MaturityInstruction)}."))
                + $"\n\n{Inr(total)} was debited from savings. Available balance: {Inr(balance)}.");
            db.SaveChanges();
            return new Booking(quoteId, booked.Select(ToDeposit).ToList(), total, balance);
        });
    }

    private static Booking? BookedAlready(BankDbContext db, string customerId, string quoteId)
    {
        if (!db.Quotes.Any(q => q.Id == quoteId && q.CustomerId == customerId && q.Status == "booked")) return null;
        var existing = db.Deposits.AsNoTracking().Where(d => d.QuoteId == quoteId).OrderBy(d => d.QuoteLeg).AsEnumerable().Select(ToDeposit).ToList();
        var bal = db.Customers.Where(c => c.Id == customerId).Select(c => c.SavingsBalance).Single();
        return new Booking(quoteId, existing, existing.Sum(d => d.Principal), bal);
    }

    // ---------------------------------------------------------------- premature withdrawal

    /// <summary>
    /// Prices breaking an active deposit today: simple interest at (contract rate − penalty) for the days held,
    /// floored at zero (FdMath.PrematureInterest). The penalty comes from the rate card the deposit was booked on.
    /// </summary>
    public BreakPreview PreviewBreak(string customerId, string depositId)
    {
        _ = Clock; // live mode: roll the business date first
        return Read(db => PriceBreak(db, customerId, depositId).Preview);
    }

    private (DepositRow Row, BreakPreview Preview) PriceBreak(BankDbContext db, string customerId, string depositId)
    {
        var d = db.Deposits.SingleOrDefault(x => x.Id == depositId && x.CustomerId == customerId) ?? throw new BankException($"Deposit '{depositId}' not found.", 404);
        if (d.Status != DepositStatus.Active) throw new BankException($"Deposit {d.Id} is already {d.Status.ToString().ToLowerInvariant()}.", 409);
        var clock = Settings(db).BusinessDate;
        if (clock >= d.MaturityDate) throw new BankException($"Deposit {d.Id} has reached maturity; it is paid in full by end-of-day processing.", 409);
        var penalty = db.RateCards.Where(r => r.Version == d.RateCardVersion).Select(r => r.PrematurePenaltyRate).Single();
        int days = clock.DayNumber - d.StartDate.DayNumber;
        var interest = (decimal)FdMath.PrematureInterest((double)d.Principal, (double)d.AnnualRate, (double)penalty, days);
        var effective = Math.Max(0, d.AnnualRate - penalty);
        var terms = $"Breaking {d.Id} today ({days} days held) pays {Fmt.Pct((double)effective, 2)} simple interest " +
                    $"(deposit rate {Fmt.Pct((double)d.AnnualRate, 2)} minus {Fmt.Pct((double)penalty, 1)} penalty) instead of the {Fmt.Inr((double)d.Interest)} due at maturity.";
        var tds = ComputeTds(db, customerId, clock, interest);
        if (tds.Tds > 0) terms += $" TDS of {Fmt.Inr((double)tds.Tds)} is deducted ({tds.Basis}).";
        return (d, new BreakPreview(d.Id, clock, days, d.Principal, d.AnnualRate, penalty, effective, interest, d.Principal + interest, d.Interest - interest, terms)
        { Tds = tds.Tds, TdsBasis = tds.Basis });
    }

    /// <summary>
    /// Breaks a deposit: credits principal + reduced interest to savings, marks it Closed, one ledger entry, one
    /// transaction. The caller must confirm and echo the previewed payout; the unique payout index forbids a second credit.
    /// </summary>
    public BreakResult BreakDeposit(string customerId, string depositId, bool explicitConfirmation, decimal expectedPayout)
    {
        if (!explicitConfirmation) throw new BankException("Early withdrawal requires explicit confirmation (confirm = true).");
        return Write("break", db =>
        {
            var (d, p) = PriceBreak(db, customerId, depositId);
            if (p.Payout != expectedPayout)
                throw new BankException($"The payout is now {Fmt.Inr((double)p.Payout)}, not {Fmt.Inr((double)expectedPayout)} (the business date changed). Review the new amount.", 409);
            d.Status = DepositStatus.Closed; d.PaidOutOn = p.AsOf; d.PaidAmount = p.Payout;
            db.LedgerEntries.Add(new LedgerEntryRow
            {
                CustomerId = customerId, Date = p.AsOf, Amount = p.Payout, Description = $"FD PREMATURE {d.Id} {d.ProductCode}",
                Category = "deposit", EntryType = EntryTypes.FdPremature, DepositId = d.Id,
            });
            db.SaveChanges();
            var tds = DeductTds(db, d, p.AsOf, p.Interest);
            var net = p.Payout - tds;
            db.Customers.Where(c => c.Id == customerId).ExecuteUpdate(s => s.SetProperty(c => c.SavingsBalance, c => c.SavingsBalance + net));
            var balance = db.Customers.Where(c => c.Id == customerId).Select(c => c.SavingsBalance).Single();
            Notify(db, customerId, EntryTypes.FdPremature, $"Fixed deposit {d.Id} closed early",
                $"{d.Id} ({Inr(d.Principal)}) was closed on {p.AsOf:dd MMM yyyy}, before its maturity date {d.MaturityDate:dd MMM yyyy}. Paid to savings: {Inr(p.Payout)}"
                + (tds > 0 ? $" less TDS {Inr(tds)} = {Inr(net)}" : "") + $". Available balance: {Inr(balance)}.\n\nIf you did not ask for this, contact the bank at once.");
            db.SaveChanges();
            return new BreakResult(ToDeposit(d), p.Payout, balance) { Tds = tds };
        });
    }

    // ---------------------------------------------------------------- end-of-day processing: maturities + savings interest

    /// <summary>Moves the business date and runs end-of-day processing for the days passed, in the same transaction.</summary>
    public List<Payout> AdvanceClock(int days) => AdvanceClockDetailed(days).Payouts.ToList();

    public EndOfDayResult AdvanceClockDetailed(int days)
    {
        if (LiveClock) throw new BankException("The business date follows the calendar in live mode; it cannot be moved by hand.", 409);
        if (days is < 1 or > 800) throw new BankException("Advance between 1 and 800 days.");
        return Write("settlement", db =>
        {
            var s = Settings(db);
            s.BusinessDate = s.BusinessDate.AddDays(days);
            db.SaveChanges();
            return EndOfDay(db, "clock-advance");
        });
    }

    /// <summary>Settles anything due at the current date and accrues/credits savings interest. Idempotent.</summary>
    public List<Payout> ProcessMaturities() => RunEndOfDay("manual").Payouts.ToList();

    /// <summary>The end-of-day job (scheduled by <see cref="EndOfDayJob"/> or triggered by an admin). Idempotent.</summary>
    public EndOfDayResult RunEndOfDay(string trigger) => Write("settlement", db => { AdvanceToToday(db); return EndOfDay(db, trigger); }, syncDate: false);

    // ---------------------------------------------------------------- TDS on FD interest

    public static int FinancialYearOf(DateOnly d) => d.Month >= 4 ? d.Year : d.Year - 1;
    public static string FyLabel(int fy) => $"FY {fy}-{(fy + 1) % 100:D2}";

    /// <summary>Works out the TDS on one FD interest payment, given what was already paid and deducted this financial year.</summary>
    private TdsComputation ComputeTds(BankDbContext db, string customerId, DateOnly date, decimal interest)
    {
        var c = db.Customers.AsNoTracking().Single(x => x.Id == customerId);
        int fy = FinancialYearOf(date);
        var t = _opt.Tax;
        if (interest <= 0) return new(fy, 0, 0, 0, "no interest");
        if (c.TdsDeclarationFy == fy) return new(fy, interest, 0, 0, $"Form 15G/15H declared for {FyLabel(fy)}");
        bool senior = IsSenior(c.DateOfBirth, fy);
        var threshold = senior ? t.SeniorThreshold : t.Threshold;
        var prior = db.TdsRecords.Where(r => r.CustomerId == customerId && r.FinancialYear == fy);
        decimal paidBefore = prior.Sum(r => (decimal?)r.Interest) ?? 0, deductedBefore = prior.Sum(r => (decimal?)r.Tds) ?? 0;
        var total = paidBefore + interest;
        var rate = c.Pan != null ? t.RateWithPan : t.RateWithoutPan;
        if (total <= threshold)
            return new(fy, interest, 0, 0, $"{FyLabel(fy)} FD interest {Fmt.Inr((double)total)} within the {Fmt.Inr((double)threshold)} threshold");
        // Once the year's interest passes the threshold, TDS applies to the whole year's interest (rounded to the rupee).
        var due = Math.Round(total * rate, 0, MidpointRounding.AwayFromZero) - deductedBefore;
        return new(fy, interest, rate, Math.Max(0, due),
            $"{Fmt.Pct((double)rate, 0)}{(c.Pan == null ? " (no PAN)" : "")} on {FyLabel(fy)} FD interest {Fmt.Inr((double)total)}, above the {Fmt.Inr((double)threshold)} threshold{(senior ? " for senior citizens" : "")}");
    }

    private bool IsSenior(DateOnly? dob, int fy) => dob is { } b && b.AddYears(_opt.Tax.SeniorAge) <= new DateOnly(fy + 1, 3, 31);

    /// <summary>Records the payment, books any TDS as its own ledger debit and returns it (the caller credits payout − TDS).</summary>
    private decimal DeductTds(BankDbContext db, DepositRow d, DateOnly date, decimal interest)
    {
        var t = ComputeTds(db, d.CustomerId, date, interest);
        db.TdsRecords.Add(new TdsRecordRow
        {
            CustomerId = d.CustomerId, FinancialYear = t.FinancialYear, DepositId = d.Id, Date = date, Interest = Math.Max(0, interest), Rate = t.Rate, Tds = t.Tds, Basis = t.Basis,
        });
        d.TdsDeducted = t.Tds;
        if (t.Tds > 0)
            db.LedgerEntries.Add(new LedgerEntryRow
            {
                CustomerId = d.CustomerId, Date = date, Amount = -t.Tds, Description = $"TDS ON FD INTEREST {d.Id} {FyLabel(t.FinancialYear)}",
                Category = "tax", EntryType = EntryTypes.Tds, DepositId = d.Id,
            });
        db.SaveChanges();
        return t.Tds;
    }

    public TaxSummary TaxSummary(string customerId, int? financialYear = null) => Read(db =>
    {
        var c = db.Customers.SingleOrDefault(x => x.Id == customerId) ?? throw new BankException($"Unknown customer '{customerId}'.", 404);
        int fy = financialYear ?? FinancialYearOf(Settings(db).BusinessDate);
        var rows = db.TdsRecords.Where(r => r.CustomerId == customerId && r.FinancialYear == fy).OrderBy(r => r.Date).ThenBy(r => r.Id).ToList();
        bool senior = IsSenior(c.DateOfBirth, fy);
        return new TaxSummary(customerId, fy, FyLabel(fy), c.Pan != null, senior, c.TdsDeclarationFy == fy,
            senior ? _opt.Tax.SeniorThreshold : _opt.Tax.Threshold, c.Pan != null ? _opt.Tax.RateWithPan : _opt.Tax.RateWithoutPan,
            rows.Sum(r => r.Interest), rows.Sum(r => r.Tds), rows);
    });

    public List<TdsRecordRow> TdsRegister(int? financialYear) => Read(db =>
    {
        int fy = financialYear ?? FinancialYearOf(Settings(db).BusinessDate);
        return db.TdsRecords.Where(r => r.FinancialYear == fy).OrderBy(r => r.Date).ThenBy(r => r.Id).ToList();
    });

    // ---------------------------------------------------------------- customers: opening an account, KYC profile

    public static bool ValidPan(string pan) => System.Text.RegularExpressions.Regex.IsMatch(pan, "^[A-Z]{5}[0-9]{4}[A-Z]$");

    /// <summary>Opens a new savings customer with a zero balance (self-service registration). Returns the customer id.</summary>
    public string OpenCustomer(string name, DateOnly dateOfBirth, string? pan)
    {
        name = name.Trim();
        if (name.Length is < 2 or > 80) throw new BankException("Name must be 2 to 80 characters.");
        pan = NormalisePan(pan);
        return Write("open", db =>
        {
            var s = Settings(db);
            if (dateOfBirth > s.BusinessDate.AddYears(-18)) throw new BankException("You must be 18 or older to open an account.");
            if (dateOfBirth < s.BusinessDate.AddYears(-120)) throw new BankException("Check the date of birth.");
            if (pan != null && db.Customers.Any(c => c.Pan == pan)) throw new BankException("An account with this PAN already exists.", 409);
            string id;
            do id = $"C{s.NextCustomerNumber++:D6}"; while (db.Customers.Any(c => c.Id == id));
            db.Customers.Add(new CustomerRow { Id = id, Name = name, Profile = $"Customer since {s.BusinessDate:d MMM yyyy}", OpenedOn = s.BusinessDate, DateOfBirth = dateOfBirth, Pan = pan });
            db.SaveChanges();
            return id;
        });
    }

    /// <summary>Removes a customer that has no ledger history yet (used to undo a registration whose sign-in could not be created).</summary>
    public void DeleteEmptyCustomer(string id) => Write("open", db =>
    {
        if (db.LedgerEntries.Any(l => l.CustomerId == id) || db.Deposits.Any(d => d.CustomerId == id) || db.Quotes.Any(q => q.CustomerId == id)) return 0;
        return db.Customers.Where(c => c.Id == id).ExecuteDelete();
    });

    private static string? NormalisePan(string? pan)
    {
        if (string.IsNullOrWhiteSpace(pan)) return null;
        pan = pan.Trim().ToUpperInvariant();
        if (!ValidPan(pan)) throw new BankException("PAN must look like ABCDE1234F.");
        return pan;
    }

    public CustomerProfile Profile(string id) => Read(db => ToProfile(db.Customers.SingleOrDefault(c => c.Id == id) ?? throw new BankException($"Unknown customer '{id}'.", 404), FinancialYearOf(Settings(db).BusinessDate)));

    private static CustomerProfile ToProfile(CustomerRow c, int fy) =>
        new(c.Id, c.Name, c.OpenedOn, c.DateOfBirth, c.Pan is { } p ? new string('X', 5) + p[5..9] + "X" : null, c.TdsDeclarationFy == fy, fy,
            c.NomineeName is { } n ? new Nominee(n, c.NomineeRelation ?? "", c.NomineeDateOfBirth ?? default, c.NomineeGuardian) : null, c.ClosedOn);

    public bool IsClosed(string id) => Read(db => db.Customers.Where(c => c.Id == id).Select(c => c.ClosedOn).SingleOrDefault() != null);

    /// <summary>
    /// Closes a customer account. Only with no active deposit and a zero balance (withdraw or transfer first), so no money
    /// is ever stranded. Records are kept (record-keeping rules); the caller blocks sign-in.
    /// </summary>
    public CustomerProfile CloseAccount(string id) => Write("close", db =>
    {
        var c = db.Customers.SingleOrDefault(x => x.Id == id) ?? throw new BankException($"Unknown customer '{id}'.", 404);
        if (c.ClosedOn != null) throw new BankException("This account is already closed.", 409);
        var active = db.Deposits.Where(d => d.CustomerId == id && d.Status == DepositStatus.Active).Select(d => d.Id).ToList();
        if (active.Count > 0) throw new BankException($"Close or wait for your active fixed deposits first ({string.Join(", ", active)}).", 409);
        if (c.SavingsBalance != 0) throw new BankException($"Withdraw your balance of {Inr(c.SavingsBalance)} first, so nothing is left in the account.", 409);
        var today = Settings(db).BusinessDate;
        c.ClosedOn = today;
        Notify(db, id, "account_closed", $"Account {id} closed",
            $"Your account {id} was closed on {today:dd MMM yyyy} at your request. Statements and tax records stay available from the bank on request.\n\nIf you did not ask for this, contact the bank at once.");
        db.SaveChanges();
        return ToProfile(c, FinancialYearOf(today));
    });

    /// <summary>Queues an alert outside a money movement (for example a sign-in from a new address).</summary>
    public void QueueAlert(string customerId, string kind, string subject, string body) => Write("alert", db =>
    {
        Notify(db, customerId, kind, subject, body); db.SaveChanges(); return 0;
    }, syncDate: false);

    public static DateTime IndiaTime(DateTimeOffset utc) => TimeZoneInfo.ConvertTime(utc, India).DateTime;

    /// <summary>Interest paid and TDS deducted in a financial year, for the customer's certificate.</summary>
    public InterestCertificate Certificate(string id, int? financialYear) => Read(db =>
    {
        var c = db.Customers.SingleOrDefault(x => x.Id == id) ?? throw new BankException($"Unknown customer '{id}'.", 404);
        var today = Settings(db).BusinessDate;
        int fy = financialYear ?? FinancialYearOf(today);
        if (fy > FinancialYearOf(today) || fy < 2000) throw new BankException("Choose a financial year up to the current one.");
        var from = new DateOnly(fy, 4, 1); var to = new DateOnly(fy + 1, 3, 31);
        var fd = (from r in db.TdsRecords join d in db.Deposits on r.DepositId equals d.Id
                  where r.CustomerId == id && r.FinancialYear == fy orderby r.Date, r.Id
                  select new CertificateFdLine(r.Date, d.Id, d.ProductCode, d.Principal, r.Interest, r.Rate, r.Tds, r.Basis)).ToList();
        var savings = db.LedgerEntries.Where(l => l.CustomerId == id && l.EntryType == EntryTypes.Interest && l.Date >= from && l.Date <= to)
            .OrderBy(l => l.Date).Select(l => new CertificateSavingsLine(l.Date, l.Description, l.Amount)).ToList();
        return new InterestCertificate(id, c.Name, c.Pan, fy, FyLabel(fy), from, to < today ? to : today, today, fd, savings);
    });

    /// <summary>Readiness for a load balancer: database reachable, schema current, and (live) end-of-day ran in the last 26 hours.</summary>
    public (bool Ready, List<string> Problems) Readiness(bool expectDailyJob)
    {
        var problems = new List<string>();
        try
        {
            using var db = NewDb();
            if (!db.Database.CanConnect()) problems.Add("database unreachable");
            else
            {
                if (db.Database.GetPendingMigrations().Any()) problems.Add("database schema is behind: run scripts/db-setup.sh");
                if (expectDailyJob && LiveClock)
                {
                    var last = db.JobRuns.OrderByDescending(j => j.Id).Select(j => (DateTime?)j.StartedUtc).FirstOrDefault();
                    if (last == null || _now().UtcDateTime - last > TimeSpan.FromHours(26)) problems.Add($"end-of-day has not run since {last:u}");
                }
            }
        }
        catch (Exception e) { problems.Add("database error: " + e.GetType().Name); }
        return (problems.Count == 0, problems);
    }

    public static readonly string[] NomineeRelations = { "Spouse", "Son", "Daughter", "Father", "Mother", "Brother", "Sister", "Other relative", "Other" };

    /// <summary>Registers, replaces (name non-empty) or cancels (name empty) the nominee. A minor nominee needs a guardian.</summary>
    public CustomerProfile SetNominee(string id, string? name, string? relation, DateOnly? dateOfBirth, string? guardian) => Write("nominee", db =>
    {
        var c = db.Customers.SingleOrDefault(x => x.Id == id) ?? throw new BankException($"Unknown customer '{id}'.", 404);
        var today = Settings(db).BusinessDate;
        name = name?.Trim();
        if (string.IsNullOrEmpty(name))
        {
            c.NomineeName = c.NomineeRelation = c.NomineeGuardian = null; c.NomineeDateOfBirth = null;
            Notify(db, id, "nominee", "Nominee cancelled", $"The nomination on account {id} was cancelled on {today:dd MMM yyyy}. If you did not do this, contact the bank at once.");
        }
        else
        {
            if (name.Length < 2 || name.Length > 100) throw new BankException("Enter the nominee's full name (2 to 100 characters).");
            var rel = NomineeRelations.FirstOrDefault(r => string.Equals(r, relation?.Trim(), StringComparison.OrdinalIgnoreCase))
                      ?? throw new BankException("Choose the nominee's relationship: " + string.Join(", ", NomineeRelations) + ".");
            if (dateOfBirth is not { } dob || dob > today || dob < today.AddYears(-120)) throw new BankException("Enter the nominee's date of birth.");
            guardian = string.IsNullOrWhiteSpace(guardian) ? null : guardian.Trim();
            bool minor = dob > today.AddYears(-18);
            if (minor && (guardian is null || guardian.Length < 2)) throw new BankException("The nominee is under 18: enter the name of a guardian who will act for them.");
            if (guardian?.Length > 100) throw new BankException("The guardian's name is too long.");
            c.NomineeName = name; c.NomineeRelation = rel; c.NomineeDateOfBirth = dob; c.NomineeGuardian = minor ? guardian : null;
            Notify(db, id, "nominee", "Nominee registered", $"{name} ({rel.ToLowerInvariant()}) is now the nominee on account {id}, from {today:dd MMM yyyy}. If you did not do this, contact the bank at once.");
        }
        db.SaveChanges();
        return ToProfile(c, FinancialYearOf(today));
    });

    // ---------------------------------------------------------------- maturity instructions and alerts

    /// <summary>Sets what happens to an active deposit at maturity. Takes effect at the next settlement.</summary>
    public Deposit SetMaturityInstruction(string customerId, string depositId, string? instruction) => Write("instruction", db =>
    {
        var i = MaturityInstructions.All.FirstOrDefault(x => x == instruction?.Trim().ToLowerInvariant())
                ?? throw new BankException("Instruction must be one of: " + string.Join(", ", MaturityInstructions.All) + ".");
        var d = db.Deposits.SingleOrDefault(x => x.Id == depositId && x.CustomerId == customerId) ?? throw new BankException($"Deposit '{depositId}' not found.", 404);
        if (d.Status != DepositStatus.Active) throw new BankException($"Deposit {d.Id} is already {d.Status.ToString().ToLowerInvariant()}.", 409);
        d.MaturityInstruction = i;
        db.SaveChanges();
        return ToDeposit(d);
    });

    public static string InstructionText(string i) => i switch
    {
        MaturityInstructions.RenewPrincipal => "renew the principal, pay the interest to savings",
        MaturityInstructions.RenewAll => "renew principal and interest",
        _ => "pay everything to savings",
    };

    /// <summary>Queues a customer alert in the current transaction (outbox); NotificationSender e-mails it after commit.</summary>
    private void Notify(BankDbContext db, string customerId, string kind, string subject, string body) =>
        db.Notifications.Add(new NotificationRow { CustomerId = customerId, CreatedUtc = _now().UtcDateTime, Kind = kind, Subject = subject, Body = body });

    private static string Inr(decimal x) => Fmt.Inr((double)x);

    /// <summary>Updates KYC details used for TDS: PAN (only adds or corrects), date of birth, and a Form 15G/15H declaration for the current financial year.</summary>
    public CustomerProfile UpdateProfile(string id, string? pan, DateOnly? dateOfBirth, bool? declaration15GH)
    {
        var p = NormalisePan(pan);
        return Write("profile", db =>
        {
            var c = db.Customers.SingleOrDefault(x => x.Id == id) ?? throw new BankException($"Unknown customer '{id}'.", 404);
            var s = Settings(db);
            int fy = FinancialYearOf(s.BusinessDate);
            if (p != null && p != c.Pan)
            {
                if (db.Customers.Any(x => x.Pan == p && x.Id != id)) throw new BankException("This PAN is registered to another customer.", 409);
                c.Pan = p;
            }
            if (dateOfBirth is { } dob)
            {
                if (dob > s.BusinessDate.AddYears(-18) || dob < s.BusinessDate.AddYears(-120)) throw new BankException("Check the date of birth.");
                c.DateOfBirth = dob;
            }
            if (declaration15GH is { } decl) c.TdsDeclarationFy = decl ? fy : (c.TdsDeclarationFy == fy ? null : c.TdsDeclarationFy);
            db.SaveChanges();
            return ToProfile(c, fy);
        });
    }

    private EndOfDayResult EndOfDay(BankDbContext db, string trigger)
    {
        var s = Settings(db);
        var payouts = Settle(db, s.BusinessDate);
        var (rows, credits, credited) = AccrueSavingsInterest(db, s);
        db.JobRuns.Add(new JobRunRow
        {
            Trigger = trigger, StartedUtc = _now().UtcDateTime, BusinessDate = s.BusinessDate, MaturitiesPaid = payouts.Count,
            AccrualRows = rows, InterestCredits = credits, InterestCredited = credited,
        });
        db.SaveChanges();
        return new EndOfDayResult(s.BusinessDate, trigger, payouts, rows, credits, credited);
    }

    private List<Payout> Settle(BankDbContext db, DateOnly clock)
    {
        var paid = new List<Payout>();
        // Repeat: a renewal made during a long catch-up can itself mature before the business date.
        while (true)
        {
            var due = db.Deposits.Where(d => d.Status == DepositStatus.Active && d.MaturityDate <= clock).OrderBy(d => d.MaturityDate).ThenBy(d => d.Id).ToList();
            if (due.Count == 0) return paid;
            foreach (var d in due)
            {
                d.Status = DepositStatus.Matured; d.PaidOutOn = d.MaturityDate; d.PaidAmount = d.MaturityAmount;
                // Unique payout index: a deposit can only ever be credited once (maturity or early, never both).
                db.LedgerEntries.Add(new LedgerEntryRow
                {
                    CustomerId = d.CustomerId, Date = d.MaturityDate, Amount = d.MaturityAmount, Description = $"FD MATURITY {d.Id} {d.ProductCode}",
                    Category = "deposit", EntryType = EntryTypes.FdMaturity, DepositId = d.Id,
                });
                db.SaveChanges();
                var tds = DeductTds(db, d, d.MaturityDate, d.MaturityAmount - d.Principal);
                var amount = d.MaturityAmount - tds;
                db.Customers.Where(c => c.Id == d.CustomerId).ExecuteUpdate(x => x.SetProperty(c => c.SavingsBalance, c => c.SavingsBalance + amount));
                string why = "";
                var renewal = d.MaturityInstruction == MaturityInstructions.Payout ? null : Renew(db, d, amount, out why);
                var text = $"{d.Id} ({Inr(d.Principal)} at {d.AnnualRate:P2}) matured on {d.MaturityDate:dd MMM yyyy}: {Inr(d.MaturityAmount)}"
                           + (tds > 0 ? $" less TDS {Inr(tds)} = {Inr(amount)}" : "") + " credited to savings.";
                if (renewal != null)
                    text += $"\n\nAs instructed, {Inr(renewal.Principal)} was renewed as {renewal.Id} ({renewal.ProductCode}) at {renewal.AnnualRate:P2} until {renewal.MaturityDate:dd MMM yyyy} (maturity value {Inr(renewal.MaturityAmount)} before TDS).";
                else if (d.MaturityInstruction != MaturityInstructions.Payout)
                    text += $"\n\nIt could not be renewed ({why}), so the full amount stays in savings.";
                var balance = db.Customers.Where(c => c.Id == d.CustomerId).Select(c => c.SavingsBalance).Single();
                Notify(db, d.CustomerId, EntryTypes.FdMaturity, renewal != null ? $"Fixed deposit {d.Id} matured and renewed" : $"Fixed deposit {d.Id} matured",
                    text + $" Available balance: {Inr(balance)}.");
                db.SaveChanges();
                paid.Add(new Payout(d.CustomerId, ToDeposit(d)));
            }
        }
    }

    /// <summary>
    /// Renews a matured deposit on the same product at the rate card in force on its maturity date's settlement,
    /// starting on the maturity date. The renewal amount is debited from the savings just credited, in the same
    /// transaction, with its own booking entry.
    /// </summary>
    private DepositRow? Renew(BankDbContext db, DepositRow old, decimal netPayout, out string why)
    {
        var s = Settings(db);
        var p = db.RateProducts.AsNoTracking().SingleOrDefault(x => x.Version == s.RateCardVersion && x.Code == old.ProductCode);
        var amount = old.MaturityInstruction == MaturityInstructions.RenewAll ? netPayout : old.Principal;
        why = "";
        if (p is null) { why = $"product {old.ProductCode} is no longer offered"; return null; }
        if (amount < p.MinAmount || amount > p.MaxAmount) { why = $"{Inr(amount)} is outside the {Inr(p.MinAmount)} to {Inr(p.MaxAmount)} range for {p.Code}"; return null; }
        if (db.Customers.Where(c => c.Id == old.CustomerId && c.SavingsBalance >= amount)
              .ExecuteUpdate(x => x.SetProperty(c => c.SavingsBalance, c => c.SavingsBalance - amount)) != 1) { why = "the savings balance is too low"; return null; }
        var start = old.MaturityDate;
        var interest = (decimal)FdMath.Interest((double)amount, (double)p.AnnualRate, p.TenorMonths, start);
        var id = $"FD{s.NextDepositNumber++:00000}";
        var d = new DepositRow
        {
            Id = id, CustomerId = old.CustomerId, ProductCode = p.Code, TenorMonths = p.TenorMonths, AnnualRate = p.AnnualRate, Principal = amount,
            StartDate = start, MaturityDate = FdMath.MaturityDate(start, p.TenorMonths), Interest = interest, MaturityAmount = amount + interest,
            Status = DepositStatus.Active, MaturityInstruction = old.MaturityInstruction, RenewedFrom = old.Id,
            QuoteId = $"renewal-{old.Id}", QuoteLeg = 1, RateCardVersion = s.RateCardVersion,
        };
        old.RenewedTo = id;
        db.Deposits.Add(d);
        db.LedgerEntries.Add(new LedgerEntryRow
        {
            CustomerId = old.CustomerId, Date = start, Amount = -amount, Description = $"FD RENEWED {id} {p.Code} FROM {old.Id}",
            Category = "deposit", EntryType = EntryTypes.FdBooking, DepositId = id,
        });
        db.SaveChanges();
        return d;
    }

    /// <summary>
    /// Accrues daily savings interest for every day since the last run (sql/interest_accrual.sql), and credits each
    /// completed month on the first day of the next month. Month by month, so a credit is in the balance before the
    /// next month's days are accrued.
    /// </summary>
    private static (int Rows, int Credits, decimal Credited) AccrueSavingsInterest(BankDbContext db, BankSettings s)
    {
        int rows = 0, credits = 0; decimal credited = 0;
        var day = s.LastAccrualDate.AddDays(1);
        while (day <= s.BusinessDate)
        {
            if (day.Day == 1) { var (n, amt) = CreditMonth(db, day.AddMonths(-1), day); credits += n; credited += amt; }
            var monthEnd = new DateOnly(day.Year, day.Month, 1).AddMonths(1).AddDays(-1);
            var segmentEnd = monthEnd < s.BusinessDate ? monthEnd : s.BusinessDate;
            rows += db.Database.ExecuteSqlRaw(SqlFiles.InterestAccrual, DateParam("@from", day), DateParam("@to", segmentEnd));
            day = segmentEnd.AddDays(1);
        }
        s.LastAccrualDate = s.BusinessDate;
        db.SaveChanges();
        return (rows, credits, credited);
    }

    private static (int Count, decimal Amount) CreditMonth(BankDbContext db, DateOnly periodStart, DateOnly creditDate)
    {
        var periodEnd = creditDate.AddDays(-1);
        var sums = db.SavingsAccruals
            .Where(a => a.AccrualDate >= periodStart && a.AccrualDate <= periodEnd
                        && !db.InterestCredits.Any(ic => ic.CustomerId == a.CustomerId && ic.PeriodStart == periodStart))
            .GroupBy(a => a.CustomerId).Select(g => new { CustomerId = g.Key, Amount = g.Sum(a => a.Amount) }).ToList();
        int n = 0; decimal total = 0;
        foreach (var x in sums.OrderBy(x => x.CustomerId))
        {
            var amount = Math.Round(x.Amount, 2, MidpointRounding.AwayFromZero);
            if (amount <= 0) continue;
            var entry = new LedgerEntryRow
            {
                CustomerId = x.CustomerId, Date = creditDate, Amount = amount, Description = $"SAVINGS INTEREST {periodStart:MMM yyyy}",
                Category = "interest", EntryType = EntryTypes.Interest,
            };
            db.LedgerEntries.Add(entry);
            db.SaveChanges();
            db.InterestCredits.Add(new InterestCreditRow { CustomerId = x.CustomerId, PeriodStart = periodStart, CreditedOn = creditDate, Amount = amount, LedgerEntryId = entry.Id });
            db.SaveChanges();
            db.Customers.Where(c => c.Id == x.CustomerId).ExecuteUpdate(u => u.SetProperty(c => c.SavingsBalance, c => c.SavingsBalance + amount));
            n++; total += amount;
        }
        return (n, total);
    }

    private static SqlParameter DateParam(string name, DateOnly d) => new(name, SqlDbType.Date) { Value = d.ToDateTime(TimeOnly.MinValue) };

    // ---------------------------------------------------------------- rates

    /// <summary>
    /// Publishes a new rate card version in one transaction. Future quotes and plans use it, open quotes that contain a
    /// changed product are invalidated, and booked deposits keep the terms stored on them.
    /// </summary>
    public PublishResult PublishRates(IReadOnlyList<RateChange> changes, decimal? savingsRate, string admin)
    {
        if (changes.Count == 0 && savingsRate is null) throw new BankException("No changes to publish.");
        foreach (var ch in changes)
            if (ch.AnnualRate is <= 0 or >= 0.20m) throw new BankException($"Rate for {ch.ProductCode} must be between 0% and 20%.");
        if (savingsRate is <= 0 or >= 0.20m) throw new BankException("Savings rate must be between 0% and 20%.");
        return Write("publish", db =>
        {
            var s = Settings(db);
            var next = LoadCard(db, s.RateCardVersion);
            var changed = new List<string>();
            foreach (var ch in changes)
            {
                var p = next.Products.FirstOrDefault(x => x.Code == ch.ProductCode) ?? throw new BankException($"Unknown product '{ch.ProductCode}'.");
                if (p.AnnualRate != ch.AnnualRate) { p.AnnualRate = ch.AnnualRate; changed.Add(p.Code); }
            }
            bool savingsChanged = savingsRate is { } sr && sr != next.SavingsRate;
            if (savingsChanged) next.SavingsRate = savingsRate!.Value;
            if (changed.Count == 0 && !savingsChanged) throw new BankException("The submitted rates match the current card.");
            next.Version = s.RateCardVersion + 1; next.EffectiveFrom = s.BusinessDate; next.PublishedBy = admin;
            db.RateCards.Add(ToRow(next));
            s.RateCardVersion = next.Version;
            db.SaveChanges();
            int invalidated = 0;
            foreach (var code in changed)
                invalidated += db.Quotes.Where(q => q.Status == "open" && q.Legs.Any(l => l.ProductCode == code))
                                 .ExecuteUpdate(x => x.SetProperty(q => q.Status, "invalidated"));
            return new PublishResult(next, changed, invalidated);
        });
    }

    // ---------------------------------------------------------------- admin reports (the SQL in sql/ runs as written)

    public List<CustomerDepositSummary> CustomerSummary() => Read(db =>
        db.Database.SqlQueryRaw<CustomerDepositSummary>(SqlFiles.CustomerDepositSummary, DateParam("@asOf", Settings(db).BusinessDate)).ToList());

    public List<FdValuation> DepositValuations(string? status) => Read(db =>
        db.Database.SqlQueryRaw<FdValuation>(SqlFiles.FdMaturityValue, DateParam("@asOf", Settings(db).BusinessDate),
            new SqlParameter("@status", SqlDbType.NVarChar, 12) { Value = (object?)status ?? DBNull.Value }).ToList());

    public List<JobRunRow> RecentJobRuns(int take = 20) => Read(db => db.JobRuns.OrderByDescending(j => j.Id).Take(take).ToList());

    /// <summary>Savings interest accrued but not yet credited (the current, incomplete month).</summary>
    public decimal UncreditedInterest(string customerId) => Read(db =>
    {
        var last = db.InterestCredits.Where(c => c.CustomerId == customerId).Max(c => (DateOnly?)c.PeriodStart);
        var sum = db.SavingsAccruals.Where(a => a.CustomerId == customerId && (last == null || a.AccrualDate >= last.Value.AddMonths(1))).Sum(a => (decimal?)a.Amount) ?? 0;
        return Math.Round(sum, 2, MidpointRounding.AwayFromZero);
    });

    /// <summary>Total deposits report: bank-wide totals, active FDs by product, and the customer-wise summary.</summary>
    public object Report()
    {
        var customers = CustomerSummary();
        var active = DepositValuations(nameof(DepositStatus.Active));
        return new
        {
            asOf = Clock,
            totals = new
            {
                customers = customers.Count,
                savingsBalance = customers.Sum(c => c.SavingsBalance),
                activeFdCount = customers.Sum(c => c.ActiveFdCount),
                activeFdPrincipal = customers.Sum(c => c.ActiveFdPrincipal),
                activeFdMaturityValue = customers.Sum(c => c.ActiveFdMaturityValue),
                activeFdAccruedInterest = customers.Sum(c => c.ActiveFdAccruedInterest),
                savingsInterestCredited = customers.Sum(c => c.SavingsInterestCredited),
                totalDeposits = customers.Sum(c => c.TotalDeposits),
            },
            byProduct = active.GroupBy(d => d.ProductCode).OrderBy(g => g.Min(d => d.TenorMonths))
                              .Select(g => new { productCode = g.Key, count = g.Count(), principal = g.Sum(d => d.Principal), maturityValue = g.Sum(d => d.StoredMaturityValue) }),
            customers,
        };
    }
}

public sealed record CustomerDepositSummary(string CustomerId, string Name, decimal SavingsBalance, int ActiveFdCount, decimal ActiveFdPrincipal,
    decimal ActiveFdMaturityValue, decimal ActiveFdAccruedInterest, decimal SavingsInterestCredited, decimal TotalDeposits, DateOnly? LastTransactionDate);

public sealed record FdValuation(string DepositId, string CustomerId, string CustomerName, string ProductCode, string Status, decimal Principal,
    decimal AnnualRate, int TenorMonths, DateOnly StartDate, DateOnly MaturityDate, int DaysHeld, int TermDays, decimal ComputedInterest,
    decimal ComputedMaturityValue, decimal StoredMaturityValue, decimal AccruedInterestToDate, decimal? PaidAmount);

/// <summary>The .sql files in the repo's sql/ folder, embedded at build time, so the documented SQL is the SQL that runs.</summary>
public static class SqlFiles
{
    public static string InterestAccrual => Load("interest_accrual.sql");
    public static string CustomerDepositSummary => Load("customer_deposit_summary.sql");
    public static string FdMaturityValue => Load("fd_maturity_value.sql");

    private static readonly Dictionary<string, string> Cache = new();
    private static string Load(string name)
    {
        lock (Cache)
        {
            if (Cache.TryGetValue(name, out var s)) return s;
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("sql." + name) ?? throw new FileNotFoundException($"Embedded SQL {name} missing.");
            return Cache[name] = new StreamReader(stream).ReadToEnd();
        }
    }
}
