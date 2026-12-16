using JP.Api.Entities;
using JP.Api.IntegrationTests.Infrastructure;
using JP.Api.Services.Mailing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace JP.Api.IntegrationTests;

/// <summary>
/// The outbox cycle against a real database and a fake SMTP server. The test factory uses
/// BatchSize 3 and MaxAttempts 3, so the batch and "gives up" cases need only a few rows.
/// </summary>
public class EmailOutboxProcessorTests(IntegrationFixture fixture) : IntegrationTestBase(fixture)
{
    private FakeEmailSender Sender => Fixture.Factory.EmailSender;

    private static readonly DateTime LongAgo = DateTime.UtcNow.AddDays(-31);

    /// <summary>Adds a mail straight in the outbox. Due now unless told otherwise.</summary>
    private Task<Guid> AddEmailAsync(
        string subject = "Sujet", DateTime? nextAttemptAt = null, int attempts = 0,
        DateTime? createdAt = null, DateTime? sentAt = null) =>
        WithDbAsync(async db =>
        {
            var email = new OutboxEmail
            {
                Kind = EmailKind.Welcome, To = "alice@example.com", Subject = subject,
                HtmlBody = "<p>Bonjour</p>", TextBody = "Bonjour",
                NextAttemptAt = nextAttemptAt ?? DateTime.UtcNow.AddMinutes(-1),
                Attempts = attempts, CreatedAt = createdAt ?? DateTime.UtcNow, SentAt = sentAt
            };
            db.OutboxEmails.Add(email);
            await db.SaveChangesAsync();
            return email.Id;
        });

    private Task<OutboxEmail> GetAsync(Guid id) =>
        WithDbAsync(db => db.OutboxEmails.AsNoTracking().SingleAsync(m => m.Id == id));

