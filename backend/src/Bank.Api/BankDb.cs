using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Bank.Api;

// ------------------------------------------------------------------------------------------------ EF Core entities (SQL Server)

/// <summary>Sign-in account (ASP.NET Core Identity). Customers are linked to one savings customer.</summary>
public sealed class AppUser : IdentityUser
{
    public string DisplayName { get; set; } = "";
    public string? CustomerId { get; set; }
}

/// <summary>Single row (Id = 1) holding bank-wide state. Every write transaction locks it first, which serialises writers.</summary>
public sealed class BankSettings
{
    public int Id { get; set; } = 1;
    public DateOnly BusinessDate { get; set; }
    public int NextDepositNumber { get; set; }
    public int RateCardVersion { get; set; }
    /// <summary>Savings interest has been accrued for every day up to and including this date.</summary>
    public DateOnly LastAccrualDate { get; set; }
    /// <summary>Next number for customers who open an account themselves (C000001, C000002, ...).</summary>
    public int NextCustomerNumber { get; set; } = 1;
    public string InitSource { get; set; } = "";
    public DateTime InitialisedUtc { get; set; }
}

public sealed class CustomerRow
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Profile { get; set; } = "";
    public string DemoNote { get; set; } = "";
    public decimal SavingsBalance { get; set; }
    public DateOnly? OpenedOn { get; set; }
    /// <summary>Used for the senior-citizen TDS threshold (60 or older at any time in the financial year).</summary>
    public DateOnly? DateOfBirth { get; set; }
    /// <summary>Permanent Account Number. Without it TDS is deducted at the higher rate.</summary>
    public string? Pan { get; set; }
    /// <summary>Financial year (start year, e.g. 2026 for FY 2026-27) for which the customer declared Form 15G/15H: no TDS that year.</summary>
    public int? TdsDeclarationFy { get; set; }
    /// <summary>Nominee who receives the balance and deposits if the customer dies (Banking Regulation Act s.45ZA).</summary>
    public string? NomineeName { get; set; }
    public string? NomineeRelation { get; set; }
    public DateOnly? NomineeDateOfBirth { get; set; }
    /// <summary>Required when the nominee is a minor.</summary>
    public string? NomineeGuardian { get; set; }
    /// <summary>Set when the customer closed the account; the records are kept, sign-in is blocked.</summary>
    public DateOnly? ClosedOn { get; set; }
}

/// <summary>
/// Transactional outbox for customer alerts: written in the same transaction as the money movement, sent afterwards
/// by NotificationSender, so an alert is never lost and never sent for a rolled-back movement.
/// </summary>
public sealed class NotificationRow
{
    public long Id { get; set; }
    public string CustomerId { get; set; } = "";
    public DateTime CreatedUtc { get; set; }
    public string Kind { get; set; } = "";
    public string Subject { get; set; } = "";
    public string Body { get; set; } = "";
    /// <summary>pending, sending (claimed by an instance; SentUtc = claim time), sent, skipped (no e-mail address) or failed (gave up after 5 attempts).</summary>
    public string Status { get; set; } = "pending";
    public int Attempts { get; set; }
    public DateTime? SentUtc { get; set; }
    public string? LastError { get; set; }
}

/// <summary>One FD interest payment and the tax deducted at source on it (Income-tax Act 2025 s.393(1); formerly s.194A).</summary>
public sealed class TdsRecordRow
{
    public long Id { get; set; }
    public string CustomerId { get; set; } = "";
    /// <summary>Start year of the financial year (April to March).</summary>
    public int FinancialYear { get; set; }
    public string DepositId { get; set; } = "";
    public DateOnly Date { get; set; }
    public decimal Interest { get; set; }
    public decimal Rate { get; set; }
    public decimal Tds { get; set; }
    public string Basis { get; set; } = "";
}

public sealed class RateCardRow
{
    public int Version { get; set; }
    public DateOnly EffectiveFrom { get; set; }
    public string PublishedBy { get; set; } = "";
    public decimal SavingsRate { get; set; }
    public int MaxDepositsPerPlan { get; set; }
    public decimal PrematurePenaltyRate { get; set; }
    public List<RateProductRow> Products { get; set; } = new();
}

