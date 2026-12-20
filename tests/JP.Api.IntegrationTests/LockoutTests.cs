using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using JP.Api.Dtos;
using JP.Api.Entities;
using JP.Api.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;

namespace JP.Api.IntegrationTests;

/// <summary>
/// Too many wrong passwords in a row lock the account. The limit is lowered to 3 here (10 in production)
/// so the scenarios stay short; the request limits (per IP) stay off, they have their own tests.
/// </summary>
public class LockoutTests(IntegrationFixture fixture) : IntegrationTestBase(fixture)
{
    private const string Password = "Password123!";
    private const int MaxFailedAttempts = 3;

    private HttpClient LockoutClient() => Fixture.Factory
        .WithWebHostBuilder(b => b.UseSetting("RateLimiting:Lockout:MaxFailedAttempts", MaxFailedAttempts.ToString()))
        .CreateClient();

    private static Task<HttpResponseMessage> LoginAsync(HttpClient client, string password) =>
        client.PostAsJsonAsync("/api/auth/login", new LoginRequest("alice", password), Json);

    private static async Task WrongPasswordsAsync(HttpClient client, int count)
    {
        for (var i = 0; i < count; i++)
            Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(client, "wrong-password")).StatusCode);
    }

    [Fact]
    public async Task EnoughWrongPasswords_LockTheAccount_EvenForTheRightPassword()
    {
        await RegisterUserAsync("alice");
        var client = LockoutClient();

        await WrongPasswordsAsync(client, MaxFailedAttempts);

        Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(client, Password)).StatusCode);
    }

    [Fact]
    public async Task FewerWrongPasswordsThanTheLimit_DoNotLockTheAccount()
    {
        await RegisterUserAsync("alice");
        var client = LockoutClient();

        await WrongPasswordsAsync(client, MaxFailedAttempts - 1);

        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(client, Password)).StatusCode);
    }

    [Fact]
    public async Task ALockedAccount_AnswersExactlyLikeAWrongPassword()
    {
        await RegisterUserAsync("alice");
        var client = LockoutClient();
        var wrong = await LoginAsync(client, "wrong-password");
        await WrongPasswordsAsync(client, MaxFailedAttempts - 1);

        var locked = await LoginAsync(client, Password);

        // Nothing tells a stranger that this account exists, nor that it is locked
        Assert.Equal(wrong.StatusCode, locked.StatusCode);
        Assert.Equal(await wrong.Content.ReadAsStringAsync(), await locked.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task ASuccessfulLogin_ResetsTheCountOfWrongPasswords()
    {
        await RegisterUserAsync("alice");
        var client = LockoutClient();

        // 2 + 2 wrong passwords would lock the account if the right one in between did not reset the count
        await WrongPasswordsAsync(client, MaxFailedAttempts - 1);
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(client, Password)).StatusCode);
        await WrongPasswordsAsync(client, MaxFailedAttempts - 1);

        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(client, Password)).StatusCode);
    }

    [Fact]
    public async Task TheLockoutEnds_AndTheRightPasswordWorksAgain()
    {
        await RegisterUserAsync("alice");
        var client = LockoutClient();
        await WrongPasswordsAsync(client, MaxFailedAttempts);

        // Instead of waiting 15 minutes: the lockout date is moved into the past
        await WithDbAsync(db => db.Users.ExecuteUpdateAsync(
            s => s.SetProperty(u => u.LockoutEnd, DateTimeOffset.UtcNow.AddMinutes(-1))));

        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(client, Password)).StatusCode);
    }

    [Fact]
    public async Task ResettingThePassword_UnlocksTheAccount()
    {
        var alice = await RegisterUserAsync("alice");
        var client = LockoutClient();
        await WrongPasswordsAsync(client, MaxFailedAttempts);

        (await client.PostAsJsonAsync("/api/auth/forgot-password", new ForgotPasswordRequest("alice@example.com"), Json))
            .EnsureSuccessStatusCode();
        var mail = await WithDbAsync(db => db.OutboxEmails.AsNoTracking()
            .SingleAsync(m => m.UserId == alice.Id && m.Kind == EmailKind.PasswordReset));
        var query = QueryHelpers.ParseQuery(new Uri(Regex.Match(mail.TextBody!, @"https?://\S+").Value).Query);

        var reset = await client.PostAsJsonAsync("/api/auth/reset-password",
            new ResetPasswordRequest(Guid.Parse(query["uid"]!), query["token"]!, "N3w-Passw0rd!"), Json);

        Assert.Equal(HttpStatusCode.NoContent, reset.StatusCode);
        var login = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest("alice", "N3w-Passw0rd!"), Json);
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
    }
}
