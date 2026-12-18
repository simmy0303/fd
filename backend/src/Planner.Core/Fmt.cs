namespace Planner.Core;

public static class Fmt
{
    /// <summary>Indian digit grouping without relying on ICU culture data: 1234567 → ₹12,34,567.</summary>
    public static string Inr(double x)
    {
        long v = (long)Math.Round(Math.Abs(x));
        string s = v.ToString();
        string grouped;
        if (s.Length <= 3) grouped = s;
        else
        {
            string last3 = s[^3..], rest = s[..^3];
            var parts = new List<string>();
            while (rest.Length > 2) { parts.Insert(0, rest[^2..]); rest = rest[..^2]; }
            if (rest.Length > 0) parts.Insert(0, rest);
            grouped = string.Join(",", parts) + "," + last3;
        }
        return (x < 0 ? "−" : "") + "₹" + grouped;
    }

    public static string Pct(double p, int digits = 1) => (p * 100).ToString("F" + digits, System.Globalization.CultureInfo.InvariantCulture) + "%";
    public static string Date(DateOnly d) => d.ToString("d MMM yyyy", System.Globalization.CultureInfo.InvariantCulture);
}
