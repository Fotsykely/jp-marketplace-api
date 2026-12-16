using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.AspNetCore.DataProtection;

namespace JP.Api.Services;

/// <summary>
/// Settings of the token used by the "confirm your address" link. Identity's default provider has ONE lifespan
/// for every kind of token, and a password reset must stay short (1 hour) while a person may read the welcome
/// mail days later. A second provider, with its own lifespan, solves that.
/// </summary>
public class EmailConfirmationTokenProviderOptions : DataProtectionTokenProviderOptions
{
    public const string ProviderName = "EmailConfirmation";

    public EmailConfirmationTokenProviderOptions()
    {
        // The name is part of what the token is protected with: a confirmation token is useless as a reset token
        Name = ProviderName;
    }
}

public class EmailConfirmationTokenProvider<TUser>(
    IDataProtectionProvider dataProtectionProvider,
    IOptions<EmailConfirmationTokenProviderOptions> options,
    ILogger<DataProtectorTokenProvider<TUser>> logger)
    : DataProtectorTokenProvider<TUser>(dataProtectionProvider, options, logger)
    where TUser : class;
