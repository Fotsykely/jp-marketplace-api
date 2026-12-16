namespace JP.Api.Services.Mailing;

/// <summary>Bound to the "Frontend" section of appsettings: where the links of the mails point to.</summary>
public class FrontendOptions
{
    public const string SectionName = "Frontend";

    /// <summary>Public address of the Next.js site, without a trailing slash. Set the real one in production.</summary>
    public string BaseUrl { get; set; } = "http://localhost:3000";
}
