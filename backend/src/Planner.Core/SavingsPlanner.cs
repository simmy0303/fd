namespace Planner.Core;

/// <summary>
/// Advisory planner. Objective: maximise expected gross interest (FD + savings) over the customer's
/// maximum lock-up period, subject to
///   P(liquid balance &lt; customer buffer on any day) ≤ max(α, P_all-liquid),
/// offer limits (min/max per deposit, max deposits per plan), tenor ≤ max lock-up, and a minimum
/// worthwhile gain. Returns money-movement suggestions only; it never books anything.
/// </summary>
public static class SavingsPlanner
{
    private sealed record Scored(LadderOptimizer.Candidate C, LadderOptimizer.Score S);

    public static PlanResult Plan(PlanRequest req, PopulationPriors priors, PlannerOptions? opts = null, CustomerModel? model = null)
    {
        opts ??= PlannerOptions.Default;
        var m = model ?? CustomerModel.Build(req.History, req.AsOf, priors);
        int horizon = Baselines.HorizonDays(req.AsOf, req.MaxLockMonths);
        int len = horizon + 1;
        var declared = req.ExtraExpenses.Where(e => e.Date >= req.AsOf && e.Date.DayNumber - req.AsOf.DayNumber < len).OrderBy(e => e.Date).ToList();
        var effReq = req with { ExtraExpenses = declared };

        bool sparse = m.HistoryDays < opts.MinHistoryDays || m.Blocks.Count < 3;
        string? fallbackReason = sparse && opts.AllowFallback
            ? $"Only {m.HistoryDays} days of transaction history (the forecast needs at least {opts.MinHistoryDays}). Using a conservative fixed rule instead of the scenario model."
            : null;

        var paths = ScenarioEngine.Generate(m, priors, len, declared, opts, opts.Seed, req.ScheduledInflows);
        var allowedProducts = req.Offers.Products.Where(p => p.TenorMonths <= req.MaxLockMonths).ToList();
        var opt = new LadderOptimizer(req.AsOf, req.LiquidBalance, req.MinBuffer, paths, allowedProducts, req.Offers.SavingsRate).WithPaths(paths);
        int k = opt.Products.Length;
        var zero = new double[k];
        var liquid = opt.Evaluate(zero);
        double allowed = Math.Max(req.RiskTolerance, liquid.ShortfallProbability);

        // ---- candidate search -------------------------------------------------------------
        var scored = new List<Scored>();
        double step = Math.Max(1000, Math.Round(req.LiquidBalance / 80 / 1000) * 1000);
        bool anyProduct = k > 0 && req.LiquidBalance >= opt.Products.Min(p => p.MinAmount);
        var patterns = k > 0 ? opt.Patterns(opts.AllowLadders, req.Offers.MaxDepositsPerPlan) : new();
        if (anyProduct)
        {
            for (double total = step; total <= req.LiquidBalance + 1e-6; total += step)
                foreach (var (w, name) in patterns)
                {
                    var a = opt.Allocate(w, total, out _);
                    if (a != null) scored.Add(new(new(a, name), opt.Evaluate(a)));
                }
            if (opts.AlignToObligations && declared.Count > 0)
                foreach (var c in AlignedCandidates(opt, declared, step, req.LiquidBalance, req.Offers.MaxDepositsPerPlan, opts.AllowLadders))
                    scored.Add(new(c, opt.Evaluate(c.Amounts)));
        }

        var feasible = scored.Where(x => x.S.ShortfallProbability <= allowed + 1e-12).ToList();
        Scored? best = feasible.OrderByDescending(x => Math.Round(x.S.Gross))
                               .ThenBy(x => x.C.Count).ThenBy(x => x.C.Locked).FirstOrDefault();
        bool gainTooSmall = best != null && best.S.Gross - liquid.Gross < opts.MinGainAbsolute;

        double[] chosen = best != null && !gainTooSmall ? best.C.Amounts : zero;
        string chosenStructure = best != null && !gainTooSmall ? best.C.Structure : "liquid";

        // ---- fallback / baseline -------------------------------------------------------------
        var baselinePick = Baselines.FixedReserve(m, effReq, 3);
        var baselineAmounts = ToAmounts(opt, baselinePick);
        if (fallbackReason != null)
        {
            chosen = ToAmounts(opt, Baselines.SparseFallback(m, effReq));
            chosenStructure = chosen.Any(x => x > 0) ? "single" : "liquid";
        }

        var preferred = MakeOption(opt, "preferred", fallbackReason != null ? "Recommended (fallback rule)" : "Recommended", chosen, req);
        var allLiquidOpt = MakeOption(opt, "all-liquid", "Keep everything liquid", zero, req);
        var baselineOpt = MakeOption(opt, "baseline", "Rule of thumb: 3-month reserve + one deposit", baselineAmounts, req);

        // Credible alternative: the best plan that earns more by accepting more risk (within +10 pts);
        // otherwise the best feasible plan with a different structure.
        PlanOption? alternative = null, otherStructure = null;
        var prefGross = preferred.ExpectedGrossInterest;
        var higher = scored.Where(x => x.S.ShortfallProbability > allowed && x.S.ShortfallProbability <= allowed + 0.10 && x.S.Gross > prefGross + 1)
                           .OrderByDescending(x => x.S.Gross).FirstOrDefault();
        bool prefIsLadder = chosen.Count(x => x > 0) > 1;
        var other = feasible.Where(x => (x.C.Count > 1) != prefIsLadder && !x.C.Amounts.SequenceEqual(chosen))
                            .OrderByDescending(x => x.S.Gross).FirstOrDefault();
        if (other != null && chosen.Any(x => x > 0))
            otherStructure = MakeOption(opt, "other-structure", prefIsLadder ? "Best single deposit" : "Best ladder", other.C.Amounts, req);
        if (higher != null)
            alternative = MakeOption(opt, "higher-yield", "Higher yield, more risk", higher.C.Amounts, req);
        else if (otherStructure != null)
            alternative = otherStructure with { Key = "alternative" };
        else if (chosen.Any(x => x > 0))
            alternative = allLiquidOpt with { Key = "alternative" };

        // ---- explanation ---------------------------------------------------------------------
        var drivers = new List<Driver>();
        Driver binding;
        if (fallbackReason != null)
            binding = new Driver("sparse-history", "Not enough history for a forecast", fallbackReason,
                new Dictionary<string, double> { ["historyDays"] = m.HistoryDays, ["requiredDays"] = opts.MinHistoryDays });
        else
            binding = ExplainBinding(opt, req, liquid, allowed, chosen, chosenStructure, patterns, step, scored, gainTooSmall, best, opts);
        drivers.Add(binding);
        drivers.AddRange(SecondaryDrivers(opt, req, declared, chosen, liquid, allowed));

        var frontier = Frontier(scored, liquid, allowed);
        var forecasts = new[] { 30, 90, horizon }.Distinct().Where(h => h <= len).Select(h =>
        {
            var c = ScenarioEngine.CumulativeAt(paths, h);
            Array.Sort(c);
            return new ForecastSummary(h, Stats.QuantileSorted(c, 0.05), Stats.QuantileSorted(c, 0.5), Stats.QuantileSorted(c, 0.95), paths.KnownFlows.Take(h).Sum());
        }).ToList();

        var known = m.ActiveStreams.Select(s => new KnownFlow(s.Description, s.IsIncome ? s.TypicalAmount : -s.TypicalAmount, s.PeriodDays,
                        RecurringDetector.Project(s, req.AsOf, req.AsOf.AddDays(400)).Select(x => x.Date).DefaultIfEmpty(req.AsOf).First())).ToList();

        bool drift = opts.UseDriftGuard && m.DriftDetected;
        if (drift && fallbackReason == null)
            drivers.Add(new Driver("recent-drift", "Your recent months look different",
                $"Over the last 3 months your uncertain cash flow ran {Fmt.Inr(-m.RecentShift * m.ResidualOutflowScale)} per month worse than in the same months a year earlier. The forecast therefore weights recent months much more heavily (half-life {opts.DriftHalfLifeDays:0} days) and ignores last year's seasonal pattern.",
                new Dictionary<string, double> { ["recentShiftPerMonth"] = m.RecentShift * m.ResidualOutflowScale, ["halfLifeDays"] = opts.DriftHalfLifeDays }));

        var assumptions = new List<string>
        {
            $"Planning horizon = your maximum lock-up ({req.MaxLockMonths} months, {horizon} days). No deposit may mature after it.",
            $"{opts.Scenarios} simulated daily cash paths. Known recurring flows are projected as detected; uncertain spending is resampled from your own 30-day history blocks (recent months weighted more, {Fmt.Pct(opts.SeasonalMatchProbability, 0)} chance of reusing the same season last year).",
            $"Uncertain outflows grow {Fmt.Pct(opts.OutflowGrowthPerYear, 0)}/yr. Recurring income does not grow.",
            opts.UseShocks
                ? $"Large unexpected expenses: {m.EmergencyRatePerYear:0.00}/yr for you (population {priors.EmergencyRatePerYear:0.00}/yr, shrunk toward your history), typical size {Math.Exp(priors.EmergencyLogMean):0.0}× your monthly outflow ({Fmt.Inr(m.MonthlyOutflow)})."
                : "Shock scenarios disabled.",
            opts.UseShocks && m.ActiveStreams.Any(s => s.IsIncome && s.PeriodDays == 30)
                ? $"Salary/pension can stop: {Fmt.Pct(priors.IncomeInterruptionHazardPerMonth, 2)} chance per month, lasting {priors.InterruptionDurationsMonths.Min():0}–{priors.InterruptionDurationsMonths.Max():0} months (learned from the training population)."
                : "No regular monthly income detected, so income variability comes from your history only.",
            $"Uncertainty multiplier {paths.Dispersion:0.00} (calibrated on held-out 2023 data so 90% ranges cover about 90%).",
            $"Deposits are treated as locked until maturity. Breaking early is possible at a {Fmt.Pct(req.Offers.PrematurePenaltyRate, 1)} rate penalty, but the plan never relies on it.",
            req.ScheduledInflows.Count > 0
                ? $"Existing deposits returning to savings: {string.Join("; ", req.ScheduledInflows.Select(i => $"{Fmt.Inr(i.Amount)} on {Fmt.Date(i.Date)}"))}."
                : "No existing deposits are due back.",
            $"Interest: deposit rates as offered; savings {Fmt.Pct(req.Offers.SavingsRate, 2)} p.a. on the liquid balance; before tax.",
            $"Risk limit: at most {Fmt.Pct(allowed)} of paths may dip below your {Fmt.Inr(req.MinBuffer)} buffer" +
                (allowed > req.RiskTolerance + 1e-9 ? $" (raised from {Fmt.Pct(req.RiskTolerance)} because staying fully liquid already has {Fmt.Pct(liquid.ShortfallProbability)} risk: deposits may not add risk)." : "."),
        };

        return new PlanResult(
            fallbackReason != null ? "fallback-rule" : "scenario-ladder", fallbackReason, req.AsOf, horizon,
            req.LiquidBalance, req.MinBuffer, req.MaxLockMonths, req.RiskTolerance, allowed,
            preferred, alternative, otherStructure, baselineOpt, allLiquidOpt, binding, drivers, frontier, forecasts,
            known.Where(x => x.Amount < 0).ToList(), known.Where(x => x.Amount > 0).ToList(), declared, assumptions,
            paths.Dispersion, m.HistoryDays, opts.Scenarios);
    }

