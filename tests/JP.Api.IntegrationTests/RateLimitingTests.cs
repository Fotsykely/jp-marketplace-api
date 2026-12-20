using System.Net;
using System.Net.Http.Json;
using JP.Api.Dtos;
using JP.Api.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;

namespace JP.Api.IntegrationTests;

/// <summary>
/// The request limits, switched on with tiny values (3 requests per minute) in an API instance of their own:
/// the shared one has them off, because the other tests sign in and write far more than a person would.
/// </summary>
public class RateLimitingTests(IntegrationFixture fixture) : IntegrationTestBase(fixture)
{
    private const int Limit = 3;

    private WebApplicationFactory<Program> LimitedFactory() => Fixture.Factory
        .WithWebHostBuilder(b =>
        {
            b.UseSetting("RateLimiting:Enabled", "true");
            b.UseSetting("RateLimiting:Auth:PermitLimit", Limit.ToString());
            b.UseSetting("RateLimiting:Writes:PermitLimit", Limit.ToString());
        });

    private static Task<HttpResponseMessage> LoginAsync(HttpClient client) =>
        client.PostAsJsonAsync("/api/auth/login", new LoginRequest("nobody", "wrong-password"), Json);

    private static Task<HttpResponseMessage> WriteAsync(HttpClient client) =>
        client.PutAsJsonAsync("/api/users/me/contact", new UpdateContactRequest(TestPhone), Json);

    [Fact]
    public async Task Login_IsRefusedWith429_OnceTheLimitIsReached()
    {
        var client = LimitedFactory().CreateClient();

        for (var i = 0; i < Limit; i++)
            Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(client)).StatusCode);
        var refused = await LoginAsync(client);

        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        Assert.True(refused.Headers.RetryAfter?.Delta > TimeSpan.Zero, "Retry-After must say when to come back");
        Assert.Contains("Trop de requêtes", await refused.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task TheAuthRoutes_ShareOneLimit_PerIpAddress()
    {
        var client = LimitedFactory().CreateClient();

        for (var i = 0; i < Limit; i++) await LoginAsync(client);

        // Another anonymous route of /api/auth counts in the same budget
        var forgot = await client.PostAsJsonAsync("/api/auth/forgot-password", new ForgotPasswordRequest("a@example.com"), Json);
        Assert.Equal(HttpStatusCode.TooManyRequests, forgot.StatusCode);
    }

    [Fact]
    public async Task Writes_AreLimitedPerUser_NotForEveryone()
    {
        var alice = await RegisterUserAsync("alice");
        var bob = await RegisterUserAsync("bob");
        var limited = LimitedFactory();
        var asAlice = ClientWithTokenOf(limited, alice);
        var asBob = ClientWithTokenOf(limited, bob);

        for (var i = 0; i < Limit; i++)
            Assert.Equal(HttpStatusCode.OK, (await WriteAsync(asAlice)).StatusCode);

        Assert.Equal(HttpStatusCode.TooManyRequests, (await WriteAsync(asAlice)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await WriteAsync(asBob)).StatusCode);
    }

    [Fact]
    public async Task Reads_AreNotLimited()
    {
        var client = LimitedFactory().CreateClient();

        for (var i = 0; i < Limit * 3; i++)
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/items")).StatusCode);
    }

    [Fact]
    public async Task WhenSwitchedOff_NothingIsLimited()
    {
        // The shared instance of the tests has the limits off
        var client = CreateClient();

        for (var i = 0; i < Limit * 3; i++)
            Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(client)).StatusCode);
    }

    /// <summary>The same user (same token), but talking to the API instance that has the limits on.</summary>
    private static HttpClient ClientWithTokenOf(WebApplicationFactory<Program> limited, TestUser user)
    {
        var client = limited.CreateClient();
        client.DefaultRequestHeaders.Authorization = user.Client.DefaultRequestHeaders.Authorization;
        return client;
    }
}