public sealed class RateProductRow
{
    public int Version { get; set; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public int TenorMonths { get; set; }
    public decimal AnnualRate { get; set; }
    public decimal MinAmount { get; set; }
    public decimal MaxAmount { get; set; }
}

public sealed class QuoteRow
{
    public string Id { get; set; } = "";
    public string CustomerId { get; set; } = "";
    public DateOnly StartDate { get; set; }
    public DateTime ExpiresUtc { get; set; }
    public int RateCardVersion { get; set; }
    public string Status { get; set; } = "open";
    public DateTime CreatedUtc { get; set; }
    public List<QuoteLegRow> Legs { get; set; } = new();
}

public sealed class QuoteLegRow
{
    public string QuoteId { get; set; } = "";
    public int Leg { get; set; }
    public string ProductCode { get; set; } = "";
    public string ProductName { get; set; } = "";
    public int TenorMonths { get; set; }
    public decimal AnnualRate { get; set; }
    public decimal Amount { get; set; }
    public decimal Interest { get; set; }
    public DateOnly MaturityDate { get; set; }
}

public sealed class DepositRow
{
    public string Id { get; set; } = "";
    public string CustomerId { get; set; } = "";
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
    public decimal? PaidAmount { get; set; }
    /// <summary>Tax deducted at source from this deposit's interest when it was paid (PaidAmount is before TDS).</summary>
    public decimal TdsDeducted { get; set; }
    /// <summary>What happens at maturity: payout (to savings), renew-principal (interest to savings) or renew-all.</summary>
    public string MaturityInstruction { get; set; } = MaturityInstructions.Payout;
    public string? RenewedFrom { get; set; }
    public string? RenewedTo { get; set; }
    public string QuoteId { get; set; } = "";
    public int QuoteLeg { get; set; }
    public int RateCardVersion { get; set; }
}

public static class MaturityInstructions
{
    public const string Payout = "payout", RenewPrincipal = "renew-principal", RenewAll = "renew-all";
    public static readonly string[] All = { Payout, RenewPrincipal, RenewAll };
}

public static class EntryTypes
{
    public const string Activity = "activity", CashDeposit = "cash_deposit", CashWithdrawal = "cash_withdrawal",
        FdBooking = "fd_booking", FdMaturity = "fd_maturity", FdPremature = "fd_premature", Interest = "savings_interest", Tds = "tds";
    public static readonly string[] All = { Activity, CashDeposit, CashWithdrawal, FdBooking, FdMaturity, FdPremature, Interest, Tds };
}

public sealed class LedgerEntryRow
{
    public long Id { get; set; }
    public string CustomerId { get; set; } = "";
    public DateOnly Date { get; set; }
    public decimal Amount { get; set; }
    public string Description { get; set; } = "";
    public string Category { get; set; } = "";
    public string EntryType { get; set; } = EntryTypes.Activity;
    public string? DepositId { get; set; }
    /// <summary>Client-chosen idempotency key for cash movements: a retried request with the same key is not applied twice.</summary>
    public string? RequestId { get; set; }
}

/// <summary>One day of savings interest for one customer (end-of-day balance × rate / 365), before it is credited.</summary>
public sealed class SavingsAccrualRow
{
    public string CustomerId { get; set; } = "";
    public DateOnly AccrualDate { get; set; }
    public decimal ClosingBalance { get; set; }
    public decimal AnnualRate { get; set; }
    public decimal Amount { get; set; }
}

/// <summary>Monthly credit of accrued savings interest. The primary key makes a second credit for the same month impossible.</summary>
public sealed class InterestCreditRow
{
    public string CustomerId { get; set; } = "";
    public DateOnly PeriodStart { get; set; }
    public DateOnly CreditedOn { get; set; }
    public decimal Amount { get; set; }
    public long LedgerEntryId { get; set; }
}

/// <summary>Audit row for each end-of-day run (scheduled, manual, or after an admin clock change).</summary>
public sealed class JobRunRow
{
    public long Id { get; set; }
    public string Trigger { get; set; } = "";
    public DateTime StartedUtc { get; set; }
    public DateOnly BusinessDate { get; set; }
    public int MaturitiesPaid { get; set; }
    public int AccrualRows { get; set; }
    public int InterestCredits { get; set; }
    public decimal InterestCredited { get; set; }
}

/// <summary>Append-only audit trail: sign-ins, account changes, and every customer/admin request that changes something.</summary>
public sealed class AuditEventRow
{
    public long Id { get; set; }
    public DateTime Utc { get; set; }
    public string Actor { get; set; } = "";
    public string? Ip { get; set; }
    public string Action { get; set; } = "";
    public string? Target { get; set; }
    public bool Success { get; set; }
    public string? Detail { get; set; }
}

public sealed class BankDbContext(DbContextOptions<BankDbContext> options) : IdentityDbContext<AppUser>(options)
{
    public DbSet<BankSettings> Settings => Set<BankSettings>();
    public DbSet<CustomerRow> Customers => Set<CustomerRow>();
    public DbSet<RateCardRow> RateCards => Set<RateCardRow>();
    public DbSet<RateProductRow> RateProducts => Set<RateProductRow>();
    public DbSet<QuoteRow> Quotes => Set<QuoteRow>();
    public DbSet<QuoteLegRow> QuoteLegs => Set<QuoteLegRow>();
    public DbSet<DepositRow> Deposits => Set<DepositRow>();
    public DbSet<LedgerEntryRow> LedgerEntries => Set<LedgerEntryRow>();
    public DbSet<SavingsAccrualRow> SavingsAccruals => Set<SavingsAccrualRow>();
    public DbSet<InterestCreditRow> InterestCredits => Set<InterestCreditRow>();
    public DbSet<JobRunRow> JobRuns => Set<JobRunRow>();
    public DbSet<TdsRecordRow> TdsRecords => Set<TdsRecordRow>();
    public DbSet<AuditEventRow> AuditEvents => Set<AuditEventRow>();
    public DbSet<NotificationRow> Notifications => Set<NotificationRow>();

