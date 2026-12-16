using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using JP.Api.Dtos;
using JP.Api.Entities;
using JP.Api.IntegrationTests.Infrastructure;
using JP.Api.Services;
using JP.Api.Services.Mailing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace JP.Api.IntegrationTests;

/// <summary>The welcome mail, the confirmation link, its re-sending, and what an unconfirmed address may not do.</summary>
public class EmailConfirmationTests(IntegrationFixture fixture) : IntegrationTestBase(fixture)
{
    private const string Password = "Password123!";

    // ---------- helpers ----------

    /// <summary>Registers through the API itself (not the helper), so the welcome mail stays in the outbox.</summary>
    private async Task<(AuthResponse Auth, HttpClient Client)> RegisterRawAsync(string userName = "alice")
    {
        var response = await CreateClient().PostAsJsonAsync("/api/auth/register",
            new RegisterRequest(userName, $"{userName}@example.com", Password, "Lyon"), Json);
        response.EnsureSuccessStatusCode();
        var auth = (await response.Content.ReadFromJsonAsync<AuthResponse>(Json))!;
        var client = CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", auth.AccessToken);
        return (auth, client);
    }

    private Task<HttpResponseMessage> ConfirmAsync(Guid userId, string token) =>
        CreateClient().PostAsJsonAsync("/api/auth/confirm-email", new ConfirmEmailRequest(userId, token), Json);

    private Task<List<OutboxEmail>> MailsAsync(EmailKind kind) =>
        WithDbAsync(db => db.OutboxEmails.AsNoTracking().Where(m => m.Kind == kind).OrderBy(m => m.CreatedAt).ToListAsync());

    private async Task<(Guid UserId, string Token)> LatestLinkAsync(EmailKind kind)
    {
        var mail = (await MailsAsync(kind)).Last();
        var url = new Uri(Regex.Match(mail.TextBody!, @"https?://\S+").Value);
        var query = QueryHelpers.ParseQuery(url.Query);
        return (Guid.Parse(query["uid"]!), query["token"]!);
    }

    private Task<bool> IsConfirmedAsync(Guid userId) =>
        WithDbAsync(db => db.Users.Where(u => u.Id == userId).Select(u => u.EmailConfirmed).SingleAsync());

