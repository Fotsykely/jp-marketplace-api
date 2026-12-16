using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using JP.Api.Dtos;
using JP.Api.Entities;
using JP.Api.IntegrationTests.Infrastructure;
using JP.Api.Services.Mailing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.AspNetCore.Identity;

namespace JP.Api.IntegrationTests;

/// <summary>"Mot de passe oublié": the mail with the link, then the new password.</summary>
public class PasswordResetTests(IntegrationFixture fixture) : IntegrationTestBase(fixture)
{
    private const string OldPassword = "Password123!";
    private const string NewPassword = "N3w-Passw0rd!";

    private Task<HttpResponseMessage> ForgotAsync(string email) =>
        CreateClient().PostAsJsonAsync("/api/auth/forgot-password", new ForgotPasswordRequest(email), Json);

    private Task<HttpResponseMessage> ResetAsync(Guid userId, string token, string password) =>
        CreateClient().PostAsJsonAsync("/api/auth/reset-password", new ResetPasswordRequest(userId, token, password), Json);

    private Task<HttpResponseMessage> LoginAsync(string login, string password) =>
        CreateClient().PostAsJsonAsync("/api/auth/login", new LoginRequest(login, password), Json);

    private Task<List<OutboxEmail>> MailsAsync(EmailKind kind) =>
        WithDbAsync(db => db.OutboxEmails.AsNoTracking().Where(m => m.Kind == kind).OrderBy(m => m.CreatedAt).ToListAsync());

    /// <summary>The link of the latest reset mail, read the way the person (and the front end) would: from the mail.</summary>
    private async Task<(Uri Url, Guid UserId, string Token)> LatestResetLinkAsync()
    {
        var mail = (await MailsAsync(EmailKind.PasswordReset)).Last();
        var url = new Uri(Regex.Match(mail.TextBody!, @"https?://\S+").Value);
        var query = QueryHelpers.ParseQuery(url.Query);
        return (url, Guid.Parse(query["uid"]!), query["token"]!);
    }

    // ---------- forgot-password ----------

    [Fact]
    public async Task Forgot_ForAnExistingAccount_Returns204_AndQueuesAMailWithTheLink()
    {
        var alice = await RegisterUserAsync("alice");

        var response = await ForgotAsync("alice@example.com");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var mail = Assert.Single(await MailsAsync(EmailKind.PasswordReset));
        Assert.Equal("alice@example.com", mail.To);
        Assert.Equal(alice.Id, mail.UserId);
        Assert.Equal("Réinitialise ton mot de passe", mail.Subject);
        Assert.Contains("alice", mail.TextBody);
        Assert.Contains("1 heure", mail.TextBody);

        var (url, userId, token) = await LatestResetLinkAsync();
        Assert.StartsWith("http://localhost:3000/mot-de-passe/nouveau?", url.ToString());
        Assert.Equal(alice.Id, userId);
        // URL-safe: no "+", "/" or "=" that a mail client or a browser could mangle
        Assert.DoesNotContain('+', token);
        Assert.DoesNotContain('/', token);
        Assert.DoesNotContain('=', token);
    }

    [Fact]
    public async Task Forgot_TheMailIsDelivered_ThroughTheOutboxWorker()
    {
        await RegisterUserAsync("alice");
        await ForgotAsync("alice@example.com");

        using var scope = Fixture.Factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<EmailOutboxProcessor>().ProcessBatchAsync(CancellationToken.None);

        var sent = Assert.Single(Fixture.Factory.EmailSender.Sent);
        Assert.Equal("alice@example.com", sent.To);
        Assert.Contains("mot-de-passe/nouveau", sent.Html);
    }

    [Fact]
    public async Task Forgot_ForAnUnknownAddress_Returns204_AndQueuesNothing()
    {
        await RegisterUserAsync("alice");

        var response = await ForgotAsync("nobody@example.com");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Empty(await MailsAsync(EmailKind.PasswordReset));
    }

    [Fact]
    public async Task Forgot_AnswersTheSameWayWhetherTheAccountExistsOrNot()
    {
        await RegisterUserAsync("alice");

        var known = await ForgotAsync("alice@example.com");
        var unknown = await ForgotAsync("nobody@example.com");

        // The endpoint must not tell who has an account: same status, same headers, same (empty) body
        Assert.Equal(known.StatusCode, unknown.StatusCode);
        Assert.Equal(await known.Content.ReadAsStringAsync(), await unknown.Content.ReadAsStringAsync());
        Assert.Equal(
            known.Headers.Select(h => h.Key).Order(),
            unknown.Headers.Select(h => h.Key).Order());
    }

