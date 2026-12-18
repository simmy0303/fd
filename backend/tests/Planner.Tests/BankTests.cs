using System.Text.Json;
using Bank.Api;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Planner.Core;
using Xunit;

namespace Planner.Tests;

/// <summary>
/// A throw-away database on the real SQL Server from docker-compose.yml (created by the EF Core migrations, dropped
/// afterwards). Bank tests never use a fake or in-memory provider.
/// </summary>
public sealed class TestDb : IDisposable
{
    public string Name { get; } = "fdp_test_" + Guid.NewGuid().ToString("N")[..12];
    public string ConnectionString { get; }
    public TestDb() => ConnectionString = DevSql.ConnectionString(Name);
    public BankService NewBank(Func<DateTimeOffset>? now = null) => new(ConnectionString, DemoSeed.Create, now);

    public void Dispose()
    {
        SqlConnection.ClearAllPools();
        using var c = new SqlConnection(DevSql.ConnectionString("master"));
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = $"IF DB_ID('{Name}') IS NOT NULL BEGIN ALTER DATABASE [{Name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{Name}]; END";
        cmd.ExecuteNonQuery();
    }
}

public sealed class BankTests
{
    private static string Fingerprint(BankService b) => JsonSerializer.Serialize(b.Export());
    private static void Throws(Action a, int status, string what)
    {
        var e = Assert.Throws<BankException>(a);
        Assert.True(e.Status == status, $"{what}: status {e.Status} ({e.Message}), expected {status}");
    }
    /// <summary>Savings balance without credited savings interest (so FD/cash arithmetic can be checked exactly).</summary>
    private static decimal ExInterest(Customer c) => c.SavingsBalance - c.Transactions.Where(t => t.Category == "interest").Sum(t => t.Amount);
    private static int RawExec(BankService bank, string sql, params object[] args) { using var db = bank.NewDb(); return db.Database.ExecuteSqlRaw(sql, args); }

    // ---------------------------------------------------------------- database, seeding, booking

    [Fact(DisplayName = "SQL Server: migrations create the schema; a fresh database is seeded reproducibly; reopening does not reseed")]
    public void Seeding()
    {
        using var d1 = new TestDb(); using var d2 = new TestDb();
        var a = d1.NewBank(); var b = d2.NewBank();
        Assert.Equal("seeded", a.InitSource);
        Assert.Equal(Fingerprint(a), Fingerprint(b));
        Assert.Equal("existing", d1.NewBank().InitSource);
        using var db = a.NewDb();
        Assert.Contains(db.Database.GetAppliedMigrations(), m => m.EndsWith("_InitialCreate"));
        Assert.Empty(db.Database.GetPendingMigrations());
        Assert.Equal("Microsoft.EntityFrameworkCore.SqlServer", db.Database.ProviderName);
    }

    [Fact(DisplayName = "Booking requires explicit confirmation and enough balance")]
    public void BookingChecks()
    {
        using var t = new TestDb(); var bank = t.NewBank();
        var q = bank.CreateQuote("asha", "FD-6M", 100_000);
        Throws(() => bank.Confirm("asha", q.QuoteId, false), 400, "no consent");
        Throws(() => bank.CreateQuote("ravi", "FD-6M", 5_000_000), 400, "over balance");
        Throws(() => bank.CreateQuote("asha", "FD-6M", 5_000), 400, "below minimum");
        Throws(() => bank.Confirm("ravi", q.QuoteId, true), 404, "someone else's quote");
        Assert.Empty(bank.Get("asha").Deposits);
        Assert.Equal(780_000m, bank.Get("asha").SavingsBalance);
    }

    [Fact(DisplayName = "Confirm debits once (idempotent) and maturity pays the quoted amount")]
    public void ConfirmAndMaturity()
    {
        using var t = new TestDb(); var bank = t.NewBank();
        var q = bank.CreateQuote("asha", "FD-6M", 96_000);
        var b1 = bank.Confirm("asha", q.QuoteId, true);
        var b2 = bank.Confirm("asha", q.QuoteId, true);
        Assert.Equal(b1.Deposits.Single().Id, b2.Deposits.Single().Id);
        Assert.Single(bank.Get("asha").Deposits);
        Assert.Equal(780_000m - 96_000m, bank.Get("asha").SavingsBalance);
        bank.AdvanceClock(180);
        Assert.Equal(DepositStatus.Active, bank.Get("asha").Deposits[0].Status);
        var paid = bank.AdvanceClock(2);
        Assert.Single(paid);
        Assert.Equal(780_000m - 96_000m + q.Legs[0].MaturityAmount, ExInterest(bank.Get("asha")));
        Assert.Equal(96_000m + (decimal)FdMath.Interest(96_000, 0.064, 6, DemoSeed.DemoClock), q.Legs[0].MaturityAmount);
        Assert.Equal(q.Legs[0].MaturityAmount, bank.Get("asha").Deposits[0].PaidAmount);
    }