    private Task SetConfirmedAsync(Guid userId, bool confirmed) =>
        WithDbAsync(db => db.Users.Where(u => u.Id == userId)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.EmailConfirmed, confirmed)));

    private Task AgeMailsAsync() =>
        WithDbAsync(db => db.OutboxEmails.ExecuteUpdateAsync(
            s => s.SetProperty(m => m.CreatedAt, DateTime.UtcNow.AddMinutes(-3))));

    private static async Task AssertEmailNotConfirmedAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("\"code\":\"email_not_confirmed\"", await response.Content.ReadAsStringAsync());
    }

    // ---------- registration and the welcome mail ----------

    [Fact]
    public async Task Register_StartsUnconfirmed_AndQueuesTheWelcomeMailWithTheLink()
    {
        var (auth, _) = await RegisterRawAsync("alice");

        Assert.False(auth.User.EmailConfirmed);
        var mail = Assert.Single(await MailsAsync(EmailKind.Welcome));
        Assert.Equal("alice@example.com", mail.To);
        Assert.Equal(auth.User.Id, mail.UserId);
        Assert.Equal("Bienvenue sur JP Marketplace", mail.Subject);
        Assert.Contains("alice", mail.TextBody);
        Assert.Contains("3 jours", mail.TextBody);

        var (userId, token) = await LatestLinkAsync(EmailKind.Welcome);
        Assert.Equal(auth.User.Id, userId);
        Assert.False(string.IsNullOrEmpty(token));
        Assert.Contains("http://localhost:3000/confirmer-email?uid=", mail.TextBody);
    }

    [Fact]
    public async Task Register_TheWelcomeMailIsDelivered_ThroughTheOutboxWorker()
    {
        await RegisterRawAsync("alice");

        using var scope = Fixture.Factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<EmailOutboxProcessor>().ProcessBatchAsync(CancellationToken.None);

        var sent = Assert.Single(Fixture.Factory.EmailSender.Sent);
        Assert.Equal("alice@example.com", sent.To);
        Assert.Contains("Confirmer mon adresse", sent.Html);
    }

    [Fact]
    public async Task Register_Refused_CreatesNoAccountAndQueuesNoMail()
    {
        await RegisterRawAsync("alice");
        await WithDbAsync(db => db.OutboxEmails.ExecuteDeleteAsync());

        // Same e-mail address: Identity refuses
        var again = await CreateClient().PostAsJsonAsync("/api/auth/register",
            new RegisterRequest("alice2", "alice@example.com", Password, null), Json);

        Assert.Equal(HttpStatusCode.BadRequest, again.StatusCode);
        Assert.Empty(await MailsAsync(EmailKind.Welcome));
        Assert.Equal(1, await WithDbAsync(db => db.Users.CountAsync()));
    }

    [Fact]
    public async Task TheAccountDetails_TellWhetherTheAddressIsConfirmed()
    {
        var (auth, client) = await RegisterRawAsync("alice");
        var (userId, token) = await LatestLinkAsync(EmailKind.Welcome);

        var before = await client.GetFromJsonAsync<UserDto>("/api/auth/me", Json);
        await ConfirmAsync(userId, token);
        var after = await client.GetFromJsonAsync<UserDto>("/api/auth/me", Json);

        Assert.False(before!.EmailConfirmed);
        Assert.True(after!.EmailConfirmed);
        var login = await CreateClient().PostAsJsonAsync("/api/auth/login", new LoginRequest("alice", Password), Json);
        Assert.True((await login.Content.ReadFromJsonAsync<AuthResponse>(Json))!.User.EmailConfirmed);
        Assert.Equal(auth.User.Id, after.Id);
    }

    // ---------- confirm-email ----------

    [Fact]
    public async Task Confirm_WithTheLinkOfTheMail_ConfirmsTheAddress_WithoutAnyLogin()
    {
        var (auth, _) = await RegisterRawAsync("alice");
        var (userId, token) = await LatestLinkAsync(EmailKind.Welcome);

        var response = await ConfirmAsync(userId, token); // an anonymous client: the link is the proof

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.True(await IsConfirmedAsync(auth.User.Id));
    }

    [Fact]
    public async Task Confirm_DoesNotCutTheSessions()
    {
        // Unlike a password change, confirming must not log anybody out (the person is often on another device)
        var (_, client) = await RegisterRawAsync("alice");
        var (userId, token) = await LatestLinkAsync(EmailKind.Welcome);

        await ConfirmAsync(userId, token);

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/auth/me")).StatusCode);
    }

    [Fact]
    public async Task Confirm_SecondClick_IsHarmless()
    {
        await RegisterRawAsync("alice");
        var (userId, token) = await LatestLinkAsync(EmailKind.Welcome);
        await ConfirmAsync(userId, token);

        var again = await ConfirmAsync(userId, token);

        Assert.Equal(HttpStatusCode.NoContent, again.StatusCode);
    }

    [Fact]
    public async Task Confirm_AnOldLink_ForAnAddressConfirmedAnotherWay_IsHarmless()
    {
        // Confirmed by a password reset (which also confirms), then the welcome mail's link is clicked
        var (auth, _) = await RegisterRawAsync("alice");
        var (userId, token) = await LatestLinkAsync(EmailKind.Welcome);
        await SetConfirmedAsync(auth.User.Id, true);

        Assert.Equal(HttpStatusCode.NoContent, (await ConfirmAsync(userId, token)).StatusCode);
    }

    [Fact]
    public async Task Confirm_WithAWrongToken_Returns400_AndConfirmsNothing()
    {
        var (auth, _) = await RegisterRawAsync("alice");
        var (userId, token) = await LatestLinkAsync(EmailKind.Welcome);

        var response = await ConfirmAsync(userId, token[..^3] + "abc");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("invalide ou a expiré", await response.Content.ReadAsStringAsync());
        Assert.False(await IsConfirmedAsync(auth.User.Id));
    }

    [Theory]
    [InlineData("")]
    [InlineData("***not base64***")]
    [InlineData("a")]
    public async Task Confirm_WithAMalformedToken_Returns400(string token)
    {
        var (auth, _) = await RegisterRawAsync("alice");

        var response = await ConfirmAsync(auth.User.Id, token);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.False(await IsConfirmedAsync(auth.User.Id));
    }

    [Fact]
    public async Task Confirm_WithAnUnknownAccount_Returns400_LikeAnyInvalidLink()
    {
        var response = await ConfirmAsync(Guid.NewGuid(), "anything");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Confirm_TheTokenOfOneAccountDoesNotConfirmAnother()
    {
        await RegisterRawAsync("alice");
        var (bob, _) = await RegisterRawAsync("bob");
        var aliceToken = (await MailsAsync(EmailKind.Welcome)).Select(m => m)
            .Where(m => m.To == "alice@example.com")
            .Select(m => QueryHelpers.ParseQuery(new Uri(Regex.Match(m.TextBody!, @"https?://\S+").Value).Query)["token"].ToString())
            .Single();

        var response = await ConfirmAsync(bob.User.Id, aliceToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.False(await IsConfirmedAsync(bob.User.Id));
    }

    [Fact]
    public async Task Confirm_TheLinkStopsWorking_WhenThePasswordChangedMeanwhile()
    {
        // The token is tied to the security stamp, like the reset token: a changed password revokes old links
        var (auth, client) = await RegisterRawAsync("alice");
        var (userId, token) = await LatestLinkAsync(EmailKind.Welcome);
        await client.PostAsync("/api/auth/logout-all", null); // changes the stamp

        var response = await ConfirmAsync(userId, token);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.False(await IsConfirmedAsync(auth.User.Id));
    }

    [Fact]
    public async Task APasswordResetToken_CannotConfirmTheAddress_AndTheOtherWayAround()
    {
        // Two providers with their own names: a token is useless for the other purpose
        var (auth, _) = await RegisterRawAsync("alice");
        await CreateClient().PostAsJsonAsync("/api/auth/forgot-password", new ForgotPasswordRequest("alice@example.com"), Json);
        var reset = await LatestLinkAsync(EmailKind.PasswordReset);
        var confirmation = await LatestLinkAsync(EmailKind.Welcome);

        var confirmWithReset = await ConfirmAsync(reset.UserId, reset.Token);
        var resetWithConfirmation = await CreateClient().PostAsJsonAsync("/api/auth/reset-password",
            new ResetPasswordRequest(confirmation.UserId, confirmation.Token, "N3w-Passw0rd!"), Json);

        Assert.Equal(HttpStatusCode.BadRequest, confirmWithReset.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, resetWithConfirmation.StatusCode);
        Assert.False(await IsConfirmedAsync(auth.User.Id));
        var login = await CreateClient().PostAsJsonAsync("/api/auth/login", new LoginRequest("alice", Password), Json);
        Assert.Equal(HttpStatusCode.OK, login.StatusCode); // the password did not change
    }

    // ---------- resend-confirmation ----------

    [Fact]
    public async Task Resend_RequiresALogin()
    {
        var response = await CreateClient().PostAsync("/api/auth/resend-confirmation", null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Resend_RightAfterRegistering_Returns429_WithRetryAfter_AndQueuesNothing()
    {
        // The welcome mail counts: its link is still in the inbox
        var (_, client) = await RegisterRawAsync("alice");

        var response = await client.PostAsync("/api/auth/resend-confirmation", null);

        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.Equal("120", response.Headers.GetValues("Retry-After").Single());
        Assert.Empty(await MailsAsync(EmailKind.ConfirmEmail));
    }

    [Fact]
    public async Task Resend_AfterTheDelay_QueuesANewMailWhoseLinkWorks()
    {
        var (auth, client) = await RegisterRawAsync("alice");
        await AgeMailsAsync();

        var response = await client.PostAsync("/api/auth/resend-confirmation", null);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var mail = Assert.Single(await MailsAsync(EmailKind.ConfirmEmail));
        Assert.Equal("alice@example.com", mail.To);
        Assert.Equal("Confirme ton adresse e-mail", mail.Subject);

        var (userId, token) = await LatestLinkAsync(EmailKind.ConfirmEmail);
        Assert.Equal(HttpStatusCode.NoContent, (await ConfirmAsync(userId, token)).StatusCode);
        Assert.True(await IsConfirmedAsync(auth.User.Id));
    }

    [Fact]
    public async Task Resend_TwiceInARow_QueuesOnlyOneMail()
    {
        var (_, client) = await RegisterRawAsync("alice");
        await AgeMailsAsync();

        await client.PostAsync("/api/auth/resend-confirmation", null);
        var second = await client.PostAsync("/api/auth/resend-confirmation", null);

        Assert.Equal(HttpStatusCode.TooManyRequests, second.StatusCode);
        Assert.Single(await MailsAsync(EmailKind.ConfirmEmail));
    }

    [Fact]
    public async Task Resend_WhenAlreadyConfirmed_DoesNothing()
    {
        var (auth, client) = await RegisterRawAsync("alice");
        await SetConfirmedAsync(auth.User.Id, true);
        await AgeMailsAsync();

        var response = await client.PostAsync("/api/auth/resend-confirmation", null);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Empty(await MailsAsync(EmailKind.ConfirmEmail));
    }

    [Fact]
    public async Task Resend_TheOlderLinkAndTheNewOneBothWork_UntilOneIsUsed()
    {
        var (auth, client) = await RegisterRawAsync("alice");
        var welcome = await LatestLinkAsync(EmailKind.Welcome);
        await AgeMailsAsync();
        await client.PostAsync("/api/auth/resend-confirmation", null);
        var resent = await LatestLinkAsync(EmailKind.ConfirmEmail);

        // Neither stops the other (the stamp is the same); once confirmed, the second click is harmless
        Assert.Equal(HttpStatusCode.NoContent, (await ConfirmAsync(resent.UserId, resent.Token)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await ConfirmAsync(welcome.UserId, welcome.Token)).StatusCode);
        Assert.True(await IsConfirmedAsync(auth.User.Id));
    }

    // ---------- what an unconfirmed address may not do ----------

    [Fact]
    public async Task Publishing_WithAnUnconfirmedAddress_IsRefused_ThenAllowedOnceConfirmed()
    {
        var categoryId = await CreateCategoryAsync();
        var seller = await RegisterUserAsync("alice", withConfirmedEmail: false);
        var shopId = await CreateShopAsync(seller);
        var request = new CreateItemRequest("Robe fleurie", "Une belle robe en très bon état.", 50m, "Zara", "M",
            ItemCondition.VeryGood, categoryId, shopId, null);

        await AssertEmailNotConfirmedAsync(await seller.Client.PostAsJsonAsync("/api/items", request, Json));
        Assert.Equal(0, await WithDbAsync(db => db.Items.CountAsync()));

        await SetConfirmedAsync(seller.Id, true);
        var created = await seller.Client.PostAsJsonAsync("/api/items", request, Json);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
    }

    [Fact]
    public async Task MakingAnOffer_WithAnUnconfirmedAddress_IsRefused()
    {
        var categoryId = await CreateCategoryAsync();
        var seller = await RegisterUserAsync("alice");
        var item = await CreateItemAsync(seller, categoryId);
        var buyer = await RegisterUserAsync("bob", withConfirmedEmail: false);

        var response = await buyer.Client.PostAsJsonAsync($"/api/items/{item.Id}/offers", new CreateOfferRequest(40m), Json);

        await AssertEmailNotConfirmedAsync(response);
        Assert.Equal(0, await WithDbAsync(db => db.Offers.CountAsync()));
    }

    [Fact]
    public async Task Reserving_WithAnUnconfirmedAddress_IsRefused()
    {
        var categoryId = await CreateCategoryAsync();
        var seller = await RegisterUserAsync("alice");
        var item = await CreateItemAsync(seller, categoryId);
        var buyer = await RegisterUserAsync("bob", withConfirmedEmail: false);

        await AssertEmailNotConfirmedAsync(await buyer.Client.PostAsync($"/api/items/{item.Id}/reserve", null));

        Assert.Equal(ItemStatus.Available, await GetItemStatusAsync(item.Id));
    }

    [Fact]
    public async Task Accepting_WithAnUnconfirmedAddress_IsRefused()
    {
        var categoryId = await CreateCategoryAsync();
        var seller = await RegisterUserAsync("alice");
        var item = await CreateItemAsync(seller, categoryId);
        var buyer = await RegisterUserAsync("bob");
        var offer = await MakeOfferAsync(buyer, item.Id, 40m);
        await SetConfirmedAsync(seller.Id, false);

        await AssertEmailNotConfirmedAsync(await seller.Client.PostAsync($"/api/offers/{offer.Id}/accept", null));

        Assert.Equal(ItemStatus.Available, await GetItemStatusAsync(item.Id));
    }

    [Fact]
    public async Task Countering_WithAnUnconfirmedAddress_IsRefused()
    {
        var categoryId = await CreateCategoryAsync();
        var seller = await RegisterUserAsync("alice");
        var item = await CreateItemAsync(seller, categoryId);
        var buyer = await RegisterUserAsync("bob");
        var offer = await MakeOfferAsync(buyer, item.Id, 30m);
        await SetConfirmedAsync(seller.Id, false);

        var response = await seller.Client.PostAsJsonAsync($"/api/offers/{offer.Id}/counter", new CounterOfferRequest(45m), Json);

        await AssertEmailNotConfirmedAsync(response);
    }

    [Fact]
    public async Task TheEmailCheckComesBeforeThePhoneCheck()
    {
        var categoryId = await CreateCategoryAsync();
        var seller = await RegisterUserAsync("alice");
        var item = await CreateItemAsync(seller, categoryId);
        var buyer = await RegisterUserAsync("bob", withPhone: false, withConfirmedEmail: false);

        var response = await buyer.Client.PostAsync($"/api/items/{item.Id}/reserve", null);

        // The first step is the one the person can do from their mailbox
        Assert.Contains("email_not_confirmed", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task WithAConfirmedAddressButNoPhone_ThePhoneIsStillRequired()
    {
        var categoryId = await CreateCategoryAsync();
        var seller = await RegisterUserAsync("alice");
        var item = await CreateItemAsync(seller, categoryId);
        var buyer = await RegisterUserAsync("bob", withPhone: false);

        var response = await buyer.Client.PostAsync($"/api/items/{item.Id}/reserve", null);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("phone_required", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task TheOtherPersonsAddress_DoesNotMatter()
    {
        var categoryId = await CreateCategoryAsync();
        var seller = await RegisterUserAsync("alice");
        var item = await CreateItemAsync(seller, categoryId);
        await SetConfirmedAsync(seller.Id, false); // the seller's address is not confirmed any more
        var buyer = await RegisterUserAsync("bob");

        var offer = await buyer.Client.PostAsJsonAsync($"/api/items/{item.Id}/offers", new CreateOfferRequest(40m), Json);

        Assert.Equal(HttpStatusCode.Created, offer.StatusCode);
    }

    [Fact]
    public async Task WithAnUnconfirmedAddress_ThePersonCanStillLogInDeclineAndReadTheirAccount()
    {
        // Confirmation gates the actions that commit someone else, not the account itself
        var categoryId = await CreateCategoryAsync();
        var seller = await RegisterUserAsync("alice");
        var item = await CreateItemAsync(seller, categoryId);
        var buyer = await RegisterUserAsync("bob");
        var offer = await MakeOfferAsync(buyer, item.Id, 40m);
        await SetConfirmedAsync(seller.Id, false);

        var login = await CreateClient().PostAsJsonAsync("/api/auth/login", new LoginRequest("alice", Password), Json);
        var me = await seller.Client.GetAsync("/api/auth/me");
        var decline = await seller.Client.PostAsync($"/api/offers/{offer.Id}/decline", null);

        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
        Assert.Equal(HttpStatusCode.OK, decline.StatusCode);
    }

    // ---------- settings ----------

    [Fact]
    public void TheConfirmationLinkLastsThreeDays_AndTheResetLinkOneHour()
    {
        using var scope = Fixture.Factory.Services.CreateScope();

        var confirmation = scope.ServiceProvider.GetRequiredService<IOptions<EmailConfirmationTokenProviderOptions>>().Value;
        var reset = scope.ServiceProvider.GetRequiredService<IOptions<Microsoft.AspNetCore.Identity.DataProtectionTokenProviderOptions>>().Value;

        Assert.Equal(TimeSpan.FromDays(3), confirmation.TokenLifespan);
        Assert.Equal(TimeSpan.FromHours(1), reset.TokenLifespan);
        Assert.NotEqual(reset.Name, confirmation.Name);
    }

    [Fact]
    public async Task TheDemoAccounts_AreConfirmed()
    {
        // No mail can reach @jp-marketplace.dev: the demo users could never confirm, and could not trade
        using var scope = Fixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<JP.Api.Data.AppDbContext>();
        var users = scope.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<User>>();

        await JP.Api.Data.SeedData.SeedAsync(db, users);

        var demo = await db.Users.AsNoTracking().Where(u => u.Email!.EndsWith("@jp-marketplace.dev")).ToListAsync();
        Assert.Equal(2, demo.Count);
        Assert.All(demo, u => Assert.True(u.EmailConfirmed));
    }
}
