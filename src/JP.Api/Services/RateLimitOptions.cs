namespace JP.Api.Services;

/// <summary>Bound to the "RateLimiting" section of appsettings.</summary>
public class RateLimitOptions
{
    public const string SectionName = "RateLimiting";

    /// <summary>Switch for the request limits (the account lockout is always on).</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Anonymous routes of /api/auth (login, register, Google, forgot/reset password, confirm e-mail):
    /// counted per IP address, because the caller has no account yet.
    /// </summary>
    public WindowLimit Auth { get; set; } = new() { PermitLimit = 10, Window = TimeSpan.FromMinutes(1) };

    /// <summary>Everything that writes (offers, items, shops, photos...): counted per signed-in user.</summary>
    public WindowLimit Writes { get; set; } = new() { PermitLimit = 60, Window = TimeSpan.FromMinutes(1) };

    public LockoutSettings Lockout { get; set; } = new();

    public class WindowLimit
    {
        /// <summary>How many requests are accepted in one window.</summary>
        public int PermitLimit { get; set; }

        public TimeSpan Window { get; set; }
    }

    public class LockoutSettings
    {
        /// <summary>Wrong passwords in a row before the account is locked.</summary>
        public int MaxFailedAttempts { get; set; } = 10;

        /// <summary>How long a locked account refuses every login, even with the right password.</summary>
        public TimeSpan Duration { get; set; } = TimeSpan.FromMinutes(15);
    }
}
