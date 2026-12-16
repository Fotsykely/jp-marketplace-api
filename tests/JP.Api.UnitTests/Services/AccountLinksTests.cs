using JP.Api.Services.Mailing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;

namespace JP.Api.UnitTests.Services;

public class AccountLinksTests
{
    private static AccountLinks Links(string baseUrl = "https://jp.test") =>
        new(Options.Create(new FrontendOptions { BaseUrl = baseUrl }));

    // A real Identity token is Base64 with "+", "/" and "=" in it
    private const string IdentityToken = "CfDJ8Pq+3/zk0ab=cd+ef/gh==";

    [Fact]
    public void EncodeToken_ThenDecode_GivesTheSameToken()
    {
        var encoded = AccountLinks.EncodeToken(IdentityToken);

        Assert.True(AccountLinks.TryDecodeToken(encoded, out var token));
        Assert.Equal(IdentityToken, token);
    }

    [Fact]
    public void EncodeToken_HasNoCharacterThatBreaksAUrl()
    {
        var encoded = AccountLinks.EncodeToken(IdentityToken);

        Assert.DoesNotContain('+', encoded);
        Assert.DoesNotContain('/', encoded);
        Assert.DoesNotContain('=', encoded);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("***")]
    [InlineData("a")] // one Base64 character cannot be decoded
    public void TryDecodeToken_RefusesWhatIsNotAnEncodedToken(string? value)
    {
        Assert.False(AccountLinks.TryDecodeToken(value, out var token));
        Assert.Equal("", token);
    }

    [Fact]
    public void ResetPassword_PointsToTheFrontEnd_WithTheAccountAndTheEncodedToken()
    {
        var userId = Guid.NewGuid();

        var url = new Uri(Links().ResetPassword(userId, IdentityToken));

        Assert.Equal("https://jp.test/mot-de-passe/nouveau", url.GetLeftPart(UriPartial.Path));
        var query = QueryHelpers.ParseQuery(url.Query);
        Assert.Equal(userId.ToString(), query["uid"]);
        Assert.True(AccountLinks.TryDecodeToken(query["token"], out var token));
        Assert.Equal(IdentityToken, token);
    }

    [Fact]
    public void ConfirmEmail_PointsToTheConfirmationPage()
    {
        var url = new Uri(Links().ConfirmEmail(Guid.NewGuid(), IdentityToken));

        Assert.Equal("https://jp.test/confirmer-email", url.GetLeftPart(UriPartial.Path));
    }

    [Theory]
    [InlineData("https://jp.test/")]
    [InlineData("https://jp.test")]
    public void ATrailingSlashInTheBaseUrl_DoesNotDoubleTheSlash(string baseUrl)
    {
        var links = Links(baseUrl);

        Assert.Equal("https://jp.test/mot-de-passe-oublie", links.ForgotPasswordPage());
        Assert.Equal("https://jp.test/compte/securite", links.SecurityPage());
        Assert.Equal("https://jp.test", links.Home());
    }
}
