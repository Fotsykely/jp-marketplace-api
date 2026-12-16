using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace JP.Api.Services;

/// <summary>
/// What the JWT carries instead of the account's security stamp.
/// Identity changes the stamp whenever the password changes (or on "log out everywhere"), so a token
/// whose fingerprint no longer matches the stored stamp belongs to a revoked session.
/// A JWT is readable by anyone who holds it, and Identity also uses the stamp as the key of its other
/// codes (reset links, confirmation links): so the token only gets a one-way fingerprint, never the stamp.
/// </summary>
public static class SecurityStampFingerprint
{
    /// <summary>Name of the claim in the token ("sstamp", like the other short JWT claim names).</summary>
    public const string ClaimType = "sstamp";

    /// <summary>The first 16 bytes of the SHA-256 of the stamp, in URL-safe Base64.</summary>
    public static string Of(string? securityStamp)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(securityStamp ?? string.Empty));
        return Base64Url.EncodeToString(hash.AsSpan(0, 16));
    }

    public static bool Matches(string? securityStamp, string? fingerprint) =>
        fingerprint is not null && string.Equals(Of(securityStamp), fingerprint, StringComparison.Ordinal);
}
