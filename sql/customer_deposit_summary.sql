-- Customer-wise deposit summary (SQL Server). Used by GET /api/admin/report.
-- Parameter: @asOf (date, the business date).
-- One row per customer: savings balance, active FDs (count, principal, maturity value, interest accrued so far),
-- savings interest credited to date, total deposits held (savings + active FD principal) and last activity.
SELECT c.Id                                                     AS CustomerId,
       c.Name,
       c.SavingsBalance,
       COUNT(d.Id)                                              AS ActiveFdCount,
       ISNULL(SUM(d.Principal), 0)                              AS ActiveFdPrincipal,
       ISNULL(SUM(d.MaturityAmount), 0)                         AS ActiveFdMaturityValue,
       ISNULL(SUM(CAST(ROUND(d.Interest
                             * DATEDIFF(day, d.StartDate, CASE WHEN @asOf < d.MaturityDate THEN @asOf ELSE d.MaturityDate END)
                             / NULLIF(DATEDIFF(day, d.StartDate, d.MaturityDate), 0), 2) AS decimal(18, 2))), 0)
                                                                AS ActiveFdAccruedInterest,
       ISNULL(ic.Credited, 0)                                   AS SavingsInterestCredited,
       c.SavingsBalance + ISNULL(SUM(d.Principal), 0)           AS TotalDeposits,
       le.LastTransactionDate
FROM Customers AS c
LEFT JOIN Deposits AS d
       ON d.CustomerId = c.Id AND d.Status = 'Active'
LEFT JOIN (SELECT CustomerId, SUM(Amount) AS Credited FROM InterestCredits GROUP BY CustomerId) AS ic
       ON ic.CustomerId = c.Id
LEFT JOIN (SELECT CustomerId, MAX(Date) AS LastTransactionDate FROM LedgerEntries GROUP BY CustomerId) AS le
       ON le.CustomerId = c.Id
GROUP BY c.Id, c.Name, c.SavingsBalance, ic.Credited, le.LastTransactionDate
ORDER BY TotalDeposits DESC, c.Id;