    [Fact(DisplayName = "Failed write during booking rolls back everything, also after restart; retry succeeds once")]
    public void BookingRollback()
    {
        using var t = new TestDb(); var bank = t.NewBank();
        var before = Fingerprint(bank);
        var q = bank.CreateQuote("asha", "FD-6M", 10_000);
        bank.FailBeforeCommit = p => p == "booking";
        Throws(() => bank.Confirm("asha", q.QuoteId, true), 503, "booking with failing commit");
        Assert.Equal(before, Fingerprint(bank));
        Assert.Equal("open", bank.QuoteStatus(q.QuoteId));
        var restarted = t.NewBank();
        Assert.Equal(before, Fingerprint(restarted));
        var d = restarted.Confirm("asha", q.QuoteId, true);
        var again = bank.Confirm("asha", q.QuoteId, true); // idempotent answer even with the fault still armed
        Assert.Equal(d.Deposits.Single().Id, again.Deposits.Single().Id);
        var c = restarted.Get("asha");
        Assert.Single(c.Deposits);
        Assert.Equal(770_000m, c.SavingsBalance);
        Assert.Single(c.Transactions, x => x.Description.StartsWith("FD BOOKED"));
    }

    [Fact(DisplayName = "Failed write during payout rolls back clock, balance, ledger and status; retry pays once; DB refuses a second credit")]
    public void PayoutRollback()
    {
        using var t = new TestDb(); var bank = t.NewBank();
        var q = bank.CreateQuote("asha", "FD-3M", 50_000);
        var dep = bank.Confirm("asha", q.QuoteId, true).Deposits.Single();
        var before = Fingerprint(bank);
        bank.FailBeforeCommit = p => p == "settlement";
        Throws(() => bank.AdvanceClock(120), 503, "settlement with failing commit");
        Throws(() => bank.ProcessMaturities(), 503, "settle with failing commit");
        Assert.Equal(before, Fingerprint(bank));
        Assert.Equal(before, Fingerprint(t.NewBank()));
        bank.FailBeforeCommit = null;
        var paid = bank.AdvanceClock(120);
        Assert.Single(paid);
        Assert.Equal(730_000m + q.Legs[0].MaturityAmount, ExInterest(bank.Get("asha")));
        Assert.Empty(bank.ProcessMaturities());
        Assert.Empty(bank.ProcessMaturities());
        Assert.Single(bank.Get("asha").Transactions, x => x.Description.StartsWith("FD MATURITY"));
        foreach (var type in new[] { "fd_maturity", "fd_premature" })
        {
            var e = Assert.Throws<SqlException>(() => RawExec(bank,
                "INSERT INTO LedgerEntries(CustomerId,Date,Amount,Description,Category,EntryType,DepositId) VALUES('asha','2026-05-05',1,'dup','deposit',{0},{1})", type, dep.Id));
            Assert.Equal(2601, e.Number); // unique index UX_LedgerEntries_OnePayout
        }
        Assert.Throws<SqlException>(() => RawExec(bank, "UPDATE Customers SET SavingsBalance = -1 WHERE Id = 'ravi'")); // CHECK constraint
    }

    [Fact(DisplayName = "Concurrent bookings cannot overspend (threads and two bank instances on one database)")]
    public void ConcurrentBookings()
    {
        using var t = new TestDb(); var bank = t.NewBank();
        var other = t.NewBank(); // stands in for a second server process
        var quotes = Enumerable.Range(0, 8).Select(_ => bank.CreateQuote("asha", "FD-12M", 300_000)).ToList(); // 8 × ₹3L vs ₹7.8L
        int ok = 0, refused = 0;
        Parallel.ForEach(quotes.Select((q, i) => (q, i)), x =>
        {
            try { (x.i % 2 == 0 ? bank : other).Confirm("asha", x.q.QuoteId, true); Interlocked.Increment(ref ok); }
            catch (BankException e) when (e.Status == 409) { Interlocked.Increment(ref refused); }
        });
        var c = bank.Get("asha");
        Assert.Equal((2, 6), (ok, refused));
        Assert.Equal(180_000m, c.SavingsBalance);
        Assert.Equal(2, c.Deposits.Count);
    }

