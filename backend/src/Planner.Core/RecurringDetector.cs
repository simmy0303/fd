using System.Text.RegularExpressions;

namespace Planner.Core;

public sealed record RecurringStream(
    string Key, string Description, bool IsIncome, int PeriodDays, double TypicalAmount,
    int DayOfMonth, DateOnly LastDate, int Occurrences, bool ShiftsOffWeekend = false);

/// <summary>
/// Separates known obligations (and known income) from uncertain flows.
/// A stream is recurring when the same normalised description repeats at a regular interval
/// (≈ monthly, quarterly, half-yearly or yearly) with a stable amount, and is still active.
/// </summary>
public static partial class RecurringDetector
{
    private static readonly (int Period, int Tol, int MinCount)[] Periods =
    {
        (30, 4, 3), (91, 10, 2), (182, 15, 2), (365, 20, 2),
    };

    public const double MaxAmountCv = 0.2;

    [GeneratedRegex(@"[\d#/\-:]+")] private static partial Regex Digits();
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> NormCache = new();

    public static string Normalize(string d) =>
        NormCache.GetOrAdd(d, x => Spaces().Replace(Digits().Replace(x.ToUpperInvariant(), " "), " ").Trim());

    public static List<RecurringStream> Detect(IReadOnlyList<Txn> history, DateOnly asOf, bool requireActive = true)
    {
        var result = new List<RecurringStream>();
        foreach (var g in history.Where(t => t.Date < asOf && t.Amount != 0)
                                 .GroupBy(t => (Key: Normalize(t.Description), Income: t.Amount > 0)))
        {
            var items = g.OrderBy(t => t.Date).ToList();
            if (items.Count < 2) continue;
            var intervals = new List<int>();
            for (int i = 1; i < items.Count; i++) intervals.Add(items[i].Date.DayNumber - items[i - 1].Date.DayNumber);
            // Same-day duplicates would make every interval look tiny; streams with them are not "regular".
            double medInterval = Stats.Median(intervals.Select(x => (double)x));

            foreach (var (period, tol, minCount) in Periods)
            {
                if (items.Count < minCount) continue;
                if (Math.Abs(medInterval - period) > tol) continue;
                // Long gaps (e.g. income interruptions) are allowed as long as most intervals are regular.
                double regular = intervals.Count(x => Math.Abs(x - period) <= tol) / (double)intervals.Count;
                if (regular < 0.7) continue;
                var recent = items.TakeLast(6).Select(t => Math.Abs(t.Amount)).ToList();
                double mean = recent.Average();
                if (mean <= 0 || Stats.StdDev(recent) / mean > MaxAmountCv) continue;
                var last = items[^1].Date;
                if (requireActive && asOf.DayNumber - last.DayNumber > period + tol + 3) break;
                double typical = Stats.Median(items.TakeLast(3).Select(t => Math.Abs(t.Amount)));
                int dom = (int)Math.Round(Stats.Median(items.TakeLast(6).Select(t => (double)t.Date.Day)));
                // Learned business-day convention: never posted on a weekend, and sometimes posted off its usual day.
                var tail = items.TakeLast(12).ToList();
                bool shifts = period == 30 && tail.All(t => t.Date.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday))
                              && tail.Any(t => t.Date.Day != dom);
                result.Add(new RecurringStream(g.Key.Key, items[^1].Description, g.Key.Income, period, typical, dom, last, items.Count, shifts));
                break;
            }
        }
        return result;
    }

    /// <summary>Projected occurrences in [from, toExclusive). Signed amounts.</summary>
    public static IEnumerable<(DateOnly Date, double Amount)> Project(RecurringStream s, DateOnly from, DateOnly toExclusive)
    {
        double signed = s.IsIncome ? s.TypicalAmount : -s.TypicalAmount;
        for (int k = 1; k < 400; k++)
        {
            DateOnly d;
            if (s.PeriodDays == 30)
            {
                var m = new DateOnly(s.LastDate.Year, s.LastDate.Month, 1).AddMonths(k);
                d = new DateOnly(m.Year, m.Month, Math.Min(s.DayOfMonth, DateTime.DaysInMonth(m.Year, m.Month)));
                if (s.ShiftsOffWeekend)
                    d = d.DayOfWeek switch { DayOfWeek.Saturday => d.AddDays(-1), DayOfWeek.Sunday => d.AddDays(-2), _ => d };
            }
            else d = s.LastDate.AddDays(s.PeriodDays * k);

            if (d >= toExclusive) yield break;
            // A month-start payment made early (e.g. on the 30th) already covers the next calendar month.
            if (s.PeriodDays == 30 && d.DayNumber - s.LastDate.DayNumber < 30 - 4) continue;
            if (d < from)
            {
                // Expected but not yet seen and only slightly overdue: assume it lands today.
                if (from.DayNumber - d.DayNumber <= 5) yield return (from, signed);
                continue;
            }
            yield return (d, signed);
        }
    }

    public static bool Matches(RecurringStream s, Txn t) => (t.Amount > 0) == s.IsIncome && Normalize(t.Description) == s.Key;
}
