namespace JP.Api.Services.Mailing;

/// <summary>Bound to the "Email" section of appsettings.</summary>
public class EmailOptions
{
    public const string SectionName = "Email";

    /// <summary>
    /// The sender address. Without a domain name, Resend only accepts "onboarding@resend.dev", and
    /// only delivers to the address of the Resend account itself. Set the real one once the domain is verified.
    /// </summary>
    public string FromAddress { get; set; } = "";

    public string FromName { get; set; } = "JP Marketplace";

    public SmtpOptions Smtp { get; set; } = new();
}

/// <summary>How the SMTP connection is secured.</summary>
public enum SmtpSecurity
{
    None,         // plain text: only for a local test server (Mailpit)
    StartTls,     // starts in plain text, then upgrades (port 587): the usual choice
    SslOnConnect  // encrypted from the first byte (port 465)
}

/// <summary>Bound to "Email:Smtp". The user name and password go through user-secrets or environment variables.</summary>
public class SmtpOptions
{
    /// <summary>Empty means "not configured": e-mails stay in the outbox and are not delivered.</summary>
    public string Host { get; set; } = "";

    public int Port { get; set; } = 587;
    public SmtpSecurity Security { get; set; } = SmtpSecurity.None;

    /// <summary>With Resend: "resend". Leave empty for a server without login (Mailpit).</summary>
    public string? UserName { get; set; }

    /// <summary>With Resend: the API key.</summary>
    public string? Password { get; set; }
}