    [Fact(DisplayName = "Quotes are persisted: a quote survives a restart; expired or stale-date quotes are refused")]
    public void QuotePersistence()
    {
        using var t = new TestDb(); var bank = t.NewBank();
        var q = bank.CreateQuote("asha", "FD-3M", 50_000);
        Assert.Single(t.NewBank().Confirm("asha", q.QuoteId, true).Deposits);
        var now = DateTimeOffset.UtcNow;
        var b2 = t.NewBank(() => now);
        var q2 = b2.CreateQuote("asha", "FD-3M", 50_000);
        now += BankService.QuoteLifetime + TimeSpan.FromSeconds(1);
        Throws(() => b2.Confirm("asha", q2.QuoteId, true), 409, "expired");
        var q3 = bank.CreateQuote("asha", "FD-3M", 50_000);
        bank.AdvanceClock(1);
        Throws(() => bank.Confirm("asha", q3.QuoteId, true), 409, "stale date");
    }

    [Fact(DisplayName = "Publishing rates: new quotes use them, affected open quotes are withdrawn, booked terms are preserved")]
    public void PublishRates()
    {
        using var t = new TestDb(); var bank = t.NewBank();
        var booked = bank.Confirm("asha", bank.CreateQuote("asha", "FD-6M", 100_000).QuoteId, true).Deposits.Single();
        var open6 = bank.CreateQuote("asha", "FD-6M", 50_000);
        var open12 = bank.CreateQuote("asha", "FD-12M", 50_000);
        var r = bank.PublishRates(new[] { new RateChange("FD-6M", 0.0700m) }, null, "admin");
        Assert.Equal(2, r.Card.Version);
        Assert.Equal(new[] { "FD-6M" }, r.ChangedProducts);
        Assert.Equal(1, r.InvalidatedQuotes);
        Throws(() => bank.Confirm("asha", open6.QuoteId, true), 409, "withdrawn 6M quote");
        Assert.Equal(0.069m, bank.Confirm("asha", open12.QuoteId, true).Deposits.Single().AnnualRate);
        var fresh = bank.CreateQuote("asha", "FD-6M", 50_000);
        Assert.Equal((0.07m, 2), (fresh.Legs[0].AnnualRate, fresh.RateCardVersion));
        var keep = bank.Get("asha").Deposits.First(d => d.Id == booked.Id);
        Assert.Equal((0.064m, booked.MaturityAmount, 1), (keep.AnnualRate, keep.MaturityAmount, keep.RateCardVersion));
        var before = ExInterest(bank.Get("asha"));
        bank.AdvanceClock(182);
        Assert.Equal(before + booked.MaturityAmount, ExInterest(bank.Get("asha")));
        Assert.Equal(1, bank.RateHistory().Single().Version);
        bank.FailBeforeCommit = p => p == "publish";
        Throws(() => bank.PublishRates(new[] { new RateChange("FD-3M", 0.06m) }, null, "admin"), 503, "failed publish");
        Assert.Equal(2, bank.Rates.Version);
    }

