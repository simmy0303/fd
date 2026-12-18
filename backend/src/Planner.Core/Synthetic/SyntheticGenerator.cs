namespace Planner.Core.Synthetic;

public enum Persona { Salaried, Gig, Retiree, Family, Young }

/// <summary>Regime knobs. "shifted" is a stress regime the priors never see: more shocks, more volatility and a spending step-up.</summary>
public sealed record Regime(string Name, double EmergencyMult, double JobLossMult, double VolatilityMult, double SpendStepUp, DateOnly? StepUpFrom)
{
    public static Regime Base { get; } = new("base", 1, 1, 1, 0, null);
    public static Regime Shifted { get; } = new("shifted", 2.0, 3.0, 1.4, 0.25, new DateOnly(2024, 4, 1));
}

public sealed record SyntheticCustomer(string Id, Persona Persona, string Regime, double OpeningBalance, DateOnly Start,
                                       double MonthlyIncome, List<Txn> Txns)
{
    public double BalanceBefore(DateOnly d) => OpeningBalance + Txns.Where(t => t.Date < d).Sum(t => t.Amount);
}

/// <summary>
/// Seeded generator of daily transaction histories. Every number below is a documented modelling choice
/// (see README "Synthetic data"); nothing is calibrated to real customers.
/// </summary>
public static class SyntheticGenerator
{
    private sealed record PersonaSpec(
        double IncomeMedian, double IncomeSigma, double RentShare, double RentProb, double EmiShare, double EmiProb,
        double SipShare, double SipProb, double DiscShare, double DiscSigma, double EmergencyRate, double JobLossHazard,
        double InsuranceProb, double LumpRate, double LumpShare);

    private static readonly Dictionary<Persona, PersonaSpec> Specs = new()
    {
        [Persona.Salaried] = new(90_000, 0.35, 0.22, 0.80, 0.12, 0.5, 0.10, 0.6, 0.30, 0.90, 0.40, 0.006, 0.6, 1.0, 0.30),
        [Persona.Gig] = new(70_000, 0.35, 0.25, 0.85, 0.08, 0.3, 0.04, 0.3, 0.38, 1.00, 0.50, 0.0, 0.4, 0.5, 0.30),
        [Persona.Retiree] = new(45_000, 0.25, 0.15, 0.30, 0.00, 0.0, 0.05, 0.3, 0.45, 0.80, 0.80, 0.0, 0.9, 0.5, 0.30),
        [Persona.Family] = new(130_000, 0.30, 0.20, 0.70, 0.15, 0.6, 0.08, 0.5, 0.32, 0.90, 0.50, 0.005, 0.7, 0.5, 0.30),
        [Persona.Young] = new(55_000, 0.25, 0.28, 0.90, 0.08, 0.3, 0.06, 0.5, 0.45, 1.15, 0.30, 0.010, 0.3, 2.0, 0.40),
    };

    private static readonly string[] Merchants =
    {
        "UPI GROCERY MART", "UPI FOOD DELIVERY", "UPI FUEL STATION", "CARD ONLINE SHOPPING", "UPI PHARMACY",
        "UPI CAFE", "CARD DEPT STORE", "UPI LOCAL TRANSPORT", "ATM CASH WITHDRAWAL", "UPI KIRANA STORE",
    };
    private static readonly string[] EmergencyDescriptions =
        { "HOSPITAL PAYMENT", "VEHICLE REPAIR", "HOME REPAIR", "FAMILY EMERGENCY TRANSFER", "DEVICE REPLACEMENT" };
    private static readonly string[] Employers = { "ORION SYSTEMS", "BLUEWAVE LTD", "NOVA LABS", "KESTREL INFRA", "MERIDIAN CO" };

    public static List<SyntheticCustomer> Population(int perPersona, Regime regime, int seed, DateOnly start, DateOnly endExclusive)
    {
        var list = new List<SyntheticCustomer>();
        int i = 0;
        foreach (Persona p in Enum.GetValues<Persona>())
            for (int k = 0; k < perPersona; k++, i++)
                list.Add(Generate($"{regime.Name}-{p.ToString().ToLowerInvariant()}-{k:000}", p, regime, seed * 10_007 + i * 31 + 1, start, endExclusive));
        return list;
    }