    /// <summary>"your 5.0% limit", or, when raised because staying liquid is already riskier, "the 22.0% search limit (raised from your 5.0% because staying liquid already carries that risk)".</summary>
    private static string LimitPhrase(double allowed, double requested) =>
        allowed > requested + 1e-9
            ? $"the {Fmt.Pct(allowed)} search limit (raised from your requested {Fmt.Pct(requested)} because staying liquid already carries that estimated risk)"
            : $"your {Fmt.Pct(allowed)} limit";

    private static double[] ToAmounts(LadderOptimizer opt, (FdProduct Product, double Amount)? pick)
    {
        var a = new double[opt.Products.Length];
        if (pick is { } p)
        {
            int j = Array.FindIndex(opt.Products, x => x.TenorMonths == p.Product.TenorMonths);
            if (j >= 0) a[j] = p.Amount;
        }
        return a;
    }

    private static IEnumerable<LadderOptimizer.Candidate> AlignedCandidates(
        LadderOptimizer opt, List<PlannedExpense> declared, double step, double balance, int maxDeposits, bool allowLadders)
    {
        int k = opt.Products.Length;
        var bases = new List<double[]>();
        double[] combined = new double[k];
        foreach (var e in declared)
        {
            int day = e.Date.DayNumber - opt.AsOf.DayNumber;
            int j = Array.FindLastIndex(opt.MaturityDay, d => d <= day);
            if (j < 0) continue;
            double rung = Math.Max(opt.Products[j].MinAmount, Math.Ceiling(Math.Abs(e.Amount) / 1000) * 1000);
            var b = new double[k]; b[j] = rung; bases.Add(b);
            combined[j] += rung;
        }
        if (bases.Count > 1) bases.Add(combined);
        foreach (var b in bases)
        {
            if (b.Count(x => x > 0) > maxDeposits || b.Sum() > balance) continue;
            if (opt.Validate(b, out _)) yield return new(b, "aligned");
            for (double rest = step; b.Sum() + rest <= balance + 1e-6; rest += step)
                for (int j = 0; j < k; j++)
                {
                    var a = (double[])b.Clone();
                    a[j] += rest;
                    if (a.Count(x => x > 0) > (allowLadders ? maxDeposits : 1)) continue;
                    if (opt.Validate(a, out _)) yield return new(a, "aligned");
                }
        }
    }

