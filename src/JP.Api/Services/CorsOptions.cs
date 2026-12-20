namespace JP.Api.Services;

/// <summary>Bound to the "Cors" section of appsettings.</summary>
public class CorsOptions
{
    public const string SectionName = "Cors";

    /// <summary>
    /// Sites allowed to call the API from a browser (e.g. "https://www.example.com"), without a trailing slash.
    /// Empty means no browser site is allowed. In production: <c>Cors__AllowedOrigins__0=https://...</c>.
    /// </summary>
    public string[] AllowedOrigins { get; set; } = [];
}
