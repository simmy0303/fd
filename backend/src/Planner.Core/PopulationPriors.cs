using System.Text.Json;
using System.Text.Json.Serialization;

namespace Planner.Core;

public sealed record CalibrationReport(
    DateOnly FirstDecision, DateOnly LastDecision, DateOnly LastTargetDay, int Decisions,
    int HorizonDays, double TargetCoverage, double ChosenMultiplier,
    IReadOnlyList<CalibrationPoint> Grid);

public sealed record CalibrationPoint(double Multiplier, double Coverage90, double Coverage80);

/// <summary>
/// Parameters learned from the training population (training period only). This is the "model" the
/// planner loads for local inference: shock rates, shock sizes, income-interruption hazard, a library of
/// normalised spending blocks used to shrink sparse histories, and the calibrated dispersion multiplier.
/// </summary>
public sealed class PopulationPriors
{
    public string Version { get; set; } = "1";
    public DateOnly FitCutoff { get; set; }
    public int FitCustomers { get; set; }
    public double FitCustomerYears { get; set; }
    public double EmergencyRatePerYear { get; set; } = 0.5;
    public double EmergencyLogMean { get; set; } = 0.0;
    public double EmergencyLogSd { get; set; } = 0.6;
    public int EmergencyEventsObserved { get; set; }
    public double IncomeInterruptionHazardPerMonth { get; set; } = 0.005;
    public double[] InterruptionDurationsMonths { get; set; } = { 2, 3, 4 };
    public int InterruptionEventsObserved { get; set; }
    public double PopMeanDailyNormalized { get; set; }
    public float[][] NormalizedBlocks { get; set; } = Array.Empty<float[]>();
    public double DispersionMultiplier { get; set; } = 1.0;
    public CalibrationReport? Calibration { get; set; }

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false, DefaultIgnoreCondition = JsonIgnoreCondition.Never };

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(path, JsonSerializer.Serialize(this, Json));
    }

    public static PopulationPriors Load(string path) =>
        JsonSerializer.Deserialize<PopulationPriors>(File.ReadAllText(path), Json)
        ?? throw new InvalidDataException($"Could not read priors from {path}");
}

public static class PriorFitter
{
    /// <summary>Fit population priors using only transactions before <paramref name="cutoff"/>.</summary>
    public static PopulationPriors Fit(IEnumerable<IReadOnlyList<Txn>> customers, DateOnly cutoff, int maxBlocks = 4000, int seed = 7)
    {
        int nCust = 0, nLarge = 0, nInterrupt = 0;
        double years = 0, exposureMonths = 0;
        var logRatios = new List<double>();
        var durations = new List<double>();
        var blocks = new List<float[]>();

        foreach (var txns in customers)
        {
            var m = CustomerModel.Build(txns, cutoff, null);
            if (m.HistoryDays < 180 || m.MonthlyOutflow <= 0) continue;
            nCust++;
            years += m.HistoryDays / 365.0;
            nLarge += m.LargeIrregular.Count;
            logRatios.AddRange(m.LargeIrregular.Select(t => Math.Log(-t.Amount / m.MonthlyOutflow)));

            foreach (var s in m.AllStreams.Where(s => s.IsIncome && s.PeriodDays == 30))
            {
                var dates = txns.Where(t => t.Date < cutoff && RecurringDetector.Matches(s, t)).Select(t => t.Date).OrderBy(d => d).ToList();
                if (dates.Count < 3) continue;
                exposureMonths += (cutoff.DayNumber - dates[0].DayNumber) / 30.4;
                for (int i = 1; i < dates.Count; i++)
                {
                    int gap = dates[i].DayNumber - dates[i - 1].DayNumber;
                    if (gap > 45) { nInterrupt++; durations.Add(Math.Max(1, Math.Round(gap / 30.4) - 1)); }
                }
                int open = cutoff.DayNumber - dates[^1].DayNumber;
                if (open > 45) { nInterrupt++; durations.Add(Math.Max(1, Math.Round(open / 30.4))); } // censored: lower bound
            }

            if (m.ResidualOutflowScale > 0)
                blocks.AddRange(m.Blocks.Select(b => b.Select(x => (float)(x / m.ResidualOutflowScale)).ToArray()));
        }

        var rng = new Random(seed);
        var sample = blocks.OrderBy(_ => rng.Next()).Take(maxBlocks).ToArray();
        double logMean = logRatios.Count > 0 ? logRatios.Average() : 0;
        double logSd = logRatios.Count > 1 ? Stats.StdDev(logRatios) : 0.6;

        return new PopulationPriors
        {
            FitCutoff = cutoff,
            FitCustomers = nCust,
            FitCustomerYears = Math.Round(years, 1),
            EmergencyRatePerYear = years > 0 ? nLarge / years : 0.5,
            EmergencyLogMean = logMean,
            EmergencyLogSd = Math.Max(0.2, logSd),
            EmergencyEventsObserved = nLarge,
            IncomeInterruptionHazardPerMonth = exposureMonths > 0 ? nInterrupt / exposureMonths : 0.005,
            InterruptionDurationsMonths = durations.Count > 0 ? durations.ToArray() : new double[] { 2, 3, 4 },
            InterruptionEventsObserved = nInterrupt,
            PopMeanDailyNormalized = sample.Length > 0 ? sample.Average(b => b.Average(x => (double)x)) : -1.0 / 30,
            NormalizedBlocks = sample,
        };
    }
}
