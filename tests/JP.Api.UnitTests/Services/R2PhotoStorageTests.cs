using JP.Api.Services;

namespace JP.Api.UnitTests.Services;

/// <summary>The naming and URL rules of the R2 storage (the upload itself needs a real bucket).</summary>
public class R2PhotoStorageTests
{
    private const string Base = "https://images.example.com";

    [Fact]
    public void BuildKey_IsAGeneratedName_WithTheLowercasedExtension()
    {
        var key = R2PhotoStorage.BuildKey(".JPG");

        Assert.Matches(@"^[0-9a-f]{32}\.jpg$", key);
        Assert.NotEqual(key, R2PhotoStorage.BuildKey(".JPG"));
    }

    [Theory]
    [InlineData("https://images.example.com")]
    [InlineData("https://images.example.com/")]
    public void PublicUrl_JoinsTheBaseAndTheKey_WithOneSlash(string baseUrl) =>
        Assert.Equal("https://images.example.com/a.jpg", R2PhotoStorage.PublicUrl(baseUrl, "a.jpg"));

    [Fact]
    public void TryGetKey_ReadsBackTheKeyOfOurUrls() =>
        Assert.Equal("a.jpg", R2PhotoStorage.TryGetKey(Base, $"{Base}/a.jpg"));

    [Theory]
    [InlineData("/uploads/a.jpg")]                    // saved before R2: not in the bucket
    [InlineData("https://other.example.com/a.jpg")]   // someone else's address
    [InlineData("https://images.example.com.evil.org/a.jpg")]
    [InlineData("https://images.example.com/")]       // no key at all
    public void TryGetKey_IsNull_ForAnythingThatIsNotAnObjectOfTheBucket(string url) =>
        Assert.Null(R2PhotoStorage.TryGetKey(Base, url));

    [Fact]
    public void TryGetKey_KeepsOnlyTheLastSegment_SoACraftedUrlCannotReachAnotherObject() =>
        Assert.Equal("secret.jpg", R2PhotoStorage.TryGetKey(Base, $"{Base}/../private/secret.jpg"));

    [Theory]
    [InlineData(".jpg", "image/jpeg")]
    [InlineData(".png", "image/png")]
    [InlineData(".webp", "image/webp")]
    [InlineData(".exe", "application/octet-stream")]
    public void ContentTypeFor_FollowsTheExtension(string extension, string expected) =>
        Assert.Equal(expected, R2PhotoStorage.ContentTypeFor(extension));
}
