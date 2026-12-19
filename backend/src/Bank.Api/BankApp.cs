using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.HttpOverrides;
using System.Security.Claims;
using System.Text;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.FileProviders;
using Planner.Core;

namespace Bank.Api;

public sealed record BankAppOptions
{
    public string RepoRoot { get; init; } = Paths.RepoRoot(AppContext.BaseDirectory);
    public string? PriorsPath { get; init; }
    /// <summary>SQL Server connection string (default: ConnectionStrings:Bank, else the local docker-compose database "fdplanner").</summary>
    public string? ConnectionString { get; init; }
    /// <summary>How often the end-of-day job runs (default EndOfDay:IntervalMinutes, else 60 minutes). Zero disables the schedule.</summary>
    public TimeSpan? EndOfDayInterval { get; init; }
    /// <summary>When set, every write transaction fails just before COMMIT while this file exists (demo/test fault injection only).</summary>
    public string? FaultSentinel { get; init; }
    public string[] Urls { get; init; } = Array.Empty<string>();
    public bool Quiet { get; init; }
    /// <summary>"live" or "demo"; null reads Bank:Mode (default live).</summary>
    public string? Mode { get; init; }
    /// <summary>Overrides the clock (tests).</summary>
    public Func<DateTimeOffset>? Now { get; init; }
}

public static class BankApp
{
    public const string CustomerClaim = "customer_id";