    private static PlanOption MakeOption(LadderOptimizer opt, string key, string label, double[] amounts, PlanRequest req)
    {
        var (s, p95, firstShort, medLow) = opt.EvaluateDetailed(amounts);
        var interest = opt.Interests(amounts);
        var legs = new List<DepositLeg>();
        for (int j = 0; j < amounts.Length; j++)
            if (amounts[j] > 0)
                legs.Add(new DepositLeg(opt.Products[j].Code, opt.Products[j].TenorMonths, opt.Products[j].AnnualRate, amounts[j],
                    FdMath.MaturityDate(req.AsOf, opt.Products[j].TenorMonths), interest[j], amounts[j] + interest[j]));
        double locked = amounts.Sum();
        string summary = legs.Count == 0
            ? $"Keep {Fmt.Inr(req.LiquidBalance)} liquid. Expected savings interest {Fmt.Inr(s.SavingsInterest)} over {req.MaxLockMonths} months; {Fmt.Pct(s.ShortfallProbability)} chance of dipping below your {Fmt.Inr(req.MinBuffer)} buffer."
            : $"Lock {Fmt.Inr(locked)} in {legs.Count} deposit{(legs.Count > 1 ? "s" : "")} and keep {Fmt.Inr(req.LiquidBalance - locked)} liquid. Expected interest {Fmt.Inr(s.Gross)} over {req.MaxLockMonths} months; {Fmt.Pct(s.ShortfallProbability)} chance of dipping below your {Fmt.Inr(req.MinBuffer)} buffer.";
        return new PlanOption(key, label, legs, locked, req.LiquidBalance - locked, s.FdInterest, s.SavingsInterest, s.Gross,
            s.ShortfallProbability, s.MeanDeficitGivenShortfall, p95, firstShort, medLow, summary);
    }

