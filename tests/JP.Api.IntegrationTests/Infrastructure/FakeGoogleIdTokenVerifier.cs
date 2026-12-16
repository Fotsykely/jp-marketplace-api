using System.Collections.Concurrent;
using JP.Api.Services.GoogleSignIn;

namespace JP.Api.IntegrationTests.Infrastructure;

/// <summary>
/// Stands in for Google in the integration tests: a test "issues" a token for an identity, and the API
/// accepts exactly that token. Any other string is a forged token. Cleared before each test.
/// </summary>
public class FakeGoogleIdTokenVerifier : IGoogleIdTokenVerifier
{
    private readonly ConcurrentDictionary<string, GoogleIdentity> _tokens = new();

    /// <summary>A token Google would have given for this person.</summary>
    public string IssueTokenFor(
        string email, string subject = "google-sub-1", bool emailVerified = true,
        string? givenName = null, string? name = null)
    {
        var token = $"fake-id-token-{Guid.NewGuid():N}";
        _tokens[token] = new GoogleIdentity(subject, email, emailVerified, givenName, name);
        return token;
    }

    public Task<GoogleIdentity?> VerifyAsync(string idToken, CancellationToken ct) =>
        Task.FromResult(_tokens.GetValueOrDefault(idToken));

    public void Reset() => _tokens.Clear();
}
