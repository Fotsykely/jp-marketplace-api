using Google.Apis.Auth;
using Microsoft.Extensions.Options;

namespace JP.Api.Services.GoogleSignIn;

/// <summary>What Google says about the person, once the ID token is proven genuine.</summary>
public record GoogleIdentity(string Subject, string Email, bool EmailVerified, string? GivenName, string? Name);

/// <summary>
/// Checks an ID token received from the front end. Behind an interface so the tests can say "this token
/// belongs to jean@gmail.com" without calling Google.
/// </summary>
public interface IGoogleIdTokenVerifier
{
    /// <summary>The identity in the token, or null when the token is not valid (forged, expired, for another app).</summary>
    Task<GoogleIdentity?> VerifyAsync(string idToken, CancellationToken ct);
}

public class GoogleIdTokenVerifier(IOptions<GoogleOptions> options) : IGoogleIdTokenVerifier
{
    public async Task<GoogleIdentity?> VerifyAsync(string idToken, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(idToken)) return null;

        try
        {
            // Checks the signature against Google's public keys (cached by the library), the issuer, the
            // expiry, and that the token was issued FOR THIS APP: a token Google gave to another site is refused.
            var payload = await GoogleJsonWebSignature.ValidateAsync(
                idToken, new GoogleJsonWebSignature.ValidationSettings { Audience = [options.Value.ClientId] });

            return new GoogleIdentity(payload.Subject, payload.Email, payload.EmailVerified, payload.GivenName, payload.Name);
        }
        // The library reports a bad token in several ways: InvalidJwtException for a well-formed but wrong one,
        // and plain Format/Argument/Json exceptions when the text is not even a JWT. All of them mean "not a
        // valid token" (401). A network failure while fetching Google's keys is NOT one of them: it must stay
        // an error, or an outage at Google would look like every person sending a bad token.
        catch (Exception e) when (e is InvalidJwtException or FormatException or ArgumentException
                                      or Newtonsoft.Json.JsonException or System.Text.Json.JsonException)
        {
            return null;
        }
    }
}
