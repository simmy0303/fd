using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bank.Api;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Planner.Tests;

/// <summary>The real ASP.NET Core host on a random port, real Identity sign-in, real SQL Server database.</summary>
public sealed class HttpTests : IAsyncLifetime
{
    private readonly TestDb _db = new();
    private WebApplication _app = null!;
    private string _base = "";

    public async Task InitializeAsync()
    {
        _app = BankApp.Create(new BankAppOptions
        {
            RepoRoot = PlannerTests.Root, ConnectionString = _db.ConnectionString, Urls = new[] { "http://127.0.0.1:0" }, Quiet = true,
            EndOfDayInterval = TimeSpan.Zero, Mode = "demo",
        });
        await _app.StartAsync();
        _base = _app.Urls.First();
    }

    public async Task DisposeAsync() { await _app.StopAsync(); await _app.DisposeAsync(); _db.Dispose(); }

    private HttpClient Client() => new(new HttpClientHandler { CookieContainer = new CookieContainer(), UseCookies = true }) { BaseAddress = new Uri(_base) };

    private static async Task<HttpResponseMessage> Send(HttpClient h, string method, string path, object? body = null)
    {
        var req = new HttpRequestMessage(new HttpMethod(method), path);
        if (body != null) req.Content = JsonContent.Create(body);
        return await h.SendAsync(req);
    }

    private static async Task Is(HttpClient h, string method, string path, int want, object? body = null)
    {
        var r = await Send(h, method, path, body);
        Assert.True((int)r.StatusCode == want, $"{method} {path}: got {(int)r.StatusCode}, want {want}: {await r.Content.ReadAsStringAsync()}");
    }