    [Fact(DisplayName = "Plan booking: all legs in one confirmation, all-or-nothing, refused if rates changed since the plan")]
    public void PlanBooking()
    {
        using var t = new TestDb(); var bank = t.NewBank();
        var legs = new[] { new LegRequest("FD-6M", 213_000), new LegRequest("FD-24M", 107_000) };
        var q = bank.CreateQuote("asha", legs, 46_000, planRateCardVersion: 1);
        Assert.Equal((2, 320_000m, 460_000m), (q.Legs.Count, q.TotalAmount, q.BalanceAfter));
        bank.FailBeforeCommit = p => p == "booking";
        var before = Fingerprint(bank);
        Throws(() => bank.Confirm("asha", q.QuoteId, true), 503, "failed plan booking");
        Assert.Equal(before, Fingerprint(bank));
        bank.FailBeforeCommit = null;
        var b = bank.Confirm("asha", q.QuoteId, true);
        Assert.Equal(new[] { "FD-6M", "FD-24M" }, b.Deposits.Select(d => d.ProductCode));
        Assert.Equal((320_000m, 460_000m), (b.TotalDebited, b.BalanceAfter));
        Assert.Equal(2, bank.Get("asha").Transactions.Count(x => x.Description.StartsWith("FD BOOKED")));
        Throws(() => bank.CreateQuote("asha", new[] { new LegRequest("FD-6M", 50_000), new LegRequest("FD-24M", 5_000) }), 400, "one bad leg refuses the whole quote");
        bank.PublishRates(new[] { new RateChange("FD-24M", 0.065m) }, null, "admin");
        Throws(() => bank.CreateQuote("asha", legs, null, planRateCardVersion: 1), 409, "plan computed on v1, rates now v2");
        Throws(() => bank.CreateQuote("asha", "FD-6M", 50_000, null, planRateCardVersion: 1), 409, "single leg from a stale plan");
    }

    // ---------------------------------------------------------------- savings cash movements

    [Fact(DisplayName = "Cash deposit and withdrawal: balance-checked, validated, logged in the ledger, rolled back on failure")]
    public void CashMovements()
    {
        using var t = new TestDb(); var bank = t.NewBank();
        var dep = bank.DepositCash("ravi", 15_000.50m, "Client payment");
        Assert.Equal(100_000.50m, dep.BalanceAfter);
        var wd = bank.WithdrawCash("ravi", 50_000m, null);
        Assert.Equal((-50_000m, 50_000.50m), (wd.Amount, wd.BalanceAfter));
        Throws(() => bank.WithdrawCash("ravi", 50_000.51m, null), 409, "overdraft");
        Throws(() => bank.WithdrawCash("ravi", 0, null), 400, "zero");
        Throws(() => bank.DepositCash("ravi", 10.001m, null), 400, "sub-paisa");
        Throws(() => bank.DepositCash("ravi", 10_00_001m, null), 400, "over per-transaction limit");
        Throws(() => bank.DepositCash("nobody", 10m, null), 404, "unknown customer");
        var c = bank.Get("ravi");
        Assert.Equal(50_000.50m, c.SavingsBalance);
        Assert.Contains(c.Transactions, x => x.Description == "CASH DEPOSIT Client payment" && x.Amount == 15_000.50m && x.Date == DemoSeed.DemoClock);
        Assert.Contains(c.Transactions, x => x.Description == "CASH WITHDRAWAL Cash withdrawal" && x.Amount == -50_000m);
        var before = Fingerprint(bank);
        bank.FailBeforeCommit = p => p == "cash";
        Throws(() => bank.WithdrawCash("ravi", 1_000m, null), 503, "failed withdrawal");
        Assert.Equal(before, Fingerprint(bank));
    }

    [Fact(DisplayName = "Cash requestId: a retried request moves money once, a reused id for another amount is refused")]
    public void CashIdempotency()
    {
        using var t = new TestDb(); var bank = t.NewBank(); var other = t.NewBank();
        var first = bank.WithdrawCash("ravi", 20_000m, null, "req-1");
        var retry = other.WithdrawCash("ravi", 20_000m, null, "req-1");   // e.g. the client timed out and retried
        Assert.False(first.Replayed); Assert.True(retry.Replayed);
        Assert.Equal((65_000m, 65_000m), (first.BalanceAfter, retry.BalanceAfter));
        Throws(() => bank.WithdrawCash("ravi", 30_000m, null, "req-1"), 409, "same id, different amount");
        Throws(() => bank.DepositCash("ravi", 20_000m, null, "req-1"), 409, "same id, other direction");
        Throws(() => bank.DepositCash("ravi", 1m, null, "bad id!"), 400, "invalid id");
        bank.DepositCash("asha", 1m, null, "req-1");                          // ids are per customer
        Assert.Equal(65_000m, bank.Get("ravi").SavingsBalance);
        Assert.Single(bank.Get("ravi").Transactions, x => x.Description == "CASH WITHDRAWAL Cash withdrawal");
    }

