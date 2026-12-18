namespace Planner.Core;

/// <summary>
/// Generates joint daily net-flow paths over the planning horizon:
///   known recurring flows (deterministic)  + customer-declared expenses (deterministic)
/// + uncertain flows (block bootstrap of the customer's residual, recency/seasonal weighted,
///   shrunk toward population blocks, dispersion scaled by the calibrated multiplier)
/// + shocks (large irregular expenses; recurring-income interruptions).
/// Index 0 = AsOf. Payouts on day d are available before that day's flows.
/// </summary>
public static class ScenarioEngine
{
    public sealed record Paths(double[][] Flows, double[] KnownFlows, int Length, double Dispersion, bool[] IncomeInterrupted, int[] LargeExpenses);

    public static Paths Generate(
        CustomerModel m, PopulationPriors priors, int length, IReadOnlyList<PlannedExpense> declared,
        PlannerOptions opts, int seed, IReadOnlyList<PlannedExpense>? inflows = null)
    {
        double s = opts.DispersionOverride ?? (opts.UseCalibration ? priors.DispersionMultiplier : 1.0);
        var asOf = m.AsOf;
        var end = asOf.AddDays(length);

        // Deterministic part: recurring outflows and declared expenses. Income kept separate so it can be interrupted.
        var known = new double[length];
        var incomeEvents = new List<(int Day, double Amount)>();
        foreach (var st in m.ActiveStreams)
            foreach (var (d, amt) in RecurringDetector.Project(st, asOf, end))
            {
                int idx = d.DayNumber - asOf.DayNumber;
                if (st.IsIncome && st.PeriodDays == 30) incomeEvents.Add((idx, amt));
                else known[idx] += amt;
            }
        foreach (var e in declared)
        {
            int idx = e.Date.DayNumber - asOf.DayNumber;
            if (idx >= 0 && idx < length) known[idx] -= Math.Abs(e.Amount);
        }
        foreach (var e in inflows ?? Array.Empty<PlannedExpense>())
        {
            int idx = e.Date.DayNumber - asOf.DayNumber;
            if (idx >= 0 && idx < length) known[idx] += Math.Abs(e.Amount);
        }
        var knownWithIncome = (double[])known.Clone();
        foreach (var (d, a) in incomeEvents) knownWithIncome[d] += a;

        int nb = m.Blocks.Count;
        bool drift = opts.UseDriftGuard && m.DriftDetected;
        double halfLife = drift ? opts.DriftHalfLifeDays : opts.RecencyHalfLifeDays;
        double seasonalP = drift ? 0 : opts.SeasonalMatchProbability;
        double[] cumW = new double[Math.Max(1, nb)];
        for (int k = 0; k < nb; k++)
            cumW[k] = (k > 0 ? cumW[k - 1] : 0) + Math.Pow(0.5, CustomerModel.BlockDays * k / halfLife);
        double popWeight = nb == 0 ? 1.0 : opts.PopulationShrinkageBlocks / (opts.PopulationShrinkageBlocks + nb);
        double scale = m.ResidualOutflowScale > 0 ? m.ResidualOutflowScale : Math.Max(m.MonthlyOutflow, 1) * 0.6;
        double muCust = m.MeanDailyResidual;
        double muPop = priors.PopMeanDailyNormalized * scale;
        bool havePop = priors.NormalizedBlocks.Length > 0;
        double monthlyOutflow = Math.Max(m.MonthlyOutflow, 1);

        int n = opts.Scenarios;
        var flows = new double[n][];
        var interrupted = new bool[n];
        var shocks = new int[n];
        var rng = new Random(seed);
        int nBlocksNeeded = (length + CustomerModel.BlockDays - 1) / CustomerModel.BlockDays;

        for (int p = 0; p < n; p++)
        {
            var f = (double[])known.Clone();
            for (int b = 0; b < nBlocksNeeded; b++)
            {
                int offset = b * CustomerModel.BlockDays;
                double[]? src = null; float[]? popSrc = null;
                double u = rng.NextDouble();
                if (nb == 0 || (havePop && u < popWeight)) { if (havePop) popSrc = priors.NormalizedBlocks[rng.Next(priors.NormalizedBlocks.Length)]; }
                else if (rng.NextDouble() < seasonalP && m.SeasonalBlock(offset) is { } seasonal) src = seasonal;
                else src = m.Blocks[rng.WeightedIndex(cumW)];

                for (int i = 0; i < CustomerModel.BlockDays; i++)
                {
                    int t = offset + i;
                    if (t >= length) break;
                    double v;
                    if (src != null) v = muCust + s * (src[i] - muCust);
                    else if (popSrc != null) v = muPop + s * (popSrc[i] * scale - muPop);
                    else v = 0;
                    if (v < 0) v *= Math.Pow(1 + opts.OutflowGrowthPerYear, t / 365.0);
                    f[t] += v;
                }
            }

            // Income, possibly interrupted.
            if (incomeEvents.Count > 0)
            {
                int stopFrom = int.MaxValue, stopTo = -1;
                if (opts.UseShocks)
                {
                    for (int month = 0; month * 30 < length; month++)
                        if (rng.NextDouble() < priors.IncomeInterruptionHazardPerMonth)
                        {
                            double dur = priors.InterruptionDurationsMonths[rng.Next(priors.InterruptionDurationsMonths.Length)];
                            stopFrom = month * 30; stopTo = stopFrom + (int)Math.Round(dur * 30.4);
                            interrupted[p] = true;
                            break;
                        }
                }
                foreach (var (d, a) in incomeEvents)
                    if (d < stopFrom || d >= stopTo) f[d] += a;
            }

            if (opts.UseShocks)
            {
                int k = rng.Poisson(m.EmergencyRatePerYear * length / 365.0);
                for (int j = 0; j < k; j++)
                {
                    int day = rng.Next(length);
                    double ratio = rng.LogNormal(priors.EmergencyLogMean, priors.EmergencyLogSd);
                    f[day] -= Math.Max(CustomerModel.LargeIrregularThreshold, ratio) * monthlyOutflow;
                    shocks[p]++;
                }
            }
            flows[p] = f;
        }
        return new Paths(flows, knownWithIncome, length, s, interrupted, shocks);
    }

    /// <summary>Cumulative net flow at horizon h (sum of days 0..h−1) for every path.</summary>
    public static double[] CumulativeAt(Paths paths, int h)
    {
        var r = new double[paths.Flows.Length];
        for (int p = 0; p < r.Length; p++) { double c = 0; var f = paths.Flows[p]; for (int t = 0; t < h && t < f.Length; t++) c += f[t]; r[p] = c; }
        return r;
    }
}
