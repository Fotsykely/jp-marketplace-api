using System.Collections.Concurrent;
using JP.Api.Services.Mailing;

namespace JP.Api.IntegrationTests.Infrastructure;

/// <summary>
/// Stands in for the SMTP server in the integration tests: keeps what would have been sent, and lets a
/// test make the sending fail or take time. One instance for the whole run, cleared before each test.
/// </summary>
public class FakeEmailSender : IEmailSender
{
    private readonly ConcurrentQueue<EmailMessage> _sent = new();

    /// <summary>Runs before each "sending": throw to simulate a refusal, await to simulate a slow server.</summary>
    public Func<EmailMessage, Task>? OnSend { get; set; }

    public IReadOnlyList<EmailMessage> Sent => _sent.ToArray();

    public async Task SendAsync(EmailMessage message, CancellationToken ct)
    {
        if (OnSend is not null) await OnSend(message);
        _sent.Enqueue(message);
    }

    public void Reset()
    {
        _sent.Clear();
        OnSend = null;
    }
}
