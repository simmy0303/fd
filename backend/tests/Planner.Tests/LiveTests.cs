using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bank.Api;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Planner.Tests;

/// <summary>TDS on FD interest, and live mode: calendar business date, self-service accounts, password reset.</summary>
public sealed class LiveTests
{
    private static void Throws(Action a, int status, string what)
    {
        var e = Assert.Throws<BankException>(a);
        Assert.True(e.Status == status, $"{what}: status {e.Status} ({e.Message}), expected {status}");
    }

    /// <summary>Books one FD for asha (after topping up savings) and returns its id.</summary>
    private static Deposit Book(BankService bank, string product, decimal amount)
    {
        bank.DepositCash("asha", 10_00_000m, "top-up");
        var q = bank.CreateQuote("asha", product, amount);
        return bank.Confirm("asha", q.QuoteId, true).Deposits.Single();
    }

    [Fact(DisplayName = "TDS: 20% without PAN once FY FD interest passes ₹50,000; debited separately; recorded")]
    public void TdsWithoutPan()
    {
        using var t = new TestDb(); var bank = t.NewBank();
        var d = Book(bank, "FD-12M", 9_00_000m);
        Assert.True(d.Interest > 50_000m, $"test needs interest above the threshold, got {d.Interest}");
        var before = bank.Get("asha").SavingsBalance;
        bank.AdvanceClock(370);
        var c = bank.Get("asha");
        var paid = c.Deposits.Single(x => x.Id == d.Id);
        var tds = Math.Round(d.Interest * 0.20m, 0, MidpointRounding.AwayFromZero);
        Assert.Equal(tds, paid.TdsDeducted);
        Assert.Equal(d.MaturityAmount, paid.PaidAmount);                   // gross, as booked
        Assert.Contains(c.Transactions, x => x.Amount == -tds && x.Category == "tax" && x.Description.StartsWith("TDS ON FD INTEREST " + d.Id));
        var interest = c.Transactions.Where(x => x.Category == "interest").Sum(x => x.Amount);
        Assert.Equal(before + d.MaturityAmount - tds, c.SavingsBalance - interest);
        var tax = bank.TaxSummary("asha", BankService.FinancialYearOf(paid.MaturityDate));
        Assert.Equal((d.Interest, tds, false), (tax.FdInterestPaid, tax.TdsDeducted, tax.PanOnFile));
    }

    [Fact(DisplayName = "TDS: 10% with PAN; senior threshold ₹1,00,000; none with Form 15G/15H; below threshold none")]
    public void TdsRules()
    {
        decimal Run(Action<BankService> setup, string product, decimal amount)
        {
            using var t = new TestDb(); var bank = t.NewBank();
            setup(bank);
            var d = Book(bank, product, amount);
            bank.AdvanceClock(d.TenorMonths * 31 + 5);
            return bank.Get("asha").Deposits.Single(x => x.Id == d.Id).TdsDeducted;
        }
        var withPan = Run(b => b.UpdateProfile("asha", "abcde1234f", null, null), "FD-12M", 9_00_000m);
        Assert.True(withPan > 0);
        using (var t = new TestDb())
        {
            var b = t.NewBank(); var d = Book(b, "FD-12M", 9_00_000m);
            Assert.Equal(Math.Round(d.Interest * 0.10m, 0, MidpointRounding.AwayFromZero), withPan);
        }
        Assert.Equal(0m, Run(b => b.UpdateProfile("asha", null, new DateOnly(1950, 6, 1), null), "FD-12M", 9_00_000m)); // senior: ~₹62k < ₹1 lakh
        using (var t = new TestDb())
        {
            // Form 15G/15H covers one financial year: a deposit maturing in the same FY pays no TDS, the next FY's does.
            var low = new BankOptions { Tax = new TaxRules { Threshold = 10_000m } };
            var b = new BankService(t.ConnectionString, DemoSeed.Create, null, low);
            b.AdvanceClock(90);                                               // 5 Apr 2026: FY 2026-27
            b.UpdateProfile("asha", null, null, true);
            var d1 = Book(b, "FD-6M", 5_00_000m);
            b.AdvanceClock(190);
            Assert.True(d1.Interest > 10_000m);
            Assert.Equal(0m, b.Get("asha").Deposits.Single(x => x.Id == d1.Id).TdsDeducted);
            var d2 = Book(b, "FD-6M", 5_00_000m);                             // matures in FY 2027-28: declaration no longer applies
            b.AdvanceClock(190);
            Assert.True(b.Get("asha").Deposits.Single(x => x.Id == d2.Id).TdsDeducted > 0);
        }
        Assert.Equal(0m, Run(_ => { }, "FD-6M", 1_00_000m));                                                          // below threshold
        using var t2 = new TestDb(); var bank = t2.NewBank();
        Throws(() => bank.UpdateProfile("asha", "12345", null, null), 400, "bad PAN");
        bank.UpdateProfile("asha", "ABCDE1234F", null, null);
        Throws(() => bank.UpdateProfile("ravi", "ABCDE1234F", null, null), 409, "PAN of another customer");
        Assert.Equal("XXXXX1234X", bank.Profile("asha").PanMasked);
    }

