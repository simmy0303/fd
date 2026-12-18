using Planner.Core;
using Planner.Core.Synthetic;

namespace Planner.Eval;

public sealed record EvalConfig(bool Quick)
{
    public DateOnly DataStart { get; } = new(2021, 1, 1);
    public DateOnly DataEnd { get; } = new(2026, 4, 1);          // exclusive
    public DateOnly FitCutoff { get; } = new(2023, 1, 1);        // priors use data strictly before this
    public DateOnly TestStart { get; } = new(2024, 1, 1);        // first test decision/forecast date
    public int CalHorizon { get; } = 90;
    public int BasePerPersona => Quick ? 12 : 40;
    public int ShiftedPerPersona => Quick ? 6 : 20;
    public int ForecastPaths => Quick ? 150 : 300;
    public int ForecastDateStride => Quick ? 6 : 2;
    public int DecisionPaths => Quick ? 200 : 500;
    public double DecisionSampleRate => 1.0;
    public double DeclaredProbability => 0.35;
    public int SparseHistoryDays => 60;
}

public static class Seeds
{
    /// <summary>Stable across processes (string.GetHashCode is randomised per process).</summary>
    public static int Of(string id, DateOnly d, int salt)
    {
        unchecked
        {
            uint h = 2166136261;
            foreach (char ch in $"{id}|{d:yyyy-MM-dd}|{salt}") { h ^= ch; h *= 16777619; }
            return (int)(h & 0x7FFFFFFF);
        }
    }
}

public static class Truth
{
    public static double NetFlow(SyntheticCustomer c, DateOnly d, int h)
    {
        var end = d.AddDays(h);
        return c.Txns.Where(t => t.Date >= d && t.Date < end).Sum(t => t.Amount);
    }

    /// <summary>Simple historical baseline: net flow of every h-day window in the last 365 days (7-day step).</summary>
    public static double[] HistoricalWindows(SyntheticCustomer c, DateOnly d, int h)
    {
        var list = new List<double>();
        var lo = d.AddDays(-365);
        var daily = c.Txns.Where(t => t.Date >= lo && t.Date < d).GroupBy(t => t.Date).ToDictionary(g => g.Key, g => g.Sum(t => t.Amount));
        for (var e = d; e.AddDays(-h) >= lo; e = e.AddDays(-7))
        {
            double s = 0;
            for (var x = e.AddDays(-h); x < e; x = x.AddDays(1)) if (daily.TryGetValue(x, out var v)) s += v;
            list.Add(s);
        }
        return list.ToArray();
    }
}

public sealed record ForecastObs(string Set, string Persona, string Method, int Horizon, double Actual, double Point,
                                 double Q05, double Q10, double Q90, double Q95, double Scale);

public sealed record ForecastRow(string Set, string Subset, string Method, int Horizon, int N, double Mae, double RelMae,
                                 double Coverage80, double Coverage90, double MeanWidth90, double Pinball)
{
    public static IEnumerable<ForecastRow> Aggregate(IEnumerable<ForecastObs> obs, string subset) =>
        obs.GroupBy(o => (o.Set, o.Method, o.Horizon)).Select(g =>
        {
            var l = g.ToList();
            double Pin(double y, double q, double tau) => Math.Max(tau * (y - q), (tau - 1) * (y - q));
            return new ForecastRow(g.Key.Set, subset, g.Key.Method, g.Key.Horizon, l.Count,
                l.Average(o => Math.Abs(o.Actual - o.Point)),
                Stats.Median(l.Select(o => Math.Abs(o.Actual - o.Point) / o.Scale)),
                l.Average(o => o.Actual >= o.Q10 && o.Actual <= o.Q90 ? 1.0 : 0),
                l.Average(o => o.Actual >= o.Q05 && o.Actual <= o.Q95 ? 1.0 : 0),
                l.Average(o => o.Q95 - o.Q05),
                l.Average(o => (Pin(o.Actual, o.Q05, 0.05) + Pin(o.Actual, o.Point, 0.5) + Pin(o.Actual, o.Q95, 0.95)) / 3));
        }).OrderBy(r => r.Set).ThenBy(r => r.Horizon).ThenBy(r => r.Method);
}

