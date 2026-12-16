using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace JP.Api.Services.Mailing;

/// <summary>A button in the mail. Only absolute http(s) links are accepted.</summary>
public record EmailAction(string Label, string Url);

/// <summary>What a mail says, without any layout: <see cref="EmailRenderer"/> turns it into HTML and plain text.</summary>
public record EmailTemplate(
    string Subject,
    string Heading,
    IReadOnlyList<string> Paragraphs,
    EmailAction? Action = null,
    string? Footnote = null);

/// <summary>The finished mail: what is stored in the outbox.</summary>
public record EmailContent(string Subject, string Html, string Text);

/// <summary>
/// One layout for every mail of the site (same colours as the front end), in HTML and in plain text.
/// Every value is HTML-encoded: an item title or a user name can contain anything.
/// </summary>
public static partial class EmailRenderer
{
    public const string BrandName = "JP Marketplace";

    // The "Subject" column holds 200 characters
    private const int MaxSubjectLength = 200;

    private const string Brand = "#ffd400";
    private const string Ink = "#0a0a0a";
    private const string Muted = "#525252";

    public static EmailContent Render(EmailTemplate template)
    {
        if (template.Action is { } action && !IsHttpUrl(action.Url))
            throw new ArgumentException("The link of a mail must be an absolute http(s) URL.", nameof(template));

        var subject = Truncate(SingleLine(template.Subject), MaxSubjectLength);
        var heading = SingleLine(template.Heading);
        return new EmailContent(subject, RenderHtml(subject, heading, template), RenderText(heading, template));
    }

    private static string RenderHtml(string subject, string heading, EmailTemplate template)
    {
        static string e(string value) => WebUtility.HtmlEncode(value);
        var html = new StringBuilder();
        html.Append($"""
            <!DOCTYPE html>
            <html lang="fr">
            <head>
            <meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <title>{e(subject)}</title>
            </head>
            <body style="margin:0;padding:0;background:#f4f4f0;">
            <table role="presentation" width="100%" cellpadding="0" cellspacing="0" style="background:#f4f4f0;padding:24px 12px;">
            <tr><td align="center">
            <table role="presentation" width="100%" cellpadding="0" cellspacing="0" style="max-width:560px;background:#ffffff;border:2px solid {Ink};">
            <tr><td style="background:{Brand};border-bottom:2px solid {Ink};padding:16px 24px;font:bold 18px Arial,Helvetica,sans-serif;text-transform:uppercase;color:{Ink};">{e(BrandName)}</td></tr>
            <tr><td style="padding:24px;font:16px/1.5 Arial,Helvetica,sans-serif;color:{Ink};">
            <h1 style="margin:0 0 16px;font:bold 22px/1.2 Arial,Helvetica,sans-serif;text-transform:uppercase;color:{Ink};">{e(heading)}</h1>

            """);

        foreach (var paragraph in template.Paragraphs)
            html.Append($"""<p style="margin:0 0 16px;">{e(paragraph)}</p>""").Append('\n');

        if (template.Action is { } action)
        {
            html.Append($"""
                <p style="margin:24px 0;"><a href="{e(action.Url)}" style="display:inline-block;background:{Brand};border:2px solid {Ink};color:{Ink};padding:12px 20px;font:bold 15px Arial,Helvetica,sans-serif;text-decoration:none;text-transform:uppercase;">{e(action.Label)}</a></p>
                <p style="margin:0 0 16px;font-size:13px;color:{Muted};">Si le bouton ne fonctionne pas, copie ce lien dans ton navigateur :<br><a href="{e(action.Url)}" style="color:{Ink};word-break:break-all;">{e(action.Url)}</a></p>

                """);
        }

        if (!string.IsNullOrWhiteSpace(template.Footnote))
            html.Append($"""<p style="margin:0 0 16px;font-size:13px;color:{Muted};">{e(template.Footnote)}</p>""").Append('\n');

        html.Append($"""
            </td></tr>
            </table>
            <p style="max-width:560px;margin:16px 0 0;font:12px/1.4 Arial,Helvetica,sans-serif;color:{Muted};">Tu reçois ce message parce qu'un compte {e(BrandName)} utilise cette adresse e-mail.</p>
            </td></tr>
            </table>
            </body>
            </html>
            """);
        return html.ToString();
    }

    private static string RenderText(string heading, EmailTemplate template)
    {
        var text = new StringBuilder();
        text.AppendLine(heading.ToUpperInvariant()).AppendLine();

        foreach (var paragraph in template.Paragraphs)
            text.AppendLine(paragraph).AppendLine();

        if (template.Action is { } action)
            text.AppendLine($"{action.Label} :").AppendLine(action.Url).AppendLine();

        if (!string.IsNullOrWhiteSpace(template.Footnote))
            text.AppendLine(template.Footnote).AppendLine();

        text.AppendLine("--");
        text.Append($"Tu reçois ce message parce qu'un compte {BrandName} utilise cette adresse e-mail.");
        return text.ToString();
    }

    private static bool IsHttpUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https";

    // A line break in a subject or a heading must not be able to start another mail header
    private static string SingleLine(string value) => Whitespace().Replace(value, " ").Trim();

    private static string Truncate(string value, int max) =>
        value.Length <= max ? value : string.Concat(value.AsSpan(0, max - 1), "…");

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