    private static async Task<JsonElement> Json(HttpClient h, string method, string path, object? body = null)
    {
        var r = await Send(h, method, path, body);
        var text = await r.Content.ReadAsStringAsync();
        Assert.True(r.IsSuccessStatusCode, $"{method} {path}: {(int)r.StatusCode} {text}");
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    private async Task<HttpClient> SignIn(string user)
    {
        var h = Client();
        await Is(h, "POST", "/api/auth/login", 200, new { username = user, password = $"{user}-demo-2026" });
        return h;
    }

    [Fact(DisplayName = "HTTP: health reports SQL Server; Identity users and roles live in the database")]
    public async Task Health()
    {
        var j = await Json(Client(), "GET", "/api/health");
        Assert.StartsWith("SQL Server 16.", j.GetProperty("storage").GetString());
        var bank = _app.Services.GetRequiredService<BankService>();
        using var db = bank.NewDb();
        Assert.Equal(4, db.Users.Count());
        Assert.All(db.Users.ToList(), u => Assert.StartsWith("AQAAAA", u.PasswordHash)); // Identity v3 PBKDF2 hash, never the password
        Assert.Equal(2, db.Roles.Count());
    }

    [Fact(DisplayName = "HTTP: signed-out denied, customers isolated, admin endpoints admin-only")]
    public async Task AccessControl()
    {
        const int U = 401, F = 403, OK = 200;
        var anon = Client();
        await Is(anon, "GET", "/api/customers/asha", U);
        await Is(anon, "POST", "/api/customers/asha/plan", U, new { maxLockMonths = 12 });
        await Is(anon, "POST", "/api/customers/asha/cash/withdraw", U, new { amount = 10 });
        await Is(anon, "POST", "/api/admin/clock/advance", U, new { days = 1 });
        await Is(anon, "GET", "/api/admin/report", U);
        await Is(anon, "GET", "/api/evaluation", U);
        await Is(anon, "POST", "/api/auth/login", U, new { username = "asha", password = "wrong" });
        await Is(anon, "POST", "/api/auth/login", U, new { username = "nobody", password = "x" });

        var asha = await SignIn("asha");
        await Is(asha, "GET", "/api/customers/asha", OK);
        await Is(asha, "GET", "/api/customers/asha/statement", OK);
        foreach (var (m, p, b) in new (string, string, object?)[]
        {
            ("GET", "/api/customers/ravi", null), ("GET", "/api/customers/ravi/statement", null), ("GET", "/api/customers/ravi/deposits", null),
            ("POST", "/api/customers/ravi/plan", new { maxLockMonths = 12 }),
            ("POST", "/api/customers/ravi/deposits/quote", new { productCode = "FD-6M", amount = 10000 }),
            ("POST", "/api/customers/ravi/deposits/quote-plan", new { legs = new[] { new { productCode = "FD-6M", amount = 10000 } } }),
            ("POST", "/api/customers/ravi/deposits/confirm", new { quoteId = "Q-X", confirm = true }),
            ("POST", "/api/customers/ravi/cash/deposit", new { amount = 10 }), ("POST", "/api/customers/ravi/cash/withdraw", new { amount = 10 }),
            ("GET", "/api/customers/ravi/deposits/FD00001/break", null), ("POST", "/api/customers/ravi/deposits/FD00001/break", new { confirm = true, expectedPayout = 1 }),
        }) await Is(asha, m, p, F, b);
        foreach (var (m, p, b) in new (string, string, object?)[]
        {
            ("GET", "/api/admin/rates", null), ("POST", "/api/admin/rates", new { changes = new[] { new { productCode = "FD-6M", annualRate = 0.08 } } }),
            ("POST", "/api/admin/clock/advance", new { days = 1 }), ("POST", "/api/admin/demo/reset", null), ("POST", "/api/admin/settle", null),
            ("GET", "/api/admin/customers", null), ("GET", "/api/admin/deposits", null), ("GET", "/api/admin/report", null),
            ("GET", "/api/admin/jobs", null), ("POST", "/api/admin/jobs/end-of-day", null),
        }) await Is(asha, m, p, F, b);

        var admin = await SignIn("admin");
        await Is(admin, "GET", "/api/customers/asha", F);
        await Is(admin, "POST", "/api/admin/rates", OK, new { changes = new[] { new { productCode = "FD-6M", annualRate = 0.066 } } });
        await Is(admin, "POST", "/api/admin/clock/advance", OK, new { days = 1 });

        await Is(asha, "POST", "/api/auth/logout", OK);
        await Is(asha, "GET", "/api/customers/asha", U);
    }

    [Fact(DisplayName = "HTTP: five wrong passwords lock the account (Identity lockout), even for the right password")]
    public async Task Lockout()
    {
        var h = Client();
        for (int i = 0; i < 4; i++) await Is(h, "POST", "/api/auth/login", 401, new { username = "ravi", password = "wrong-password" });
        await Is(h, "POST", "/api/auth/login", 423, new { username = "ravi", password = "wrong-password" });
        await Is(h, "POST", "/api/auth/login", 423, new { username = "ravi", password = "ravi-demo-2026" });
        await Is(Client(), "POST", "/api/auth/login", 200, new { username = "meera", password = "meera-demo-2026" });
    }

    [Fact(DisplayName = "HTTP end to end: cash in/out, book an FD, break it early, run end-of-day, admin reports")]
    public async Task EndToEnd()
    {
        var asha = await SignIn("asha");
        var admin = await SignIn("admin");
        Assert.Equal(805_000m, (await Json(asha, "POST", "/api/customers/asha/cash/deposit", new { amount = 25_000, description = "Bonus" })).GetProperty("balanceAfter").GetDecimal());
        Assert.Equal(800_000m, (await Json(asha, "POST", "/api/customers/asha/cash/withdraw", new { amount = 5_000 })).GetProperty("balanceAfter").GetDecimal());
        await Is(asha, "POST", "/api/customers/asha/cash/withdraw", 409, new { amount = 900_000 });

        var quote = await Json(asha, "POST", "/api/customers/asha/deposits/quote", new { productCode = "FD-12M", amount = 100_000 });
        var booking = await Json(asha, "POST", "/api/customers/asha/deposits/confirm", new { quoteId = quote.GetProperty("quoteId").GetString(), confirm = true });
        var fd = booking.GetProperty("deposits")[0].GetProperty("id").GetString();

        var run = await Json(admin, "POST", "/api/admin/clock/advance", new { days = 40 });
        Assert.Equal(3, run.GetProperty("run").GetProperty("interestCredits").GetInt32());

        var preview = await Json(asha, "GET", $"/api/customers/asha/deposits/{fd}/break");
        var payout = preview.GetProperty("payout").GetDecimal();
        Assert.Equal(100_646.58m, payout); // 100000 × (6.90% − 1.00%) × 40/365
        await Is(asha, "POST", $"/api/customers/asha/deposits/{fd}/break", 409, new { confirm = true, expectedPayout = payout - 1 });
        var broken = await Json(asha, "POST", $"/api/customers/asha/deposits/{fd}/break", new { confirm = true, expectedPayout = payout });
        Assert.Equal("Closed", broken.GetProperty("deposit").GetProperty("status").GetString());

        var me = await Json(asha, "GET", "/api/customers/asha");
        Assert.Equal(broken.GetProperty("balanceAfter").GetDecimal(), me.GetProperty("balance").GetDecimal());
        Assert.True(me.GetProperty("interestAccruedThisPeriod").GetDecimal() > 0);

        var report = await Json(admin, "GET", "/api/admin/report");
        var totals = report.GetProperty("totals");
        Assert.Equal(3, totals.GetProperty("customers").GetInt32());
        Assert.Equal(0, totals.GetProperty("activeFdCount").GetInt32());
        Assert.Equal(totals.GetProperty("savingsBalance").GetDecimal(), totals.GetProperty("totalDeposits").GetDecimal());
        Assert.Equal(3, (await Json(admin, "GET", "/api/admin/customers")).GetArrayLength());
        Assert.Equal("Closed", (await Json(admin, "GET", "/api/admin/deposits?status=closed"))[0].GetProperty("status").GetString());
        await Is(admin, "GET", "/api/admin/deposits?status=bogus", 400);
        var eod = await Json(admin, "POST", "/api/admin/jobs/end-of-day");
        Assert.Equal(0, eod.GetProperty("accrualRows").GetInt32());
        Assert.Equal(2, (await Json(admin, "GET", "/api/admin/jobs")).GetArrayLength());
    }
}