public sealed record DecisionCase(
    SyntheticCustomer Customer, DateOnly Date, int LockMonths, int Length, double StartBalance, double Buffer,
    List<PlannedExpense> Declared, PlanRequest Request, CustomerModel Model, string Key, EvalConfig Cfg)
{
    public static DecisionCase Create(SyntheticCustomer c, DateOnly d, int lockMonths, Random rng, PopulationPriors priors,
                                      OfferBook offers, EvalConfig cfg, bool allowDeclared = true)
    {
        var history = c.Txns.Where(t => t.Date < d).ToList();
        var m = CustomerModel.Build(history, d, priors);
        double buffer = Math.Max(10_000, Math.Round(0.5 * m.MonthlyOutflow / 1000) * 1000);
        int len = Baselines.HorizonDays(d, lockMonths) + 1;
        var declared = new List<PlannedExpense>();
        double u = rng.NextDouble();
        if (allowDeclared && u < cfg.DeclaredProbability)
        {
            double amount = Math.Round(rng.Uniform(1.0, 2.5) * Math.Max(m.MonthlyOutflow, 10_000) / 1000) * 1000;
            declared.Add(new PlannedExpense(d.AddDays(rng.Next(60, len - 15)), amount, "Declared obligation"));
        }
        double b0 = c.BalanceBefore(d);
        var req = new PlanRequest(d, b0, history, lockMonths, buffer, declared, 0.05, offers);
        return new DecisionCase(c, d, lockMonths, len, b0, buffer, declared, req, m, $"{c.Id}|{d:yyyy-MM-dd}", cfg);
    }
}

public sealed record Decision(IReadOnlyList<DepositLeg> Legs, double PredictedShortfall = double.NaN, double PredictedLiquidShortfall = double.NaN, string Method = "");
public sealed record DecisionMethod(string Name, bool OnlyWithDeclared, Func<DecisionCase, PopulationPriors, Decision> Decide);

public static class DecisionMethods
{
    public static List<DepositLeg> Leg((FdProduct Product, double Amount)? pick, DateOnly d)
    {
        if (pick is not { } p) return new();
        double i = FdMath.Interest(p.Amount, p.Product.AnnualRate, p.Product.TenorMonths, d);
        return new() { new DepositLeg(p.Product.Code, p.Product.TenorMonths, p.Product.AnnualRate, p.Amount, FdMath.MaturityDate(d, p.Product.TenorMonths), i, p.Amount + i) };
    }

    private static Func<DecisionCase, PopulationPriors, Decision> Planner(double alpha, Func<PlannerOptions, PlannerOptions>? tweak = null) =>
        (dc, priors) =>
        {
            var o = new PlannerOptions { Scenarios = dc.Cfg.DecisionPaths, Seed = Seeds.Of(dc.Key, dc.Date, 99) };
            if (tweak != null) o = tweak(o);
            var r = SavingsPlanner.Plan(dc.Request with { RiskTolerance = alpha }, priors, o, dc.Model);
            return new Decision(r.Preferred.Deposits, r.Preferred.ShortfallProbability, r.AllLiquid.ShortfallProbability, r.Method);
        };