    [Fact(DisplayName = "Concurrent withdrawals cannot overdraw")]
    public void ConcurrentWithdrawals()
    {
        using var t = new TestDb(); var bank = t.NewBank(); var other = t.NewBank();
        int ok = 0, refused = 0;
        Parallel.For(0, 12, i =>
        {
            try { (i % 2 == 0 ? bank : other).WithdrawCash("asha", 100_000m, null); Interlocked.Increment(ref ok); }
            catch (BankException e) when (e.Status == 409) { Interlocked.Increment(ref refused); }
        });
        Assert.Equal((7, 5), (ok, refused)); // ₹7.8L balance
        Assert.Equal(80_000m, bank.Get("asha").SavingsBalance);
    }

    // ---------------------------------------------------------------- premature withdrawal

    [Fact(DisplayName = "Premature withdrawal: penalised simple interest, explicit confirmation, paid once, never again at maturity")]
    public void PrematureWithdrawal()
    {
        using var t = new TestDb(); var bank = t.NewBank();
        var fd = bank.Confirm("asha", bank.CreateQuote("asha", "FD-12M", 200_000).QuoteId, true).Deposits.Single();
        bank.AdvanceClock(100);
        var p = bank.PreviewBreak("asha", fd.Id);
        Assert.Equal(100, p.DaysHeld);
        Assert.Equal(0.01m, p.PenaltyRate);
        Assert.Equal((decimal)FdMath.PrematureInterest(200_000, 0.069, 0.01, 100), p.Interest); // 200000 × 5.9% × 100/365
        Assert.Equal(3_232.88m, p.Interest);
        Assert.Equal(fd.Interest - p.Interest, p.InterestForgone);
        Throws(() => bank.BreakDeposit("asha", fd.Id, false, p.Payout), 400, "no consent");
        Throws(() => bank.BreakDeposit("asha", fd.Id, true, p.Payout + 1), 409, "stale preview");
        Throws(() => bank.BreakDeposit("ravi", fd.Id, true, p.Payout), 404, "someone else's deposit");
        var before = ExInterest(bank.Get("asha"));
        bank.FailBeforeCommit = x => x == "break";
        var fp = Fingerprint(bank);
        Throws(() => bank.BreakDeposit("asha", fd.Id, true, p.Payout), 503, "failed break");
        Assert.Equal(fp, Fingerprint(bank));
        bank.FailBeforeCommit = null;
        var r = bank.BreakDeposit("asha", fd.Id, true, p.Payout);
        Assert.Equal((DepositStatus.Closed, p.Payout), (r.Deposit.Status, r.Deposit.PaidAmount));
        Assert.Equal(before + 200_000m + 3_232.88m, ExInterest(bank.Get("asha")));
        Throws(() => bank.BreakDeposit("asha", fd.Id, true, p.Payout), 409, "already closed");
        var v = bank.DepositValuations("Closed").Single();
        Assert.Equal((100, 3_232.88m, p.Payout), (v.DaysHeld, v.AccruedInterestToDate, v.PaidAmount));
        bank.AdvanceClock(400);
        Assert.Single(bank.Get("asha").Transactions, x => x.Description.Contains(fd.Id) && x.Amount > 0);
        Assert.Equal(before + 200_000m + 3_232.88m, ExInterest(bank.Get("asha")));
    }

    [Fact(DisplayName = "Premature withdrawal is refused on the maturity date (end-of-day pays it in full)")]
    public void NoBreakAtMaturity()
    {
        using var t = new TestDb(); var bank = t.NewBank();
        var fd = bank.Confirm("asha", bank.CreateQuote("asha", "FD-3M", 20_000).QuoteId, true).Deposits.Single();
        bank.FailBeforeCommit = x => x == "settlement";
        Throws(() => bank.AdvanceClock(90), 503, "advance fails, clock unchanged");
        bank.FailBeforeCommit = null;
        Assert.Equal(0, bank.PreviewBreak("asha", fd.Id).DaysHeld);
        Assert.Equal(20_000m, bank.PreviewBreak("asha", fd.Id).Payout); // day 0: no interest
        bank.AdvanceClock(90);
        Throws(() => bank.PreviewBreak("asha", fd.Id), 409, "already matured");
    }

    // ---------------------------------------------------------------- end-of-day: savings interest accrual

