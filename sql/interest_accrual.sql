-- Daily savings-interest accrual (SQL Server). Run by the end-of-day job (BankService.AccrueSavingsInterest)
-- for one date range at a time, inside the job's transaction. Parameters: @from, @to (date).
--
-- For every customer and every day in [@from, @to]:
--   closing balance = current savings balance minus every ledger entry dated after that day
--   rate            = savings rate of the newest rate card in force on that day
--   amount          = closing balance * rate / 365, kept to 6 decimals (credited monthly, rounded to paise)
-- Re-running a range inserts nothing twice (NOT EXISTS + primary key on CustomerId, AccrualDate).
WITH days AS (
    SELECT CAST(@from AS date) AS AccrualDate
    UNION ALL
    SELECT DATEADD(day, 1, AccrualDate) FROM days WHERE AccrualDate < @to
)
INSERT INTO SavingsAccruals (CustomerId, AccrualDate, ClosingBalance, AnnualRate, Amount)
SELECT c.Id,
       d.AccrualDate,
       b.ClosingBalance,
       r.SavingsRate,
       ROUND(b.ClosingBalance * r.SavingsRate / 365.0, 6)
FROM Customers AS c
CROSS JOIN days AS d
CROSS APPLY (
    SELECT c.SavingsBalance - ISNULL(SUM(e.Amount), 0) AS ClosingBalance
    FROM LedgerEntries AS e
    WHERE e.CustomerId = c.Id AND e.Date > d.AccrualDate
) AS b
CROSS APPLY (
    SELECT TOP (1) rc.SavingsRate
    FROM RateCards AS rc
    WHERE rc.EffectiveFrom <= d.AccrualDate
    ORDER BY rc.Version DESC
) AS r
WHERE b.ClosingBalance > 0
  AND NOT EXISTS (SELECT 1 FROM SavingsAccruals AS a WHERE a.CustomerId = c.Id AND a.AccrualDate = d.AccrualDate)
OPTION (MAXRECURSION 1000);
