using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Planner.Core;
using Planner.Core.Synthetic;
using Planner.Eval;

// Reproducible evaluation. Usage:
//   dotnet run --project backend/src/Planner.Eval -c Release -- [--out eval] [--model model/priors.json] [--quick]
string outDir = Arg("--out") ?? "eval";
string modelPath = Arg("--model") ?? "model/priors.json";
bool quick = args.Contains("--quick");
string? Arg(string name) { int i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }

var sw = Stopwatch.StartNew();
var cfg = new EvalConfig(quick);
Log($"Generating synthetic data: {cfg.BasePerPersona * 5} base + {cfg.ShiftedPerPersona * 5} shifted customers, {cfg.DataStart}..{cfg.DataEnd}");
var baseCustomers = SyntheticGenerator.Population(cfg.BasePerPersona, Regime.Base, seed: 1, cfg.DataStart, cfg.DataEnd);
var shiftedCustomers = SyntheticGenerator.Population(cfg.ShiftedPerPersona, Regime.Shifted, seed: 2, cfg.DataStart, cfg.DataEnd);

// ---------------------------------------------------------------- 1. fit priors (train period, base customers only)
var priors = PriorFitter.Fit(baseCustomers.Select(c => (IReadOnlyList<Txn>)c.Txns), cfg.FitCutoff);
Log($"Priors: emergency {priors.EmergencyRatePerYear:0.000}/yr ({priors.EmergencyEventsObserved} events), income interruption {priors.IncomeInterruptionHazardPerMonth:0.0000}/month ({priors.InterruptionEventsObserved} events), {priors.NormalizedBlocks.Length} blocks");

// ---------------------------------------------------------------- 2. calibrate dispersion (calibration window, ends before embargo)
var calDates = Enumerable.Range(0, 6).Select(i => cfg.FitCutoff.AddMonths(i)).ToList();
var lastCalTarget = calDates[^1].AddDays(cfg.CalHorizon - 1);
if (lastCalTarget >= cfg.TestStart.AddMonths(-3)) throw new InvalidOperationException("Calibration targets overlap the embargo/test period.");
var calCases = (from c in baseCustomers from d in calDates select (c, d)).ToList();
var grid = new List<CalibrationPoint>();
foreach (var s in Enumerable.Range(5, 16).Select(i => i / 10.0))
{
    var hits = new ConcurrentBag<(bool c90, bool c80)>();
    Parallel.ForEach(calCases, cd =>
    {
        var (c, d) = cd;
        var m = CustomerModel.Build(c.Txns, d, priors);
        var paths = ScenarioEngine.Generate(m, priors, cfg.CalHorizon, Array.Empty<PlannedExpense>(),
            new PlannerOptions { Scenarios = cfg.ForecastPaths, DispersionOverride = s }, Seeds.Of(c.Id, d, 11));
        var q = ScenarioEngine.CumulativeAt(paths, cfg.CalHorizon); Array.Sort(q);
        double y = Truth.NetFlow(c, d, cfg.CalHorizon);
        hits.Add((y >= Stats.QuantileSorted(q, 0.05) && y <= Stats.QuantileSorted(q, 0.95), y >= Stats.QuantileSorted(q, 0.10) && y <= Stats.QuantileSorted(q, 0.90)));
    });
    grid.Add(new CalibrationPoint(s, hits.Average(h => h.c90 ? 1.0 : 0), hits.Average(h => h.c80 ? 1.0 : 0)));
}
var chosenS = grid.OrderBy(g => Math.Abs(g.Coverage90 - 0.90)).ThenBy(g => g.Multiplier).First();
priors.DispersionMultiplier = chosenS.Multiplier;
priors.Calibration = new CalibrationReport(calDates[0], calDates[^1], lastCalTarget, calCases.Count, cfg.CalHorizon, 0.90, chosenS.Multiplier, grid);
priors.Save(modelPath);
Log($"Calibration: s = {chosenS.Multiplier} (cal coverage90 {chosenS.Coverage90:P1}); saved {modelPath}");

