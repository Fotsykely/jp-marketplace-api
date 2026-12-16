using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using JP.Api.Data;
using JP.Api.Entities;

namespace JP.Api.Services.Mailing;

/// <summary>
/// One cycle of the outbox: take the mails that are due, send them one by one, note the result.
/// Scoped (it uses the DbContext): the worker creates a scope for each cycle, like a request would.
/// </summary>
public class EmailOutboxProcessor(
    AppDbContext db,
    IEmailSender sender,
    IOptions<EmailOutboxOptions> options,
    ILogger<EmailOutboxProcessor> logger)
{
    // While a mail is being sent it is "leased": pushed this far ahead so no other worker takes it.
    // If the process dies mid-send, the lease runs out and the mail is tried again (at least once, never lost).
    private static readonly TimeSpan Lease = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromHours(1);
    private const int MaxErrorLength = 1000;

    /// <summary>Takes up to BatchSize due mails and sends them. Returns how many were sent.</summary>
    public async Task<int> ProcessBatchAsync(CancellationToken ct)
    {
        var sent = 0;
        foreach (var email in await ClaimAsync(ct))
        {
            if (await TrySendAsync(email, ct)) sent++;
        }
        return sent;
    }

    /// <summary>Deletes the journal lines (sent or abandoned) older than the retention. Mails still waiting are never deleted.</summary>
    public async Task<int> PurgeOldAsync(CancellationToken ct)
    {
        var settings = options.Value;
        var cutoff = DateTime.UtcNow - settings.Retention;
        var maxAttempts = settings.MaxAttempts;
        return await db.OutboxEmails
            .Where(m => m.CreatedAt < cutoff && (m.SentAt != null || m.Attempts >= maxAttempts))
            .ExecuteDeleteAsync(ct);
    }

    // The claim is a short transaction: lock the due rows, mark them as taken, commit. The (slow) sending
    // happens afterwards, outside of any lock.
    private async Task<List<OutboxEmail>> ClaimAsync(CancellationToken ct)
    {
        var settings = options.Value;
        var now = DateTime.UtcNow;
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        // FOR UPDATE SKIP LOCKED: if another instance is claiming at the same moment, it takes other rows
        // instead of waiting, so two workers never get the same mail.
        var due = await db.OutboxEmails
            .FromSql($"""
                SELECT * FROM "OutboxEmails"
                WHERE "SentAt" IS NULL AND "Attempts" < {settings.MaxAttempts} AND "NextAttemptAt" <= {now}
                ORDER BY "NextAttemptAt"
                LIMIT {settings.BatchSize}
                FOR UPDATE SKIP LOCKED
                """)
            .ToListAsync(ct);

        foreach (var email in due)
        {
            email.Attempts++;
            email.NextAttemptAt = now + Lease;
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return due;
    }

    private async Task<bool> TrySendAsync(OutboxEmail email, CancellationToken ct)
    {
        try
        {
            await sender.SendAsync(new EmailMessage(email.To, email.Subject, email.HtmlBody, email.TextBody), ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw; // the app is shutting down: the lease will give the mail back
        }
        catch (Exception ex)
        {
            await RecordFailureAsync(email, ex, ct);
            return false;
        }

        email.SentAt = DateTime.UtcNow;
        email.LastError = null;
        // The one-time links are no use any more, and must not stay in the database
        email.HtmlBody = null;
        email.TextBody = null;
        await db.SaveChangesAsync(ct);
        return true;
    }

    private async Task RecordFailureAsync(OutboxEmail email, Exception ex, CancellationToken ct)
    {
        var settings = options.Value;
        var error = $"{ex.GetType().Name}: {ex.Message}";
        email.LastError = error.Length <= MaxErrorLength ? error : error[..MaxErrorLength];

        var abandoned = email.Attempts >= settings.MaxAttempts;
        if (abandoned)
        {
            email.HtmlBody = null; // nobody will send it: do not keep its links either
            email.TextBody = null;
        }
        else
        {
            email.NextAttemptAt = DateTime.UtcNow + RetryDelay(email.Attempts, settings.RetryBaseDelay);
        }
        await db.SaveChangesAsync(ct);

        // The kind and the id are enough to investigate: never the address or the content
        if (abandoned)
            logger.LogError(ex, "E-mail {EmailId} ({Kind}) abandoned after {Attempts} attempts", email.Id, email.Kind, email.Attempts);
        else
            logger.LogWarning(ex, "E-mail {EmailId} ({Kind}) failed, attempt {Attempts} of {Max}", email.Id, email.Kind, email.Attempts, settings.MaxAttempts);
    }

    /// <summary>Base delay after the first failure, then twice more each time, never more than an hour.</summary>
    public static TimeSpan RetryDelay(int attempts, TimeSpan baseDelay)
    {
        var factor = 1L << Math.Clamp(attempts - 1, 0, 20);
        var ticks = baseDelay.Ticks > MaxRetryDelay.Ticks / factor ? MaxRetryDelay.Ticks : baseDelay.Ticks * factor;
        return TimeSpan.FromTicks(Math.Min(ticks, MaxRetryDelay.Ticks));
    }
}