    private static Driver ExplainBinding(
        LadderOptimizer opt, PlanRequest req, LadderOptimizer.Score liquid, double allowed, double[] chosen, string structure,
        List<(double[] Weights, string Name)> patterns, double step, List<Scored> scored, bool gainTooSmall, Scored? best, PlannerOptions opts)
    {
        var v = new Dictionary<string, double> { ["allowedShortfallProbability"] = allowed, ["allLiquidShortfallProbability"] = liquid.ShortfallProbability, ["buffer"] = req.MinBuffer };
        if (opt.Products.Length == 0)
        {
            int shortest = req.Offers.Products.Min(p => p.TenorMonths);
            v["maxLockMonths"] = req.MaxLockMonths; v["shortestTenorMonths"] = shortest;
            return new Driver("lockup-too-short", "Lock-up limit is shorter than any deposit",
                $"Your maximum lock-up is {req.MaxLockMonths} months, and the shortest deposit offered is {shortest} months.", v);
        }
        double minAmt = opt.Products.Min(p => p.MinAmount);
        if (req.LiquidBalance < minAmt)
        {
            v["minimumDeposit"] = minAmt; v["balance"] = req.LiquidBalance;
            return new Driver("below-minimum", "Balance below the minimum deposit",
                $"Your balance {Fmt.Inr(req.LiquidBalance)} is below the {Fmt.Inr(minAmt)} minimum deposit.", v);
        }
        if (chosen.All(x => x == 0))
        {
            if (best == null)
            {
                var safest = scored.OrderBy(x => x.S.ShortfallProbability).ThenBy(x => x.C.Locked).FirstOrDefault();
                string why = "";
                if (safest != null)
                {
                    v["smallestRiskLocked"] = safest.C.Locked; v["smallestRiskShortfallProbability"] = safest.S.ShortfallProbability;
                    var att = opt.ShortfallAttribution(safest.C.Amounts);
                    v["dipShareIncomeInterruption"] = att.Income; v["dipShareLargeExpense"] = att.LargeExpense; v["dipShareOrdinary"] = att.Ordinary;
                    why = LadderOptimizer.DescribeAttribution(att);
                }
                return new Driver("risk-limit", "Any deposit would put your buffer at risk",
                    safest == null ? "No allowed deposit fits your balance." :
                    $"Even the safest option ({LadderOptimizer.Describe(safest.C.Amounts, opt.Products)}) raises the chance of dipping below your {Fmt.Inr(req.MinBuffer)} buffer from {Fmt.Pct(liquid.ShortfallProbability)} to {Fmt.Pct(safest.S.ShortfallProbability)}, above {LimitPhrase(allowed, req.RiskTolerance)}.{why} Staying liquid is the better choice right now.", v);
            }
            v["bestLockedGain"] = best.S.Gross - liquid.Gross; v["minimumGain"] = opts.MinGainAbsolute;
            return new Driver("gain-too-small", "Locking would earn too little to be worth it",
                $"The best safe deposit ({LadderOptimizer.Describe(best.C.Amounts, opt.Products)}) earns only {Fmt.Inr(best.S.Gross - liquid.Gross)} more than staying liquid (threshold {Fmt.Inr(opts.MinGainAbsolute)}).", v);
        }

        double locked = chosen.Sum();
        var current = opt.Evaluate(chosen);
        v["locked"] = locked; v["shortfallProbability"] = current.ShortfallProbability;
        // Neighbour: the same shape with one more step locked.
        double[] weights = chosen.Select(x => x / locked).ToArray();
        var next = opt.Allocate(weights, locked + step, out var violation);
        if (locked + step > req.LiquidBalance)
            return new Driver("balance-exhausted", "Almost all of your balance is already allocated", "Locking more would exceed your balance.", v);
        if (next == null)
        {
            var cap = opt.Products.Where((p, j) => chosen[j] > 0).Max(p => p.MaxAmount);
            v["maxPerDeposit"] = cap; v["maxDeposits"] = req.Offers.MaxDepositsPerPlan;
            return new Driver("offer-limit", "Deposit offer limit reached",
                $"Each deposit is capped at {Fmt.Inr(cap)} ({violation}); with at most {req.Offers.MaxDepositsPerPlan} deposits per plan, that is as much as the offers allow.", v);
        }
        var ns = opt.Evaluate(next);
        v["nextLocked"] = next.Sum(); v["nextShortfallProbability"] = ns.ShortfallProbability; v["step"] = step;
        if (ns.ShortfallProbability > allowed)
        {
            var detail = opt.EvaluateDetailed(next);
            string when = detail.MedianFirstShortfall is { } d ? $" The typical first dip would come around {Fmt.Date(d)}." : "";
            var att = opt.ShortfallAttribution(next);
            v["dipShareIncomeInterruption"] = att.Income; v["dipShareLargeExpense"] = att.LargeExpense; v["dipShareOrdinary"] = att.Ordinary;
            return new Driver("risk-limit", "Your cash buffer limits how much can be locked",
                $"Locking {Fmt.Inr(step)} more ({Fmt.Inr(next.Sum())} in total) would raise the chance of dipping below your {Fmt.Inr(req.MinBuffer)} buffer to {Fmt.Pct(ns.ShortfallProbability)}, above {LimitPhrase(allowed, req.RiskTolerance)} (this plan: {Fmt.Pct(current.ShortfallProbability)}).{when}{LadderOptimizer.DescribeAttribution(att)}", v);
        }
        return new Driver("best-tradeoff", "Best interest within your risk limit",
            $"Among all plans within {LimitPhrase(allowed, req.RiskTolerance)}, this {structure} earns the most.", v);
    }