    public static List<DecisionMethod> All(EvalConfig cfg) => new()
    {
        new("all liquid", false, (_, _) => new Decision(Array.Empty<DepositLeg>())),
        new("baseline: 3-month reserve + 1 FD", false, (dc, _) => new Decision(Leg(Baselines.FixedReserve(dc.Model, dc.Request, 3), dc.Date))),
        new("baseline: 6-month reserve + 1 FD", false, (dc, _) => new Decision(Leg(Baselines.FixedReserve(dc.Model, dc.Request, 6), dc.Date))),
        new("planner (α=1%)", false, Planner(0.01)),
        new("planner (α=2%)", false, Planner(0.02)),
        new("planner (α=5%)", false, Planner(0.05)),
        new("planner (α=10%)", false, Planner(0.10)),
        new("ablation: no shock scenarios", false, Planner(0.05, o => o with { UseShocks = false })),
        new("ablation: uncalibrated (s=1)", false, Planner(0.05, o => o with { UseCalibration = false })),
        new("variant: + drift guard (rejected)", false, Planner(0.05, o => o with { UseDriftGuard = true })),
        new("ablation: single FD only", false, Planner(0.05, o => o with { AllowLadders = false })),
        new("ablation: no obligation alignment", true, Planner(0.05, o => o with { AlignToObligations = false })),
        new("ablation: obligation not declared", true, (dc, priors) =>
        {
            var o = new PlannerOptions { Scenarios = dc.Cfg.DecisionPaths, Seed = Seeds.Of(dc.Key, dc.Date, 99) };
            var r = SavingsPlanner.Plan(dc.Request with { ExtraExpenses = Array.Empty<PlannedExpense>() }, priors, o, dc.Model);
            return new Decision(r.Preferred.Deposits, r.Preferred.ShortfallProbability, r.AllLiquid.ShortfallProbability, r.Method);
        }),
        new("baseline: 3-month reserve, obligation not declared", true, (dc, _) =>
            new Decision(Leg(Baselines.FixedReserve(dc.Model, dc.Request with { ExtraExpenses = Array.Empty<PlannedExpense>() }, 3), dc.Date))),
    };

    public static List<DecisionMethod> Sparse(EvalConfig cfg) => new()
    {
        new("all liquid", false, (_, _) => new Decision(Array.Empty<DepositLeg>())),
        new("baseline: 3-month reserve + 1 FD", false, (dc, _) => new Decision(Leg(Baselines.FixedReserve(dc.Model, dc.Request, 3), dc.Date))),
        new("fallback rule (production path)", false, Planner(0.05)),
        new("planner forced on sparse history", false, Planner(0.05, o => o with { AllowFallback = false })),
    };
}

public sealed record Outcome(
    double Locked, int Deposits, double FdInterest, double SavingsInterest, bool Shortfall, double MaxDeficit, int DeficitDays,
    bool HardShortfall, double RecourseGross, bool BrokeDeposit, bool ResidualShortfall)
{
    public double Gross => FdInterest + SavingsInterest;
}

public static class Realized
{
    /// <summary>Replays the realised future (plus the declared obligation, which really happens) against a plan.</summary>
    public static Outcome Simulate(DecisionCase dc, IReadOnlyList<DepositLeg> legs, OfferBook offers)
    {
        int len = dc.Length;
        var flow = new double[len];
        var end = dc.Date.AddDays(len);
        foreach (var t in dc.Customer.Txns) if (t.Date >= dc.Date && t.Date < end) flow[t.Date.DayNumber - dc.Date.DayNumber] += t.Amount;
        foreach (var e in dc.Declared) { int i = e.Date.DayNumber - dc.Date.DayNumber; if (i >= 0 && i < len) flow[i] -= e.Amount; }
        var deps = legs.Select(l => (Day: l.MaturityDate.DayNumber - dc.Date.DayNumber, l.Amount, l.Interest, l.AnnualRate)).ToList();
        double locked = deps.Sum(x => x.Amount);
        double r = offers.SavingsRate / 365.0;

        // Pass 1: deposits held to maturity (what the plan promises).
        double bal = dc.StartBalance - locked, sav = 0, maxDef = 0; int defDays = 0; bool hard = false;
        for (int t = 0; t < len; t++)
        {
            foreach (var x in deps) if (x.Day == t) bal += x.Amount + x.Interest;
            bal += flow[t];
            sav += Math.Max(0, bal) * r;
            if (bal < dc.Buffer) { defDays++; maxDef = Math.Max(maxDef, dc.Buffer - bal); }
            if (bal < 0) hard = true;
        }
        double fdInt = deps.Where(x => x.Day < len).Sum(x => x.Interest);

        // Pass 2: recourse — break deposits (earliest maturity first) when the balance drops below the buffer.
        var active = deps.OrderBy(x => x.Day).ToList();
        double bal2 = dc.StartBalance - locked, sav2 = 0, int2 = 0; bool broke = false, residual = false;
        for (int t = 0; t < len; t++)
        {
            for (int i = active.Count - 1; i >= 0; i--)
                if (active[i].Day == t) { bal2 += active[i].Amount + active[i].Interest; int2 += active[i].Interest; active.RemoveAt(i); }
            bal2 += flow[t];
            while (bal2 < dc.Buffer && active.Count > 0)
            {
                var x = active[0]; active.RemoveAt(0); broke = true;
                double pi = FdMath.PrematureInterest(x.Amount, x.AnnualRate, offers.PrematurePenaltyRate, t);
                bal2 += x.Amount + pi; int2 += pi;
            }
            if (bal2 < dc.Buffer && locked > 0 && broke) residual = true;
            sav2 += Math.Max(0, bal2) * r;
        }
        return new Outcome(locked, deps.Count, fdInt, sav, defDays > 0, maxDef, defDays, hard, int2 + sav2, broke, residual);
    }
}

