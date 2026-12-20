using JP.Api.Services;
using Microsoft.Extensions.Configuration;

namespace JP.Api.UnitTests.Services;

/// <summary>What the API refuses in production, and what it accepts.</summary>
public class ProductionConfigurationCheckTests
{
    private static Dictionary<string, string?> Good() => new()
    {
        ["Jwt:Key"] = "0123456789abcdef0123456789abcdef-random",
        ["Frontend:BaseUrl"] = "https://www.example.com",
        ["Email:Smtp:Host"] = "smtp.resend.com"
    };

    private static IReadOnlyList<string> Check(Dictionary<string, string?> settings) =>
        ProductionConfigurationCheck.Problems(new ConfigurationBuilder().AddInMemoryCollection(settings).Build());

    [Fact]
    public void ACompleteConfiguration_HasNoProblem() => Assert.Empty(Check(Good()));

    [Fact]
    public void AShortJwtKey_IsRefused()
    {
        var settings = Good();
        settings["Jwt:Key"] = "too-short";

        Assert.Contains(Check(settings), p => p.StartsWith("Jwt:Key must have"));
    }

    [Fact]
    public void TheDevelopmentJwtKey_IsRefused_EvenWhenLongEnough()
    {
        var settings = Good();
        settings["Jwt:Key"] = "dev-only-signing-key-change-me-in-production-0123456789";

        Assert.Contains(Check(settings), p => p.Contains("development key"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("http://localhost:3000")]
    [InlineData("http://www.example.com")]       // not https
    [InlineData("https://localhost")]
    [InlineData("www.example.com")]              // not an absolute URL
    public void AFrontendAddressThatIsNotPublicHttps_IsRefused(string baseUrl)
    {
        var settings = Good();
        settings["Frontend:BaseUrl"] = baseUrl;

        Assert.Contains(Check(settings), p => p.StartsWith("Frontend:BaseUrl"));
    }

    [Fact]
    public void WithoutAMailServer_IsRefused()
    {
        var settings = Good();
        settings.Remove("Email:Smtp:Host");

        Assert.Contains(Check(settings), p => p.StartsWith("Email:Smtp:Host"));
    }

    [Fact]
    public void StripeSettings_AreOnlyCheckedWhenPaymentsAreEnabled()
    {
        Assert.Empty(Check(Good()));

        var settings = Good();
        settings["Payments:Enabled"] = "true";
        var problems = Check(settings);

        Assert.Contains(problems, p => p.Contains("Stripe:SecretKey"));
        Assert.Contains(problems, p => p.Contains("Stripe:SuccessUrl"));   // the default points to localhost
    }

    [Fact]
    public void EveryProblemIsReportedAtOnce()
    {
        var problems = Check(new Dictionary<string, string?>());

        Assert.Equal(3, problems.Count);
    }

    [Fact]
    public void EnsureValid_ThrowsOneExceptionListingTheProblems()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>()).Build();

        var error = Assert.Throws<InvalidOperationException>(() => ProductionConfigurationCheck.EnsureValid(config));

        Assert.Contains("Jwt:Key", error.Message);
        Assert.Contains("Frontend:BaseUrl", error.Message);
        Assert.Contains("Email:Smtp:Host", error.Message);
    }
}