    [Fact(DisplayName = "Maturity instructions: renew principal or all at maturity, chained catch-up, alerts queued; bad input refused")]
    public void MaturityInstructions()
    {
        using var t = new TestDb(); var bank = t.NewBank();
        var d = Book(bank, "FD-6M", 1_00_000m);
        Throws(() => bank.SetMaturityInstruction("asha", d.Id, "roll-over"), 400, "unknown instruction");
        Throws(() => bank.SetMaturityInstruction("ravi", d.Id, "renew-all"), 404, "someone else's deposit");
        Assert.Equal("renew-principal", bank.SetMaturityInstruction("asha", d.Id, "Renew-Principal").MaturityInstruction);
        var before = bank.Get("asha").SavingsBalance;
        bank.AdvanceClock(d.MaturityDate.DayNumber - bank.Clock.DayNumber);
        var c = bank.Get("asha");
        var old = c.Deposits.Single(x => x.Id == d.Id);
        Assert.Equal(DepositStatus.Matured, old.Status);
        var renewed = c.Deposits.Single(x => x.Id == old.RenewedTo);
        Assert.Equal((1_00_000m, d.MaturityDate, d.Id, DepositStatus.Active, "renew-principal"),
                     (renewed.Principal, renewed.StartDate, renewed.RenewedFrom, renewed.Status, renewed.MaturityInstruction));
        var interest = c.Transactions.Where(x => x.Category == "interest").Sum(x => x.Amount);
        Assert.Equal(before + d.Interest - old.TdsDeducted, c.SavingsBalance - interest);   // only the interest reached savings
        Assert.Contains(c.Transactions, x => x.Description == $"FD RENEWED {renewed.Id} FD-6M FROM {d.Id}" && x.Amount == -1_00_000m);
        Throws(() => bank.SetMaturityInstruction("asha", d.Id, "payout"), 409, "matured deposit");

        // renew-all over a long catch-up: FD-3M renews itself four times in one end-of-day run, compounding.
        var q = Book(bank, "FD-3M", 50_000m);
        bank.SetMaturityInstruction("asha", q.Id, "renew-all");
        bank.AdvanceClock(400);
        var chain = new List<Deposit>(); var all = bank.Get("asha").Deposits;
        for (var x = all.Single(y => y.Id == q.Id); x != null; x = all.SingleOrDefault(y => y.Id == x.RenewedTo)) chain.Add(x);
        Assert.True(chain.Count >= 5, $"expected a chain of renewals, got {chain.Count}");
        for (int i = 1; i < chain.Count; i++) Assert.Equal(chain[i - 1].MaturityAmount - chain[i - 1].TdsDeducted, chain[i].Principal);
        Assert.Equal(DepositStatus.Active, chain[^1].Status);

        using var db = bank.NewDb();
        var alerts = db.Notifications.Where(n => n.CustomerId == "asha").Select(n => n.Kind).ToList();
        Assert.Contains("fd_booking", alerts);
        Assert.True(alerts.Count(k => k == "fd_maturity") >= chain.Count, string.Join(",", alerts));
        Assert.Contains("cash_deposit", alerts);
    }

