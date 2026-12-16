using JP.Api.IntegrationTests.Infrastructure;
using JP.Api.Services;
using JP.Api.Services.Mailing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace JP.Api.IntegrationTests;

/// <summary>The settings of appsettings.json, as the application really reads them.</summary>
public class ConfigurationTests(IntegrationFixture fixture) : IntegrationTestBase(fixture)
{
    [Fact]
    public void ReservationDuration_IsFortyEightHours_NotFortyEightDays()
    {
        // "48:00:00" would be read as 48 days: this test reads the real appsettings.json
        using var scope = Fixture.Factory.Services.CreateScope();

        var options = scope.ServiceProvider.GetRequiredService<IOptions<ReservationExpiryOptions>>().Value;

        Assert.Equal(TimeSpan.FromHours(48), options.Duration);
    }

    [Fact]
    public void Session_LastsSevenDays()
    {
        // Sessions are revocable (security stamp), so they can last a week
        using var scope = Fixture.Factory.Services.CreateScope();

        var jwt = scope.ServiceProvider.GetRequiredService<IOptions<JwtOptions>>().Value;

        Assert.Equal(TimeSpan.FromDays(7), TimeSpan.FromMinutes(jwt.ExpirationMinutes));
    }

    [Fact]
    public void EmailOutbox_KeepsTheJournalThirtyDays_AndRetriesAfterAMinute()
    {
        // "30.00:00:00" is 30 days; "30:00:00" would be read as 30 DAYS too: this reads the real appsettings.json
        using var scope = Fixture.Factory.Services.CreateScope();

        var outbox = scope.ServiceProvider.GetRequiredService<IOptions<EmailOutboxOptions>>().Value;

        Assert.Equal(TimeSpan.FromDays(30), outbox.Retention);
        Assert.Equal(TimeSpan.FromMinutes(1), outbox.RetryBaseDelay);
    }

    [Fact]
    public void Email_HasASenderName_AndNoSmtpServerOutsideDevelopment()
    {
        // Production must say where to send (user-secrets or environment): nothing is assumed for it
        using var scope = Fixture.Factory.Services.CreateScope();

        var email = scope.ServiceProvider.GetRequiredService<IOptions<EmailOptions>>().Value;

        Assert.Equal("JP Marketplace", email.FromName);
        Assert.False(string.IsNullOrWhiteSpace(email.FromAddress));
        Assert.Equal("", email.Smtp.Host);
    }

    [Fact]
    public void ReservationLimit_IsThreePerBuyer()
    {
        using var scope = Fixture.Factory.Services.CreateScope();

        var limit = scope.ServiceProvider.GetRequiredService<IOptions<ReservationLimitOptions>>().Value;

        Assert.Equal(3, limit.MaxActivePerBuyer);
    }
}
