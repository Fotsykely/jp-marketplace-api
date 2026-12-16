namespace JP.Api.Services;

/// <summary>
/// Turns the phone number a user typed ("034 12 345 67") into the international form that
/// <c>tel:</c> and WhatsApp links need ("+261341234567").
/// </summary>
public static class PhoneNumbers
{
    /// <summary>Madagascar: a number that starts with a single 0 is a local number.</summary>
    public const string DefaultCountryCode = "261";

    private const int MinDigits = 8;
    private const int MaxDigits = 15; // E.164

    /// <summary>
    /// "+261 34 12 345 67", "00261341234567" and "034 12 345 67" all give "+261341234567".
    /// Returns null when what was typed cannot be a phone number (too few or too many digits).
    /// </summary>
    public static string? ToInternational(string? typed, string defaultCountryCode = DefaultCountryCode)
    {
        if (string.IsNullOrWhiteSpace(typed)) return null;

        var trimmed = typed.Trim();
        var digits = new string(trimmed.Where(char.IsAsciiDigit).ToArray());

        string international;
        if (trimmed.StartsWith('+')) international = digits;
        else if (digits.StartsWith("00")) international = digits[2..];
        else if (digits.StartsWith('0')) international = defaultCountryCode + digits[1..];
        else international = digits; // typed without the + (e.g. "261341234567")

        return international.Length is >= MinDigits and <= MaxDigits ? "+" + international : null;
    }
}