    [Fact(DisplayName = "Alerts outbox: two sender instances racing send every alert exactly once; no address means skipped")]
    public async Task OutboxExactlyOnceAcrossInstances()
    {
        using var t = new TestDb(); var bank = t.NewBank();
        using (var db = bank.NewDb())
        {
            db.Users.Add(new AppUser { UserName = "asha", NormalizedUserName = "ASHA", Email = "asha@example.test", DisplayName = "Asha", CustomerId = "asha", SecurityStamp = "s" });
            db.SaveChanges();
        }
        for (int i = 0; i < 40; i++) bank.DepositCash("asha", 100 + i, $"alert {i}");
        bank.DepositCash("ravi", 500, "no address");                         // ravi has no sign-in in this test
        var dir = Path.Combine(Path.GetTempPath(), "fdp-outbox-" + Guid.NewGuid().ToString("N"));
        try
        {
            var cfg = new Microsoft.Extensions.Configuration.ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Email:PickupDirectory"] = dir }).Build();
            var mail = new SmtpEmailSender(cfg, dir, Microsoft.Extensions.Logging.Abstractions.NullLogger<SmtpEmailSender>.Instance);
            NotificationSender Sender() => new(bank, mail, TimeSpan.FromSeconds(1), Microsoft.Extensions.Logging.Abstractions.NullLogger<NotificationSender>.Instance);
            var a = Sender(); var b = Sender();
            // Regression: pooled connections that just ran SERIALIZABLE ledger writes must not break the claim.
            bank.DepositCash("asha", 1, "pool warm-up"); _ = bank.Get("asha");
            int total = 0;
            for (int round = 0; round < 4; round++) total += (await Task.WhenAll(a.SendPendingAsync(), b.SendPendingAsync())).Sum();
            Assert.Equal(41, total);
            Assert.Equal(41, Directory.GetFiles(dir, "*.eml").Length);
            Assert.Equal(41, Directory.GetFiles(dir, "*.eml").Select(Eml.Read).Select(m => Regex.Match(m.Body, @"₹[\d,.]+").Value).Distinct().Count());
            using var db = bank.NewDb();
            Assert.Equal(41, db.Notifications.Count(n => n.CustomerId == "asha" && n.Status == "sent"));
            Assert.Equal("skipped", db.Notifications.Single(n => n.CustomerId == "ravi").Status);
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Fact(DisplayName = "Certificate: FY interest and TDS per deposit, savings interest, totals; future FY refused; HTML encoded")]
    public void Certificate()
    {
        using var t = new TestDb(); var bank = t.NewBank();
        var d = Book(bank, "FD-12M", 9_00_000m);
        bank.AdvanceClock(d.MaturityDate.DayNumber - bank.Clock.DayNumber + 1);
        int fy = BankService.FinancialYearOf(d.MaturityDate);
        var c = bank.Certificate("asha", fy);
        var line = Assert.Single(c.FdLines);
        Assert.Equal((d.Id, d.Interest, 9_00_000m), (line.DepositId, line.Interest, line.Principal));
        Assert.Equal(bank.Get("asha").Deposits.Single(x => x.Id == d.Id).TdsDeducted, c.Tds);
        var savings = bank.Get("asha").Transactions.Where(x => x.Category == "interest" && BankService.FinancialYearOf(x.Date) == fy).Sum(x => x.Amount);
        Assert.Equal(savings, c.SavingsInterest);
        Assert.Equal(new DateOnly(fy, 4, 1), c.From);
        Throws(() => bank.Certificate("asha", BankService.FinancialYearOf(bank.Clock) + 1), 400, "future year");
        var html = CertificateHtml.Render(c with { Name = "<script>alert(1)</script>" }, "Bank");
        Assert.DoesNotContain("<script>", html);
        Assert.Contains("&lt;script&gt;", html);
        Assert.Contains(d.Id, html);
        Assert.True(bank.Readiness(expectDailyJob: false).Ready);
    }

    [Fact(DisplayName = "Closure: refused with an active FD or money in the account; then closed once; alert queued")]
    public void CloseAccount()
    {
        using var t = new TestDb(); var bank = t.NewBank();
        var d = Book(bank, "FD-3M", 50_000m);
        Throws(() => bank.CloseAccount("asha"), 409, "active FD");
        var preview = bank.PreviewBreak("asha", d.Id);
        bank.BreakDeposit("asha", d.Id, true, preview.Payout);
        Throws(() => bank.CloseAccount("asha"), 409, "balance left");
        for (var left = bank.Get("asha").SavingsBalance; left > 0; left = bank.Get("asha").SavingsBalance)
            bank.WithdrawCash("asha", Math.Min(left, 10_00_000m), "closing");
        Assert.Equal(bank.Clock, bank.CloseAccount("asha").ClosedOn);
        Assert.True(bank.IsClosed("asha"));
        Throws(() => bank.CloseAccount("asha"), 409, "already closed");
        using var db = bank.NewDb();
        Assert.Equal(1, db.Notifications.Count(n => n.CustomerId == "asha" && n.Kind == "account_closed"));
    }

    [Fact(DisplayName = "Nominee: register with relation and date of birth; minor needs a guardian; cancel; alert queued")]
    public void Nominee()
    {
        using var t = new TestDb(); var bank = t.NewBank();
        Throws(() => bank.SetNominee("asha", "Rohan Rao", "Cousin twice removed", new DateOnly(1990, 1, 1), null), 400, "unknown relation");
        Throws(() => bank.SetNominee("asha", "Rohan Rao", "Son", new DateOnly(2015, 1, 1), null), 400, "minor without guardian");
        Throws(() => bank.SetNominee("asha", "Rohan Rao", "Son", bank.Clock.AddDays(1), null), 400, "born tomorrow");
        var p = bank.SetNominee("asha", " Rohan Rao ", "son", new DateOnly(2015, 1, 1), "Asha Rao");
        Assert.Equal(new Nominee("Rohan Rao", "Son", new DateOnly(2015, 1, 1), "Asha Rao"), p.Nominee);
        Assert.Equal("Asha Rao", bank.Profile("asha").Nominee!.Guardian);
        Assert.Null(bank.SetNominee("asha", "Meena Rao", "Spouse", new DateOnly(1985, 3, 3), "ignored").Nominee!.Guardian); // adult: no guardian kept
        Assert.Null(bank.SetNominee("asha", "", null, null, null).Nominee);
        using var db = bank.NewDb();
        Assert.Equal(3, db.Notifications.Count(n => n.CustomerId == "asha" && n.Kind == "nominee"));
    }

    [Fact(DisplayName = "TDS on early withdrawal: preview shows it, confirm deducts exactly that")]
    public void TdsOnBreak()
    {
        using var t = new TestDb(); var bank = t.NewBank();
        var d = Book(bank, "FD-24M", 10_00_000m);
        bank.AdvanceClock(500);
        var p = bank.PreviewBreak("asha", d.Id);
        Assert.True(p.Interest > 50_000m && p.Tds == Math.Round(p.Interest * 0.20m, 0, MidpointRounding.AwayFromZero), $"{p.Interest} {p.Tds}");
        var before = bank.Get("asha").SavingsBalance;
        var r = bank.BreakDeposit("asha", d.Id, true, p.Payout);
        Assert.Equal(p.Tds, r.Tds);
        Assert.Equal(before + p.NetCredit, r.BalanceAfter);
    }

    [Fact(DisplayName = "Live mode: calendar business date rolls forward by itself, cannot be moved or reset; new customers start empty")]
    public void LiveClock()
    {
        using var t = new TestDb();
        var now = new DateTimeOffset(2026, 12, 16, 20, 0, 0, TimeSpan.Zero);  // 17 Dec 01:30 in India
        var bank = new BankService(t.ConnectionString, () => BankApp.LiveSeed(() => now), () => now, new BankOptions { LiveClock = true });
        Assert.Equal(new DateOnly(2026, 12, 17), bank.Clock);
        Throws(() => bank.AdvanceClock(1), 409, "manual advance");
        Throws(() => bank.Reset(DemoSeed.Create()), 409, "reset");
        var id = bank.OpenCustomer("Test Customer", new DateOnly(1990, 1, 1), null);
        Assert.Matches("^C[0-9]{6}$", id);
        Assert.Equal(0m, bank.Get(id).SavingsBalance);
        Throws(() => bank.OpenCustomer("Too Young", new DateOnly(2015, 1, 1), null), 400, "under 18");
        bank.DepositCash(id, 1_00_000m, null);
        now = now.AddDays(20);                                               // the calendar moves on
        Assert.Equal(new DateOnly(2027, 1, 6), bank.Clock);                  // reading the clock ran end-of-day
        Assert.Contains(bank.RecentJobRuns(), j => j.Trigger == "date-rollover");
        Assert.Contains(bank.Get(id).Transactions, x => x.Description == "SAVINGS INTEREST Dec 2026" && x.Amount > 0);
    }
}

/// <summary>Live mode over HTTP: admin from configuration, registration, password reset by e-mailed link, change password.</summary>
public sealed class LiveHttpTests : IAsyncLifetime
{
    private readonly TestDb _db = new();
    private readonly string _mail = Path.Combine(Path.GetTempPath(), "fdp-mail-" + Guid.NewGuid().ToString("N")[..8]);
    private WebApplication _app = null!;
    private string _base = "";
    private const string AdminPw = "test-admin-password-1";

