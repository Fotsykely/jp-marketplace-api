using Microsoft.Extensions.Options;

namespace JP.Api.Services.Mailing;

// Same shape as ReservationExpiryWorker: a BackgroundService lives for the whole life of the app and is a
// singleton, but the DbContext is scoped, so each cycle creates its own scope.
public class EmailOutboxWorker(
    IServiceScopeFactory scopeFactory,
    IOptions<EmailOutboxOptions> options,
    IOptions<EmailOptions> email,
    ILogger<EmailOutboxWorker> logger) : BackgroundService
{
    private static readonly TimeSpan PurgeEvery = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (string.IsNullOrWhiteSpace(email.Value.Smtp.Host))
            logger.LogWarning("Email:Smtp:Host is not set: e-mails are queued but cannot be delivered");

        using var timer = new PeriodicTimer(options.Value.PollInterval);
        var nextPurge = DateTime.UtcNow;

        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                var processor = scope.ServiceProvider.GetRequiredService<EmailOutboxProcessor>();

                var sent = await processor.ProcessBatchAsync(stoppingToken);
                if (sent > 0)
                    logger.LogInformation("Sent {Count} e-mail(s)", sent);

                if (DateTime.UtcNow >= nextPurge)
                {
                    var removed = await processor.PurgeOldAsync(stoppingToken);
                    nextPurge = DateTime.UtcNow + PurgeEvery;
                    if (removed > 0)
                        logger.LogInformation("Deleted {Count} old e-mail journal line(s)", removed);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break; // normal shutdown
            }
            catch (Exception ex)
            {
                // A transient error (database down...) must not kill the loop for good
                logger.LogError(ex, "E-mail outbox cycle failed");
            }
        }
    }
}
