using JP.Api.Services;

namespace JP.Api.UnitTests.Services;

public class PhoneNumbersTests
{
    [Theory]
    [InlineData("034 12 345 67", "+261341234567")]      // local number: the leading 0 becomes the country code
    [InlineData("0341234567", "+261341234567")]
    [InlineData("(034) 12.345-67", "+261341234567")]    // separators are ignored
    [InlineData("+261 34 12 345 67", "+261341234567")]  // already international
    [InlineData("00261341234567", "+261341234567")]     // 00 is the + of landlines
    [InlineData("261341234567", "+261341234567")]       // typed without the +
    [InlineData("+33 6 12 34 56 78", "+33612345678")]   // another country is kept as it is
    [InlineData("  034 12 345 67  ", "+261341234567")]
    public void ToInternational_NormalisesWhatWasTyped(string typed, string expected)
    {
        Assert.Equal(expected, PhoneNumbers.ToInternational(typed));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("()()()")]            // allowed by the pattern, but not a number
    [InlineData("12345")]             // too short
    [InlineData("034 12")]
    [InlineData("+1234567890123456")] // 16 digits: more than any phone number
    public void ToInternational_ReturnsNull_WhenItCannotBeAPhoneNumber(string? typed)
    {
        Assert.Null(PhoneNumbers.ToInternational(typed));
    }

    [Fact]
    public void ToInternational_UsesTheGivenCountryCodeForLocalNumbers()
    {
        Assert.Equal("+33612345678", PhoneNumbers.ToInternational("06 12 34 56 78", defaultCountryCode: "33"));
    }
}
