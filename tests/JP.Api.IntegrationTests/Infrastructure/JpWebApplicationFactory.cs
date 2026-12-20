using JP.Api.Services.GoogleSignIn;
using JP.Api.Services.Mailing;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace JP.Api.IntegrationTests.Infrastructure;

/// <summary>
/// Starts the real API in memory (no network port) with test settings.
/// <c>WebApplicationFactory&lt;Program&gt;</c> runs Program.cs, so the tests go through the same
/// controllers, services, EF Core and JWT validation as production.
/// </summary>
public class JpWebApplicationFactory(string connectionString) : WebApplicationFactory<Program>
{
    public const string JwtKey = "integration-tests-signing-key-0123456789-abcdef";
    public const string StripeWebhookSecret = "whsec_integration_tests_secret";

    private readonly string _photoDirectory =
        Path.Combine(Path.GetTempPath(), "jp-api-tests-uploads-" + Guid.NewGuid().ToString("N"));

    /// <summary>Replaces the SMTP server: tests read what the API "sent" here.</summary>
    public FakeEmailSender EmailSender { get; } = new();

    /// <summary>Replaces Google: tests choose which ID tokens "Google" accepts.</summary>
    public FakeGoogleIdTokenVerifier GoogleVerifier { get; } = new();

    /// <summary>The client id the tests configure: "Continue with Google" exists when there is one.</summary>
    public const string GoogleClientId = "test-google-client-id.apps.googleusercontent.com";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        // Not "Development": that environment would run the migrations and the demo seed against
        // the developer's own database. The fixture migrates the test container itself.
        builder.UseEnvironment("Testing");

        // UseSetting is read by Program.cs even for the values it reads eagerly (like Jwt:Key).
        builder.UseSetting("ConnectionStrings:Default", connectionString);
        builder.UseSetting("Jwt:Key", JwtKey);
        // Online payment is off by default in the app; the Stripe tests need the checkout endpoint
        builder.UseSetting("Payments:Enabled", "true");
        builder.UseSetting("Stripe:SecretKey", "sk_test_not_used_in_tests");
        builder.UseSetting("Stripe:WebhookSecret", StripeWebhookSecret);

        // Request limits are off by default: the tests sign in and write far more than a person would.
        // RateLimitingTests turns them on (with tiny limits) in its own factory.
        builder.UseSetting("RateLimiting:Enabled", "false");

        // The expiry worker must never wake up in the middle of a test and touch our data
        builder.UseSetting("ReservationExpiry:CheckInterval", "24:00:00");

        // Same for the e-mail worker: tests run the processor themselves, when they want to.
        // A small batch and few attempts make the batch and "gives up" cases quick to arrange.
        builder.UseSetting("EmailOutbox:PollInterval", "24:00:00");
        builder.UseSetting("EmailOutbox:BatchSize", "3");
        builder.UseSetting("EmailOutbox:MaxAttempts", "3");
        // "Continue with Google" is switched on, with a fake instead of the real check of the ID token
        builder.UseSetting("Google:ClientId", GoogleClientId);
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IEmailSender>();
            services.AddSingleton<IEmailSender>(EmailSender);
            services.RemoveAll<IGoogleIdTokenVerifier>();
            services.AddSingleton<IGoogleIdTokenVerifier>(GoogleVerifier);
        });

        // Uploaded photos go to a temporary folder, not into the project
        builder.UseSetting("PhotoStorage:Directory", _photoDirectory);
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing && Directory.Exists(_photoDirectory))
            Directory.Delete(_photoDirectory, recursive: true);
    }
}
