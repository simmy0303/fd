namespace Planner.Core;

/// <summary>Transparent rules used as the decision baseline and as the sparse-history fallback.</summary>
public static class Baselines
{
    public static int HorizonDays(DateOnly asOf, int maxLockMonths) => asOf.AddMonths(maxLockMonths).DayNumber - asOf.DayNumber;

    public static double DeclaredWithin(IReadOnlyList<PlannedExpense> declared, DateOnly asOf, int maxLockMonths)
    {
        var end = asOf.AddMonths(maxLockMonths);
        return declared.Where(e => e.Date >= asOf && e.Date <= end).Sum(e => Math.Abs(e.Amount));
    }

    /// <summary>
    /// Fixed reserve: keep buffer + N × average monthly outflow (last 6 blocks) + declared expenses liquid,
    /// put the rest in one deposit at the longest tenor within the lock-up limit.
    /// </summary>
    public static (FdProduct Product, double Amount)? FixedReserve(CustomerModel m, PlanRequest req, double months)
    {
        var product = LongestWithin(req.Offers, req.MaxLockMonths);
        if (product is null) return null;
        double avgOutflow = AverageMonthlyOutflow(req.History, req.AsOf, 6) ?? m.MonthlyOutflow;
        double reserve = req.MinBuffer + months * avgOutflow + DeclaredWithin(req.ExtraExpenses, req.AsOf, req.MaxLockMonths);
        double amount = Math.Min(product.MaxAmount, Math.Floor((req.LiquidBalance - reserve) / 1000) * 1000);
        return amount >= product.MinAmount ? (product, amount) : null;
    }

    /// <summary>
    /// Sparse-history fallback: a deliberately conservative rule that needs no model.
    /// Reserve = buffer + declared + 6 × observed monthly outflow × 1.25, one deposit of at most 6 months.
    /// Below 30 days of history nothing is locked.
    /// </summary>
    public static (FdProduct Product, double Amount)? SparseFallback(CustomerModel m, PlanRequest req)
    {
        if (m.HistoryDays < 30) return null;
        var product = LongestWithin(req.Offers, Math.Min(req.MaxLockMonths, 6));
        if (product is null) return null;
        double observed = -req.History.Where(t => t.Date < req.AsOf && t.Amount < 0).Sum(t => t.Amount) / m.HistoryDays * 30.4;
        double reserve = req.MinBuffer + DeclaredWithin(req.ExtraExpenses, req.AsOf, req.MaxLockMonths) + 6 * observed * 1.25;
        double amount = Math.Min(product.MaxAmount, Math.Floor((req.LiquidBalance - reserve) / 1000) * 1000);
        return amount >= product.MinAmount ? (product, amount) : null;
    }

    public static FdProduct? LongestWithin(OfferBook offers, int maxMonths) =>
        offers.Products.Where(p => p.TenorMonths <= maxMonths).OrderByDescending(p => p.TenorMonths).ThenByDescending(p => p.AnnualRate).FirstOrDefault();

    public static double? AverageMonthlyOutflow(IReadOnlyList<Txn> history, DateOnly asOf, int blocks)
    {
        var start = asOf.AddDays(-30 * blocks);
        var first = history.Count > 0 ? history.Min(t => t.Date) : asOf;
        if (first > start) return null;
        return -history.Where(t => t.Date >= start && t.Date < asOf && t.Amount < 0).Sum(t => t.Amount) / blocks;
    }
}
