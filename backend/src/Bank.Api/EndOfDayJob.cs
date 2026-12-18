namespace Bank.Api;

/// <summary>
/// Scheduled end-of-day processing (ASP.NET Core hosted service): pays matured deposits and accrues/credits savings
/// interest up to the business date. Runs once at startup to catch up, then on a fixed interval. Each run is one
/// idempotent transaction and is recorded in JobRuns; admins can also trigger it (POST /api/admin/jobs/end-of-day).
/// </summary>
public sealed class EndOfDayJob(BankService bank, TimeSpan interval, ILogger<EndOfDayJob> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        using var timer = new PeriodicTimer(interval);
        do
        {
            try
            {
                var r = bank.RunEndOfDay("scheduled");
                log.LogInformation("End-of-day {Date}: {Paid} maturities paid, {Rows} accrual rows, {Credits} interest credits ({Amount})",
                    r.BusinessDate, r.Payouts.Count, r.AccrualRows, r.InterestCredits, r.InterestCredited);
            }
            catch (Exception e) { log.LogError(e, "End-of-day run failed; it will retry at the next interval."); }
        } while (await timer.WaitForNextTickAsync(stop));
    }
}