    public async Task InitializeAsync()
    {
        _app = BankApp.Create(new BankAppOptions
        {
            RepoRoot = PlannerTests.Root, ConnectionString = _db.ConnectionString, Urls = new[] { "http://127.0.0.1:0" }, Quiet = true,
            EndOfDayInterval = TimeSpan.Zero, Mode = "live",
        }, new[] { $"--Bank:AdminPassword={AdminPw}", "--Bank:RequireHttps=false", $"--Email:PickupDirectory={_mail}", $"--Bank:KeysDirectory={_mail}/keys", "--Notifications:IntervalSeconds=1", "--Bank:TrustedProxies=127.0.0.1" });
        await _app.StartAsync();
        _base = _app.Urls.First();
    }

    public async Task DisposeAsync()
    {
        await _app.StopAsync(); await _app.DisposeAsync(); _db.Dispose();
        if (Directory.Exists(_mail)) Directory.Delete(_mail, true);
    }

    /// <summary>Bodies (decoded) of the e-mails written to the pickup folder with this subject.</summary>
    private List<string> Mails(string subject) => !Directory.Exists(_mail) ? new() : Directory.GetFiles(_mail, "*.eml")
        .Select(Eml.Read).Where(m => m.Subject == subject).Select(m => m.Body).ToList();

    /// <summary>Waits up to 15 s for an e-mail whose body contains the text.</summary>
    private async Task<string> MailWith(string text)
    {
        for (int i = 0; i < 60; i++)
        {
            if (Directory.Exists(_mail) && Directory.GetFiles(_mail, "*.eml").Select(Eml.Read).FirstOrDefault(m => m.Body.Contains(text)) is { Body: { } b }) return b;
            await Task.Delay(250);
        }
        throw new Xunit.Sdk.XunitException($"No e-mail containing '{text}'");
    }

    private string? _adminKey;

    /// <summary>Signs in as the configured admin, setting up two-step sign-in on first use (required for staff in live mode).</summary>
    private async Task<HttpClient> AdminClient()
    {
        var c = Client();
        var (_, r) = await Send(c, "POST", "/api/auth/login", new { username = "admin", password = AdminPw });
        if (_adminKey == null)
        {
            _adminKey = (await Send(c, "POST", "/api/auth/2fa/setup")).Body.GetProperty("sharedKey").GetString()!;
            Assert.Equal(200, (await Send(c, "POST", "/api/auth/2fa/enable", new { code = Totp.Code(_adminKey, DateTimeOffset.UtcNow) })).Status);
        }
        else
        {
            Assert.True(r.GetProperty("twoFactorRequired").GetBoolean());
            Assert.Equal(200, (await Send(c, "POST", "/api/auth/login/2fa", new { code = Totp.Code(_adminKey, DateTimeOffset.UtcNow) })).Status);
        }
        return c;
    }

    private HttpClient Client() => new(new HttpClientHandler { CookieContainer = new CookieContainer(), UseCookies = true }) { BaseAddress = new Uri(_base) };

    private static async Task<(int Status, JsonElement Body)> Send(HttpClient h, string method, string path, object? body = null)
    {
        var req = new HttpRequestMessage(new HttpMethod(method), path);
        if (body != null) req.Content = JsonContent.Create(body);
        var r = await h.SendAsync(req);
        var text = await r.Content.ReadAsStringAsync();
        return ((int)r.StatusCode, text.Length > 0 ? JsonDocument.Parse(text).RootElement.Clone() : default);
    }