    private Task MakeDueAsync(Guid id) =>
        WithDbAsync(db => db.OutboxEmails.Where(m => m.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.NextAttemptAt, DateTime.UtcNow.AddMinutes(-1))));

    private async Task<int> RunAsync()
    {
        using var scope = Fixture.Factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<EmailOutboxProcessor>().ProcessBatchAsync(CancellationToken.None);
    }

    private async Task<int> PurgeAsync()
    {
        using var scope = Fixture.Factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<EmailOutboxProcessor>().PurgeOldAsync(CancellationToken.None);
    }

    // ---------- Sending ----------

    [Fact]
    public async Task ADueMail_IsSent_AndItsContentIsErased()
    {
        var id = await AddEmailAsync("Bienvenue");

        var sent = await RunAsync();

        Assert.Equal(1, sent);
        var message = Assert.Single(Sender.Sent);
        Assert.Equal("alice@example.com", message.To);
        Assert.Equal("Bienvenue", message.Subject);
        Assert.Equal("<p>Bonjour</p>", message.Html);
        Assert.Equal("Bonjour", message.Text);

        var email = await GetAsync(id);
        Assert.NotNull(email.SentAt);
        Assert.Equal(1, email.Attempts);
        Assert.Null(email.LastError);
        // The links in it are one-time secrets: only the journal line stays
        Assert.Null(email.HtmlBody);
        Assert.Null(email.TextBody);
    }

    [Fact]
    public async Task AMailForTheFuture_IsLeftAlone()
    {
        var id = await AddEmailAsync(nextAttemptAt: DateTime.UtcNow.AddMinutes(10));

        var sent = await RunAsync();

        Assert.Equal(0, sent);
        Assert.Empty(Sender.Sent);
        Assert.Equal(0, (await GetAsync(id)).Attempts);
    }

    [Fact]
    public async Task ASentMail_IsNeverSentTwice()
    {
        await AddEmailAsync();

        await RunAsync();
        await RunAsync();

        Assert.Single(Sender.Sent);
    }

    [Fact]
    public async Task ACycle_TakesAtMostOneBatch()
    {
        for (var i = 1; i <= 5; i++) await AddEmailAsync($"Mail {i}");

        Assert.Equal(3, await RunAsync()); // BatchSize is 3 in the tests
        Assert.Equal(2, await RunAsync());
        Assert.Equal(0, await RunAsync());
        Assert.Equal(5, Sender.Sent.Select(m => m.Subject).Distinct().Count());
    }

    [Fact]
    public async Task TheOldestDueMailsGoFirst()
    {
        await AddEmailAsync("recent", nextAttemptAt: DateTime.UtcNow.AddMinutes(-1));
        await AddEmailAsync("oldest", nextAttemptAt: DateTime.UtcNow.AddMinutes(-30));
        await AddEmailAsync("older", nextAttemptAt: DateTime.UtcNow.AddMinutes(-10));
        await AddEmailAsync("last", nextAttemptAt: DateTime.UtcNow.AddMinutes(-1).AddSeconds(1));

        await RunAsync(); // three of the four

        // In the order they were waiting, and the fourth one is left for the next cycle
        Assert.Equal(["oldest", "older", "recent"], Sender.Sent.Select(m => m.Subject));
    }

    [Fact]
    public async Task WhileAMailIsBeingSent_ItIsLeasedAndNoOtherCycleTakesIt()
    {
        var id = await AddEmailAsync();
        var insideSend = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        Sender.OnSend = async _ => { insideSend.SetResult(); await release.Task; };

        var first = RunAsync();          // blocks inside the "SMTP server"
        await insideSend.Task;
        var concurrent = await RunAsync(); // another cycle, meanwhile
        release.SetResult();
        var firstResult = await first;

        Assert.Equal(0, concurrent);
        Assert.Equal(1, firstResult);
        Assert.Single(Sender.Sent);
        Assert.Equal(1, (await GetAsync(id)).Attempts);
    }

    [Fact]
    public async Task SeveralWorkersAtOnce_NeverSendTheSameMailTwice()
    {
        for (var i = 1; i <= 8; i++) await AddEmailAsync($"Mail {i}");
        Sender.OnSend = _ => Task.Delay(40); // a slow server makes the cycles overlap

        await Task.WhenAll(RunAsync(), RunAsync(), RunAsync());
        await RunAsync(); // whatever a cycle left behind

        var subjects = Sender.Sent.Select(m => m.Subject).ToList();
        Assert.Equal(8, subjects.Count);
        Assert.Equal(8, subjects.Distinct().Count());
    }

    // ---------- Failures ----------

    [Fact]
    public async Task AFailedMail_KeepsItsContent_RecordsWhy_AndWaitsBeforeTheNextAttempt()
    {
        var id = await AddEmailAsync();
        Sender.OnSend = _ => throw new IOException("SMTP server unreachable");

        var sent = await RunAsync();

        Assert.Equal(0, sent);
        var email = await GetAsync(id);
        Assert.Null(email.SentAt);
        Assert.Equal(1, email.Attempts);
        Assert.Contains("SMTP server unreachable", email.LastError);
        Assert.NotNull(email.HtmlBody); // still needed for the next attempt
        // The base delay is one minute after the first failure
        Assert.InRange(email.NextAttemptAt, DateTime.UtcNow.AddSeconds(50), DateTime.UtcNow.AddSeconds(70));
    }

    [Fact]
    public async Task AFailedMail_IsNotTriedAgainBeforeItsDelay_ThenIsSent()
    {
        var id = await AddEmailAsync();
        Sender.OnSend = _ => throw new IOException("down");
        await RunAsync();
        Sender.Reset(); // the server is back

        Assert.Equal(0, await RunAsync()); // too early
        Assert.Empty(Sender.Sent);

        await MakeDueAsync(id);
        Assert.Equal(1, await RunAsync());

        var email = await GetAsync(id);
        Assert.NotNull(email.SentAt);
        Assert.Equal(2, email.Attempts);
        Assert.Null(email.LastError); // the error of the first attempt is gone
        Assert.Single(Sender.Sent);
    }

    [Fact]
    public async Task OneFailingMail_DoesNotStopTheOthersOfTheBatch()
    {
        await AddEmailAsync("bad");
        await AddEmailAsync("good");
        Sender.OnSend = message => message.Subject == "bad" ? throw new IOException("rejected") : Task.CompletedTask;

        var sent = await RunAsync();

        Assert.Equal(1, sent);
        Assert.Equal("good", Assert.Single(Sender.Sent).Subject);
    }

    [Fact]
    public async Task AMailThatKeepsFailing_IsAbandoned_AndItsContentIsErased()
    {
        var id = await AddEmailAsync();
        Sender.OnSend = _ => throw new IOException("still down");

        for (var attempt = 1; attempt <= 3; attempt++) // MaxAttempts is 3 in the tests
        {
            await RunAsync();
            await MakeDueAsync(id);
        }

        var email = await GetAsync(id);
        Assert.Equal(3, email.Attempts);
        Assert.Null(email.SentAt);
        Assert.Contains("still down", email.LastError);
        Assert.Null(email.HtmlBody); // nobody will send it: its links must not stay in the database
        Assert.Null(email.TextBody);

        Sender.Reset(); // even with a healthy server, it is not tried any more
        Assert.Equal(0, await RunAsync());
        Assert.Empty(Sender.Sent);
    }

    [Fact]
    public async Task TheRecordedError_IsCutToWhatTheColumnHolds()
    {
        var id = await AddEmailAsync();
        Sender.OnSend = _ => throw new IOException(new string('x', 5000));

        await RunAsync();

        Assert.Equal(1000, (await GetAsync(id)).LastError!.Length);
    }

    // ---------- Journal ----------

    [Fact]
    public async Task Purge_DeletesOldSentAndAbandonedMails_ButNeverAMailStillWaiting()
    {
        var oldSent = await AddEmailAsync(createdAt: LongAgo, sentAt: LongAgo);
        var oldAbandoned = await AddEmailAsync(createdAt: LongAgo, attempts: 3);
        var oldButWaiting = await AddEmailAsync(createdAt: LongAgo, attempts: 1);
        var recentSent = await AddEmailAsync(sentAt: DateTime.UtcNow);

        var removed = await PurgeAsync();

        Assert.Equal(2, removed);
        var remaining = await WithDbAsync(db => db.OutboxEmails.Select(m => m.Id).ToListAsync());
        Assert.DoesNotContain(oldSent, remaining);
        Assert.DoesNotContain(oldAbandoned, remaining);
        Assert.Contains(oldButWaiting, remaining);
        Assert.Contains(recentSent, remaining);
    }

    [Fact]
    public async Task DeletingAnAccount_KeepsItsMailsInTheJournal()
    {
        var alice = await RegisterUserAsync("alice");
        await WithDbAsync(async db =>
        {
            db.OutboxEmails.Add(new OutboxEmail { UserId = alice.Id, Kind = EmailKind.Welcome, To = "a@example.com", Subject = "s" });
            await db.SaveChangesAsync();
        });

        await WithDbAsync(async db =>
        {
            db.Users.RemoveRange(db.Users);
            await db.SaveChangesAsync();
        });

        var email = await WithDbAsync(db => db.OutboxEmails.AsNoTracking().SingleAsync());
        Assert.Null(email.UserId);
    }
}
