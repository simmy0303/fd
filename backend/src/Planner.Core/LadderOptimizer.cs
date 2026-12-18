namespace Planner.Core;

/// <summary>
/// Scores deposit allocations against a fixed set of scenario paths.
/// Because balances only jump up at maturity dates, the minimum balance on a path is
///   min_k ( segmentMin_k − locked + Σ payouts that matured before segment k ),
/// so each candidate costs O(paths × tenors) instead of O(paths × days).
/// </summary>
public sealed class LadderOptimizer
{
    public sealed record Candidate(double[] Amounts, string Structure)
    {
        public double Locked => Amounts.Sum();
        public int Count => Amounts.Count(a => a > 0);
    }

    public sealed record Score(
        double ShortfallProbability, double FdInterest, double SavingsInterest, double MeanDeficitGivenShortfall)
    {
        public double Gross => FdInterest + SavingsInterest;
    }

    public DateOnly AsOf { get; }
    public int Length { get; }
    public double StartBalance { get; }
    public double Buffer { get; }
    public FdProduct[] Products { get; }
    public int[] MaturityDay { get; }
    private readonly double[][] _bal;
    private readonly double[][] _segMin;
    private readonly double _meanSumBal;
    private readonly double _savingsRate;

    public LadderOptimizer(DateOnly asOf, double startBalance, double buffer, ScenarioEngine.Paths paths,
                           IEnumerable<FdProduct> products, double savingsRate)
    {
        AsOf = asOf; Length = paths.Length; StartBalance = startBalance; Buffer = buffer; _savingsRate = savingsRate;
        Products = products.Where(p => FdMath.MaturityDate(asOf, p.TenorMonths).DayNumber - asOf.DayNumber < Length)
                           .GroupBy(p => p.TenorMonths).Select(g => g.OrderByDescending(p => p.AnnualRate).First())
                           .OrderBy(p => p.TenorMonths).ToArray();
        MaturityDay = Products.Select(p => FdMath.MaturityDate(asOf, p.TenorMonths).DayNumber - asOf.DayNumber).ToArray();

        int n = paths.Flows.Length, k = Products.Length;
        _bal = new double[n][];
        _segMin = new double[n][];
        double sumAll = 0;
        for (int p = 0; p < n; p++)
        {
            var f = paths.Flows[p];
            var b = new double[Length];
            double c = startBalance, s = 0;
            for (int t = 0; t < Length; t++) { c += f[t]; b[t] = c; s += c; }
            sumAll += s;
            _bal[p] = b;
            var seg = new double[k + 1];
            int start = 0;
            for (int j = 0; j <= k; j++)
            {
                int end = j < k ? MaturityDay[j] : Length;
                double mn = double.PositiveInfinity;
                for (int t = start; t < end; t++) if (b[t] < mn) mn = b[t];
                seg[j] = mn;
                start = end;
            }
            _segMin[p] = seg;
        }
        _meanSumBal = n > 0 ? sumAll / n : 0;
    }

    public int PathCount => _bal.Length;

    private ScenarioEngine.Paths? _paths;
    public LadderOptimizer WithPaths(ScenarioEngine.Paths p) { _paths = p; return this; }

    /// <summary>
    /// What the dipping paths have in common: share with a salary/pension interruption, share with a large
    /// unexpected expense (and no interruption), and share with neither (ordinary spending variability).
    /// </summary>
    public (int Dips, double Income, double LargeExpense, double Ordinary) ShortfallAttribution(double[] amounts)
    {
        if (_paths is null) return (0, 0, 0, 0);
        var interest = Interests(amounts);
        double locked = amounts.Sum();
        int k = Products.Length, dips = 0, inc = 0, big = 0;
        for (int p = 0; p < _segMin.Length; p++)
        {
            double acc = -locked, mb = double.PositiveInfinity;
            for (int j = 0; j <= k; j++) { mb = Math.Min(mb, _segMin[p][j] + acc); if (j < k) acc += amounts[j] + interest[j]; }
            if (mb >= Buffer) continue;
            dips++;
            if (_paths.IncomeInterrupted[p]) inc++;
            else if (_paths.LargeExpenses[p] > 0) big++;
        }
        return dips == 0 ? (0, 0, 0, 0) : (dips, (double)inc / dips, (double)big / dips, (double)(dips - inc - big) / dips);
    }

    public static string DescribeAttribution((int Dips, double Income, double LargeExpense, double Ordinary) a)
    {
        if (a.Dips == 0) return "";
        var parts = new List<(double Share, string Text)>
        {
            (a.Income, "a salary or pension interruption"),
            (a.LargeExpense, "a large unexpected expense"),
            (a.Ordinary, "ordinary month-to-month spending swings"),
        }.Where(x => x.Share >= 0.05).OrderByDescending(x => x.Share).Select(x => $"{Fmt.Pct(x.Share, 0)} {x.Text}");
        return $" Of the simulated paths that dip, {string.Join(", ", parts)}.";
    }

    public double[] Interests(double[] amounts)
    {
        var r = new double[amounts.Length];
        for (int j = 0; j < amounts.Length; j++) r[j] = FdMath.Interest(amounts[j], Products[j].AnnualRate, Products[j].TenorMonths, AsOf);
        return r;
    }