    [Fact(DisplayName = "HTTP live: register, use the account, reset a forgotten password by e-mail link, change password; admin from config")]
    public async Task Accounts()
    {
        var anon = Client();
        var (st, mode) = await Send(anon, "GET", "/api/mode");
        Assert.Equal((200, "live", true, false), (st, mode.GetProperty("mode").GetString(), mode.GetProperty("registration").GetBoolean(), mode.GetProperty("demoAccounts").GetBoolean()));
        Assert.Equal(15, mode.GetProperty("sessionIdleMinutes").GetInt32());   // banking-style idle timeout in live mode
        Assert.Equal(401, (await Send(anon, "POST", "/api/auth/login", new { username = "asha", password = "asha-demo-2026" })).Status); // no demo users in live mode

        var h = Client();
        var reg = new { username = "priya.n", email = "priya@example.test", displayName = "Priya Nair", password = "correct horse battery", dateOfBirth = "1991-04-02", pan = "" };
        Assert.Equal(400, (await Send(h, "POST", "/api/auth/register", reg with { password = "short" })).Status);
        var (rs, me) = await Send(h, "POST", "/api/auth/register", reg);
        Assert.Equal(201, rs);
        var cid = me.GetProperty("customerId").GetString()!;
        Assert.Equal(409, (await Send(Client(), "POST", "/api/auth/register", reg with { username = "priya2" })).Status);   // e-mail taken

        // The new, empty account works end to end: dashboard, planner (no history yet), cash, profile, tax.
        var (cs, cust) = await Send(h, "GET", $"/api/customers/{cid}");
        Assert.Equal((200, 0m), (cs, cust.GetProperty("balance").GetDecimal()));
        Assert.Equal(200, (await Send(h, "POST", $"/api/customers/{cid}/cash/deposit", new { amount = 250000, requestId = "r1" })).Status);
        var (ps, plan) = await Send(h, "POST", $"/api/customers/{cid}/plan", new { maxLockMonths = 12, riskTolerance = 0.05 });
        Assert.True(ps == 200, plan.ToString());
        Assert.Equal(200, (await Send(h, "PUT", $"/api/customers/{cid}/profile", new { pan = "PQRSN1234K" })).Status);
        var (ts, tax) = await Send(h, "GET", $"/api/customers/{cid}/tax");
        Assert.Equal((200, true, 50000m), (ts, tax.GetProperty("panOnFile").GetBoolean(), tax.GetProperty("threshold").GetDecimal()));

        // Forgotten password: same answer for unknown e-mail; the link in the e-mail resets it once.
        Assert.Equal(202, (await Send(anon, "POST", "/api/auth/forgot-password", new { email = "nobody@example.test" })).Status);
        Assert.Empty(Mails("Reset your password"));
        Assert.Equal(202, (await Send(anon, "POST", "/api/auth/forgot-password", new { email = "priya@example.test" })).Status);
        var eml = Mails("Reset your password").Single();
        var link = Regex.Match(eml, @"/reset-password\?email=([^&\s]+)&token=([A-Za-z0-9_-]+)");
        Assert.True(link.Success, eml);
        var token = link.Groups[2].Value;
        Assert.Equal(400, (await Send(anon, "POST", "/api/auth/reset-password", new { email = "priya@example.test", token = token + "x", newPassword = "a brand new passphrase" })).Status);
        Assert.Equal(200, (await Send(anon, "POST", "/api/auth/reset-password", new { email = "priya@example.test", token, newPassword = "a brand new passphrase" })).Status);
        Assert.Equal(400, (await Send(anon, "POST", "/api/auth/reset-password", new { email = "priya@example.test", token, newPassword = "another new passphrase" })).Status); // single use
        Assert.Equal(401, (await Send(Client(), "POST", "/api/auth/login", new { username = "priya.n", password = "correct horse battery" })).Status);
        var h2 = Client();
        Assert.Equal(200, (await Send(h2, "POST", "/api/auth/login", new { username = "priya.n", password = "a brand new passphrase" })).Status);
        Assert.Equal(400, (await Send(h2, "POST", "/api/auth/change-password", new { currentPassword = "wrong wrong wrong", newPassword = "third passphrase here" })).Status);
        Assert.Equal(200, (await Send(h2, "POST", "/api/auth/change-password", new { currentPassword = "a brand new passphrase", newPassword = "third passphrase here" })).Status);

        // Admin comes from configuration; live mode refuses moving the date or resetting.
        // Staff must use two-step sign-in: password alone reaches no admin data.
        var a = Client();
        Assert.Equal(200, (await Send(a, "POST", "/api/auth/login", new { username = "admin", password = AdminPw })).Status);
        var (bs, blocked) = await Send(a, "GET", "/api/admin/customers");
        Assert.Equal((403, "admin_2fa_required"), (bs, blocked.GetProperty("code").GetString()));
        a = await AdminClient();
        var (cu, customers) = await Send(a, "GET", "/api/admin/customers");
        Assert.Equal((200, 1), (cu, customers.GetArrayLength()));
        Assert.Equal(409, (await Send(a, "POST", "/api/admin/clock/advance", new { days = 1 })).Status);
        Assert.Equal(409, (await Send(a, "POST", "/api/admin/demo/reset")).Status);
        Assert.Equal(200, (await Send(a, "GET", "/api/admin/tds")).Status);
    }