    public static SyntheticCustomer Generate(string id, Persona persona, Regime regime, int seed, DateOnly start, DateOnly endExclusive,
                                             double? incomeOverride = null, double? spendMultOverride = null, double? openingMonthsOverride = null)
    {
        var rng = new Random(seed);
        var sp = Specs[persona];
        double income = incomeOverride ?? sp.IncomeMedian * rng.LogNormal(0, sp.IncomeSigma);
        double spendMult = spendMultOverride ?? rng.Uniform(0.8, 1.3); // some customers live close to (or beyond) their means
        double opening = income * (openingMonthsOverride ?? rng.Uniform(1, 6));
        var tx = new List<Txn>();
        string employer = Employers[rng.Next(Employers.Length)];

        bool hasRent = rng.NextDouble() < sp.RentProb, hasEmi = rng.NextDouble() < sp.EmiProb, hasSip = rng.NextDouble() < sp.SipProb;
        bool hasInsurance = rng.NextDouble() < sp.InsuranceProb;
        int insuranceMonth = rng.Next(1, 13);
        double rent = income * sp.RentShare * rng.Uniform(0.8, 1.2), emi = income * sp.EmiShare * rng.Uniform(0.8, 1.2), sip = income * sp.SipShare;
        double discSigma = sp.DiscSigma * regime.VolatilityMult;
        double emergencyRate = sp.EmergencyRate * regime.EmergencyMult;
        double jobHazard = sp.JobLossHazard * regime.JobLossMult;
        double gigDryProb = 0.08 * regime.JobLossMult;
        int unemployedUntil = -1;
        double salary = income;

        int monthIndex = 0;
        for (var m = new DateOnly(start.Year, start.Month, 1); m < endExclusive; m = m.AddMonths(1), monthIndex++)
        {
            int dim = DateTime.DaysInMonth(m.Year, m.Month);
            DateOnly Day(int d) => new(m.Year, m.Month, Math.Min(d, dim));
            void Add(DateOnly d, double amt, string desc, string cat) { if (d >= start && d < endExclusive) tx.Add(new Txn(d, Math.Round(amt), desc, cat)); }

            // Annual raises / indexation.
            if (monthIndex > 0 && m.Month == 4 && persona is Persona.Salaried or Persona.Family or Persona.Young) salary *= 1 + rng.Uniform(0.04, 0.10);
            if (monthIndex > 0 && m.Month == 1 && persona is Persona.Retiree) salary *= 1.03;
            if (monthIndex > 0 && m.Month == 1 && persona is Persona.Gig) salary *= 1.05;

            bool employed = monthIndex >= unemployedUntil;
            if (employed && jobHazard > 0 && rng.NextDouble() < jobHazard) { unemployedUntil = monthIndex + rng.Next(2, 6); employed = false; }

            // ---- income
            if (persona == Persona.Gig)
            {
                double monthIncome = salary * rng.LogNormal(-0.06, 0.35 * regime.VolatilityMult) * (rng.NextDouble() < gigDryProb ? 0.25 : 1.0);
                int payments = rng.Poisson(3) + 1;
                var w = Enumerable.Range(0, payments).Select(_ => rng.Uniform(0.3, 1.0)).ToArray();
                double ws = w.Sum();
                for (int i = 0; i < payments; i++) Add(Day(rng.Next(1, dim + 1)), monthIncome * w[i] / ws, $"CLIENT PAYMENT {rng.Next(100, 999)}", "income");
            }
            else if (employed)
            {
                var payday = Day(1);
                if (payday.DayOfWeek == DayOfWeek.Sunday) payday = payday.AddDays(-2);
                else if (payday.DayOfWeek == DayOfWeek.Saturday) payday = payday.AddDays(-1);
                Add(payday, salary, persona == Persona.Retiree ? "PENSION CREDIT" : $"SALARY CREDIT {employer}", "income");
            }

            // ---- known obligations
            if (hasRent) Add(Day(5), -rent, "RENT TRANSFER", "rent");
            if (hasEmi) Add(Day(7), -emi, "LOAN EMI", "emi");
            if (hasSip && employed) Add(Day(10), -sip, "SIP MUTUAL FUND", "investment");
            Add(Day(15 + rng.Next(-3, 4)), -income * 0.025 * (1 + 0.12 * rng.Normal()), "ELECTRICITY BILL", "utilities");
            Add(Day(20), -Math.Round(income * 0.008 / 10) * 10, "MOBILE POSTPAID", "utilities");
            if (hasInsurance && m.Month == insuranceMonth) Add(Day(12), -income * 0.5, "INSURANCE PREMIUM", "insurance");
            if (persona == Persona.Family && (m.Month == 4 || m.Month == 10)) Add(Day(8), -income * 1.1, "SCHOOL FEES", "education");

            // ---- uncertain spending
            double yearsIn = monthIndex / 12.0;
            double growth = Math.Pow(1.06, yearsIn);
            double festival = m.Month is 10 or 11 ? 1.4 : 1.0;
            double step = regime.StepUpFrom is { } su && m >= su ? 1 + regime.SpendStepUp : 1.0;
            double monthLevel = rng.LogNormal(-0.5 * 0.12 * 0.12, 0.12 * regime.VolatilityMult);
            double target = sp.DiscShare * income * spendMult * growth * festival * step * monthLevel * (employed ? 1 : 0.75);
            double perDay = target / dim;
            for (int d = 1; d <= dim; d++)
            {
                var date = Day(d);
                double wk = date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday ? 1.3 : 0.88;
                int n = rng.Poisson(2);
                for (int i = 0; i < n; i++)
                    Add(date, -perDay * wk / 2 * rng.LogNormal(-0.5 * discSigma * discSigma, discSigma), Merchants[rng.Next(Merchants.Length)], "discretionary");
            }
            // Planned-but-irregular lumps (travel, gadgets): part of normal uncertain spending.
            for (int i = rng.Poisson(sp.LumpRate / 12); i > 0; i--)
                Add(Day(rng.Next(1, dim + 1)), -income * sp.LumpShare * rng.LogNormal(0, 0.4), "CARD TRAVEL BOOKING", "lumpy");

            // ---- shocks
            for (int i = rng.Poisson(emergencyRate / 12); i > 0; i--)
                Add(Day(rng.Next(1, dim + 1)), -income * rng.LogNormal(0, 0.6), EmergencyDescriptions[rng.Next(EmergencyDescriptions.Length)], "emergency");
        }
        tx.Sort((a, b) => a.Date.CompareTo(b.Date));
        return new SyntheticCustomer(id, persona, regime.Name, Math.Round(opening), start, income, tx);
    }
}
