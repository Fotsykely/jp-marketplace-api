using System.Globalization;

namespace JP.Api.Services.Mailing;

/// <summary>
/// An amount as a person reads it in a mail: "50 000 Ar", "12,50 €". Written by hand on purpose: the output must
/// not depend on the culture data of the machine (a container without ICU would print something else).
/// </summary>
public static class MoneyFormat
{
    private static readonly NumberFormatInfo French = new()
    {
        NumberGroupSeparator = " ", // narrow no-break space: the figures never split across two lines
        NumberDecimalSeparator = ",",
        NumberGroupSizes = [3]
    };

    /// <param name="currency">ISO 4217 code, any case (the <c>Stripe:Currency</c> setting).</param>
    public static string Format(decimal amount, string currency)
    {
        var code = currency.Trim().ToUpperInvariant();
        return code switch
        {
            // The ariary has no subunit in practice: prices are whole numbers
            "MGA" => $"{amount.ToString("N0", French)} Ar",
            "EUR" => $"{amount.ToString(HasCents(amount) ? "N2" : "N0", French)} €",
            "USD" => $"{amount.ToString(HasCents(amount) ? "N2" : "N0", French)} $",
            _ => $"{amount.ToString(HasCents(amount) ? "N2" : "N0", French)} {code}"
        };
    }

    private static bool HasCents(decimal amount) => amount != decimal.Truncate(amount);
}
