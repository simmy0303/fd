namespace Planner.Core;

/// <summary>A posted transaction. Positive = credit, negative = debit.</summary>
public sealed record Txn(DateOnly Date, double Amount, string Description, string Category = "");

/// <summary>A customer-declared future expense (e.g. school fees on a known date).</summary>
public sealed record PlannedExpense(DateOnly Date, double Amount, string Label);

public sealed record FdProduct(string Code, string Name, int TenorMonths, double AnnualRate, double MinAmount, double MaxAmount);

public sealed record OfferBook(
    IReadOnlyList<FdProduct> Products,
    double SavingsRate,
    int MaxDepositsPerPlan,
    double PrematurePenaltyRate)
{
    /// <summary>Synthetic demo offer sheet. Rates are illustrative, not any real bank's.</summary>
    public static OfferBook Default { get; } = new(
        new[]
        {
            new FdProduct("FD-3M", "3-month deposit", 3, 0.0575, 10_000, 1_000_000),
            new FdProduct("FD-6M", "6-month deposit", 6, 0.0640, 10_000, 1_000_000),
            new FdProduct("FD-12M", "12-month deposit", 12, 0.0690, 10_000, 1_000_000),
            new FdProduct("FD-24M", "24-month deposit", 24, 0.0710, 10_000, 1_000_000),
        },
        SavingsRate: 0.0275,
        MaxDepositsPerPlan: 3,
        PrematurePenaltyRate: 0.01);
}

public sealed record PlanRequest(
    DateOnly AsOf,
    double LiquidBalance,
    IReadOnlyList<Txn> History,
    int MaxLockMonths,
    double MinBuffer,
    IReadOnlyList<PlannedExpense> ExtraExpenses,
    double RiskTolerance,
    OfferBook Offers)
{
    /// <summary>Known future credits, e.g. existing deposits maturing back into savings. Deterministic.</summary>
    public IReadOnlyList<PlannedExpense> ScheduledInflows { get; init; } = Array.Empty<PlannedExpense>();
}

/// <summary>Switches used by the evaluation ablations. Defaults are the production configuration.</summary>
public sealed record PlannerOptions
{
    public bool UseShocks { get; init; } = true;
    public bool UseCalibration { get; init; } = true;
    public bool AllowLadders { get; init; } = true;
    public bool AlignToObligations { get; init; } = true;
    public bool AllowFallback { get; init; } = true;
    public int Scenarios { get; init; } = 500;
    public int Seed { get; init; } = 20261126;
    /// <summary>Minimum expected interest gain over staying liquid before any lock-up is recommended.</summary>
    public double MinGainAbsolute { get; init; } = 250;
    public double OutflowGrowthPerYear { get; init; } = 0.05;
    public double SeasonalMatchProbability { get; init; } = 0.35;
    public double RecencyHalfLifeDays { get; init; } = 365;
    /// <summary>
    /// Experimental: when the last 3 months are clearly worse than the same months a year earlier, weight recent
    /// months more. Off by default: in the evaluation it worsened forecast error and did not measurably reduce shortfalls.
    /// </summary>
    public bool UseDriftGuard { get; init; } = false;
    public double DriftHalfLifeDays { get; init; } = 60;
    public int MinHistoryDays { get; init; } = 90;
    public double PopulationShrinkageBlocks { get; init; } = 3;
    /// <summary>Overrides the calibrated multiplier (used by the calibration search itself).</summary>
    public double? DispersionOverride { get; init; }
    public static PlannerOptions Default { get; } = new();
}

public sealed record DepositLeg(
    string ProductCode, int TenorMonths, double AnnualRate, double Amount,
    DateOnly MaturityDate, double Interest, double MaturityAmount);

public sealed record PlanOption(
    string Key,
    string Label,
    IReadOnlyList<DepositLeg> Deposits,
    double LockedAmount,
    double LiquidAfterBooking,
    double FdInterest,
    double ExpectedSavingsInterest,
    double ExpectedGrossInterest,
    double ShortfallProbability,
    double ExpectedDeficitGivenShortfall,
    double P95Deficit,
    DateOnly? MedianFirstShortfallDate,
    double LowestMedianBalance,
    string Summary);

/// <summary>A constraint or assumption that shaped the recommendation, with the planner's own numbers.</summary>
public sealed record Driver(string Code, string Title, string Detail, IReadOnlyDictionary<string, double> Values);

public sealed record FrontierPoint(double LockedAmount, double ExpectedGrossInterest, double ShortfallProbability, bool Feasible, string Structure);

/// <summary>Distribution of cumulative net flow (credits − debits) over the next HorizonDays.</summary>
public sealed record ForecastSummary(int HorizonDays, double P05, double P50, double P95, double KnownNet);

public sealed record KnownFlow(string Description, double Amount, int PeriodDays, DateOnly NextDate);

public sealed record PlanResult(
    string Method,
    string? FallbackReason,
    DateOnly AsOf,
    int HorizonDays,
    double LiquidBalance,
    double MinBuffer,
    int MaxLockMonths,
    double RiskTolerance,
    double AllowedShortfallProbability,
    PlanOption Preferred,
    PlanOption? Alternative,
    PlanOption? OtherStructure,
    PlanOption Baseline,
    PlanOption AllLiquid,
    Driver Binding,
    IReadOnlyList<Driver> Drivers,
    IReadOnlyList<FrontierPoint> Frontier,
    IReadOnlyList<ForecastSummary> Forecasts,
    IReadOnlyList<KnownFlow> KnownObligations,
    IReadOnlyList<KnownFlow> KnownIncome,
    IReadOnlyList<PlannedExpense> DeclaredExpenses,
    IReadOnlyList<string> Assumptions,
    double DispersionMultiplier,
    int HistoryDays,
    int ScenarioCount);