    [Fact(DisplayName = "HTTP live: e-mail confirmation, authenticator 2FA with recovery codes, audit trail, CSV statement")]
    public async Task SecurityFeatures()
    {
        var h = Client();
        var reg = new { username = "omar.k", email = "omar@example.test", displayName = "Omar Khan", password = "first long passphrase", dateOfBirth = "1985-09-09" };
        var (rs, me) = await Send(h, "POST", "/api/auth/register", reg);
        Assert.Equal((201, false), (rs, me.GetProperty("emailConfirmed").GetBoolean()));
        var cid = me.GetProperty("customerId").GetString()!;

        // E-mail confirmation link from the welcome e-mail.
        var conf = Regex.Match(Mails("Confirm your e-mail address").Single(), @"/confirm-email\?userId=([^&\s]+)&token=([A-Za-z0-9_-]+)");
        Assert.True(conf.Success);
        var userId = Uri.UnescapeDataString(conf.Groups[1].Value);
        Assert.Equal(400, (await Send(h, "POST", "/api/auth/confirm-email", new { userId, token = "bad" })).Status);
        Assert.Equal(200, (await Send(h, "POST", "/api/auth/confirm-email", new { userId, token = conf.Groups[2].Value })).Status);
        Assert.True((await Send(h, "GET", "/api/auth/me")).Body.GetProperty("emailConfirmed").GetBoolean());

        // Turn on 2FA with an authenticator app.
        var (_, setup) = await Send(h, "POST", "/api/auth/2fa/setup");
        var key = setup.GetProperty("sharedKey").GetString()!;
        Assert.StartsWith("otpauth://totp/", setup.GetProperty("authenticatorUri").GetString());
        Assert.Equal(400, (await Send(h, "POST", "/api/auth/2fa/enable", new { code = "000000" })).Status);
        var (es, enabled) = await Send(h, "POST", "/api/auth/2fa/enable", new { code = Totp.Code(key, DateTimeOffset.UtcNow) });
        Assert.Equal(200, es);
        var recovery = enabled.GetProperty("recoveryCodes").EnumerateArray().Select(x => x.GetString()!).ToList();
        Assert.Equal(10, recovery.Count);

        // Password alone is no longer enough; the code (or a recovery code, once) completes sign-in.
        var c2 = Client();
        var (ls, step) = await Send(c2, "POST", "/api/auth/login", new { username = "omar.k", password = "first long passphrase" });
        Assert.Equal((200, true), (ls, step.GetProperty("twoFactorRequired").GetBoolean()));
        Assert.Equal(401, (await Send(c2, "GET", $"/api/customers/{cid}")).Status);
        Assert.Equal(401, (await Send(c2, "POST", "/api/auth/login/2fa", new { code = "123456" })).Status);
        Assert.Equal(200, (await Send(c2, "POST", "/api/auth/login/2fa", new { code = Totp.Code(key, DateTimeOffset.UtcNow) })).Status);
        Assert.Equal(200, (await Send(c2, "GET", $"/api/customers/{cid}")).Status);
        var c3 = Client();
        await Send(c3, "POST", "/api/auth/login", new { username = "omar.k", password = "first long passphrase" });
        Assert.Equal(200, (await Send(c3, "POST", "/api/auth/login/2fa", new { recoveryCode = recovery[0] })).Status);
        var c4 = Client();
        await Send(c4, "POST", "/api/auth/login", new { username = "omar.k", password = "first long passphrase" });
        Assert.Equal(401, (await Send(c4, "POST", "/api/auth/login/2fa", new { recoveryCode = recovery[0] })).Status);   // used once

        // Money movements are audited with their outcome; the customer sees their own security activity.
        Assert.Equal(200, (await Send(h, "POST", $"/api/customers/{cid}/cash/deposit", new { amount = 5000, description = "=HYPERLINK(\"x\")", requestId = "a1" })).Status);
        Assert.Equal(409, (await Send(h, "POST", $"/api/customers/{cid}/cash/withdraw", new { amount = 999999, requestId = "a2" })).Status);
        var (_, activity) = await Send(h, "GET", "/api/auth/activity");
        var actions = activity.EnumerateArray().Select(a => a.GetProperty("action").GetString()).ToList();
        Assert.Contains("two-factor on", actions);
        Assert.Contains("sign-in with recovery code", actions);
        Assert.Contains("POST /api/customers/{id}/cash/withdraw", actions);
        Assert.Contains(activity.EnumerateArray(), a => a.GetProperty("action").GetString() == "POST /api/customers/{id}/cash/withdraw" && !a.GetProperty("success").GetBoolean());
        var admin = await AdminClient();
        var (aus, audit) = await Send(admin, "GET", "/api/admin/audit?actor=omar.k");
        Assert.True(aus == 200 && audit.GetArrayLength() >= 8, audit.ToString());
        Assert.Equal(403, (await Send(h, "GET", "/api/admin/audit")).Status);

        // CSV statement: running balance, formula-like text defused.
        var csv = await (await h.GetAsync($"/api/customers/{cid}/statement.csv")).Content.ReadAsStringAsync();
        Assert.Contains("Date,Description,Category,Amount (INR),Balance after (INR)", csv);
        Assert.Contains("\"CASH DEPOSIT =HYPERLINK(\"\"x\"\")\"", csv);   // quoted; starts with text, so no formula
        Assert.Equal("\"'=HYPERLINK(\"\"x\"\")\"", Bank.Api.Statement.Cell("=HYPERLINK(\"x\")"));
        Assert.Equal("\"'-1+2\"", Bank.Api.Statement.Cell("-1+2"));
        Assert.Contains(",5000.00,5000.00", csv);
    }