    protected override void ConfigureConventions(ModelConfigurationBuilder c)
    {
        c.Properties<decimal>().HavePrecision(18, 2);
        c.Properties<string>().HaveMaxLength(200);
    }

    protected override void OnModelCreating(ModelBuilder b)
    {
        base.OnModelCreating(b);
        const string Rate = "decimal(9,6)";
        foreach (var t in new[] { typeof(QuoteRow), typeof(DepositRow), typeof(LedgerEntryRow), typeof(SavingsAccrualRow), typeof(InterestCreditRow) })
            b.Entity(t).Property<string>("CustomerId").HasMaxLength(40);

        b.Entity<BankSettings>(e =>
        {
            e.ToTable("BankSettings", t => t.HasCheckConstraint("CK_BankSettings_SingleRow", "[Id] = 1"));
            e.Property(x => x.Id).ValueGeneratedNever();
        });
        b.Entity<CustomerRow>(e =>
        {
            e.ToTable("Customers", t => t.HasCheckConstraint("CK_Customers_NonNegative", "[SavingsBalance] >= 0"));
            e.Property(x => x.Id).HasMaxLength(40);
            e.Property(x => x.DemoNote).HasMaxLength(400);
            e.Property(x => x.Pan).HasMaxLength(10);
            e.Property(x => x.NomineeName).HasMaxLength(100);
            e.Property(x => x.NomineeRelation).HasMaxLength(40);
            e.Property(x => x.NomineeGuardian).HasMaxLength(100);
            e.HasIndex(x => x.Pan).IsUnique().HasFilter("[Pan] IS NOT NULL"); // one customer per PAN
        });
        b.Entity<RateCardRow>(e =>
        {
            e.ToTable("RateCards");
            e.HasKey(x => x.Version);
            e.Property(x => x.Version).ValueGeneratedNever();
            e.Property(x => x.SavingsRate).HasColumnType(Rate);
            e.Property(x => x.PrematurePenaltyRate).HasColumnType(Rate);
            e.HasMany(x => x.Products).WithOne().HasForeignKey(p => p.Version);
        });
        b.Entity<RateProductRow>(e =>
        {
            e.ToTable("RateProducts");
            e.HasKey(x => new { x.Version, x.Code });
            e.Property(x => x.Code).HasMaxLength(20);
            e.Property(x => x.AnnualRate).HasColumnType(Rate);
        });
        b.Entity<QuoteRow>(e =>
        {
            e.ToTable("Quotes", t => t.HasCheckConstraint("CK_Quotes_Status", "[Status] IN ('open','booked','invalidated')"));
            e.Property(x => x.Id).HasMaxLength(20);
            e.Property(x => x.Status).HasMaxLength(12);
            e.HasOne<CustomerRow>().WithMany().HasForeignKey(x => x.CustomerId);
            e.HasMany(x => x.Legs).WithOne().HasForeignKey(l => l.QuoteId);
        });
        b.Entity<QuoteLegRow>(e =>
        {
            e.ToTable("QuoteLegs");
            e.HasKey(x => new { x.QuoteId, x.Leg });
            e.Property(x => x.QuoteId).HasMaxLength(20);
            e.Property(x => x.ProductCode).HasMaxLength(20);
            e.Property(x => x.AnnualRate).HasColumnType(Rate);
        });
        b.Entity<DepositRow>(e =>
        {
            e.ToTable("Deposits");
            e.Property(x => x.Id).HasMaxLength(20);
            e.Property(x => x.QuoteId).HasMaxLength(40);
            e.Property(x => x.MaturityInstruction).HasMaxLength(20).HasDefaultValue(MaturityInstructions.Payout);
            e.Property(x => x.RenewedFrom).HasMaxLength(20);
            e.Property(x => x.RenewedTo).HasMaxLength(20);
            e.Property(x => x.AnnualRate).HasColumnType(Rate);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(12);
            e.HasOne<CustomerRow>().WithMany().HasForeignKey(x => x.CustomerId);
            e.HasIndex(x => new { x.QuoteId, x.QuoteLeg }).IsUnique();
            e.HasIndex(x => new { x.Status, x.MaturityDate });
        });
        b.Entity<LedgerEntryRow>(e =>
        {
            e.ToTable("LedgerEntries", t => t.HasCheckConstraint("CK_LedgerEntries_Type",
                "[EntryType] IN (" + string.Join(",", EntryTypes.All.Select(x => $"'{x}'")) + ")"));
            e.Property(x => x.EntryType).HasMaxLength(20);
            e.Property(x => x.DepositId).HasMaxLength(20);
            e.HasOne<CustomerRow>().WithMany().HasForeignKey(x => x.CustomerId);
            e.HasOne<DepositRow>().WithMany().HasForeignKey(x => x.DepositId);
            e.HasIndex(x => new { x.CustomerId, x.Date });
            e.Property(x => x.RequestId).HasMaxLength(64);
            e.HasIndex(x => new { x.CustomerId, x.RequestId }).IsUnique().HasFilter("[RequestId] IS NOT NULL").HasDatabaseName("UX_LedgerEntries_RequestId");
            // A deposit is debited once and paid out once (at maturity or early, never both).
            e.HasIndex(x => x.DepositId).IsUnique().HasFilter("[EntryType] = 'fd_booking'").HasDatabaseName("UX_LedgerEntries_OneBooking");
            e.HasIndex(x => x.DepositId).IsUnique().HasFilter("[EntryType] IN ('fd_maturity','fd_premature')").HasDatabaseName("UX_LedgerEntries_OnePayout");
        });
        b.Entity<TdsRecordRow>(e =>
        {
            e.ToTable("TdsRecords");
            e.Property(x => x.CustomerId).HasMaxLength(40);
            e.Property(x => x.DepositId).HasMaxLength(20);
            e.Property(x => x.Rate).HasColumnType(Rate);
            e.HasOne<CustomerRow>().WithMany().HasForeignKey(x => x.CustomerId);
            e.HasOne<DepositRow>().WithMany().HasForeignKey(x => x.DepositId);
            e.HasIndex(x => x.DepositId).IsUnique(); // one interest payment per deposit
            e.HasIndex(x => new { x.CustomerId, x.FinancialYear });
        });
        b.Entity<SavingsAccrualRow>(e =>
        {
            e.ToTable("SavingsAccruals");
            e.HasKey(x => new { x.CustomerId, x.AccrualDate });
            e.Property(x => x.AnnualRate).HasColumnType(Rate);
            e.Property(x => x.Amount).HasColumnType("decimal(18,6)");
            e.HasOne<CustomerRow>().WithMany().HasForeignKey(x => x.CustomerId);
        });
        b.Entity<InterestCreditRow>(e =>
        {
            e.ToTable("InterestCredits");
            e.HasKey(x => new { x.CustomerId, x.PeriodStart });
            e.HasOne<CustomerRow>().WithMany().HasForeignKey(x => x.CustomerId);
            e.HasOne<LedgerEntryRow>().WithMany().HasForeignKey(x => x.LedgerEntryId).OnDelete(DeleteBehavior.NoAction);
        });
        b.Entity<NotificationRow>(e =>
        {
            e.ToTable("Notifications");
            e.Property(x => x.CustomerId).HasMaxLength(40);
            e.Property(x => x.Kind).HasMaxLength(30);
            e.Property(x => x.Subject).HasMaxLength(200);
            e.Property(x => x.Body).HasMaxLength(4000);
            e.Property(x => x.Status).HasMaxLength(12);
            e.Property(x => x.LastError).HasMaxLength(500);
            e.HasIndex(x => new { x.Status, x.Id });
            e.HasIndex(x => x.CustomerId);
        });
        b.Entity<AuditEventRow>(e =>
        {
            e.ToTable("AuditEvents");
            e.Property(x => x.Actor).HasMaxLength(64);
            e.Property(x => x.Ip).HasMaxLength(45);
            e.Property(x => x.Action).HasMaxLength(80);
            e.Property(x => x.Target).HasMaxLength(80);
            e.Property(x => x.Detail).HasMaxLength(500);
            e.HasIndex(x => x.Utc);
            e.HasIndex(x => new { x.Actor, x.Utc });
        });
        b.Entity<JobRunRow>(e =>
        {
            e.ToTable("JobRuns");
            e.Property(x => x.Trigger).HasMaxLength(20);
        });
        // Ledger data is never removed by cascade: deleting a customer with history must fail.
        foreach (var fk in b.Model.GetEntityTypes().Where(t => t.ClrType.Namespace == typeof(BankDbContext).Namespace && t.ClrType != typeof(AppUser))
                             .SelectMany(t => t.GetForeignKeys()))
            fk.DeleteBehavior = DeleteBehavior.Restrict;
    }
}

/// <summary>Lets the official <c>dotnet ef</c> tool build the model at design time (migrations, SQL script).</summary>
public sealed class BankDbContextFactory : IDesignTimeDbContextFactory<BankDbContext>
{
    public BankDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<BankDbContext>().UseSqlServer(DevSql.ConnectionString("fdplanner")).Options);
}

