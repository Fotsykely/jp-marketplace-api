using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Options;
using MimeKit;

namespace JP.Api.Services.Mailing;

/// <summary>One mail, ready for the SMTP server.</summary>
public record EmailMessage(string To, string Subject, string? Html, string? Text);

/// <summary>
/// Sends one mail. Throws when the server did not accept it, so the caller can try again later.
/// An interface (like IPhotoStorage) so tests use a fake instead of a real SMTP server.
/// </summary>
public interface IEmailSender
{
    Task SendAsync(EmailMessage message, CancellationToken ct);
}

public class SmtpEmailSender(IOptions<EmailOptions> options) : IEmailSender
{
    public async Task SendAsync(EmailMessage message, CancellationToken ct)
    {
        var settings = options.Value;
        var smtp = settings.Smtp;

        if (string.IsNullOrWhiteSpace(smtp.Host))
            throw new InvalidOperationException("Email:Smtp:Host is not configured.");
        if (string.IsNullOrWhiteSpace(settings.FromAddress))
            throw new InvalidOperationException("Email:FromAddress is not configured.");

        var hasCredentials = !string.IsNullOrEmpty(smtp.UserName);
        // A wrong setting must never send the login (the Resend API key) in clear text
        if (hasCredentials && smtp.Security == SmtpSecurity.None)
            throw new InvalidOperationException(
                "Email:Smtp has a user name but Security is None: refusing to send credentials unencrypted. Use StartTls or SslOnConnect.");
        // Say what is missing: otherwise MailKit fails later with "Value cannot be null (Parameter 'password')"
        if (hasCredentials && string.IsNullOrEmpty(smtp.Password))
            throw new InvalidOperationException("Email:Smtp:UserName is set but Email:Smtp:Password is not (for Resend, the password is the API key).");

        var mime = new MimeMessage();
        mime.From.Add(new MailboxAddress(settings.FromName, settings.FromAddress));
        mime.To.Add(MailboxAddress.Parse(message.To));
        mime.Subject = message.Subject;
        // HTML and plain text together: the mail client picks the one it can show
        mime.Body = new BodyBuilder { HtmlBody = message.Html, TextBody = message.Text }.ToMessageBody();

        // CheckCertificateRevocation = false: the OCSP/CRL lookup often cannot finish (macOS, firewalls) and then
        // MailKit refuses a perfectly valid certificate ("incomplete certificate revocation check").
        // The certificate chain and the host name are still verified; only the "was it revoked" query is skipped.
        using var client = new SmtpClient { Timeout = 20_000, CheckCertificateRevocation = false };
        await client.ConnectAsync(smtp.Host, smtp.Port, ToSocketOptions(smtp.Security), ct);
        if (smtp is { UserName: { Length: > 0 } userName, Password: { } password })
            await client.AuthenticateAsync(userName, password, ct);
        // MailKit 5 sends a "request" that wraps the message (it can also carry per-recipient options)
        await client.SendAsync(new SendRequest(mime), ct);
        await client.DisconnectAsync(quit: true, ct);
    }

    private static SecureSocketOptions ToSocketOptions(SmtpSecurity security) => security switch
    {
        SmtpSecurity.StartTls => SecureSocketOptions.StartTls,       // required: no silent fallback to plain text
        SmtpSecurity.SslOnConnect => SecureSocketOptions.SslOnConnect,
        _ => SecureSocketOptions.None
    };
}
