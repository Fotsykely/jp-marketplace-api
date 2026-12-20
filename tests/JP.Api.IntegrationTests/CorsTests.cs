using System.Net;
using JP.Api.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;

namespace JP.Api.IntegrationTests;

/// <summary>Which browser sites may call the API: only those listed in the "Cors" section.</summary>
public class CorsTests(IntegrationFixture fixture) : IntegrationTestBase(fixture)
{
    private const string Allowed = "https://www.example.com";

    private WebApplicationFactory<Program> FactoryAllowing(params string[] origins) => Fixture.Factory
        .WithWebHostBuilder(b =>
        {
            for (var i = 0; i < origins.Length; i++)
                b.UseSetting($"Cors:AllowedOrigins:{i}", origins[i]);
        });

    private static async Task<HttpResponseMessage> PreflightAsync(HttpClient client, string origin)
    {
        var request = new HttpRequestMessage(HttpMethod.Options, "/api/items");
        request.Headers.Add("Origin", origin);
        request.Headers.Add("Access-Control-Request-Method", "POST");
        return await client.SendAsync(request);
    }

    [Fact]
    public async Task AListedOrigin_IsAllowed()
    {
        var client = FactoryAllowing(Allowed).CreateClient();

        var response = await PreflightAsync(client, Allowed);

        Assert.Equal(Allowed, response.Headers.GetValues("Access-Control-Allow-Origin").Single());
    }

    [Fact]
    public async Task AnUnlistedOrigin_IsNotAllowed()
    {
        var client = FactoryAllowing(Allowed).CreateClient();

        var response = await PreflightAsync(client, "https://evil.example.org");

        Assert.False(response.Headers.Contains("Access-Control-Allow-Origin"));
    }

    [Fact]
    public async Task ATrailingSlashInTheSetting_DoesNotBreakTheMatch()
    {
        var client = FactoryAllowing(Allowed + "/").CreateClient();

        var response = await PreflightAsync(client, Allowed);

        Assert.Equal(Allowed, response.Headers.GetValues("Access-Control-Allow-Origin").Single());
    }

    [Fact]
    public async Task WithoutAnySetting_NoOriginIsAllowed()
    {
        // appsettings.json ships an empty list: production must name its site explicitly
        var client = FactoryAllowing().CreateClient();

        var response = await PreflightAsync(client, Allowed);

        Assert.False(response.Headers.Contains("Access-Control-Allow-Origin"));
        Assert.NotEqual(HttpStatusCode.InternalServerError, response.StatusCode);
    }
}