    public Score Evaluate(double[] amounts)
    {
        var interest = Interests(amounts);
        double locked = amounts.Sum();
        int k = Products.Length, shortCount = 0;
        double deficitSum = 0;
        for (int p = 0; p < _segMin.Length; p++)
        {
            var seg = _segMin[p];
            double acc = -locked, mb = double.PositiveInfinity;
            for (int j = 0; j <= k; j++)
            {
                double v = seg[j] + acc;
                if (v < mb) mb = v;
                if (j < k) acc += amounts[j] + interest[j];
            }
            if (mb < Buffer) { shortCount++; deficitSum += Buffer - mb; }
        }
        double sumBal = _meanSumBal - locked * Length;
        for (int j = 0; j < k; j++) sumBal += (amounts[j] + interest[j]) * (Length - MaturityDay[j]);
        double savings = _savingsRate / 365.0 * sumBal;
        int n = _segMin.Length;
        return new Score((double)shortCount / n, interest.Sum(), savings, shortCount > 0 ? deficitSum / shortCount : 0);
    }

    /// <summary>Full per-day evaluation for the options shown to the customer.</summary>
    public (Score Score, double P95Deficit, DateOnly? MedianFirstShortfall, double MedianLowestBalance) EvaluateDetailed(double[] amounts)
    {
        var score = Evaluate(amounts);
        var interest = Interests(amounts);
        double locked = amounts.Sum();
        int n = _bal.Length;
        var deficits = new double[n];
        var mins = new double[n];
        var firstDays = new List<double>();
        for (int p = 0; p < n; p++)
        {
            var b = _bal[p];
            double add = -locked, mb = double.PositiveInfinity; int first = -1, next = 0;
            for (int t = 0; t < Length; t++)
            {
                while (next < Products.Length && MaturityDay[next] <= t) { add += amounts[next] + interest[next]; next++; }
                double v = b[t] + add;
                if (v < mb) mb = v;
                if (first < 0 && v < Buffer) first = t;
            }
            mins[p] = mb;
            deficits[p] = Math.Max(0, Buffer - mb);
            if (first >= 0) firstDays.Add(first);
        }
        DateOnly? median = firstDays.Count > 0 ? AsOf.AddDays((int)Math.Round(Stats.Median(firstDays))) : null;
        return (score, Stats.Quantile(deficits, 0.95), median, Stats.Quantile(mins, 0.5));
    }

    /// <summary>Weight patterns over available tenors (singles, 2- and 3-rung ladders).</summary>
    public List<(double[] Weights, string Name)> Patterns(bool allowLadders, int maxDeposits)
    {
        int k = Products.Length;
        var list = new List<(double[], string)>();
        for (int i = 0; i < k; i++) { var w = new double[k]; w[i] = 1; list.Add((w, "single")); }
        if (!allowLadders) return list;
        if (maxDeposits >= 2)
            for (int i = 0; i < k; i++)
                for (int j = i + 1; j < k; j++)
                    foreach (var a in new[] { 1 / 3.0, 0.5, 2 / 3.0 })
                    { var w = new double[k]; w[i] = a; w[j] = 1 - a; list.Add((w, "ladder-2")); }
        if (maxDeposits >= 3)
            for (int i = 0; i < k; i++)
                for (int j = i + 1; j < k; j++)
                    for (int l = j + 1; l < k; l++)
                        foreach (var (a, b, c) in new[] { (1 / 3.0, 1 / 3.0, 1 / 3.0), (0.5, 0.25, 0.25), (0.25, 0.5, 0.25), (0.25, 0.25, 0.5) })
                        { var w = new double[k]; w[i] = a; w[j] = b; w[l] = c; list.Add((w, "ladder-3")); }
        return list;
    }

    /// <summary>Split a total across a weight pattern in ₹1,000 units. Returns null if an offer limit is broken.</summary>
    public double[]? Allocate(double[] weights, double total, out string? violation)
    {
        violation = null;
        int k = weights.Length;
        var a = new double[k];
        int last = Array.FindLastIndex(weights, w => w > 0);
        double used = 0;
        for (int j = 0; j < k; j++)
        {
            if (weights[j] <= 0) continue;
            a[j] = j == last ? total - used : Math.Floor(weights[j] * total / 1000) * 1000;
            used += a[j];
        }
        return Validate(a, out violation) ? a : null;
    }

    public bool Validate(double[] a, out string? violation)
    {
        violation = null;
        for (int j = 0; j < a.Length; j++)
        {
            if (a[j] <= 0) continue;
            if (a[j] < Products[j].MinAmount) { violation = "min-amount"; return false; }
            if (a[j] > Products[j].MaxAmount) { violation = "max-amount"; return false; }
        }
        return true;
    }

    public static string Describe(double[] a, FdProduct[] products)
    {
        var parts = a.Select((x, j) => (x, j)).Where(z => z.x > 0).Select(z => $"₹{z.x:N0} {products[z.j].Code}");
        var s = string.Join(" + ", parts);
        return s.Length == 0 ? "Keep everything liquid" : s;
    }
}