    [Fact(DisplayName = "Savings interest: daily accrual by SQL, monthly credit once, idempotent, rolled back on failure")]
    public void SavingsInterest()
    {
        using var t = new TestDb(); var bank = t.NewBank();
        var fp = Fingerprint(bank);
        bank.FailBeforeCommit = x => x == "settlement";
        Throws(() => bank.AdvanceClock(40), 503, "failed end-of-day");
        Assert.Equal(fp, Fingerprint(bank));
        bank.FailBeforeCommit = null;

        var run = bank.AdvanceClockDetailed(40); // 6 Jan → 14 Feb
        Assert.Equal(new DateOnly(2026, 2, 14), run.BusinessDate);
        Assert.Equal(3 * 40, run.AccrualRows);
        Assert.Equal(3, run.InterestCredits); // January, credited on 1 Feb
        using (var db = bank.NewDb())
        {
            var jan = db.SavingsAccruals.Where(a => a.CustomerId == "asha" && a.AccrualDate < new DateOnly(2026, 2, 1)).OrderBy(a => a.AccrualDate).ToList();
            Assert.Equal(26, jan.Count); // 6–31 Jan
            Assert.All(jan, a => Assert.Equal(Math.Round(780_000m * 0.0275m / 365m, 6), a.Amount));
            var credit = db.InterestCredits.Single(c => c.CustomerId == "asha");
            Assert.Equal((new DateOnly(2026, 1, 1), new DateOnly(2026, 2, 1)), (credit.PeriodStart, credit.CreditedOn));
            Assert.Equal(Math.Round(jan.Sum(a => a.Amount), 2, MidpointRounding.AwayFromZero), credit.Amount);
            Assert.Equal(1_527.95m, credit.Amount); // 780000 × 2.75% × 26/365
            // February days see the credited interest in the closing balance.
            Assert.Equal(780_000m + 1_527.95m, db.SavingsAccruals.Single(a => a.CustomerId == "asha" && a.AccrualDate == new DateOnly(2026, 2, 1)).ClosingBalance);
            Assert.Equal(780_000m, db.SavingsAccruals.Single(a => a.CustomerId == "asha" && a.AccrualDate == new DateOnly(2026, 1, 31)).ClosingBalance);
        }
        Assert.Equal(780_000m + 1_527.95m, bank.Get("asha").SavingsBalance);
        Assert.Contains(bank.Get("asha").Transactions, x => x.Description == "SAVINGS INTEREST Jan 2026" && x.Amount == 1_527.95m);

        var again = bank.RunEndOfDay("manual");
        Assert.Equal((0, 0, 0), (again.AccrualRows, again.InterestCredits, again.Payouts.Count));
        Assert.Equal(780_000m + 1_527.95m, bank.Get("asha").SavingsBalance);
        Assert.Equal(Math.Round(14 * Math.Round(781_527.95m * 0.0275m / 365m, 6), 2), bank.UncreditedInterest("asha"));
        Assert.Equal(2, bank.RecentJobRuns().Count); // the failed run left no row
    }

    [Fact(DisplayName = "Savings interest uses the day's closing balance (cash movements) and the rate card in force that day")]
    public void InterestFollowsBalanceAndRate()
    {
        using var t = new TestDb(); var bank = t.NewBank();
        bank.WithdrawCash("ravi", 35_000m, null);                  // 5 Jan: 85,000 → 50,000
        bank.AdvanceClock(10);                                     // accrue 6–15 Jan on 50,000
        bank.PublishRates(Array.Empty<RateChange>(), 0.04m, "admin"); // savings 4% from 15 Jan
        bank.AdvanceClock(5);                                      // 16–20 Jan at 4%
        using var db = bank.NewDb();
        var rows = db.SavingsAccruals.Where(a => a.CustomerId == "ravi").OrderBy(a => a.AccrualDate).ToList();
        Assert.Equal(15, rows.Count);
        Assert.All(rows, a => Assert.Equal(50_000m, a.ClosingBalance));
        Assert.Equal(0.0275m, rows.First(a => a.AccrualDate == new DateOnly(2026, 1, 15)).AnnualRate); // accrued at end of 15 Jan, before publishing
        Assert.Equal(0.04m, rows.First(a => a.AccrualDate == new DateOnly(2026, 1, 16)).AnnualRate);
        Assert.Equal(Math.Round(50_000m * 0.04m / 365m, 6), rows.Last().Amount);
    }

    // ---------------------------------------------------------------- SQL reports

