namespace JP.Api.Services;

/// <summary>Bound to the "PhotoStorage" section of appsettings.</summary>
public class PhotoStorageOptions
{
    public const string SectionName = "PhotoStorage";

    public const string LocalProvider = "Local";
    public const string R2Provider = "R2";

    /// <summary>"Local" (disk of the server, for development) or "R2" (Cloudflare R2, for production).</summary>
    public string Provider { get; set; } = LocalProvider;

    /// <summary>Local only: folder where files are written, relative to the app content root.</summary>
    public string Directory { get; set; } = "uploads";

    /// <summary>Local only: URL prefix under which the folder is served.</summary>
    public string RequestPath { get; set; } = "/uploads";

    /// <summary>R2 only: the bucket and the keys to reach it.</summary>
    public R2Settings R2 { get; set; } = new();

    public bool UsesR2 => string.Equals(Provider, R2Provider, StringComparison.OrdinalIgnoreCase);

    public class R2Settings
    {
        /// <summary>Cloudflare account id (dashboard > R2 > right column).</summary>
        public string AccountId { get; set; } = "";

        /// <summary>Secret: set with user-secrets or an environment variable, never in appsettings.</summary>
        public string AccessKeyId { get; set; } = "";

        /// <summary>Secret: set with user-secrets or an environment variable, never in appsettings.</summary>
        public string SecretAccessKey { get; set; } = "";

        public string Bucket { get; set; } = "";

        /// <summary>Address under which the bucket is public, e.g. "https://images.example.com" (no trailing slash).</summary>
        public string PublicBaseUrl { get; set; } = "";
    }
}
