using Microsoft.EntityFrameworkCore;
using JP.Api.Data;
using JP.Api.Entities;

namespace JP.Api.Services.Mailing;

/// <summary>
/// How the rest of the API asks for a mail to be sent: it does not send anything itself, it puts the mail
/// in the outbox, and the background worker delivers it.
/// </summary>
public interface IEmailOutbox
{
    /// <summary>
    /// Adds the mail to the current unit of work, <b>without saving</b>: the caller's own SaveChanges (or the
    /// transaction it is in) stores it together with the business change. If that change is refused or rolled
    /// back, the mail is never sent.
    /// </summary>
    void Enqueue(Guid? userId, EmailKind kind, string to, EmailContent content);

    /// <summary>Was a mail of this kind queued for this account within this delay? Used to stop a link from being requested in a loop.</summary>
    Task<bool> QueuedRecentlyAsync(Guid userId, EmailKind kind, TimeSpan within, CancellationToken ct);

    /// <summary>Same question for several kinds at once (the welcome mail and a re-sent confirmation carry the same link).</summary>
    Task<bool> QueuedRecentlyAsync(Guid userId, IReadOnlyCollection<EmailKind> kinds, TimeSpan within, CancellationToken ct);
}

public class EmailOutboxService(AppDbContext db) : IEmailOutbox
{
    public void Enqueue(Guid? userId, EmailKind kind, string to, EmailContent content) =>
        db.OutboxEmails.Add(new OutboxEmail
        {
            UserId = userId,
            Kind = kind,
            To = to,
            Subject = content.Subject,
            HtmlBody = content.Html,
            TextBody = content.Text
        });

    public Task<bool> QueuedRecentlyAsync(Guid userId, EmailKind kind, TimeSpan within, CancellationToken ct) =>
        QueuedRecentlyAsync(userId, [kind], within, ct);

    public Task<bool> QueuedRecentlyAsync(Guid userId, IReadOnlyCollection<EmailKind> kinds, TimeSpan within, CancellationToken ct)
    {
        var since = DateTime.UtcNow - within;
        return db.OutboxEmails.AsNoTracking()
            .AnyAsync(m => m.UserId == userId && kinds.Contains(m.Kind) && m.CreatedAt >= since, ct);
    }
}
