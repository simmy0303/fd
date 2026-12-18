namespace Planner.Core;

public static class Stats
{
    public static double Median(IEnumerable<double> xs) => Quantile(xs.ToArray(), 0.5);

    /// <summary>Linear-interpolated quantile. Sorts a copy.</summary>
    public static double Quantile(double[] xs, double q)
    {
        if (xs.Length == 0) return double.NaN;
        var s = (double[])xs.Clone();
        Array.Sort(s);
        return QuantileSorted(s, q);
    }

    public static double QuantileSorted(double[] s, double q)
    {
        if (s.Length == 0) return double.NaN;
        double pos = q * (s.Length - 1);
        int lo = (int)Math.Floor(pos), hi = (int)Math.Ceiling(pos);
        return s[lo] + (s[hi] - s[lo]) * (pos - lo);
    }

    public static double Mean(IEnumerable<double> xs) { double s = 0; int n = 0; foreach (var x in xs) { s += x; n++; } return n == 0 ? double.NaN : s / n; }

    public static double StdDev(IReadOnlyList<double> xs)
    {
        if (xs.Count < 2) return 0;
        double m = xs.Average();
        return Math.Sqrt(xs.Sum(x => (x - m) * (x - m)) / (xs.Count - 1));
    }
}

/// <summary>Small random helpers over System.Random (seeded, reproducible).</summary>
public static class RandomExt
{
    public static double Normal(this Random r)
    {
        double u1 = 1.0 - r.NextDouble(), u2 = r.NextDouble();
        return Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2);
    }

    public static double LogNormal(this Random r, double mu, double sigma) => Math.Exp(mu + sigma * r.Normal());

    public static int Poisson(this Random r, double lambda)
    {
        if (lambda <= 0) return 0;
        if (lambda > 30) return Math.Max(0, (int)Math.Round(lambda + Math.Sqrt(lambda) * r.Normal()));
        double l = Math.Exp(-lambda), p = 1; int k = 0;
        do { k++; p *= r.NextDouble(); } while (p > l);
        return k - 1;
    }

    public static double Uniform(this Random r, double a, double b) => a + (b - a) * r.NextDouble();

    public static int WeightedIndex(this Random r, double[] cumulativeWeights)
    {
        double u = r.NextDouble() * cumulativeWeights[^1];
        int idx = Array.BinarySearch(cumulativeWeights, u);
        if (idx < 0) idx = ~idx;
        return Math.Min(idx, cumulativeWeights.Length - 1);
    }
}