public sealed record DecisionObs(string Set, string Persona, bool HasDeclared, int LockMonths, string Method, Outcome O, string Key, Decision D);

public sealed record DecisionRow(
    string Set, string Subset, string Method, int N, double MeanLocked, double LockedShare, double MeanGrossInterest, double MeanUpliftVsLiquid,
    double ShortfallFreq, double ShortfallCi95, double ExcessShortfallVsLiquid, double SeverityGivenShortfall, double MeanMaxDeficit,
    double P95MaxDeficit, double HardShortfallFreq, double MeanGrossWithRecourse, double BrokeFreq)
{
    public static List<DecisionRow> AggregateAll(List<DecisionObs> obs)
    {
        var liquid = obs.Where(o => o.Method == "all liquid").ToDictionary(o => o.Set + "#" + o.Key, o => o.O);
        IEnumerable<(string Subset, Func<DecisionObs, bool> F)> Subsets(string set)
        {
            yield return ("all", _ => true);
            if (set == "sparse-60d") yield break;
            yield return ("with declared obligation", o => o.HasDeclared);
            yield return ("no declared obligation", o => !o.HasDeclared);
            foreach (var p in Enum.GetNames<Persona>()) yield return ($"persona: {p}", o => o.Persona == p);
            foreach (var l in new[] { 6, 12, 24 }) yield return ($"lock-up: {l} months", o => o.LockMonths == l);
        }
        var rows = new List<DecisionRow>();
        foreach (var set in obs.Select(o => o.Set).Distinct())
            foreach (var (subset, f) in Subsets(set))
                foreach (var g in obs.Where(o => o.Set == set && f(o)).GroupBy(o => o.Method))
                {
                    var l = g.ToList();
                    if (l.Count == 0) continue;
                    double sf = l.Average(o => o.O.Shortfall ? 1.0 : 0);
                    var shorts = l.Where(o => o.O.Shortfall).ToList();
                    var defs = l.Select(o => o.O.MaxDeficit).ToArray();
                    rows.Add(new DecisionRow(set, subset, g.Key, l.Count,
                        l.Average(o => o.O.Locked),
                        ShareLocking(l),
                        l.Average(o => o.O.Gross),
                        l.Average(o => o.O.Gross - (liquid.TryGetValue(o.Set + "#" + o.Key, out var q) ? q.Gross : o.O.Gross)),
                        sf, 1.96 * Math.Sqrt(sf * (1 - sf) / l.Count),
                        l.Average(o => o.O.Shortfall && liquid.TryGetValue(o.Set + "#" + o.Key, out var q) && !q.Shortfall ? 1.0 : 0),
                        shorts.Count > 0 ? shorts.Average(o => o.O.MaxDeficit) : 0,
                        defs.Average(), Stats.Quantile(defs, 0.95),
                        l.Average(o => o.O.HardShortfall ? 1.0 : 0),
                        l.Average(o => o.O.RecourseGross),
                        l.Average(o => o.O.BrokeDeposit ? 1.0 : 0)));
                }
        return rows;
    }

    private static double ShareLocking(List<DecisionObs> l) => l.Average(o => o.O.Locked > 0 ? 1.0 : 0);

    public static List<PairedRow> Paired(List<DecisionObs> obs, string a, string b)
    {
        var res = new List<PairedRow>();
        foreach (var set in obs.Select(o => o.Set).Distinct())
        {
            var A = obs.Where(o => o.Set == set && o.Method == a).ToDictionary(o => o.Key);
            var B = obs.Where(o => o.Set == set && o.Method == b).ToDictionary(o => o.Key);
            var keys = A.Keys.Intersect(B.Keys).OrderBy(k => k).ToList();
            if (keys.Count == 0) continue;
            var diffs = keys.Select(k => A[k].O.Gross - B[k].O.Gross).ToArray();
            var rng = new Random(17);
            var boots = Enumerable.Range(0, 2000).Select(_ => { double s = 0; for (int i = 0; i < diffs.Length; i++) s += diffs[rng.Next(diffs.Length)]; return s / diffs.Length; }).OrderBy(x => x).ToArray();
            res.Add(new PairedRow(set, a, b, keys.Count, diffs.Average(),
                new[] { boots[(int)(0.025 * boots.Length)], boots[(int)(0.975 * boots.Length)] },
                diffs.Average(x => x > 1 ? 1.0 : 0),
                keys.Count(k => A[k].O.Shortfall && B[k].O.Shortfall),
                keys.Count(k => A[k].O.Shortfall && !B[k].O.Shortfall),
                keys.Count(k => !A[k].O.Shortfall && B[k].O.Shortfall)));
        }
        return res;
    }
}

