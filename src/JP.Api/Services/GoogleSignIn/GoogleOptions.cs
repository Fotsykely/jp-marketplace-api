namespace JP.Api.Services.GoogleSignIn;

/// <summary>
/// Bound to the "Google" section. The client id comes from the Google Cloud Console and goes in user-secrets
/// (Google:ClientId). It is not secret (it is visible in the address of the Google page), but it is specific to
/// one deployment. Without it the sign-in endpoint does not exist (404) and the front end hides its button.
/// The client SECRET stays on the Next.js server only: this API never needs it, it just checks the ID token.
/// </summary>
public class GoogleOptions
{
    public const string SectionName = "Google";

    public string ClientId { get; set; } = "";

    public bool IsConfigured => !string.IsNullOrWhiteSpace(ClientId);
}
