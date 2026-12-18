using Microsoft.EntityFrameworkCore;

namespace Bank.Api;

/// <summary>
/// Sends queued customer alerts (Notifications outbox) by e-mail to the address on the customer's sign-in. At-least-once:
/// a row is marked sent only after the mail server accepted it; failures retry up to 5 times, then stay as failed.
/// </summary>
public sealed class NotificationSender(BankService bank, SmtpEmailSender mail, TimeSpan interval, ILogger<NotificationSender> log) : BackgroundService
{
    public const int MaxAttempts = 5;

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        using var timer = new PeriodicTimer(interval);
        do
        {
            try { await SendPendingAsync(stop); }
            catch (Exception e) when (e is not OperationCanceledException) { log.LogError(e, "Sending alerts failed; retrying at the next interval."); }
        } while (await timer.WaitForNextTickAsync(stop));
    }

    public async Task<int> SendPendingAsync(CancellationToken stop = default)
    {
        using var db = bank.NewDb();
        // Claim a batch atomically so several app instances never send the same alert. A claim older than
        // 10 minutes (instance died mid-send) is taken over; that is the at-least-once case.
        // Explicit READ COMMITTED: a pooled connection can carry SERIALIZABLE from an earlier ledger write, and the
        // database uses read-committed snapshot, where READPAST needs READCOMMITTEDLOCK.
        List<long> ids;
        using (var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, stop))
        {
            ids = db.Database.SqlQueryRaw<long>("""
            UPDATE TOP (50) Notifications WITH (UPDLOCK, READPAST, ROWLOCK, READCOMMITTEDLOCK)
            SET Status = 'sending', SentUtc = SYSUTCDATETIME()
            OUTPUT inserted.Id AS Value
            WHERE Status = 'pending' OR (Status = 'sending' AND SentUtc < DATEADD(minute, -10, SYSUTCDATETIME()))
            """).AsEnumerable().ToList();
            await tx.CommitAsync(stop);
        }
        if (ids.Count == 0) return 0;
        var batch = await db.Notifications.Where(n => ids.Contains(n.Id)).OrderBy(n => n.Id).ToListAsync(stop);
        int sent = 0;
        foreach (var n in batch)
        {
            var to = await db.Users.Where(u => u.CustomerId == n.CustomerId).Select(u => new { u.Email, u.DisplayName }).FirstOrDefaultAsync(stop);
            if (string.IsNullOrEmpty(to?.Email)) { n.Status = "skipped"; n.SentUtc = null; n.LastError = "no e-mail address on file"; }
            else
            {
                try
                {
                    await mail.SendAsync(to.Email, $"{Accounts.Issuer}: {n.Subject}",
                        $"Dear {to.DisplayName},\n\n{n.Body}\n\n{Accounts.Issuer} never asks for your password, OTP or recovery codes by e-mail or phone.\nThis is an automatic message about account {n.CustomerId}.\n");
                    n.Status = "sent"; n.SentUtc = DateTime.UtcNow; sent++;
                }
                catch (Exception e)
                {
                    n.Attempts++; n.LastError = e.Message.Length > 500 ? e.Message[..500] : e.Message;
                    n.Status = n.Attempts >= MaxAttempts ? "failed" : "pending"; n.SentUtc = null;
                    log.LogWarning("Alert {Id} to customer {Customer} failed (attempt {Attempt}): {Error}", n.Id, n.CustomerId, n.Attempts, e.Message);
                }
            }
            await db.SaveChangesAsync(stop);
        }
        return sent;
    }
}