    [Theory]
    [InlineData("ALICE@EXAMPLE.COM")]
    [InlineData("  alice@example.com  ")]
    public async Task Forgot_IgnoresCaseAndSurroundingSpaces(string typed)
    {
        await RegisterUserAsync("alice");

        await ForgotAsync(typed);

        Assert.Single(await MailsAsync(EmailKind.PasswordReset));
    }

    [Fact]
    public async Task Forgot_TwiceInARow_QueuesOnlyOneMail()
    {
        await RegisterUserAsync("alice");

        await ForgotAsync("alice@example.com");
        var second = await ForgotAsync("alice@example.com");

        Assert.Equal(HttpStatusCode.NoContent, second.StatusCode); // no error: it would reveal the account
        Assert.Single(await MailsAsync(EmailKind.PasswordReset));
    }

    [Fact]
    public async Task Forgot_AfterTheDelay_QueuesANewMail()
    {
        await RegisterUserAsync("alice");
        await ForgotAsync("alice@example.com");
        await WithDbAsync(db => db.OutboxEmails.ExecuteUpdateAsync(
            s => s.SetProperty(m => m.CreatedAt, DateTime.UtcNow.AddMinutes(-3))));

        await ForgotAsync("alice@example.com");

        Assert.Equal(2, (await MailsAsync(EmailKind.PasswordReset)).Count);
    }

    [Fact]
    public async Task Forgot_ForOneAccount_DoesNotBlockAnotherOne()
    {
        await RegisterUserAsync("alice");
        await RegisterUserAsync("bob");

        await ForgotAsync("alice@example.com");
        await ForgotAsync("bob@example.com");

        Assert.Equal(2, (await MailsAsync(EmailKind.PasswordReset)).Count);
    }