    [Fact(DisplayName = "SQL reports: FD maturity value in SQL equals the booked value; customer-wise summary matches the ledger")]
    public void SqlReports()
    {
        using var t = new TestDb(); var bank = t.NewBank();
        var codes = new[] { "FD-3M", "FD-6M", "FD-12M", "FD-24M" };
        var q = bank.CreateQuote("asha", codes.Take(3).Select(c => new LegRequest(c, 123_456.78m)).ToList());
        bank.Confirm("asha", q.QuoteId, true);
        bank.Confirm("meera", bank.CreateQuote("meera", "FD-24M", 250_000).QuoteId, true);
        bank.AdvanceClock(30);
        var vals = bank.DepositValuations(null);
        Assert.Equal(4, vals.Count);
        Assert.All(vals, v => Assert.Equal(v.StoredMaturityValue, v.ComputedMaturityValue));
        Assert.All(vals, v => Assert.Equal(30, v.DaysHeld));
        var v12 = vals.Single(v => v.ProductCode == "FD-12M");
        Assert.Equal(Math.Round((v12.ComputedInterest) * 30 / 365m, 2), v12.AccruedInterestToDate);

        var summary = bank.CustomerSummary();
        Assert.Equal(new[] { "asha", "meera", "ravi" }, summary.Select(s => s.CustomerId).OrderBy(x => x));
        foreach (var s in summary)
        {
            var c = bank.Get(s.CustomerId);
            var active = c.Deposits.Where(d => d.Status == DepositStatus.Active).ToList();
            Assert.Equal(c.SavingsBalance, s.SavingsBalance);
            Assert.Equal(active.Count, s.ActiveFdCount);
            Assert.Equal(active.Sum(d => d.Principal), s.ActiveFdPrincipal);
            Assert.Equal(active.Sum(d => d.MaturityAmount), s.ActiveFdMaturityValue);
            Assert.Equal(c.SavingsBalance + active.Sum(d => d.Principal), s.TotalDeposits);
            Assert.Equal(c.Transactions.Where(x => x.Category == "interest").Sum(x => x.Amount), s.SavingsInterestCredited);
            Assert.Equal(c.Transactions.Max(x => x.Date), s.LastTransactionDate);
        }
        Assert.Equal(3, bank.DepositValuations("Active").Count(v => v.CustomerId == "asha"));
    }

    // ---------------------------------------------------------------- planner integration

    [Fact(DisplayName = "Planner input excludes internal FD transfers; existing deposits count as known inflows")]
    public void PlannerInputs()
    {
        using var t = new TestDb(); var bank = t.NewBank();
        var q = bank.CreateQuote("asha", "FD-6M", 96_000);
        bank.Confirm("asha", q.QuoteId, true);
        var c = bank.Get("asha");
        Assert.All(bank.PlannerHistory(c), x => Assert.False(x.Description.StartsWith("FD ")));
        var inflow = bank.ActiveDepositInflows(c).Single();
        Assert.Equal(((double)q.Legs[0].MaturityAmount, q.Legs[0].MaturityDate), (inflow.Amount, inflow.Date));
    }

    [Fact(DisplayName = "Planner regression: Asha demo plans match the published README numbers")]
    public void AshaRegression()
    {
        Assert.True(File.Exists(PlannerTests.PriorsPath), "model/priors.json present");
        using var t = new TestDb(); var bank = t.NewBank();
        var c = bank.Get("asha");
        var hist = bank.PlannerHistory(c);
        var m = CustomerModel.Build(hist, bank.Clock, PlannerTests.Priors);
        double buffer = BankApp.SuggestedBuffer(m);
        PlanResult P(params PlannedExpense[] e) => SavingsPlanner.Plan(new PlanRequest(bank.Clock, 780_000, hist, 24, buffer, e, 0.05, bank.Offers), PlannerTests.Priors, PlannerOptions.Default, m);
        var a = P();
        Assert.Equal(46_000, buffer);
        Assert.Equal(350_000, a.Preferred.LockedAmount);
        Assert.Equal("FD-24M", a.Preferred.Deposits.Single().ProductCode);
        var b = P(new PlannedExpense(new DateOnly(2026, 8, 1), 300_000, "School admission"));
        var legs = b.Preferred.Deposits.ToDictionary(d => d.ProductCode, d => d.Amount);
        Assert.Equal(2, legs.Count);
        Assert.Equal((213_000, 107_000), (legs["FD-6M"], legs["FD-24M"]));
        Assert.True(b.Preferred.Deposits.First(d => d.ProductCode == "FD-6M").MaturityDate < new DateOnly(2026, 8, 1));
    }
}