public sealed record PairedRow(string Set, string A, string B, int N, double MeanGrossDiff, double[] MeanGrossDiffCi95,
                               double AEarnsMoreShare, int BothShortfall, int OnlyAShortfall, int OnlyBShortfall);

public sealed record RiskCalibrationRow(string Set, string Subset, string Method, int N, double PredictedShortfall, double RealizedShortfall,
                                        double PredictedLiquid, double RealizedLiquid);

public static class RiskCalibration
{
    /// <summary>Does the planner's own shortfall probability match what actually happened?</summary>
    public static List<RiskCalibrationRow> Build(List<DecisionObs> obs)
    {
        var liquid = obs.Where(o => o.Method == "all liquid").ToDictionary(o => o.Set + "#" + o.Key, o => o.O);
        var rows = new List<RiskCalibrationRow>();
        var planners = obs.Where(o => !double.IsNaN(o.D.PredictedShortfall)).ToList();
        foreach (var g in planners.GroupBy(o => (o.Set, o.Method)))
        {
            void Add(string subset, List<DecisionObs> l)
            {
                if (l.Count == 0) return;
                rows.Add(new RiskCalibrationRow(g.Key.Set, subset, g.Key.Method, l.Count, l.Average(o => o.D.PredictedShortfall), l.Average(o => o.O.Shortfall ? 1.0 : 0),
                    l.Average(o => o.D.PredictedLiquidShortfall), l.Average(o => liquid.TryGetValue(o.Set + "#" + o.Key, out var q) && q.Shortfall ? 1.0 : 0)));
            }
            Add("all", g.ToList());
            foreach (var p in g.GroupBy(o => o.Persona)) Add("persona: " + p.Key, p.ToList());
            foreach (var p in g.GroupBy(o => o.LockMonths)) Add($"lock-up: {p.Key} months", p.ToList());
        }
        return rows;
    }
}