    private static IEnumerable<Driver> SecondaryDrivers(LadderOptimizer opt, PlanRequest req, List<PlannedExpense> declared, double[] chosen,
                                                        LadderOptimizer.Score liquid, double allowed)
    {
        var longer = req.Offers.Products.Where(p => p.TenorMonths > req.MaxLockMonths).OrderByDescending(p => p.AnnualRate).FirstOrDefault();
        double bestAllowedRate = opt.Products.Length > 0 ? opt.Products.Max(p => p.AnnualRate) : req.Offers.SavingsRate;
        if (longer != null && longer.AnnualRate > bestAllowedRate)
            yield return new Driver("lockup-cap", "Maximum lock-up caps the rate",
                $"A {longer.TenorMonths}-month deposit pays {Fmt.Pct(longer.AnnualRate, 2)}, but your {req.MaxLockMonths}-month lock-up limit keeps the best available rate at {Fmt.Pct(bestAllowedRate, 2)}.",
                new Dictionary<string, double> { ["maxLockMonths"] = req.MaxLockMonths, ["excludedRate"] = longer.AnnualRate, ["bestAllowedRate"] = bestAllowedRate });

        if (chosen.Count(x => x > 0) >= req.Offers.MaxDepositsPerPlan)
            yield return new Driver("max-deposits", "Uses the maximum number of deposits",
                $"The offer allows at most {req.Offers.MaxDepositsPerPlan} deposits per plan.", new Dictionary<string, double> { ["maxDeposits"] = req.Offers.MaxDepositsPerPlan });

        foreach (var e in declared)
        {
            int day = e.Date.DayNumber - opt.AsOf.DayNumber;
            var maturing = Enumerable.Range(0, chosen.Length).Where(j => chosen[j] > 0 && opt.MaturityDay[j] <= day).ToList();
            double before = maturing.Sum(j => chosen[j]);
            string detail = maturing.Count > 0
                ? $"{Fmt.Inr(before)} in {string.Join(", ", maturing.Select(j => opt.Products[j].Code))} matures on {Fmt.Date(opt.AsOf.AddDays(opt.MaturityDay[maturing.Max()]))}, before {e.Label} ({Fmt.Inr(e.Amount)} on {Fmt.Date(e.Date)}), so that money earns interest until it is needed."
                : $"{e.Label} ({Fmt.Inr(e.Amount)} on {Fmt.Date(e.Date)}) is covered from the liquid balance; no deposit matures before it.";
            yield return new Driver("declared-expense", $"Planned: {e.Label}", detail,
                new Dictionary<string, double> { ["amount"] = e.Amount, ["daysAway"] = day, ["maturingBefore"] = before });
        }

        yield return new Driver("buffer", "Your minimum cash buffer",
            $"Staying fully liquid, there is a {Fmt.Pct(liquid.ShortfallProbability)} chance your balance dips below {Fmt.Inr(req.MinBuffer)} within {req.MaxLockMonths} months anyway.",
            new Dictionary<string, double> { ["buffer"] = req.MinBuffer, ["allLiquidShortfallProbability"] = liquid.ShortfallProbability, ["allowed"] = allowed });
    }

    private static List<FrontierPoint> Frontier(List<Scored> scored, LadderOptimizer.Score liquid, double allowed)
    {
        var pts = new List<FrontierPoint> { new(0, liquid.Gross, liquid.ShortfallProbability, liquid.ShortfallProbability <= allowed, "liquid") };
        double bestGross = liquid.Gross;
        foreach (var x in scored.OrderBy(x => x.S.ShortfallProbability).ThenByDescending(x => x.S.Gross))
        {
            if (x.S.Gross <= bestGross + 1) continue;
            bestGross = x.S.Gross;
            pts.Add(new(x.C.Locked, x.S.Gross, x.S.ShortfallProbability, x.S.ShortfallProbability <= allowed + 1e-12, x.C.Structure));
        }
        if (pts.Count <= 40) return pts;
        var thinned = new List<FrontierPoint>();
        for (int i = 0; i < 40; i++) thinned.Add(pts[(int)Math.Round(i * (pts.Count - 1) / 39.0)]);
        return thinned.Distinct().ToList();
    }
}
