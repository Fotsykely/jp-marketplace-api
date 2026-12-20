namespace JP.Api.Services;

/// <summary>
/// Refuses to start in production with settings that are fine on a laptop and wrong online: a weak or demo signing key,
/// links to localhost in the e-mails, no mail server. Nothing fails loudly otherwise: the API would start and send
/// broken links. All the problems are reported together, so one deploy is enough to fix them.
/// </summary>
public static class ProductionConfigurationCheck
{
    public const int MinimumJwtKeyLength = 32;

    /// <summary>The problems found, one sentence each; empty when the configuration is fit for production.</summary>
    public static IReadOnlyList<string> Problems(IConfiguration config)
    {
        var problems = new List<string>();

        var jwtKey = config[$"{JwtOptions.SectionName}:{nameof(JwtOptions.Key)}"] ?? "";
        if (jwtKey.Length < MinimumJwtKeyLength)
            problems.Add($"Jwt:Key must have at least {MinimumJwtKeyLength} characters (random, kept secret).");
        else if (jwtKey.Contains("change-me", StringComparison.OrdinalIgnoreCase))
            problems.Add("Jwt:Key is still the development key: set a random one of your own.");

        var frontend = config["Frontend:BaseUrl"] ?? "";
        if (!IsPublicHttpsUrl(frontend))
            problems.Add("Frontend:BaseUrl must be the public https:// address of the site (the links of the e-mails point to it).");

        if (string.IsNullOrWhiteSpace(config["Email:Smtp:Host"]))
            problems.Add("Email:Smtp:Host is empty: no e-mail (confirmation, password reset, notifications) could be sent.");

        // Online payment is off by default; when it is on, Stripe sends the buyer back to these pages
        if (config.GetValue<bool>("Payments:Enabled"))
        {
            if (string.IsNullOrWhiteSpace(config["Stripe:SecretKey"]) || string.IsNullOrWhiteSpace(config["Stripe:WebhookSecret"]))
                problems.Add("Payments are enabled but Stripe:SecretKey or Stripe:WebhookSecret is empty.");
            var defaults = new StripeOptions();
            if (!IsPublicHttpsUrl(config["Stripe:SuccessUrl"] ?? defaults.SuccessUrl)
                || !IsPublicHttpsUrl(config["Stripe:CancelUrl"] ?? defaults.CancelUrl))
                problems.Add("Stripe:SuccessUrl and Stripe:CancelUrl must be public https:// addresses.");
        }

        return problems;
    }

    /// <summary>Throws one exception that lists every problem. Call it only in production.</summary>
    public static void EnsureValid(IConfiguration config)
    {
        var problems = Problems(config);
        if (problems.Count > 0)
            throw new InvalidOperationException(
                "The configuration is not fit for production:" + Environment.NewLine + "- " + string.Join(Environment.NewLine + "- ", problems));
    }

    private static bool IsPublicHttpsUrl(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps
        && !uri.IsLoopback
        && !uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase);
}