// ---------------------------------------------------------------- 3. forecast evaluation (test period)
var fcDates = Enumerable.Range(0, 24).Select(i => cfg.TestStart.AddMonths(i)).Where(d => d.AddDays(90) <= cfg.DataEnd).ToList();
var forecastRows = new List<ForecastRow>();
foreach (var (setName, pop) in new[] { ("base", baseCustomers), ("shifted", shiftedCustomers) })
{
    var cases = (from c in pop from d in fcDates.Where((_, i) => i % cfg.ForecastDateStride == 0) select (c, d)).ToList();
    var acc = new ConcurrentBag<ForecastObs>();
    Parallel.ForEach(cases, cd =>
    {
        var (c, d) = cd;
        var m = CustomerModel.Build(c.Txns, d, priors);
        double scaleRef = Math.Max(1, m.MonthlyOutflow);
        var variants = new (string Name, PlannerOptions? Opts)[]
        {
            ("historical-baseline", null),
            ("scenario (uncalibrated s=1)", new PlannerOptions { Scenarios = cfg.ForecastPaths, DispersionOverride = 1.0 }),
            ("scenario (no shocks)", new PlannerOptions { Scenarios = cfg.ForecastPaths, UseShocks = false }),
            ("scenario + drift guard (rejected)", new PlannerOptions { Scenarios = cfg.ForecastPaths, UseDriftGuard = true }),
            ("scenario (calibrated)", new PlannerOptions { Scenarios = cfg.ForecastPaths }),
        };
        foreach (int h in new[] { 30, 90 })
        {
            double y = Truth.NetFlow(c, d, h);
            foreach (var (name, o) in variants)
            {
                double[] q;
                if (o is null) q = Truth.HistoricalWindows(c, d, h);
                else { q = ScenarioEngine.CumulativeAt(ScenarioEngine.Generate(m, priors, h, Array.Empty<PlannedExpense>(), o, Seeds.Of(c.Id, d, 23)), h); }
                Array.Sort(q);
                double point = o is null ? q.Average() : Stats.QuantileSorted(q, 0.5);
                acc.Add(new ForecastObs(setName, c.Persona.ToString(), name, h, y, point,
                    Stats.QuantileSorted(q, 0.05), Stats.QuantileSorted(q, 0.10), Stats.QuantileSorted(q, 0.90), Stats.QuantileSorted(q, 0.95), scaleRef));
            }
        }
    });
    forecastRows.AddRange(ForecastRow.Aggregate(acc, "all"));
    foreach (var g in acc.GroupBy(a => a.Persona)) forecastRows.AddRange(ForecastRow.Aggregate(g, g.Key));
    Log($"Forecast eval {setName}: {cases.Count} customer-dates");
}

// ---------------------------------------------------------------- 4. decision evaluation (test period)
var decisionDates = new[] { cfg.TestStart, cfg.TestStart.AddMonths(6), cfg.TestStart.AddMonths(12), cfg.TestStart.AddMonths(18) };
var offers = OfferBook.Default;
var methods = DecisionMethods.All(cfg);
var decisionObs = new ConcurrentBag<DecisionObs>();
var examples = new ConcurrentBag<object>();
foreach (var (setName, pop) in new[] { ("base", baseCustomers), ("shifted", shiftedCustomers) })
{
    var cases = new List<DecisionCase>();
    foreach (var c in pop)
        foreach (var d in decisionDates)
        {
            var locks = new[] { 6, 12, 24 }.Where(l => d.AddMonths(l) < cfg.DataEnd).ToArray();
            if (locks.Length == 0) continue;
            var rng = new Random(Seeds.Of(c.Id, d, 5));
            if (rng.NextDouble() > cfg.DecisionSampleRate) continue;
            int lockM = locks[rng.Next(locks.Length)];
            cases.Add(DecisionCase.Create(c, d, lockM, rng, priors, offers, cfg));
        }
    Parallel.ForEach(cases, dc =>
    {
        foreach (var method in methods)
        {
            if (method.OnlyWithDeclared && dc.Declared.Count == 0) continue;
            var dec = method.Decide(dc, priors);
            var o = Realized.Simulate(dc, dec.Legs, offers);
            decisionObs.Add(new DecisionObs(setName, dc.Customer.Persona.ToString(), dc.Declared.Count > 0, dc.LockMonths, method.Name, o, dc.Key, dec));
        }
    });
    Log($"Decision eval {setName}: {cases.Count} decisions × {methods.Count} methods");
}

