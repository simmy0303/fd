using Bank.Api;
using Planner.Core;
using Planner.Core.Synthetic;
using Xunit;

namespace Planner.Tests;

/// <summary>Planner and interest-maths tests (no database).</summary>
public sealed class PlannerTests
{
    internal static readonly string Root = Paths.RepoRoot(AppContext.BaseDirectory);
    internal static readonly string PriorsPath = Path.Combine(Root, "model", "priors.json");
    internal static readonly PopulationPriors Priors = File.Exists(PriorsPath) ? PopulationPriors.Load(PriorsPath) : new PopulationPriors();
    private static readonly OfferBook Offers = OfferBook.Default;
    private static readonly DateOnly AsOf = new(2026, 1, 5);
    private static readonly PlannerOptions Fast = new() { Scenarios = 300 };

    private static SyntheticCustomer Cust(Persona p, int seed, double income, double spend, int months = 24) =>
        SyntheticGenerator.Generate("t", p, Regime.Base, seed, AsOf.AddMonths(-months), AsOf.AddMonths(30), incomeOverride: income, spendMultOverride: spend);
    private static PlanRequest Req(SyntheticCustomer c, double balance, int lockM = 12, double buffer = 40_000, params PlannedExpense[] exp) =>
        new(AsOf, balance, c.Txns, lockM, buffer, exp, 0.05, Offers);

    [Fact(DisplayName = "FD interest: simple for 3 months, quarterly compounding from 6 months")]
    public void InterestMaths()
    {
        Assert.Equal(100_000 * 0.0575 * 90 / 365, FdMath.Interest(100_000, 0.0575, 3, new DateOnly(2026, 1, 5)), 2);
        Assert.Equal(100_000 * (Math.Pow(1 + 0.069 / 4, 4) - 1), FdMath.Interest(100_000, 0.069, 12, AsOf), 2);
        Assert.Equal(0, FdMath.PrematureInterest(100_000, 0.069, 0.01, 0));
    }

    [Fact(DisplayName = "Recurring detector finds salary; projection does not double-count early salary")]
    public void RecurringSalary()
    {
        var c = Cust(Persona.Salaried, 11, 100_000, 1.0);
        var streams = RecurringDetector.Detect(c.Txns, AsOf);
        Assert.Contains(streams, s => s.IsIncome && s.Description.StartsWith("SALARY"));
        var sal = streams.First(s => s.IsIncome && s.Description.StartsWith("SALARY"));
        var proj = RecurringDetector.Project(sal, AsOf, AsOf.AddDays(90)).ToList();
        var actual = c.Txns.Count(t => t.Date >= AsOf && t.Date < AsOf.AddDays(90) && RecurringDetector.Matches(sal, t));
        Assert.Equal(actual, proj.Count);
        Assert.All(proj, p => Assert.False(p.Date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday));
    }

    [Fact(DisplayName = "No look-ahead: future transactions do not change the model or the plan")]
    public void NoLookAhead()
    {
        var c = Cust(Persona.Salaried, 12, 100_000, 1.0);
        var past = c.Txns.Where(t => t.Date < AsOf).ToList();
        var a = SavingsPlanner.Plan(Req(c, 600_000) with { History = past }, Priors, Fast);
        var b = SavingsPlanner.Plan(Req(c, 600_000), Priors, Fast);
        Assert.Equal(a.Preferred.LockedAmount, b.Preferred.LockedAmount);
        Assert.Equal(a.Preferred.ShortfallProbability, b.Preferred.ShortfallProbability);
    }

    [Fact(DisplayName = "Plan respects risk limit, offer limits, lock-up and balance")]
    public void PlanLimits()
    {
        var c = Cust(Persona.Salaried, 13, 120_000, 0.9);
        foreach (var lockM in new[] { 3, 6, 12, 24 })
        {
            var r = SavingsPlanner.Plan(Req(c, 900_000, lockM), Priors, Fast);
            Assert.True(r.Preferred.ShortfallProbability <= r.AllowedShortfallProbability + 1e-9, $"risk within limit ({lockM}m)");
            Assert.True(r.Preferred.LockedAmount <= 900_000);
            Assert.True(r.Preferred.Deposits.Count <= Offers.MaxDepositsPerPlan);
            foreach (var d in r.Preferred.Deposits)
            {
                Assert.True(d.TenorMonths <= lockM);
                var p = Offers.Products.First(x => x.Code == d.ProductCode);
                Assert.InRange(d.Amount, p.MinAmount, p.MaxAmount);
            }
        }
    }

    [Fact(DisplayName = "Thin cushion with volatile income → keep everything liquid, with a named reason")]
    public void ThinCushion()
    {
        var r = SavingsPlanner.Plan(Req(Cust(Persona.Gig, 9202, 60_000, 1.25), 85_000, 12, 16_000), Priors, Fast);
        Assert.Empty(r.Preferred.Deposits);
        Assert.Contains(r.Binding.Code, new[] { "risk-limit", "gain-too-small" });
    }

    [Fact(DisplayName = "Lock-up shorter than any product → liquid with lockup-too-short")]
    public void LockupTooShort()
    {
        var r = SavingsPlanner.Plan(Req(Cust(Persona.Salaried, 14, 100_000, 1.0), 800_000, 2), Priors, Fast);
        Assert.Empty(r.Preferred.Deposits);
        Assert.Equal("lockup-too-short", r.Binding.Code);
    }

    [Fact(DisplayName = "Sparse history → transparent fallback rule, at most 6 months")]
    public void SparseHistory()
    {
        var c = Cust(Persona.Young, 15, 70_000, 0.9);
        var recent = c.Txns.Where(t => t.Date >= AsOf.AddDays(-45)).ToList();
        var r = SavingsPlanner.Plan(Req(c, 650_000) with { History = recent }, Priors, Fast);
        Assert.Equal("fallback-rule", r.Method);
        Assert.Equal("sparse-history", r.Binding.Code);
        Assert.All(r.Preferred.Deposits, d => Assert.True(d.TenorMonths <= 6));
    }

    [Fact(DisplayName = "Challenges: a higher buffer or an added expense never increases the locked amount")]
    public void Challenges()
    {
        var c = Cust(Persona.Salaried, 9101, 120_000, 0.85);
        var b0 = SavingsPlanner.Plan(Req(c, 780_000, 24, 46_000), Priors, Fast);
        var b1 = SavingsPlanner.Plan(Req(c, 780_000, 24, 150_000), Priors, Fast);
        var b2 = SavingsPlanner.Plan(Req(c, 780_000, 24, 46_000, new PlannedExpense(AsOf.AddDays(200), 300_000, "Fees")), Priors, Fast);
        Assert.True(b1.Preferred.LockedAmount <= b0.Preferred.LockedAmount);
        Assert.True(b2.Preferred.LockedAmount <= b0.Preferred.LockedAmount);
        Assert.Contains(b2.Drivers, d => d.Code == "declared-expense");
    }

    [Fact(DisplayName = "Deterministic: same request, same advice")]
    public void Deterministic()
    {
        var c = Cust(Persona.Family, 16, 130_000, 1.0);
        var a = SavingsPlanner.Plan(Req(c, 700_000), Priors, Fast);
        var b = SavingsPlanner.Plan(Req(c, 700_000), Priors, Fast);
        Assert.Equal(a.Preferred.Summary, b.Preferred.Summary);
        Assert.Equal(a.Binding.Detail, b.Binding.Detail);
    }
}