    public static WebApplication Create(BankAppOptions o, string[]? args = null)
    {
        var builder = WebApplication.CreateBuilder(args ?? Array.Empty<string>());
        if (o.Quiet) builder.Logging.ClearProviders();
        if (o.Urls.Length > 0) builder.WebHost.UseUrls(o.Urls);
        builder.Services.ConfigureHttpJsonOptions(j =>
        {
            j.SerializerOptions.NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals;
            j.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
        });

        string root = o.RepoRoot;
        var cfg = builder.Configuration;
        string mode = (o.Mode ?? cfg["Bank:Mode"] ?? "live").ToLowerInvariant();
        if (mode is not ("live" or "demo")) throw new InvalidOperationException("Bank:Mode must be 'live' or 'demo'.");
        bool demo = mode == "demo";
        string dbName = cfg["Bank:Database"] ?? (demo ? "fdplanner_demo" : "fdplanner");
        // Runtime login: explicit connection string, else the least-privilege fdp_app login (scripts/db-setup.sh), else sa (local only).
        string connectionString = o.ConnectionString ?? cfg.GetConnectionString("Bank") ?? (demo ? null : DevSql.AppConnectionString(dbName)) ?? DevSql.ConnectionString(dbName); // the throw-away demo database is created on the fly
        bool requireHttps = cfg.GetValue("Bank:RequireHttps", !demo);
        bool registrationOpen = cfg.GetValue("Bank:Registration", !demo);
        int sessionIdleMinutes = Math.Clamp(cfg.GetValue("Bank:SessionIdleMinutes", demo ? 480 : 15), 2, 720);
        bool requireAdmin2fa = cfg.GetValue("Bank:RequireAdminTwoFactor", !demo);
        builder.Services.AddDbContext<BankDbContext>(db => db.UseSqlServer(connectionString));
        builder.Services.AddIdentity<AppUser, IdentityRole>(i =>
        {
            // Length over composition rules (NIST SP 800-63B); lockout and rate limiting stop guessing.
            i.Password.RequiredLength = 12;
            i.Password.RequireUppercase = false;
            i.Password.RequireNonAlphanumeric = false;
            i.Password.RequireDigit = false;
            i.Lockout.MaxFailedAccessAttempts = 5;
            i.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(5);
            i.User.RequireUniqueEmail = !demo;
        }).AddEntityFrameworkStores<BankDbContext>().AddDefaultTokenProviders();
        builder.Services.Configure<DataProtectionTokenProviderOptions>(t => t.TokenLifespan = TimeSpan.FromDays(1));
        // Password change/reset or 2FA change signs out other sessions within a minute.
        builder.Services.Configure<SecurityStampValidatorOptions>(v => v.ValidationInterval = TimeSpan.FromMinutes(1));
        builder.Services.AddSingleton<AuditLog>();
        builder.Services.AddSingleton(sp => new SmtpEmailSender(cfg, Path.Combine(root, "data", "mail"), sp.GetRequiredService<ILogger<SmtpEmailSender>>()));
        builder.Services.AddSingleton<IEmailSender<AppUser>>(sp => sp.GetRequiredService<SmtpEmailSender>());
        var alertInterval = TimeSpan.FromSeconds(cfg.GetValue("Notifications:IntervalSeconds", 15));
        if (alertInterval > TimeSpan.Zero)
            builder.Services.AddHostedService(sp => new NotificationSender(sp.GetRequiredService<BankService>(), sp.GetRequiredService<SmtpEmailSender>(), alertInterval, sp.GetRequiredService<ILogger<NotificationSender>>()));
        // Requests are small JSON bodies; refuse anything large before it is read.
        builder.WebHost.ConfigureKestrel(k => { k.Limits.MaxRequestBodySize = 64 * 1024; k.AddServerHeader = false; });
        // Behind a load balancer or reverse proxy: trust X-Forwarded-For/-Proto only from the listed proxy addresses.
        var proxies = (cfg["Bank:TrustedProxies"] ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        builder.Services.Configure<ForwardedHeadersOptions>(o =>
        {
            o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            // An entry is an address (10.0.0.5) or a network (10.0.0.0/8). Bank:ForwardLimit is the number of proxy hops (e.g. 2 for CDN + host).
            foreach (var p in proxies)
                if (p.Contains('/')) o.KnownNetworks.Add(Microsoft.AspNetCore.HttpOverrides.IPNetwork.Parse(p));
                else o.KnownProxies.Add(System.Net.IPAddress.Parse(p));
            o.ForwardLimit = cfg.GetValue("Bank:ForwardLimit", 1);
        });
        // Data-protection keys (cookies, reset tokens) persist across restarts.
        builder.Services.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(cfg["Bank:KeysDirectory"] ?? Path.Combine(root, "data", "keys"))).SetApplicationName("fd-planner");
        if (requireHttps) builder.Services.AddHsts(h => { h.MaxAge = TimeSpan.FromDays(180); });
        builder.Services.ConfigureApplicationCookie(c =>
        {
            c.Cookie.Name = "fdp.auth";
            c.Cookie.HttpOnly = true;
            c.Cookie.SameSite = SameSiteMode.Strict; // CSRF mitigation: the cookie is never sent on cross-site requests
            c.Cookie.SecurePolicy = requireHttps ? CookieSecurePolicy.Always : CookieSecurePolicy.SameAsRequest;
            // Banking-style idle timeout (live default 15 minutes, renewed by activity) and a 12-hour absolute limit.
            c.ExpireTimeSpan = TimeSpan.FromMinutes(sessionIdleMinutes);
            c.SlidingExpiration = true;
            c.Events.OnValidatePrincipal = async ctx =>
            {
                if (ctx.Properties.IssuedUtc is { } issued && DateTimeOffset.UtcNow - issued > TimeSpan.FromHours(12))
                {
                    ctx.RejectPrincipal();
                    await ctx.HttpContext.SignOutAsync(IdentityConstants.ApplicationScheme);
                    return;
                }
                await SecurityStampValidator.ValidatePrincipalAsync(ctx);
            };
            c.Events.OnRedirectToLogin = ctx => { ctx.Response.StatusCode = 401; return Task.CompletedTask; };
            c.Events.OnRedirectToAccessDenied = ctx => { ctx.Response.StatusCode = 403; return Task.CompletedTask; };
        });
        builder.Services.AddRateLimiter(r =>
        {
            r.RejectionStatusCode = 429;
            // Signed-in API use: 300 requests a minute per user (per IP when signed out), against scripted abuse of one account.
            r.AddPolicy("user", ctx => RateLimitPartition.GetFixedWindowLimiter(ctx.User.Identity?.Name ?? ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = 300, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
            r.AddPolicy("login", ctx => RateLimitPartition.GetFixedWindowLimiter(ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = 20, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
        });
        builder.Services.AddAuthorization(a =>
        {
            a.AddPolicy("customer", p => p.RequireRole(DemoAccounts.CustomerRole).RequireClaim(CustomerClaim));
            a.AddPolicy("admin", p => p.RequireRole(DemoAccounts.AdminRole));
        });

        string priorsPath = o.PriorsPath ?? builder.Configuration["PRIORS_PATH"] ?? Path.Combine(root, "model", "priors.json");
        string evalPath = Path.Combine(root, "eval", "results.json");
        if (!File.Exists(priorsPath))
            throw new FileNotFoundException($"Planner model not found at {priorsPath}. Run the evaluation first: dotnet run --project backend/src/Planner.Eval -c Release");
        var priors = PopulationPriors.Load(priorsPath);
        var sentinel = o.FaultSentinel ?? builder.Configuration["LEDGER_FAULT_SENTINEL"];
        var tax = cfg.GetSection("Tax").Get<TaxRules>() ?? new TaxRules();
        var bankOptions = new BankOptions { LiveClock = !demo, Tax = tax };
        // Created after Build(), so design-time tools (dotnet ef) never touch the database.
        builder.Services.AddSingleton(_ =>
        {
            Func<LedgerState> seed = demo ? DemoSeed.Create : () => LiveSeed(o.Now);
            var b = new BankService(connectionString, seed, o.Now, bankOptions); // migrates if needed, seeds a new database
            if (!string.IsNullOrEmpty(sentinel)) b.FailBeforeCommit = _ => File.Exists(sentinel);
            return b;
        });
        var interval = o.EndOfDayInterval ?? TimeSpan.FromMinutes(builder.Configuration.GetValue("EndOfDay:IntervalMinutes", 60.0));
        if (interval > TimeSpan.Zero) builder.Services.AddHostedService(sp => new EndOfDayJob(sp.GetRequiredService<BankService>(), interval, sp.GetRequiredService<ILogger<EndOfDayJob>>()));

        var app = builder.Build();
        var bank = app.Services.GetRequiredService<BankService>();
        using (var scope = app.Services.CreateScope())
        {
            var um = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
            var rm = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
            if (demo) DemoAccounts.EnsureCreatedAsync(um, rm).GetAwaiter().GetResult();
            else Accounts.EnsureAdminAsync(um, rm, cfg, app.Logger).GetAwaiter().GetResult();
        }
        string sqlVersion;
        using (var db = bank.NewDb())
            sqlVersion = db.Database.SqlQueryRaw<string>("SELECT CAST(SERVERPROPERTY('ProductVersion') AS nvarchar(40)) + ' ' + CAST(SERVERPROPERTY('Edition') AS nvarchar(80)) AS Value").Single();
        if (proxies.Length > 0) app.UseForwardedHeaders();
        // Security headers on every response. no-referrer keeps reset/confirmation tokens in links out of Referer headers.
        app.Use(async (ctx, next) =>
        {
            var h = ctx.Response.Headers;
            h["X-Content-Type-Options"] = "nosniff";
            h["X-Frame-Options"] = "DENY";
            h["Referrer-Policy"] = "no-referrer";
            h["Permissions-Policy"] = "camera=(), microphone=(), geolocation=(), payment=()";
            h["Cross-Origin-Opener-Policy"] = "same-origin";
            h["Content-Security-Policy"] = "default-src 'self'; img-src 'self' data:; style-src 'self' 'unsafe-inline'; font-src 'self'; connect-src 'self'; "
                                           + "object-src 'none'; base-uri 'none'; form-action 'self'; frame-ancestors 'none'";
            if (ctx.Request.Path.StartsWithSegments("/api")) h["Cache-Control"] = "no-store";
            await next();
        });
        app.Use(async (ctx, next) =>
        {
            try { await next(); }
            catch (BankException e) { ctx.Response.StatusCode = e.Status; await ctx.Response.WriteAsJsonAsync(new { error = e.Message }); }
        });
        if (requireHttps)
        {
            if (!app.Environment.IsDevelopment()) app.UseHsts();
            // Load-balancer probes may use plain http; health endpoints return no customer data.
            app.UseWhen(ctx => !ctx.Request.Path.StartsWithSegments("/api/health"), b => b.UseHttpsRedirection());
        }
        app.UseRateLimiter();
        app.UseAuthentication();
        app.UseAuthorization();

        var dist = Path.Combine(root, "frontend", "dist");
        if (Directory.Exists(dist))
        {
            var fp = new PhysicalFileProvider(dist);
            app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = fp });
            app.UseStaticFiles(new StaticFileOptions { FileProvider = fp });
        }

        var api = app.MapGroup("/api");
        string dbUser = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(connectionString).UserID;
        api.MapGet("/health", () => new { ok = true, mode, storage = $"SQL Server {sqlVersion} via EF Core 8, database {bank.Database}" });
        // Readiness: 200 only when the bank can serve customers correctly; 503 with the reasons otherwise.
        api.MapGet("/health/ready", () =>
        {
            var (ready, problems) = bank.Readiness(expectDailyJob: interval > TimeSpan.Zero);
            return Results.Json(new { ready, problems }, statusCode: ready ? 200 : 503);
        });
        // Public: what the sign-in page should offer.
        api.MapGet("/mode", () => new { mode, registration = registrationOpen, demoAccounts = demo, clock = demo ? "simulated" : "calendar (Asia/Kolkata)", sessionIdleMinutes });
        Accounts.Map(api, bank, registrationOpen);

        // ---------------------------------------------------------------- sign-in (ASP.NET Core Identity on SQL Server)
        // Sign-in, registration, password and 2FA endpoints: Accounts.cs

        // ---------------------------------------------------------------- any signed-in user
        var signedIn = api.MapGroup("").RequireAuthorization();
        signedIn.MapGet("/clock", () => new { date = bank.Clock });
        signedIn.MapGet("/offers", () => bank.Rates);
        signedIn.MapGet("/evaluation", () => File.Exists(evalPath)
            ? Results.Text(File.ReadAllText(evalPath), "application/json")
            : Results.NotFound(new { error = "No evaluation results yet. Run the evaluation first." }));

        // ---------------------------------------------------------------- customer: own resources only
        var mine = api.MapGroup("/customers/{id}").RequireAuthorization("customer").AddEndpointFilter(async (ctx, next) =>
        {
            var id = ctx.HttpContext.GetRouteValue("id") as string;
            var own = ctx.HttpContext.User.FindFirstValue(CustomerClaim);
            if (string.IsNullOrEmpty(id) || !string.Equals(id, own, StringComparison.Ordinal))
                return Results.Json(new { error = "You can only access your own accounts." }, statusCode: 403);
            return await next(ctx);
        }).AddEndpointFilter(AuditLog.Filter).RequireRateLimiting("user");

        mine.MapGet("", (string id) =>
        {
            var c = bank.Get(id);
            var m = CustomerModel.Build(bank.PlannerHistory(c), bank.Clock, priors);
            return new
            {
                c.Id, c.Name, c.Profile, c.DemoNote, balance = c.SavingsBalance, clock = bank.Clock,
                historyDays = m.HistoryDays, interestAccruedThisPeriod = bank.UncreditedInterest(id), savingsRate = bank.Rates.SavingsRate, monthlyOutflow = Math.Round(m.MonthlyOutflow), suggestedBuffer = SuggestedBuffer(m),
                deposits = c.Deposits.OrderByDescending(d => d.StartDate),
                recent = c.Transactions.OrderByDescending(t => t.Date).Take(25),
            };
        });
        mine.MapGet("/statement", (string id, DateOnly? from, DateOnly? to) =>
        {
            var c = bank.Get(id);
            var f = from ?? bank.Clock.AddDays(-90); var t = to ?? bank.Clock;
            return new { c.Id, from = f, to = t, transactions = c.Transactions.Where(x => x.Date >= f && x.Date <= t).OrderBy(x => x.Date) };
        });
        // Statement download: CSV with a running balance, in posting order.
        mine.MapGet("/statement.csv", (string id, DateOnly? from, DateOnly? to) =>
        {
            var c = bank.Get(id);
            var f = from ?? bank.Clock.AddDays(-90); var t = to ?? bank.Clock;
            if (f > t) throw new BankException("'from' must be on or before 'to'.");
            return Results.File(Encoding.UTF8.GetBytes(Statement.Csv(c, f, t)), "text/csv; charset=utf-8", $"statement-{c.Id}-{f:yyyyMMdd}-{t:yyyyMMdd}.csv");
        });
        mine.MapGet("/deposits", (string id) => bank.Get(id).Deposits.OrderByDescending(d => d.StartDate));
        // KYC details used for TDS, and the customer's TDS position for a financial year.
        mine.MapGet("/profile", (string id) => bank.Profile(id));
        mine.MapPut("/profile", (string id, ProfileRequest r) => bank.UpdateProfile(id, r.Pan, r.DateOfBirth, r.Declaration15GH));
        mine.MapGet("/certificate", (string id, int? fy) =>
            Results.Content(CertificateHtml.Render(bank.Certificate(id, fy), Accounts.Issuer), "text/html; charset=utf-8"));
        mine.MapPut("/nominee", (string id, NomineeRequest r) => bank.SetNominee(id, r.Name, r.Relation, r.DateOfBirth, r.Guardian));
        mine.MapPut("/deposits/{fdId}/instruction", (string id, string fdId, InstructionRequest r) => bank.SetMaturityInstruction(id, fdId, r.Instruction));
        mine.MapGet("/tax", (string id, int? fy) => bank.TaxSummary(id, fy));

        mine.MapPost("/plan", (string id, PlanApiRequest r) =>
        {
            var c = bank.Get(id);
            if (r.MaxLockMonths is < 1 or > 60) throw new BankException("maxLockMonths must be between 1 and 60.");
            if (r.RiskTolerance is < 0.005 or > 0.25) throw new BankException("riskTolerance must be between 0.5% and 25%.");
            var clock = bank.Clock;
            var expenses = (r.ExtraExpenses ?? new()).Select(e =>
            {
                if (e.Amount <= 0) throw new BankException("Expense amounts must be positive.");
                if (e.Date < clock) throw new BankException($"Expense date {e.Date} is in the past.");
                return new PlannedExpense(e.Date, (double)e.Amount, string.IsNullOrWhiteSpace(e.Label) ? "Planned expense" : e.Label.Trim());
            }).ToList();
            var hist = bank.PlannerHistory(c);
            var m = CustomerModel.Build(hist, clock, priors);
            double buffer = r.MinBuffer is { } b ? (double)b : SuggestedBuffer(m);
            if (buffer < 0) throw new BankException("minBuffer cannot be negative.");
            var req = new PlanRequest(clock, (double)c.SavingsBalance, hist, r.MaxLockMonths, buffer, expenses, r.RiskTolerance, bank.Offers)
            { ScheduledInflows = bank.ActiveDepositInflows(c) };
            var plan = SavingsPlanner.Plan(req, priors, PlannerOptions.Default, m);
            return new
            {
                advisory = true,
                notice = "This is advice only. Probabilities are simulation estimates, not guarantees. Nothing is booked until you request a quote and explicitly confirm it.",
                rateCardVersion = bank.Rates.Version,
                ignoredExpenses = expenses.Where(e => !plan.DeclaredExpenses.Contains(e)).Select(e => e.Label),
                plan,
            };
        });
        mine.MapPost("/deposits/quote", (string id, QuoteRequest r) => bank.CreateQuote(id, r.ProductCode, r.Amount, r.MinBuffer, r.PlanRateCardVersion));
        // Book a whole recommended plan: every leg priced together and confirmed all-or-nothing.
        mine.MapPost("/deposits/quote-plan", (string id, PlanQuoteRequest r) =>
            bank.CreateQuote(id, (r.Legs ?? new()).Select(l => new LegRequest(l.ProductCode, l.Amount)).ToList(), r.MinBuffer, r.PlanRateCardVersion));
        mine.MapPost("/deposits/confirm", (string id, ConfirmRequest r) => bank.Confirm(id, r.QuoteId, r.Confirm));
        // Premature withdrawal: preview the penalised payout, then confirm echoing that payout.
        mine.MapGet("/deposits/{fdId}/break", (string id, string fdId) => bank.PreviewBreak(id, fdId));
        mine.MapPost("/deposits/{fdId}/break", (string id, string fdId, BreakRequest r) => bank.BreakDeposit(id, fdId, r.Confirm, r.ExpectedPayout));
        // Savings cash movements (balance-checked, logged in the ledger).
        mine.MapPost("/cash/deposit", (string id, CashRequest r) => bank.DepositCash(id, r.Amount, r.Description, r.RequestId));
        mine.MapPost("/cash/withdraw", (string id, CashRequest r) => bank.WithdrawCash(id, r.Amount, r.Description, r.RequestId));

        // ---------------------------------------------------------------- admin
        var admin = api.MapGroup("/admin").RequireAuthorization("admin").AddEndpointFilter(AuditLog.Filter).RequireRateLimiting("user");
        // Live: staff accounts must use two-step sign-in before they can reach any admin data or action.
        if (requireAdmin2fa)
            admin.AddEndpointFilter(async (ctx, next) =>
            {
                var users = ctx.HttpContext.RequestServices.GetRequiredService<UserManager<AppUser>>();
                if (await users.GetUserAsync(ctx.HttpContext.User) is not { TwoFactorEnabled: true })
                    return Results.Json(new { error = "Bank staff must use two-step sign-in. Open the Security tab, set it up, then come back.", code = "admin_2fa_required" }, statusCode: 403);
                return await next(ctx);
            });
        admin.MapGet("/audit", (AuditLog audit, string? actor, int? take) => audit.Recent(string.IsNullOrWhiteSpace(actor) ? null : actor.Trim(), take ?? 100));
        admin.MapGet("/rates", () => new { current = bank.Rates, history = bank.RateHistory() });
        admin.MapPost("/rates", (ClaimsPrincipal u, PublishRatesRequest r) =>
            bank.PublishRates((r.Changes ?? new()).Select(c => new RateChange(c.ProductCode, c.AnnualRate)).ToList(), r.SavingsRate, u.Identity!.Name!));
        admin.MapPost("/clock/advance", (AdvanceRequest r) => { var run = bank.AdvanceClockDetailed(r.Days); return new { date = run.BusinessDate, payouts = run.Payouts, run }; });
        admin.MapPost("/settle", () => { var run = bank.RunEndOfDay("manual"); return new { date = run.BusinessDate, payouts = run.Payouts, run }; });
        admin.MapPost("/jobs/end-of-day", () => bank.RunEndOfDay("manual"));
        admin.MapGet("/jobs", () => bank.RecentJobRuns());
        admin.MapGet("/customers", () => bank.CustomerSummary());
        Accounts.MapAdmin(admin, bank);
        admin.MapGet("/deposits", (string? status) =>
        {
            DepositStatus? st = null;
            if (status != null) st = Enum.TryParse<DepositStatus>(status, true, out var v) ? v : throw new BankException("status must be Active, Matured or Closed.");
            return bank.DepositValuations(st?.ToString());
        });
        admin.MapGet("/report", () => bank.Report());
        admin.MapGet("/tds", (int? fy) => new { financialYear = fy ?? BankService.FinancialYearOf(bank.Clock), records = bank.TdsRegister(fy) });
        admin.MapPost("/demo/reset", () => { bank.Reset(DemoSeed.Create()); return new { date = bank.Clock }; });

        app.MapFallback(async ctx =>
        {
            var index = Path.Combine(dist, "index.html");
            if (!ctx.Request.Path.StartsWithSegments("/api") && File.Exists(index)) { ctx.Response.ContentType = "text/html"; await ctx.Response.SendFileAsync(index); }
            else ctx.Response.StatusCode = 404;
        });
        app.Logger.LogInformation("Mode {Mode}: ledger database {Db} ({Source}) on SQL Server {Version} as login {User}", mode, bank.Database, bank.InitSource, sqlVersion, dbUser);
        if (!demo && string.Equals(dbUser, "sa", StringComparison.OrdinalIgnoreCase))
            app.Logger.LogWarning("Connected as sa. Run scripts/db-setup.sh to create the least-privilege fdp_app login.");
        return app;
    }

    /// <summary>A new live bank: the default rate card from today's date and no customers (they register).</summary>
    public static LedgerState LiveSeed(Func<DateTimeOffset>? now)
    {
        var india = TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata");
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime((now ?? (() => DateTimeOffset.UtcNow))(), india).DateTime);
        return new LedgerState { Clock = today, RateCard = RateCard.FromOfferBook(OfferBook.Default, 1, today, "system") };
    }


    public static double SuggestedBuffer(CustomerModel m) => Math.Max(10_000, Math.Round(0.5 * m.MonthlyOutflow / 1000) * 1000);
}

public sealed record CashRequest(decimal Amount, string? Description = null, string? RequestId = null);
public sealed record BreakRequest(bool Confirm, decimal ExpectedPayout);
public sealed record AdvanceRequest(int Days);
public sealed record ExpenseDto(DateOnly Date, decimal Amount, string? Label);
public sealed record PlanApiRequest(int MaxLockMonths = 12, decimal? MinBuffer = null, double RiskTolerance = 0.05, List<ExpenseDto>? ExtraExpenses = null);
public sealed record QuoteRequest(string ProductCode, decimal Amount, decimal? MinBuffer = null, int? PlanRateCardVersion = null);
public sealed record PlanLegDto(string ProductCode, decimal Amount);
public sealed record PlanQuoteRequest(List<PlanLegDto>? Legs, decimal? MinBuffer = null, int? PlanRateCardVersion = null);
public sealed record ConfirmRequest(string QuoteId, bool Confirm);
public sealed record RateChangeDto(string ProductCode, decimal AnnualRate);
public sealed record PublishRatesRequest(List<RateChangeDto>? Changes, decimal? SavingsRate);

public static class Paths
{
    /// <summary>Walks up from a start folder to the folder that holds backend/ and README.md.</summary>
    public static string RepoRoot(string start)
    {
        for (var d = new DirectoryInfo(start); d != null; d = d.Parent)
            if (Directory.Exists(Path.Combine(d.FullName, "backend")) && File.Exists(Path.Combine(d.FullName, "README.md"))) return d.FullName;
        return Directory.GetCurrentDirectory();
    }
}