// ---------------------------------------------------------------- 5. sparse-history test (fallback)
{
    var d = cfg.TestStart.AddMonths(6);
    var cases = baseCustomers.Where((_, i) => i % 2 == 0).Select(c =>
    {
        var truncated = c with { Txns = c.Txns.Where(t => t.Date >= d.AddDays(-cfg.SparseHistoryDays)).ToList(),
                                 OpeningBalance = c.BalanceBefore(d.AddDays(-cfg.SparseHistoryDays)) };
        return DecisionCase.Create(truncated, d, 12, new Random(Seeds.Of(c.Id, d, 9)), priors, offers, cfg, allowDeclared: false);
    }).ToList();
    var sparseMethods = DecisionMethods.Sparse(cfg);
    Parallel.ForEach(cases, dc =>
    {
        foreach (var method in sparseMethods)
        {
            var dec = method.Decide(dc, priors);
            decisionObs.Add(new DecisionObs("sparse-60d", dc.Customer.Persona.ToString(), false, dc.LockMonths, method.Name, Realized.Simulate(dc, dec.Legs, offers), dc.Key, dec));
        }
    });
    Log($"Sparse-history eval: {cases.Count} decisions");
}

// ---------------------------------------------------------------- 6. aggregate + write
var decisionRows = DecisionRow.AggregateAll(decisionObs.ToList());
var riskCal = RiskCalibration.Build(decisionObs.ToList());
var paired = DecisionRow.Paired(decisionObs.ToList(), "planner (α=5%)", "baseline: 3-month reserve + 1 FD");
var results = new
{
    generatedBy = "dotnet run --project backend/src/Planner.Eval -c Release",
    quick,
    elapsedSeconds = Math.Round(sw.Elapsed.TotalSeconds, 1),
    split = new
    {
        dataStart = cfg.DataStart, dataEndExclusive = cfg.DataEnd, fitCutoff = cfg.FitCutoff,
        calibrationDecisions = $"{calDates[0]}..{calDates[^1]}", calibrationLastTargetDay = lastCalTarget,
        embargo = $"{lastCalTarget.AddDays(1)}..{cfg.TestStart.AddDays(-1)}", testStart = cfg.TestStart,
        forecastDates = fcDates.Where((_, i) => i % cfg.ForecastDateStride == 0), decisionDates,
    },
    data = new { baseCustomers = baseCustomers.Count, shiftedCustomers = shiftedCustomers.Count, seeds = new { @base = 1, shifted = 2 } },
    priors = new
    {
        priors.FitCustomers, priors.FitCustomerYears, priors.EmergencyRatePerYear, priors.EmergencyEventsObserved,
        emergencyMedianSizeXMonthlyOutflow = Math.Exp(priors.EmergencyLogMean), priors.EmergencyLogSd,
        priors.IncomeInterruptionHazardPerMonth, priors.InterruptionEventsObserved, blocks = priors.NormalizedBlocks.Length,
        priors.DispersionMultiplier,
    },
    calibration = priors.Calibration,
    forecast = forecastRows,
    decisions = decisionRows,
    pairedVsBaseline = paired,
    riskCalibration = riskCal,
};
Directory.CreateDirectory(outDir);
var json = JsonSerializer.Serialize(results, new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
File.WriteAllText(Path.Combine(outDir, "results.json"), json);
File.WriteAllText(Path.Combine(outDir, "RESULTS.md"), Report.Markdown(results, forecastRows, decisionRows, paired, riskCal, priors, cfg));
Log($"Wrote {outDir}/results.json and {outDir}/RESULTS.md in {sw.Elapsed.TotalSeconds:0}s");

static void Log(string s) => Console.WriteLine($"[eval] {s}");
