using JP.Api.Data;
using JP.Api.Entities;
using JP.Api.IntegrationTests.Infrastructure;
using JP.Api.Services.Mailing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace JP.Api.IntegrationTests;

/// <summary>How the rest of the API puts a mail in the outbox, and the anti-spam question.</summary>
public class EmailOutboxServiceTests(IntegrationFixture fixture) : IntegrationTestBase(fixture)
{
    private static readonly EmailContent Content = new("Bienvenue", "<p>Bonjour</p>", "Bonjour");

    [Fact]
    public async Task Enqueue_StoresTheMailOnlyWhenTheCallerSaves()
    {
        var alice = await RegisterUserAsync("alice");
        using (var scope = Fixture.Factory.Services.CreateScope())
        {
            var outbox = scope.ServiceProvider.GetRequiredService<IEmailOutbox>();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

            outbox.Enqueue(alice.Id, EmailKind.Welcome, "alice@example.com", Content);

            // Nothing is written yet: the caller's SaveChanges decides
            Assert.Equal(0, await WithDbAsync(d => d.OutboxEmails.CountAsync()));
            await db.SaveChangesAsync();
        }

        var email = await WithDbAsync(d => d.OutboxEmails.AsNoTracking().SingleAsync());
        Assert.Equal(alice.Id, email.UserId);
        Assert.Equal(EmailKind.Welcome, email.Kind);
        Assert.Equal("alice@example.com", email.To);
        Assert.Equal("Bienvenue", email.Subject);
        Assert.Equal("<p>Bonjour</p>", email.HtmlBody);
        Assert.Equal("Bonjour", email.TextBody);
        Assert.Equal(0, email.Attempts);
        Assert.Null(email.SentAt);
        Assert.True(email.NextAttemptAt <= DateTime.UtcNow); // due at once
    }

    [Fact]
    public async Task Enqueue_WithoutSaving_SendsNothing()
    {
        // The business change was refused: the mail is dropped with the unit of work
        var alice = await RegisterUserAsync("alice");
        using (var scope = Fixture.Factory.Services.CreateScope())
            scope.ServiceProvider.GetRequiredService<IEmailOutbox>()
                .Enqueue(alice.Id, EmailKind.Welcome, "alice@example.com", Content);

        Assert.Equal(0, await WithDbAsync(d => d.OutboxEmails.CountAsync()));
    }

    [Fact]
    public async Task Enqueue_IsRolledBackWithTheTransactionOfTheCaller()
    {
        var alice = await RegisterUserAsync("alice");
        using (var scope = Fixture.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await using var tx = await db.Database.BeginTransactionAsync();
            scope.ServiceProvider.GetRequiredService<IEmailOutbox>()
                .Enqueue(alice.Id, EmailKind.PasswordReset, "alice@example.com", Content);
            await db.SaveChangesAsync();
            await tx.RollbackAsync(); // something later in the same operation failed
        }

        Assert.Equal(0, await WithDbAsync(d => d.OutboxEmails.CountAsync()));
    }

    // ---------- QueuedRecentlyAsync ----------

    private async Task<bool> QueuedRecentlyAsync(Guid userId, EmailKind kind, TimeSpan within)
    {
        using var scope = Fixture.Factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IEmailOutbox>()
            .QueuedRecentlyAsync(userId, kind, within, CancellationToken.None);
    }

    private Task AddQueuedAsync(Guid userId, EmailKind kind, TimeSpan age) =>
        WithDbAsync(async db =>
        {
            db.OutboxEmails.Add(new OutboxEmail
            {
                UserId = userId, Kind = kind, To = "x@example.com", Subject = "s", CreatedAt = DateTime.UtcNow - age
            });
            await db.SaveChangesAsync();
        });

    [Fact]
    public async Task QueuedRecently_IsTrue_ForAMailOfTheSameKindAndAccountInsideTheWindow()
    {
        var alice = await RegisterUserAsync("alice");
        await AddQueuedAsync(alice.Id, EmailKind.PasswordReset, TimeSpan.FromSeconds(30));

        Assert.True(await QueuedRecentlyAsync(alice.Id, EmailKind.PasswordReset, TimeSpan.FromMinutes(2)));
    }

    [Fact]
    public async Task QueuedRecently_IsFalse_ForAnotherKind()
    {
        var alice = await RegisterUserAsync("alice");
        await AddQueuedAsync(alice.Id, EmailKind.PasswordReset, TimeSpan.FromSeconds(30));

        Assert.False(await QueuedRecentlyAsync(alice.Id, EmailKind.ConfirmEmail, TimeSpan.FromMinutes(2)));
    }

    [Fact]
    public async Task QueuedRecently_IsFalse_ForAnotherAccount()
    {
        var alice = await RegisterUserAsync("alice");
        var bob = await RegisterUserAsync("bob");
        await AddQueuedAsync(alice.Id, EmailKind.PasswordReset, TimeSpan.FromSeconds(30));

        Assert.False(await QueuedRecentlyAsync(bob.Id, EmailKind.PasswordReset, TimeSpan.FromMinutes(2)));
    }

    [Fact]
    public async Task QueuedRecently_IsFalse_OnceTheWindowIsOver()
    {
        var alice = await RegisterUserAsync("alice");
        await AddQueuedAsync(alice.Id, EmailKind.PasswordReset, TimeSpan.FromMinutes(10));

        Assert.False(await QueuedRecentlyAsync(alice.Id, EmailKind.PasswordReset, TimeSpan.FromMinutes(2)));
    }

    [Fact]
    public async Task QueuedRecently_CountsAMailAlreadySent()
    {
        // Sent or not, it was asked for recently: that is what limits the requests
        var alice = await RegisterUserAsync("alice");
        await AddQueuedAsync(alice.Id, EmailKind.PasswordReset, TimeSpan.FromSeconds(10));
        await WithDbAsync(db => db.OutboxEmails.ExecuteUpdateAsync(s => s.SetProperty(m => m.SentAt, DateTime.UtcNow)));

        Assert.True(await QueuedRecentlyAsync(alice.Id, EmailKind.PasswordReset, TimeSpan.FromMinutes(2)));
    }

    [Fact]
    public async Task QueuedRecently_WithSeveralKinds_IsTrueWhenAnyOfThemMatches()
    {
        // The welcome mail and a re-sent confirmation carry the same link: one blocks the other
        var alice = await RegisterUserAsync("alice");
        await AddQueuedAsync(alice.Id, EmailKind.Welcome, TimeSpan.FromSeconds(30));

        using var scope = Fixture.Factory.Services.CreateScope();
        var outbox = scope.ServiceProvider.GetRequiredService<IEmailOutbox>();

        Assert.True(await outbox.QueuedRecentlyAsync(
            alice.Id, [EmailKind.Welcome, EmailKind.ConfirmEmail], TimeSpan.FromMinutes(2), CancellationToken.None));
        Assert.False(await outbox.QueuedRecentlyAsync(
            alice.Id, [EmailKind.ConfirmEmail, EmailKind.PasswordReset], TimeSpan.FromMinutes(2), CancellationToken.None));
        Assert.False(await outbox.QueuedRecentlyAsync(
            alice.Id, [EmailKind.Welcome, EmailKind.ConfirmEmail], TimeSpan.FromSeconds(5), CancellationToken.None));
    }
}
