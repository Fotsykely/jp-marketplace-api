using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using JP.Api.Dtos;
using JP.Api.Entities;
using JP.Api.IntegrationTests.Infrastructure;
using JP.Api.Services.GoogleSignIn;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace JP.Api.IntegrationTests;

/// <summary>"Continuer avec Google": the ID token is checked by the API, never trusted from the front end.</summary>
public class GoogleSignInTests(IntegrationFixture fixture) : IntegrationTestBase(fixture)
{
    private const string Password = "Password123!";

    private FakeGoogleIdTokenVerifier Google => Fixture.Factory.GoogleVerifier;

    private Task<HttpResponseMessage> SignInAsync(string idToken, string? userName = null, string? city = null) =>
        CreateClient().PostAsJsonAsync("/api/auth/google", new GoogleLoginRequest(idToken, userName, city), Json);

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

    private static async Task<AuthResponse> ReadAuthAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<AuthResponse>(Json))!;

    private HttpClient ClientWith(string accessToken)
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", accessToken);
        return client;
    }

    private Task<int> UserCountAsync() => WithDbAsync(db => db.Users.CountAsync());

    private Task<List<OutboxEmail>> MailsAsync(EmailKind kind) =>
        WithDbAsync(db => db.OutboxEmails.AsNoTracking().Where(m => m.Kind == kind).ToListAsync());

    private async Task<(bool HasPassword, bool EmailConfirmed, IList<UserLoginInfo> Logins)> InspectAsync(Guid userId)
    {
        using var scope = Fixture.Factory.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        var user = (await users.FindByIdAsync(userId.ToString()))!;
        return (await users.HasPasswordAsync(user), user.EmailConfirmed, await users.GetLoginsAsync(user));
    }

    // ---------- the token ----------

    [Theory]
    [InlineData("not-a-token")]
    [InlineData("a.b.c")]
    [InlineData("fake-id-token-that-nobody-issued")]
    public async Task AForgedToken_Returns401_AndCreatesNothing(string token)
    {
        var response = await SignInAsync(token, "jean");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(0, await UserCountAsync());
    }

    [Fact]
    public async Task AnAddressGoogleHasNotVerified_Returns401()
    {
        // Anybody can type somebody else's address in a Google profile field: it proves nothing
        var token = Google.IssueTokenFor("jean@example.com", emailVerified: false);

        var response = await SignInAsync(token, "jean");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(0, await UserCountAsync());
    }

    [Fact]
    public async Task WithoutAToken_Returns400()
    {
        var response = await CreateClient().PostAsJsonAsync("/api/auth/google", new { }, Json);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task WhenGoogleIsNotConfigured_TheEndpointDoesNotExist()
    {
        using var unconfigured = Fixture.Factory.WithWebHostBuilder(b => b.UseSetting("Google:ClientId", ""));
        var token = Google.IssueTokenFor("jean@example.com");

        var response = await unconfigured.CreateClient()
            .PostAsJsonAsync("/api/auth/google", new GoogleLoginRequest(token, "jean", null), Json);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(0, await UserCountAsync());
    }

    // ---------- a new person ----------

    [Fact]
    public async Task ANewPerson_WithoutAUserName_Gets409_WithASuggestion_AndNothingIsCreated()
    {
        var token = Google.IssueTokenFor("jean@example.com", givenName: "Jean-Éric", name: "Jean-Éric Dupont");

        var response = await SignInAsync(token);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var problem = await ReadJsonAsync(response);
        Assert.Equal("username_required", problem.GetProperty("code").GetString());
        Assert.Equal("jean-eric", problem.GetProperty("suggestedUserName").GetString()); // no accent, no space
        Assert.Equal(0, await UserCountAsync());
        Assert.Empty(await MailsAsync(EmailKind.Welcome));
    }

    [Theory]
    [InlineData("Marie", null, "marie.curie@example.com", "marie")]
    [InlineData(null, "Marie Curie", "marie.curie@example.com", "marie-curie")]
    [InlineData(null, null, "marie.curie@example.com", "marie-curie")]
    [InlineData("Li", null, "li@example.com", "membre")]       // too short for a user name
    [InlineData("Admin", null, "x@example.com", "membre")]     // a word the site keeps
    [InlineData("Zoë", null, "zoe@example.com", "zoe")]
    public async Task TheSuggestion_ComesFromTheNameThenTheAddress_AndIsAlwaysUsable(
        string? givenName, string? name, string email, string expected)
    {
        var token = Google.IssueTokenFor(email, givenName: givenName, name: name);

        var problem = await ReadJsonAsync(await SignInAsync(token));

        Assert.Equal(expected, problem.GetProperty("suggestedUserName").GetString());
    }

    [Fact]
    public async Task TheSuggestion_SkipsTheUserNamesAlreadyTaken_IgnoringCase()
    {
        await RegisterUserAsync("Jean");
        await RegisterUserAsync("jean-2");
        var token = Google.IssueTokenFor("jean.d@example.com", givenName: "Jean");

        var problem = await ReadJsonAsync(await SignInAsync(token));

        Assert.Equal("jean-3", problem.GetProperty("suggestedUserName").GetString());
    }

    [Fact]
    public async Task ANewPerson_WithAUserName_Gets201_AndAnAccountThatWorksAtOnce()
    {
        var token = Google.IssueTokenFor("jean@example.com", subject: "sub-jean", givenName: "Jean");

        var response = await SignInAsync(token, "jean", "Lyon");

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var auth = await ReadAuthAsync(response);
        Assert.Equal("jean", auth.User.UserName);
        Assert.Equal("jean@example.com", auth.User.Email);
        Assert.Equal("Lyon", auth.User.City);
        Assert.True(auth.User.EmailConfirmed); // Google verified it: no mail to confirm, the person can trade at once

        var me = await ClientWith(auth.AccessToken).GetFromJsonAsync<UserDto>("/api/auth/me", Json);
        Assert.Equal(auth.User.Id, me!.Id);
    }

    [Fact]
    public async Task ANewAccount_HasNoPassword_IsLinkedToGoogle_AndCannotLogInWithAGuess()
    {
        var token = Google.IssueTokenFor("jean@example.com", subject: "sub-jean");
        var auth = await ReadAuthAsync(await SignInAsync(token, "jean"));

        var (hasPassword, confirmed, logins) = await InspectAsync(auth.User.Id);

        Assert.False(hasPassword);
        Assert.True(confirmed);
        var login = Assert.Single(logins);
        Assert.Equal("Google", login.LoginProvider);
        Assert.Equal("sub-jean", login.ProviderKey);
        var byPassword = await CreateClient().PostAsJsonAsync("/api/auth/login", new LoginRequest("jean", Password), Json);
        Assert.Equal(HttpStatusCode.Unauthorized, byPassword.StatusCode);
    }

    [Fact]
    public async Task ANewAccount_GetsAWelcomeMail_WithNoLinkToConfirm()
    {
        var token = Google.IssueTokenFor("jean@example.com");

        var auth = await ReadAuthAsync(await SignInAsync(token, "jean"));

        var mail = Assert.Single(await MailsAsync(EmailKind.Welcome));
        Assert.Equal("jean@example.com", mail.To);
        Assert.Equal(auth.User.Id, mail.UserId);
        Assert.Contains("déjà confirmée", mail.TextBody);
        Assert.DoesNotContain("confirmer-email", mail.TextBody);
    }

    [Fact]
    public async Task ANewAccount_CanDoWhatNeedsAConfirmedAddress()
    {
        var categoryId = await CreateCategoryAsync();
        var token = Google.IssueTokenFor("jean@example.com");
        var auth = await ReadAuthAsync(await SignInAsync(token, "jean"));
        var jean = new TestUser(auth.User.Id, "jean", ClientWith(auth.AccessToken));
        var shopId = await CreateShopAsync(jean);

        var created = await jean.Client.PostAsJsonAsync("/api/items",
            new CreateItemRequest("Robe fleurie", "Une belle robe en très bon état.", 50m, "Zara", "M",
                ItemCondition.VeryGood, categoryId, shopId, null), Json);

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
    }

    [Fact]
    public async Task AUserNameThatIsTaken_Returns400OnTheField_AndLinksNothing()
    {
        await RegisterUserAsync("jean");
        var token = Google.IssueTokenFor("nouveau@example.com", subject: "sub-new");

        var response = await SignInAsync(token, "jean");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("DuplicateUserName", await response.Content.ReadAsStringAsync());
        Assert.Equal(1, await UserCountAsync());
        Assert.Equal(0, await WithDbAsync(db => db.UserLogins.CountAsync()));
        // The person can choose another name with the same token
        Assert.Equal(HttpStatusCode.Created, (await SignInAsync(token, "jean-nouveau")).StatusCode);
    }

    [Theory]
    [InlineData("jean dupont")]
    [InlineData("jean/dupont")]
    [InlineData("jé")]
    public async Task AnInvalidUserName_Returns400(string userName)
    {
        var token = Google.IssueTokenFor("jean@example.com");

        var response = await SignInAsync(token, userName);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, await UserCountAsync());
    }

    // ---------- somebody we already know ----------

    [Fact]
    public async Task ALinkedGoogleAccount_SignsInAgain_WithoutAUserName_AndWithoutANewAccount()
    {
        var first = await ReadAuthAsync(await SignInAsync(Google.IssueTokenFor("jean@example.com", subject: "sub-jean"), "jean"));

        // A new ID token each time, for the same person (same "sub")
        var again = await SignInAsync(Google.IssueTokenFor("jean@example.com", subject: "sub-jean"));

        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(first.User.Id, (await ReadAuthAsync(again)).User.Id);
        Assert.Equal(1, await UserCountAsync());
        Assert.Single(await MailsAsync(EmailKind.Welcome)); // welcomed once
    }

    [Fact]
    public async Task ALinkedGoogleAccount_IsRecognisedBySubject_EvenIfTheirAddressChangedAtGoogle()
    {
        var first = await ReadAuthAsync(await SignInAsync(Google.IssueTokenFor("jean@example.com", subject: "sub-jean"), "jean"));

        var again = await SignInAsync(Google.IssueTokenFor("jean.nouveau@example.com", subject: "sub-jean"));

        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(first.User.Id, (await ReadAuthAsync(again)).User.Id);
        Assert.Equal(1, await UserCountAsync());
    }

    [Fact]
    public async Task AnExistingAccountWithTheSameAddress_GetsLinked_AndKeepsItsPassword_WhenItsAddressWasConfirmed()
    {
        var alice = await RegisterUserAsync("alice"); // confirmed
        var token = Google.IssueTokenFor("alice@example.com", subject: "sub-alice");

        var response = await SignInAsync(token); // no user name needed: the account exists

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(alice.Id, (await ReadAuthAsync(response)).User.Id);
        Assert.Equal(1, await UserCountAsync());
        var (hasPassword, confirmed, logins) = await InspectAsync(alice.Id);
        Assert.True(hasPassword);
        Assert.True(confirmed);
        Assert.Equal("sub-alice", Assert.Single(logins).ProviderKey);
        var byPassword = await CreateClient().PostAsJsonAsync("/api/auth/login", new LoginRequest("alice", Password), Json);
        Assert.Equal(HttpStatusCode.OK, byPassword.StatusCode);
        Assert.Empty(await MailsAsync(EmailKind.Welcome)); // not a new person
    }

    [Fact]
    public async Task TheAddressesAreCompared_IgnoringCase()
    {
        var alice = await RegisterUserAsync("alice");
        var token = Google.IssueTokenFor("Alice@Example.COM", subject: "sub-alice");

        var response = await SignInAsync(token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(alice.Id, (await ReadAuthAsync(response)).User.Id);
        Assert.Equal(1, await UserCountAsync());
    }

    [Fact]
    public async Task AnExistingUnconfirmedAccount_GetsConfirmed_ItsPasswordIsRemoved_AndItsSessionsAreCut()
    {
        // Somebody registered with an address that is not theirs and chose a password ("pre-hijacking"). The real
        // owner now proves the address through Google: the stranger must lose the account, not keep a way in.
        var attacker = await RegisterUserAsync("victim", withConfirmedEmail: false);
        Assert.Equal(HttpStatusCode.OK, (await attacker.Client.GetAsync("/api/auth/me")).StatusCode);
        var token = Google.IssueTokenFor("victim@example.com", subject: "sub-victim");

        var response = await SignInAsync(token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var auth = await ReadAuthAsync(response);
        Assert.Equal(attacker.Id, auth.User.Id);
        Assert.True(auth.User.EmailConfirmed);
        var (hasPassword, confirmed, _) = await InspectAsync(attacker.Id);
        Assert.False(hasPassword);
        Assert.True(confirmed);
        // The password chosen by the stranger no longer works, and their open session is cut
        var byPassword = await CreateClient().PostAsJsonAsync("/api/auth/login", new LoginRequest("victim", Password), Json);
        Assert.Equal(HttpStatusCode.Unauthorized, byPassword.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await attacker.Client.GetAsync("/api/auth/me")).StatusCode);
        // The new session, issued by this very sign-in, is the one that works
        Assert.Equal(HttpStatusCode.OK, (await ClientWith(auth.AccessToken).GetAsync("/api/auth/me")).StatusCode);
    }

    [Fact]
    public async Task AGoogleOnlyAccount_CanChooseAPassword_WithForgotPassword()
    {
        var auth = await ReadAuthAsync(await SignInAsync(Google.IssueTokenFor("jean@example.com", subject: "sub-jean"), "jean"));
        await CreateClient().PostAsJsonAsync("/api/auth/forgot-password", new ForgotPasswordRequest("jean@example.com"), Json);
        var mail = (await MailsAsync(EmailKind.PasswordReset)).Single();
        var url = new Uri(System.Text.RegularExpressions.Regex.Match(mail.TextBody!, @"https?://\S+").Value);
        var query = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(url.Query);

        var reset = await CreateClient().PostAsJsonAsync("/api/auth/reset-password",
            new ResetPasswordRequest(Guid.Parse(query["uid"]!), query["token"]!, "N3w-Passw0rd!"), Json);

        Assert.Equal(HttpStatusCode.NoContent, reset.StatusCode);
        var byPassword = await CreateClient().PostAsJsonAsync("/api/auth/login", new LoginRequest("jean", "N3w-Passw0rd!"), Json);
        Assert.Equal(HttpStatusCode.OK, byPassword.StatusCode);
        // ... and Google still works
        var again = await SignInAsync(Google.IssueTokenFor("jean@example.com", subject: "sub-jean"));
        Assert.Equal(auth.User.Id, (await ReadAuthAsync(again)).User.Id);
    }

    [Fact]
    public async Task TheTokenOfOnePerson_DoesNotSignInAnother()
    {
        var alice = await RegisterUserAsync("alice");
        await RegisterUserAsync("bob");
        var aliceToken = Google.IssueTokenFor("alice@example.com", subject: "sub-alice");

        var auth = await ReadAuthAsync(await SignInAsync(aliceToken));

        Assert.Equal(alice.Id, auth.User.Id);
        Assert.NotEqual("bob", auth.User.UserName);
    }

    [Fact]
    public async Task TwoGoogleAccounts_NeverShareAnAccount()
    {
        var jean = await ReadAuthAsync(await SignInAsync(Google.IssueTokenFor("jean@example.com", subject: "sub-jean"), "jean"));
        var paul = await ReadAuthAsync(await SignInAsync(Google.IssueTokenFor("paul@example.com", subject: "sub-paul"), "paul"));

        Assert.NotEqual(jean.User.Id, paul.User.Id);
        Assert.Equal(2, await UserCountAsync());
    }

    [Fact]
    public async Task TheSessionFromGoogle_IsAnOrdinarySevenDaySession_ThatLogoutAllCuts()
    {
        var auth = await ReadAuthAsync(await SignInAsync(Google.IssueTokenFor("jean@example.com"), "jean"));
        var client = ClientWith(auth.AccessToken);
        Assert.InRange(auth.ExpiresAt, DateTime.UtcNow.AddDays(6.9), DateTime.UtcNow.AddDays(7.1));

        await client.PostAsync("/api/auth/logout-all", null);

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/auth/me")).StatusCode);
    }
}