    [Theory]
    [InlineData("not-an-email")]
    [InlineData("")]
    public async Task Forgot_WithAnInvalidAddress_Returns400(string email)
    {
        var response = await ForgotAsync(email);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    // ---------- reset-password ----------

    [Fact]
    public async Task Reset_WithTheLinkOfTheMail_ChangesThePassword()
    {
        await RegisterUserAsync("alice");
        await ForgotAsync("alice@example.com");
        var (_, userId, token) = await LatestResetLinkAsync();

        var response = await ResetAsync(userId, token, NewPassword);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync("alice", NewPassword)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync("alice", OldPassword)).StatusCode);
    }

    [Fact]
    public async Task Reset_CutsEverySessionOfTheAccount()
    {
        var alice = await RegisterUserAsync("alice");
        await ForgotAsync("alice@example.com");
        var (_, userId, token) = await LatestResetLinkAsync();
        Assert.Equal(HttpStatusCode.OK, (await alice.Client.GetAsync("/api/auth/me")).StatusCode);

        await ResetAsync(userId, token, NewPassword);

        // Somebody who had the old password (and a session) is thrown out
        Assert.Equal(HttpStatusCode.Unauthorized, (await alice.Client.GetAsync("/api/auth/me")).StatusCode);
    }

    [Fact]
    public async Task Reset_QueuesAPasswordChangedMail()
    {
        await RegisterUserAsync("alice");
        await ForgotAsync("alice@example.com");
        var (_, userId, token) = await LatestResetLinkAsync();

        await ResetAsync(userId, token, NewPassword);

        var mail = Assert.Single(await MailsAsync(EmailKind.PasswordChanged));
        Assert.Equal("alice@example.com", mail.To);
        Assert.Equal("Ton mot de passe a été modifié", mail.Subject);
        Assert.Contains("http://localhost:3000/mot-de-passe-oublie", mail.TextBody);
    }

    [Fact]
    public async Task Reset_ConfirmsTheEmailAddress()
    {
        await RegisterUserAsync("alice", withConfirmedEmail: false);
        Assert.False(await WithDbAsync(db => Task.FromResult(db.Users.Single().EmailConfirmed)));
        await ForgotAsync("alice@example.com");
        var (_, userId, token) = await LatestResetLinkAsync();

        await ResetAsync(userId, token, NewPassword);

        // Only the owner of the mailbox could have used the link
        Assert.True(await WithDbAsync(db => Task.FromResult(db.Users.Single().EmailConfirmed)));
    }

    [Fact]
    public async Task Reset_TheLinkWorksOnlyOnce()
    {
        await RegisterUserAsync("alice");
        await ForgotAsync("alice@example.com");
        var (_, userId, token) = await LatestResetLinkAsync();
        await ResetAsync(userId, token, NewPassword);

        var again = await ResetAsync(userId, token, "An0ther-Passw0rd!");

        Assert.Equal(HttpStatusCode.BadRequest, again.StatusCode);
        Assert.Contains("invalide ou a expiré", await again.Content.ReadAsStringAsync());
        // The password stays the one chosen the first time
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync("alice", NewPassword)).StatusCode);
    }

    [Fact]
    public async Task Reset_TheLinkStopsWorkingWhenThePasswordChangedAnotherWay()
    {
        var alice = await RegisterUserAsync("alice");
        await ForgotAsync("alice@example.com");
        var (_, userId, token) = await LatestResetLinkAsync();
        // The account owner remembers the password and "logs out everywhere": the stamp changes
        await alice.Client.PostAsync("/api/auth/logout-all", null);

        var response = await ResetAsync(userId, token, NewPassword);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Reset_WithAWrongToken_Returns400_AndChangesNothing()
    {
        await RegisterUserAsync("alice");
        await ForgotAsync("alice@example.com");
        var (_, userId, token) = await LatestResetLinkAsync();

        var response = await ResetAsync(userId, token[..^3] + "abc", NewPassword);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync("alice", OldPassword)).StatusCode);
        Assert.Empty(await MailsAsync(EmailKind.PasswordChanged));
    }

    [Theory]
    [InlineData("")]
    [InlineData("***not base64***")]
    [InlineData("a")]
    public async Task Reset_WithAMalformedToken_Returns400(string token)
    {
        var alice = await RegisterUserAsync("alice");

        var response = await ResetAsync(alice.Id, token, NewPassword);

        Assert.True(response.StatusCode == HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Reset_WithAnUnknownAccount_Returns400_LikeAnyInvalidLink()
    {
        var response = await ResetAsync(Guid.NewGuid(), "anything", NewPassword);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("invalide ou a expiré", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Reset_TheTokenOfOneAccountDoesNotWorkForAnother()
    {
        await RegisterUserAsync("alice");
        var bob = await RegisterUserAsync("bob");
        await ForgotAsync("alice@example.com");
        var (_, _, aliceToken) = await LatestResetLinkAsync();

        var response = await ResetAsync(bob.Id, aliceToken, NewPassword);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync("bob", OldPassword)).StatusCode);
    }

    [Theory]
    [InlineData("Short1!")]
    [InlineData("password123!")]
    [InlineData("Password!!!!")]
    public async Task Reset_WithAWeakPassword_Returns400OnTheField_AndKeepsTheLinkUsable(string weak)
    {
        await RegisterUserAsync("alice");
        await ForgotAsync("alice@example.com");
        var (_, userId, token) = await LatestResetLinkAsync();

        var response = await ResetAsync(userId, token, weak);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("newPassword", await response.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync("alice", OldPassword)).StatusCode); // nothing changed
        Assert.Empty(await MailsAsync(EmailKind.PasswordChanged));

        // A typo in the password must not waste the link
        Assert.Equal(HttpStatusCode.NoContent, (await ResetAsync(userId, token, NewPassword)).StatusCode);
    }

    [Fact]
    public async Task Reset_ANewRequestGivesALinkThatWorks_AndTheEarlierOneToo_UntilOneIsUsed()
    {
        await RegisterUserAsync("alice");
        await ForgotAsync("alice@example.com");
        var first = await LatestResetLinkAsync();
        await WithDbAsync(db => db.OutboxEmails.ExecuteUpdateAsync(
            s => s.SetProperty(m => m.CreatedAt, DateTime.UtcNow.AddMinutes(-3))));
        await ForgotAsync("alice@example.com");
        var second = await LatestResetLinkAsync();

        // Using one uses up the other: both are tied to the same security stamp
        Assert.Equal(HttpStatusCode.NoContent, (await ResetAsync(second.UserId, second.Token, NewPassword)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await ResetAsync(first.UserId, first.Token, "An0ther-Passw0rd!")).StatusCode);
    }

    [Fact]
    public async Task Reset_DoesNotNeedAToken_ForTheLoginAfterwards()
    {
        // Full path as a person lives it: forgot, mail, reset, login, me
        var alice = await RegisterUserAsync("alice");
        await ForgotAsync("alice@example.com");
        var (_, userId, token) = await LatestResetLinkAsync();
        await ResetAsync(userId, token, NewPassword);

        var login = await LoginAsync("alice@example.com", NewPassword);
        var auth = (await login.Content.ReadFromJsonAsync<AuthResponse>(Json))!;
        var client = CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);

        Assert.Equal(alice.Id, auth.User.Id);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/auth/me")).StatusCode);
    }

    // ---------- settings ----------

    [Fact]
    public void TheResetLinkIsValidForOneHour()
    {
        using var scope = Fixture.Factory.Services.CreateScope();

        var options = scope.ServiceProvider.GetRequiredService<IOptions<DataProtectionTokenProviderOptions>>().Value;

        Assert.Equal(TimeSpan.FromHours(1), options.TokenLifespan);
    }
}
