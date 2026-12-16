using JP.Api.Services;

namespace JP.Api.UnitTests.Services;

public class SecurityStampFingerprintTests
{
    [Fact]
    public void Of_IsStable_ForTheSameStamp()
    {
        Assert.Equal(SecurityStampFingerprint.Of("abc"), SecurityStampFingerprint.Of("abc"));
    }

    [Fact]
    public void Of_ChangesWhenTheStampChanges()
    {
        Assert.NotEqual(SecurityStampFingerprint.Of("abc"), SecurityStampFingerprint.Of("abd"));
    }

    [Fact]
    public void Of_IsShortAndSafeInAUrlOrAClaim()
    {
        var fingerprint = SecurityStampFingerprint.Of("ABCDEFGHIJKLMNOPQRSTUVWXYZ234567");

        // 16 bytes in URL-safe Base64, no padding
        Assert.Equal(22, fingerprint.Length);
        Assert.All(fingerprint, c => Assert.True(char.IsAsciiLetterOrDigit(c) || c is '-' or '_'));
    }

    [Fact]
    public void Matches_IsTrue_ForTheFingerprintOfTheSameStamp()
    {
        Assert.True(SecurityStampFingerprint.Matches("abc", SecurityStampFingerprint.Of("abc")));
    }

    [Fact]
    public void Matches_IsFalse_ForAnotherStamp_OrNoFingerprint()
    {
        Assert.False(SecurityStampFingerprint.Matches("abc", SecurityStampFingerprint.Of("other")));
        Assert.False(SecurityStampFingerprint.Matches("abc", null));
        Assert.False(SecurityStampFingerprint.Matches("abc", ""));
    }
}
