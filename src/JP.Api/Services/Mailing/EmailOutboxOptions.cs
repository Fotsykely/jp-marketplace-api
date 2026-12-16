namespace JP.Api.Services.Mailing;

/// <summary>Bound to the "EmailOutbox" section of appsettings. TimeSpans are written days.hh:mm:ss ("30.00:00:00" = 30 days).</summary>
public class EmailOutboxOptions
{
    public const string SectionName = "EmailOutbox";

    /// <summary>How often the background worker looks for mails to send.</summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>Most mails taken in one cycle.</summary>
    public int BatchSize { get; set; } = 20;

    /// <summary>A mail that failed this many times is abandoned.</summary>
    public int MaxAttempts { get; set; } = 5;

    /// <summary>Wait after the first failure; doubled after each following one (up to one hour).</summary>
    public TimeSpan RetryBaseDelay { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>How long a sent or abandoned mail stays in the journal before it is deleted.</summary>
    public TimeSpan Retention { get; set; } = TimeSpan.FromDays(30);
}
