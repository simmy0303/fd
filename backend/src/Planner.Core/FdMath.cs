namespace Planner.Core;

/// <summary>
/// Interest conventions shared by the planner, the evaluation and the bank ledger, so that advised
/// and booked numbers can never disagree.
/// Tenors under 6 months: simple interest on actual days / 365. Six months and longer: quarterly compounding.
/// </summary>
public static class FdMath
{
    public static DateOnly MaturityDate(DateOnly start, int tenorMonths) => start.AddMonths(tenorMonths);

    public static double Interest(double principal, double annualRate, int tenorMonths, DateOnly start)
    {
        if (principal <= 0) return 0;
        if (tenorMonths < 6)
        {
            int days = MaturityDate(start, tenorMonths).DayNumber - start.DayNumber;
            return Round2(principal * annualRate * days / 365.0);
        }
        double quarters = tenorMonths / 3.0;
        return Round2(principal * (Math.Pow(1 + annualRate / 4, quarters) - 1));
    }

    /// <summary>Payout if broken early: simple interest at (rate − penalty) for elapsed days, floored at zero.</summary>
    public static double PrematureInterest(double principal, double annualRate, double penalty, int elapsedDays)
        => Round2(principal * Math.Max(0, annualRate - penalty) * Math.Max(0, elapsedDays) / 365.0);

    public static double Round2(double x) => Math.Round(x, 2, MidpointRounding.AwayFromZero);
}
