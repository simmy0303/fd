-- FD maturity value and accrued interest (SQL Server). Used by GET /api/admin/deposits.
-- Parameters: @asOf (date, the business date), @status (nvarchar, NULL = all statuses).
--
-- Interest convention (same as Planner.Core.FdMath, so SQL and C# agree to the paisa):
--   tenor < 6 months : simple interest, principal * rate * actual days / 365
--   tenor >= 6 months: quarterly compounding, principal * ((1 + rate/4)^(months/3) - 1)
-- Accrued interest to date spreads the contracted interest evenly over the term (straight line, actual days),
-- capped at the full interest; paid deposits (matured or closed early) show the interest actually credited.
SELECT d.Id                                   AS DepositId,
       d.CustomerId,
       c.Name                                 AS CustomerName,
       d.ProductCode,
       d.Status,
       d.Principal,
       d.AnnualRate,
       d.TenorMonths,
       d.StartDate,
       d.MaturityDate,
       DATEDIFF(day, d.StartDate, h.HeldUntil)    AS DaysHeld,
       DATEDIFF(day, d.StartDate, d.MaturityDate) AS TermDays,
       x.ComputedInterest,
       d.Principal + x.ComputedInterest       AS ComputedMaturityValue,
       d.MaturityAmount                       AS StoredMaturityValue,
       CASE WHEN d.PaidAmount IS NOT NULL THEN d.PaidAmount - d.Principal
            ELSE CAST(ROUND(d.Interest * DATEDIFF(day, d.StartDate, h.HeldUntil)
                            / NULLIF(DATEDIFF(day, d.StartDate, d.MaturityDate), 0), 2) AS decimal(18, 2))
       END                                    AS AccruedInterestToDate,
       d.PaidAmount
FROM Deposits AS d
JOIN Customers AS c ON c.Id = d.CustomerId
CROSS APPLY (
    -- held until paid out (maturity or early withdrawal), else until the business date, never past maturity
    SELECT CASE WHEN d.PaidOutOn IS NOT NULL THEN d.PaidOutOn WHEN @asOf < d.MaturityDate THEN @asOf ELSE d.MaturityDate END AS HeldUntil
) AS h
CROSS APPLY (
    SELECT CAST(ROUND(
             CASE WHEN d.TenorMonths < 6
                  THEN CAST(d.Principal AS float) * CAST(d.AnnualRate AS float) * DATEDIFF(day, d.StartDate, d.MaturityDate) / 365.0
                  ELSE CAST(d.Principal AS float) * (POWER(1.0e0 + CAST(d.AnnualRate AS float) / 4.0, d.TenorMonths / 3.0e0) - 1.0)
             END, 2) AS decimal(18, 2)) AS ComputedInterest
) AS x
WHERE @status IS NULL OR d.Status = @status
ORDER BY d.MaturityDate, d.Id;