    [Fact(DisplayName = "HTTP live: transaction alerts e-mailed from the outbox, nominee and maturity instruction, admin block, security headers, body limit")]
    public async Task AlertsAndControls()
    {
        var h = Client();
        var (rs, me) = await Send(h, "POST", "/api/auth/register", new { username = "lena.d", email = "lena@example.test", displayName = "Lena Dsouza", password = "lena long passphrase", dateOfBirth = "1979-02-02" });
        Assert.Equal(201, rs);
        var cid = me.GetProperty("customerId").GetString()!;

        Assert.Equal(200, (await Send(h, "POST", $"/api/customers/{cid}/cash/deposit", new { amount = 2_00_000, requestId = "l1" })).Status);
        var alert = await MailWith("Cash deposit of");
        Assert.Contains("Available balance", alert);
        Assert.Contains("never asks for your password", alert);

        var (qs, quote) = await Send(h, "POST", $"/api/customers/{cid}/deposits/quote", new { productCode = "FD-12M", amount = 1_00_000 });
        Assert.Equal(200, qs);
        var (_, booking) = await Send(h, "POST", $"/api/customers/{cid}/deposits/confirm", new { quoteId = quote.GetProperty("quoteId").GetString(), confirm = true });
        var fd = booking.GetProperty("deposits")[0].GetProperty("id").GetString()!;
        await MailWith($"{fd} FD-12M");
        var (ins, dep) = await Send(h, "PUT", $"/api/customers/{cid}/deposits/{fd}/instruction", new { instruction = "renew-all" });
        Assert.Equal((200, "renew-all"), (ins, dep.GetProperty("maturityInstruction").GetString()));
        Assert.Equal(400, (await Send(h, "PUT", $"/api/customers/{cid}/nominee", new { name = "Kid", relation = "Daughter", dateOfBirth = "2020-01-01" })).Status);
        var (ns, prof) = await Send(h, "PUT", $"/api/customers/{cid}/nominee", new { name = "Ria Dsouza", relation = "Daughter", dateOfBirth = "2020-01-01", guardian = "Lena Dsouza" });
        Assert.Equal((200, "Ria Dsouza"), (ns, prof.GetProperty("nominee").GetProperty("name").GetString()));
        await MailWith("is now the nominee");

        // Security headers and request size limit.
        var r = await h.GetAsync("/api/auth/me");
        Assert.Equal("nosniff", r.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("no-referrer", r.Headers.GetValues("Referrer-Policy").Single());
        Assert.Contains("frame-ancestors 'none'", r.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Equal("no-store", r.Headers.CacheControl!.ToString());
        var big = await h.PostAsync($"/api/customers/{cid}/cash/deposit", new StringContent(new string(' ', 100_000) + "{}", System.Text.Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, big.StatusCode);

        // Admin blocks sign-in (reason required), customer cannot sign in, admin restores it.
        var admin = await AdminClient();
        Assert.Equal(400, (await Send(admin, "POST", $"/api/admin/customers/{cid}/block", new { blocked = true })).Status);
        Assert.Equal(200, (await Send(admin, "POST", $"/api/admin/customers/{cid}/block", new { blocked = true, reason = "Suspected account takeover" })).Status);
        var (acs, account) = await Send(admin, "GET", $"/api/admin/customers/{cid}/account");
        Assert.True(acs == 200 && account.GetProperty("user").GetProperty("blocked").GetBoolean());
        Assert.Equal("Ria Dsouza", account.GetProperty("profile").GetProperty("nominee").GetProperty("name").GetString());
        var (ls, err) = await Send(Client(), "POST", "/api/auth/login", new { username = "lena.d", password = "lena long passphrase" });
        Assert.Equal(423, ls);
        Assert.Contains("blocked by the bank", err.GetProperty("error").GetString());
        Assert.Equal(200, (await Send(admin, "POST", $"/api/admin/customers/{cid}/block", new { blocked = false })).Status);
        Assert.Equal(200, (await Send(Client(), "POST", "/api/auth/login", new { username = "lena.d", password = "lena long passphrase" })).Status);
        var (_, audit) = await Send(admin, "GET", "/api/admin/audit?actor=admin");
        Assert.Contains(audit.EnumerateArray(), a => a.GetProperty("action").GetString() == "POST /api/admin/customers/{id}/block" && (a.GetProperty("detail").GetString() ?? "").Contains("Suspected account takeover"));
        Assert.Equal(403, (await Send(h, "POST", $"/api/admin/customers/{cid}/block", new { blocked = false })).Status);
    }

    [Fact(DisplayName = "HTTP live: new-address sign-in alert (via trusted proxy), sign out everywhere, certificate, readiness, account closure")]
    public async Task SessionsCertificateClosure()
    {
        var h = Client();
        var (rs, me) = await Send(h, "POST", "/api/auth/register", new { username = "noor.a", email = "noor@example.test", displayName = "Noor Ali", password = "noor long passphrase", dateOfBirth = "1991-07-07" });
        Assert.Equal(201, rs);
        var cid = me.GetProperty("customerId").GetString()!;

        // Same address as registration: no alert. A new address (forwarded by the trusted proxy): one alert, once.
        Assert.Equal(200, (await Send(Client(), "POST", "/api/auth/login", new { username = "noor.a", password = "noor long passphrase" })).Status);
        async Task LoginFrom(string ip)
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login") { Content = JsonContent.Create(new { username = "noor.a", password = "noor long passphrase" }) };
            req.Headers.Add("X-Forwarded-For", ip);
            Assert.Equal(HttpStatusCode.OK, (await Client().SendAsync(req)).StatusCode);
        }
        await LoginFrom("203.0.113.9");
        await LoginFrom("203.0.113.9");
        var alert = await MailWith("from address 203.0.113.9");
        Assert.Contains("Sign out everywhere", alert);
        await Task.Delay(2500);
        Assert.Single(Directory.GetFiles(_mail, "*.eml").Select(Eml.Read), m => m.Body.Contains("New sign-in") || m.Body.Contains("we have not seen before"));
        var (_, act) = await Send(h, "GET", "/api/auth/activity");
        Assert.Contains(act.EnumerateArray(), a => a.GetProperty("ip").GetString() == "203.0.113.9");

        Assert.Equal(200, (await Send(h, "POST", "/api/auth/sign-out-everywhere")).Status);
        Assert.Equal(200, (await Send(h, "GET", $"/api/customers/{cid}")).Status);     // this session continues

        var cert = await h.GetAsync($"/api/customers/{cid}/certificate");
        Assert.Equal("text/html", cert.Content.Headers.ContentType!.MediaType);
        Assert.Contains("Interest and TDS certificate", await cert.Content.ReadAsStringAsync());

        HttpResponseMessage ready = null!;
        for (int i = 0; i < 20; i++) { ready = await Client().GetAsync("/api/health/ready"); if (ready.IsSuccessStatusCode) break; await Task.Delay(250); }
        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);

        // Closure: confirmation and password needed; afterwards the session ends and sign-in says closed.
        Assert.Equal(200, (await Send(h, "POST", $"/api/customers/{cid}/cash/deposit", new { amount = 1000, requestId = "n1" })).Status);
        Assert.Equal(400, (await Send(h, "POST", $"/api/customers/{cid}/close", new { confirm = false, password = "noor long passphrase" })).Status);
        Assert.Equal(400, (await Send(h, "POST", $"/api/customers/{cid}/close", new { confirm = true, password = "wrong" })).Status);
        Assert.Equal(409, (await Send(h, "POST", $"/api/customers/{cid}/close", new { confirm = true, password = "noor long passphrase" })).Status);
        Assert.Equal(200, (await Send(h, "POST", $"/api/customers/{cid}/cash/withdraw", new { amount = 1000, requestId = "n2" })).Status);
        var (cs, closed) = await Send(h, "POST", $"/api/customers/{cid}/close", new { confirm = true, password = "noor long passphrase" });
        Assert.Equal(200, cs);
        Assert.False(closed.GetProperty("closedOn").ValueKind == JsonValueKind.Null);
        Assert.Equal(401, (await Send(h, "GET", $"/api/customers/{cid}")).Status);
        var (ls, err) = await Send(Client(), "POST", "/api/auth/login", new { username = "noor.a", password = "noor long passphrase" });
        Assert.Equal(423, ls);
        Assert.Contains("closed", err.GetProperty("error").GetString());
        var admin = await AdminClient();
        Assert.Equal(409, (await Send(admin, "POST", $"/api/admin/customers/{cid}/block", new { blocked = false })).Status);
        await MailWith($"Your account {cid} was closed");
    }
}

/// <summary>Minimal reader for the .eml files System.Net.Mail writes (subject + decoded body).</summary>
public static class Eml
{
    public static (string Subject, string Body) Read(string path)
    {
        var text = File.ReadAllText(path);
        int split = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
        var head = text[..split]; var body = text[(split + 4)..];
        var subject = Regex.Match(head, @"^Subject: (.*)$", RegexOptions.Multiline).Groups[1].Value.Trim();
        if (subject.StartsWith("=?")) subject = System.Net.Mail.Attachment.CreateAttachmentFromString("", subject).Name ?? subject;
        if (head.Contains("quoted-printable", StringComparison.OrdinalIgnoreCase))
            body = Regex.Replace(Regex.Replace(body, "=\r?\n", ""), "=([0-9A-F]{2})", m => ((char)Convert.ToInt32(m.Groups[1].Value, 16)).ToString());
        else if (head.Contains("base64", StringComparison.OrdinalIgnoreCase))
            body = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(body.Replace("\r\n", "")));
        return (subject, body);
    }
}

/// <summary>RFC 6238 TOTP (HMAC-SHA1, 6 digits, 30 s): what an authenticator app computes from the shared key.</summary>
public static class Totp
{
    public static string Code(string base32Key, DateTimeOffset at)
    {
        var key = Base32(base32Key.Replace(" ", "").ToUpperInvariant());
        long step = at.ToUnixTimeSeconds() / 30;
        var msg = BitConverter.GetBytes(step); if (BitConverter.IsLittleEndian) Array.Reverse(msg);
        var h = new System.Security.Cryptography.HMACSHA1(key).ComputeHash(msg);
        int o = h[^1] & 0x0f;
        int bin = ((h[o] & 0x7f) << 24) | (h[o + 1] << 16) | (h[o + 2] << 8) | h[o + 3];
        return (bin % 1_000_000).ToString("D6");
    }

    private static byte[] Base32(string s)
    {
        const string A = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var bytes = new List<byte>(); int buf = 0, bits = 0;
        foreach (var ch in s.TrimEnd('='))
        {
            buf = (buf << 5) | A.IndexOf(ch); bits += 5;
            if (bits >= 8) { bytes.Add((byte)(buf >> (bits - 8))); bits -= 8; }
        }
        return bytes.ToArray();
    }
}
