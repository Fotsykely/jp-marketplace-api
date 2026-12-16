using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using JP.Api.Dtos;
using JP.Api.IntegrationTests.Infrastructure;
using JP.Api.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace JP.Api.IntegrationTests;

/// <summary>Register, login and "who am I" through the real API and database.</summary>
public class AuthTests(IntegrationFixture fixture) : IntegrationTestBase(fixture)
{
    private const string Password = "Password123!";

    private static RegisterRequest NewRegistration(
        string userName = "alice", string? email = null, string password = Password) =>
        new(userName, email ?? $"{userName}@example.com", password, "Lyon");

    // ---------- Register ----------

    [Fact]
    public async Task Register_WithValidData_Returns201_AToken_AndNoPassword()
    {
        var response = await CreateClient().PostAsJsonAsync("/api/auth/register", NewRegistration());

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        var auth = (await response.Content.ReadFromJsonAsync<AuthResponse>(Json))!;
        Assert.False(string.IsNullOrWhiteSpace(auth.AccessToken));
        Assert.True(auth.ExpiresAt > DateTime.UtcNow);
        Assert.Equal("alice", auth.User.UserName);
        Assert.Equal("alice@example.com", auth.User.Email);
        Assert.Equal("Lyon", auth.User.City);

        // The response must never leak the password or its hash
        var body = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain(Password, body);
        Assert.DoesNotContain("passwordHash", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Register_StoresAHashedPassword_NotThePlainOne()
    {
        await CreateClient().PostAsJsonAsync("/api/auth/register", NewRegistration());

        var stored = await WithDbAsync(db => Task.FromResult(db.Users.Single().PasswordHash));

        Assert.NotNull(stored);
        Assert.NotEqual(Password, stored);
    }

    [Fact]
    public async Task Register_ReturnedToken_IsAcceptedByProtectedEndpoints()
    {
        var client = CreateClient();
        var response = await client.PostAsJsonAsync("/api/auth/register", NewRegistration());
        var auth = (await response.Content.ReadFromJsonAsync<AuthResponse>(Json))!;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);

        var me = await client.GetAsync("/api/auth/me");

        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
    }

    [Fact]
    public async Task Register_WithDuplicateEmail_Returns400()
    {
        await RegisterUserAsync("alice");

        var response = await CreateClient().PostAsJsonAsync("/api/auth/register",
            NewRegistration("someone-else", email: "alice@example.com"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Register_WithDuplicateUserName_Returns400()
    {
        await RegisterUserAsync("alice");

        var response = await CreateClient().PostAsJsonAsync("/api/auth/register",
            NewRegistration("alice", email: "other@example.com"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Theory]
    [InlineData("Short1!")]       // 7 characters: under the 8 minimum
    [InlineData("password123!")]  // no uppercase letter
    [InlineData("Password!!!!")]  // no digit
    public async Task Register_WithWeakPassword_Returns400(string password)
    {
        var response = await CreateClient().PostAsJsonAsync("/api/auth/register",
            NewRegistration(password: password));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Theory]
    [InlineData("ab", "ab@example.com")]            // user name shorter than 3
    [InlineData("alice", "not-an-email")]           // invalid email
    public async Task Register_WithInvalidFields_Returns400(string userName, string email)
    {
        var response = await CreateClient().PostAsJsonAsync("/api/auth/register",
            NewRegistration(userName, email));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    // ---------- Login ----------

    [Theory]
    [InlineData("alice")]               // by user name
    [InlineData("alice@example.com")]   // by email
    public async Task Login_WithValidCredentials_Returns200_AndAWorkingToken(string login)
    {
        await RegisterUserAsync("alice");
        var client = CreateClient();

        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(login, Password));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var auth = (await response.Content.ReadFromJsonAsync<AuthResponse>(Json))!;
        Assert.Equal("alice", auth.User.UserName);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/auth/me")).StatusCode);
    }

    [Fact]
    public async Task Login_WithWrongPassword_Returns401()
    {
        await RegisterUserAsync("alice");

        var response = await CreateClient().PostAsJsonAsync("/api/auth/login",
            new LoginRequest("alice", "WrongPassword1!"));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Login_WithUnknownUser_Returns401_WithTheSameMessageAsAWrongPassword()
    {
        await RegisterUserAsync("alice");
        var client = CreateClient();

        var wrongPassword = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest("alice", "WrongPassword1!"));
        var unknownUser = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest("ghost", Password));

        Assert.Equal(HttpStatusCode.Unauthorized, unknownUser.StatusCode);
        // Same answer in both cases: the API must not reveal which accounts exist
        Assert.Equal(
            await wrongPassword.Content.ReadAsStringAsync(),
            await unknownUser.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Login_WithMissingFields_Returns400()
    {
        var response = await CreateClient().PostAsJsonAsync("/api/auth/login", new { });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    // ---------- Me ----------

    [Fact]
    public async Task Me_ReturnsTheLoggedInAccount()
    {
        var alice = await RegisterUserAsync("alice");

        var response = await alice.Client.GetAsync("/api/auth/me");

        var me = (await response.Content.ReadFromJsonAsync<UserDto>(Json))!;
        Assert.Equal(alice.Id, me.Id);
        Assert.Equal("alice@example.com", me.Email);
    }

    [Fact]
    public async Task Me_WithGarbageToken_Returns401()
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "not.a.jwt");

        var response = await client.GetAsync("/api/auth/me");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Me_WithTokenOfADeletedUser_Returns401()
    {
        var alice = await RegisterUserAsync("alice");
        await WithDbAsync(async db =>
        {
            db.Users.RemoveRange(db.Users);
            await db.SaveChangesAsync();
        });

        var response = await alice.Client.GetAsync("/api/auth/me");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    // ---------- Sessions (revocable: the token carries a fingerprint of the account's security stamp) ----------

    [Fact]
    public async Task LogoutAll_Returns204_AndTheTokenUsedIsRejectedAfterwards()
    {
        var alice = await RegisterUserAsync("alice");
        Assert.Equal(HttpStatusCode.OK, (await alice.Client.GetAsync("/api/auth/me")).StatusCode);

        var logout = await alice.Client.PostAsync("/api/auth/logout-all", null);

        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await alice.Client.GetAsync("/api/auth/me")).StatusCode);
    }

    [Fact]
    public async Task LogoutAll_CutsEveryOpenSessionOfTheAccount()
    {
        var alice = await RegisterUserAsync("alice");
        // A second device: another login, another token, same account
        var otherDevice = CreateClient();
        var login = await otherDevice.PostAsJsonAsync("/api/auth/login", new LoginRequest("alice", Password));
        var auth = (await login.Content.ReadFromJsonAsync<AuthResponse>(Json))!;
        otherDevice.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);
        Assert.Equal(HttpStatusCode.OK, (await otherDevice.GetAsync("/api/auth/me")).StatusCode);

        await alice.Client.PostAsync("/api/auth/logout-all", null);

        Assert.Equal(HttpStatusCode.Unauthorized, (await otherDevice.GetAsync("/api/auth/me")).StatusCode);
    }

    [Fact]
    public async Task LogoutAll_ThenLoggingInAgain_GivesAWorkingToken()
    {
        var alice = await RegisterUserAsync("alice");
        await alice.Client.PostAsync("/api/auth/logout-all", null);
        var client = CreateClient();

        var login = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest("alice", Password));
        var auth = (await login.Content.ReadFromJsonAsync<AuthResponse>(Json))!;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/auth/me")).StatusCode);
    }

    [Fact]
    public async Task LogoutAll_OnlyCutsTheSessionsOfTheCaller()
    {
        var alice = await RegisterUserAsync("alice");
        var bob = await RegisterUserAsync("bob");

        await alice.Client.PostAsync("/api/auth/logout-all", null);

        Assert.Equal(HttpStatusCode.OK, (await bob.Client.GetAsync("/api/auth/me")).StatusCode);
    }

    [Fact]
    public async Task LogoutAll_WithoutToken_Returns401()
    {
        var response = await CreateClient().PostAsync("/api/auth/logout-all", null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Session_SurvivesSavingThePhoneNumber()
    {
        // The phone number is saved straight in the table: it must not touch the security stamp
        var alice = await RegisterUserAsync("alice", withPhone: false);

        var contact = await alice.Client.PutAsJsonAsync("/api/users/me/contact", new UpdateContactRequest("034 12 345 67"), Json);

        Assert.Equal(HttpStatusCode.OK, contact.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await alice.Client.GetAsync("/api/auth/me")).StatusCode);
    }

    [Fact]
    public async Task Session_WithAFingerprintMatchingTheStoredStamp_IsAccepted()
    {
        // Sanity check of the test helper: a hand-made token with the right fingerprint works,
        // so the rejections below are really caused by the missing or wrong fingerprint
        var alice = await RegisterUserAsync("alice");
        var stamp = await WithDbAsync(db => Task.FromResult(db.Users.Single().SecurityStamp));

        var client = ClientWithToken(alice.Id, "alice", SecurityStampFingerprint.Of(stamp));

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/auth/me")).StatusCode);
    }

    [Fact]
    public async Task Session_WithATokenWithoutFingerprint_Returns401()
    {
        // A well-signed token issued before sessions were revocable: the person logs in again once
        var alice = await RegisterUserAsync("alice");

        var client = ClientWithToken(alice.Id, "alice", fingerprint: null);

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/auth/me")).StatusCode);
    }

    [Fact]
    public async Task Session_WithAFingerprintOfAnotherStamp_Returns401()
    {
        var alice = await RegisterUserAsync("alice");

        var client = ClientWithToken(alice.Id, "alice", SecurityStampFingerprint.Of("an-old-stamp"));

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/auth/me")).StatusCode);
    }

    [Fact]
    public async Task Session_IsAlsoCheckedOnOtherProtectedEndpoints()
    {
        // The check is in the authentication step, not in AuthController: it protects the whole API
        var alice = await RegisterUserAsync("alice");
        await alice.Client.PostAsync("/api/auth/logout-all", null);

        var response = await alice.Client.GetAsync("/api/users/me/favorites");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    /// <summary>A client with a hand-made token signed with the test key, to control the fingerprint claim.</summary>
    private HttpClient ClientWithToken(Guid userId, string userName, string? fingerprint)
    {
        var jwt = Fixture.Factory.Services.GetRequiredService<IOptions<JwtOptions>>().Value;
        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, userId.ToString()),
            new(JwtRegisteredClaimNames.UniqueName, userName)
        };
        if (fingerprint is not null)
            claims.Add(new Claim(SecurityStampFingerprint.ClaimType, fingerprint));

        var token = new JwtSecurityToken(
            jwt.Issuer, jwt.Audience, claims,
            expires: DateTime.UtcNow.AddMinutes(5),
            signingCredentials: new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwt.Key)), SecurityAlgorithms.HmacSha256));

        var client = CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", new JwtSecurityTokenHandler().WriteToken(token));
        return client;
    }

    // ---------- Public profile ----------

    [Fact]
    public async Task PublicProfile_IsAnonymous_AndNeverExposesTheEmail()
    {
        var alice = await RegisterUserAsync("alice");

        var response = await CreateClient().GetAsync($"/api/users/{alice.Id}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("alice", body);
        Assert.DoesNotContain("alice@example.com", body);
        Assert.DoesNotContain("email", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task PublicProfile_OfUnknownUser_Returns404()
    {
        var response = await CreateClient().GetAsync($"/api/users/{Guid.NewGuid()}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