/// <summary>
/// Local development connection to the SQL Server container from docker-compose.yml. The sa password is a local
/// test value read from MSSQL_SA_PASSWORD (environment, or the repo's .env file, which compose reads too).
/// </summary>
public static class DevSql
{
    public static string ConnectionString(string database)
    {
        string? pw = Environment.GetEnvironmentVariable("MSSQL_SA_PASSWORD");
        if (string.IsNullOrEmpty(pw))
        {
            var env = Path.Combine(Paths.RepoRoot(AppContext.BaseDirectory), ".env");
            if (!File.Exists(env)) env = Path.Combine(Paths.RepoRoot(Directory.GetCurrentDirectory()), ".env");
            if (File.Exists(env))
                pw = File.ReadLines(env).Select(l => l.Trim()).Where(l => l.StartsWith("MSSQL_SA_PASSWORD="))
                         .Select(l => l["MSSQL_SA_PASSWORD=".Length..].Trim('"')).FirstOrDefault();
        }
        if (string.IsNullOrEmpty(pw)) throw new InvalidOperationException("Set MSSQL_SA_PASSWORD (or ConnectionStrings__Bank). See .env.example and README.");
        string host = Environment.GetEnvironmentVariable("MSSQL_HOST") ?? "127.0.0.1,1433";
        return $"Server={host};Database={database};User Id=sa;Password={pw};TrustServerCertificate=True;Encrypt=True";
    }

    /// <summary>Least-privilege runtime login created by scripts/db-setup.sh (FDP_APP_PASSWORD); null if it is not configured.</summary>
    public static string? AppConnectionString(string database)
    {
        string? pw = Environment.GetEnvironmentVariable("FDP_APP_PASSWORD");
        if (string.IsNullOrEmpty(pw)) return null;
        string host = Environment.GetEnvironmentVariable("MSSQL_HOST") ?? "127.0.0.1,1433";
        return $"Server={host};Database={database};User Id=fdp_app;Password={pw};TrustServerCertificate=True;Encrypt=True";
    }
}
