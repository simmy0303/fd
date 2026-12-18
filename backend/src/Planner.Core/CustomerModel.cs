namespace Planner.Core;

/// <summary>
/// Everything the planner learns from one customer's history as of a decision date.
/// Only transactions strictly before AsOf are used, which is what keeps evaluation leakage-free.
/// </summary>
public sealed class CustomerModel
{
    public const int BlockDays = 30;
    public const int MaxBlocks = 36;
    public const double LargeIrregularThreshold = 0.6; // × monthly outflow
    public const double EmergencyShrinkageYears = 2.0;

    public DateOnly AsOf { get; private init; }
    public DateOnly HistoryStart { get; private init; }
    public int HistoryDays { get; private init; }
    /// <summary>Recurring streams still active at AsOf: these are projected forward.</summary>
    public List<RecurringStream> ActiveStreams { get; private init; } = new();
    /// <summary>All regular streams seen in history (active or not): removed from the uncertain residual.</summary>
    public List<RecurringStream> AllStreams { get; private init; } = new();
    /// <summary>Daily residual (uncertain) net flow, index 0 = HistoryStart.</summary>
    public double[] Residual { get; private init; } = Array.Empty<double>();
    /// <summary>30-day residual blocks, most recent first.</summary>
    public List<double[]> Blocks { get; private init; } = new();
    public double MonthlyOutflow { get; private init; }
    public double ResidualOutflowScale { get; private init; }
    public double MeanDailyResidual { get; private init; }
    public List<Txn> LargeIrregular { get; private init; } = new();
    public double EmergencyRatePerYear { get; private init; }
    /// <summary>Year-over-year: (last 3 blocks' mean net − the same 3 blocks a year earlier) / residual outflow scale. Negative = recently worse. Seasonally neutral.</summary>
    public double RecentShift { get; private init; }
    public const double DriftThreshold = -0.15;
    public bool DriftDetected => Blocks.Count >= 15 && RecentShift < DriftThreshold;

    public static CustomerModel Build(IReadOnlyList<Txn> allTxns, DateOnly asOf, PopulationPriors? priors)
    {
        var hist = allTxns.Where(t => t.Date < asOf).OrderBy(t => t.Date).ToList();
        var start = hist.Count > 0 ? hist[0].Date : asOf;
        int days = asOf.DayNumber - start.DayNumber;

        var all = RecurringDetector.Detect(hist, asOf, requireActive: false);
        var active = RecurringDetector.Detect(hist, asOf, requireActive: true);

        // Monthly outflow: median total debits per 30-day block (robust to one-off spikes).
        var blockDebits = new List<double>();
        for (int k = 0; k < MaxBlocks; k++)
        {
            var bs = asOf.AddDays(-BlockDays * (k + 1));
            if (bs < start) break;
            var be = asOf.AddDays(-BlockDays * k);
            blockDebits.Add(-hist.Where(t => t.Date >= bs && t.Date < be && t.Amount < 0).Sum(t => t.Amount));
        }
        double monthlyOutflow = blockDebits.Count > 0
            ? Stats.Median(blockDebits)
            : days > 0 ? -hist.Where(t => t.Amount < 0).Sum(t => t.Amount) / days * BlockDays : 0;

        var residualTxns = hist.Where(t => !all.Any(s => RecurringDetector.Matches(s, t))).ToList();
        var large = monthlyOutflow > 0
            ? residualTxns.Where(t => t.Amount < 0 && -t.Amount >= LargeIrregularThreshold * monthlyOutflow).ToList()
            : new List<Txn>();
        var largeSet = new HashSet<Txn>(large);

        var residual = new double[Math.Max(0, days)];
        foreach (var t in residualTxns)
        {
            if (largeSet.Contains(t)) continue;
            residual[t.Date.DayNumber - start.DayNumber] += t.Amount;
        }

        var blocks = new List<double[]>();
        for (int k = 0; k < MaxBlocks; k++)
        {
            int endIdx = days - BlockDays * k, startIdx = endIdx - BlockDays;
            if (startIdx < 0) break;
            blocks.Add(residual[startIdx..endIdx]);
        }

        double scale;
        if (blocks.Count > 0) scale = blocks.Average(b => -b.Where(x => x < 0).Sum());
        else scale = days > 0 ? -residual.Where(x => x < 0).Sum() / days * BlockDays : 0;
        double meanDaily = blocks.Count > 0 ? blocks.Average(b => b.Average()) : days > 0 ? residual.Average() : 0;

        double shift = 0;
        if (blocks.Count >= 15 && scale > 0)
            shift = (blocks.Take(3).Average(b => b.Sum()) - blocks.Skip(12).Take(3).Average(b => b.Sum())) / scale;

        double years = days / 365.0;
        double lambda = priors is null
            ? (years > 0 ? large.Count / years : 0)
            : (EmergencyShrinkageYears * priors.EmergencyRatePerYear + large.Count) / (EmergencyShrinkageYears + years);

        return new CustomerModel
        {
            AsOf = asOf, HistoryStart = start, HistoryDays = days, ActiveStreams = active, AllStreams = all,
            Residual = residual, Blocks = blocks, MonthlyOutflow = monthlyOutflow, ResidualOutflowScale = scale,
            MeanDailyResidual = meanDaily, LargeIrregular = large, EmergencyRatePerYear = lambda, RecentShift = shift,
        };
    }

    /// <summary>The block covering [asOf+offset−365·y, +30) from the residual series, if fully inside history.</summary>
    public double[]? SeasonalBlock(int offsetDays)
    {
        for (int y = 1; y <= 2; y++)
        {
            int startIdx = HistoryDays + offsetDays - 365 * y;
            if (startIdx >= 0 && startIdx + BlockDays <= HistoryDays) return Residual[startIdx..(startIdx + BlockDays)];
        }
        return null;
    }
}
