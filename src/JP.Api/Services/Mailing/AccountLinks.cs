using System.Text;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;

namespace JP.Api.Services.Mailing;

/// <summary>
/// The links put in the mails. They point to pages of the Next.js site. Those of an account (reset, confirmation) call
/// this API with the same values and carry the account id (never the e-mail address) and the Identity token;
/// those of a negotiation lead to an item or to the person's lists, and carry nothing secret.
/// </summary>
public class AccountLinks(IOptions<FrontendOptions> options)
{
    private string Base => options.Value.BaseUrl.TrimEnd('/');

    public string ResetPassword(Guid userId, string token) =>
        QueryHelpers.AddQueryString($"{Base}/mot-de-passe/nouveau",
            new Dictionary<string, string?> { ["uid"] = userId.ToString(), ["token"] = EncodeToken(token) });

    public string ConfirmEmail(Guid userId, string token) =>
        QueryHelpers.AddQueryString($"{Base}/confirmer-email",
            new Dictionary<string, string?> { ["uid"] = userId.ToString(), ["token"] = EncodeToken(token) });

    public string ForgotPasswordPage() => $"{Base}/mot-de-passe-oublie";

    public string SecurityPage() => $"{Base}/compte/securite";

    public string Home() => Base;

    public string Catalogue() => $"{Base}/catalogue";

    public string Item(Guid itemId) => $"{Base}/articles/{itemId}";

    /// <summary>The seller's page: offers received by default, or one of its tabs ("reservations", "vendus").</summary>
    public string MySales(string? tab = null) => tab is null ? $"{Base}/compte/ventes" : $"{Base}/compte/ventes?onglet={tab}";

    /// <summary>The buyer's page: offers made by default, or one of its tabs ("reservations", "achats").</summary>
    public string MyOffers(string? tab = null) => tab is null ? $"{Base}/compte/offres" : $"{Base}/compte/offres?onglet={tab}";

    /// <summary>Identity tokens are Base64 ("+", "/", "="): re-encoded in URL-safe Base64 so a mail client cannot break the link.</summary>
    public static string EncodeToken(string token) => WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(token));

    /// <summary>The reverse. False when the value is not a valid encoding (a link cut or edited by hand).</summary>
    public static bool TryDecodeToken(string? encoded, out string token)
    {
        token = "";
        if (string.IsNullOrWhiteSpace(encoded)) return false;
        try
        {
            token = Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(encoded));
            return token.Length > 0;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
