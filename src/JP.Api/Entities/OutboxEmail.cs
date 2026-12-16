namespace JP.Api.Entities;

/// <summary>
/// An e-mail waiting to be sent (or already sent: the row stays as a journal).
/// It is written in the same transaction as the business change that triggers it, then a background
/// worker sends it. So a refused action never sends a mail, and a mail is not lost when the SMTP
/// server is down: it is tried again later.
/// </summary>
public class OutboxEmail
{
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>The account this mail is about. Kept for the anti-spam check; null if the account is deleted.</summary>
    public Guid? UserId { get; set; }

    public EmailKind Kind { get; set; }
    public string To { get; set; } = "";
    public string Subject { get; set; } = "";

    /// <summary>
    /// The content holds one-time links (reset, confirmation): it is erased once the mail is sent,
    /// and the row stays as a journal without it. Null after sending.
    /// </summary>
    public string? HtmlBody { get; set; }
    public string? TextBody { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>Not tried before this moment. While a worker is sending the mail, it is pushed a few minutes ahead (a lease).</summary>
    public DateTime NextAttemptAt { get; set; } = DateTime.UtcNow;

    /// <summary>Number of attempts started so far. A mail that reaches the maximum without success is abandoned.</summary>
    public int Attempts { get; set; }

    /// <summary>When the SMTP server accepted the mail. Null while it still has to be sent (or was abandoned).</summary>
    public DateTime? SentAt { get; set; }

    /// <summary>Why the last attempt failed.</summary>
    public string? LastError { get; set; }
}
