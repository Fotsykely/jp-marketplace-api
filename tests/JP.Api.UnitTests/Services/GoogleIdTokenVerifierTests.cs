using JP.Api.Services.GoogleSignIn;
using Microsoft.Extensions.Options;

namespace JP.Api.UnitTests.Services;

public class GoogleIdTokenVerifierTests
{
    private static GoogleIdTokenVerifier Verifier() =>
        new(Options.Create(new GoogleOptions { ClientId = "test-client.apps.googleusercontent.com" }));

    // None of these reach Google's servers: the token is refused before any key is fetched. A token that is
    // well formed but signed with an unknown key does need Google's keys, so it is not tested here (no network in unit tests).
    [Theory]
    [InlineData("")]
    [InlineData("not-a-jwt")]
    [InlineData("a.b")]
    [InlineData("a.b.c")]
    [InlineData("***.***.***")]
    [InlineData("eyJhbGciOiJub25lIn0.eyJzdWIiOiIxIn0.")] // alg "none": the classic forged token
    public async Task AMalformedOrForgedToken_IsNotAnIdentity_AndDoesNotThrow(string token)
    {
        Assert.Null(await Verifier().VerifyAsync(token, CancellationToken.None));
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData("abc.apps.googleusercontent.com", true)]
    public void IsConfigured_OnlyWhenThereIsAClientId(string clientId, bool expected)
    {
        Assert.Equal(expected, new GoogleOptions { ClientId = clientId }.IsConfigured);
    }
}
