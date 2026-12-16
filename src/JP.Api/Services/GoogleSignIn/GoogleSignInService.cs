using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using JP.Api.Data;
using JP.Api.Entities;
using JP.Api.Services.Mailing;

namespace JP.Api.Services.GoogleSignIn;

/// <summary>What happened to a "Continue with Google" attempt. The controller turns each case into an HTTP answer.</summary>
public abstract record GoogleSignInResult
{
    /// <summary>The person is in. <see cref="Created"/> is true for a brand new account.</summary>
    public sealed record SignedIn(User User, bool Created) : GoogleSignInResult;

    /// <summary>Forged, expired or foreign token, or an e-mail address Google itself has not verified.</summary>
    public sealed record InvalidToken : GoogleSignInResult;

    /// <summary>A new person: the front end must ask which user name they want, and gives the token again with it.</summary>
    public sealed record UserNameRequired(string Suggested) : GoogleSignInResult;

    /// <summary>The chosen user name was refused (taken, wrong characters).</summary>
    public sealed record Refused(IReadOnlyList<IdentityError> Errors) : GoogleSignInResult;
}

public class GoogleSignInService(
    IGoogleIdTokenVerifier verifier,
    UserManager<User> userManager,
    AppDbContext db,
    IEmailOutbox outbox,
    AccountLinks links)
{
    /// <summary>The name Identity stores in AspNetUserLogins for these links.</summary>
    public const string LoginProvider = "Google";

    public async Task<GoogleSignInResult> SignInAsync(string idToken, string? userName, string? city, CancellationToken ct)
    {
        var identity = await verifier.VerifyAsync(idToken, ct);
        // An address Google has not verified proves nothing: anybody could claim somebody else's
        if (identity is null || !identity.EmailVerified || string.IsNullOrWhiteSpace(identity.Email))
            return new GoogleSignInResult.InvalidToken();

        // 1. This Google account is already linked: that is the whole proof.
        var linked = await userManager.FindByLoginAsync(LoginProvider, identity.Subject);
        if (linked is not null) return new GoogleSignInResult.SignedIn(linked, Created: false);

        // 2. An account already uses this (Google-verified) address: link it instead of creating a duplicate.
        var existing = await userManager.FindByEmailAsync(identity.Email);
        if (existing is not null) return await LinkAsync(existing, identity, ct);

        // 3. A new person. Without a user name yet, propose one and let the front end ask.
        if (string.IsNullOrWhiteSpace(userName))
            return new GoogleSignInResult.UserNameRequired(await SuggestUserNameAsync(identity, ct));

        return await CreateAsync(identity, userName, city, ct);
    }

    /// <summary>
    /// Links Google to an existing account. When that account's address was never confirmed, somebody may have
    /// registered with an address that is not theirs and chosen the password ("pre-hijacking"): the real owner
    /// just proved the address through Google, so we confirm it AND remove that password, which also logs out
    /// every session opened with it. The owner can choose a new password with "forgot password".
    /// </summary>
    private async Task<GoogleSignInResult> LinkAsync(User user, GoogleIdentity identity, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var added = await userManager.AddLoginAsync(user, new UserLoginInfo(LoginProvider, identity.Subject, LoginProvider));
        if (!added.Succeeded) return new GoogleSignInResult.Refused(added.Errors.ToList());

        if (!user.EmailConfirmed)
        {
            user.EmailConfirmed = true;
            await userManager.UpdateAsync(user);
            if (await userManager.HasPasswordAsync(user))
                await userManager.RemovePasswordAsync(user); // changes the security stamp
        }

        await tx.CommitAsync(ct);
        return new GoogleSignInResult.SignedIn(user, Created: false);
    }

    private async Task<GoogleSignInResult> CreateAsync(GoogleIdentity identity, string userName, string? city, CancellationToken ct)
    {
        var user = new User
        {
            UserName = userName.Trim(),
            Email = identity.Email,
            EmailConfirmed = true, // Google verified it
            City = string.IsNullOrWhiteSpace(city) ? null : city.Trim()
        };

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        // No password: this account signs in with Google (and can add a password through "forgot password")
        var created = await userManager.CreateAsync(user);
        if (!created.Succeeded) return new GoogleSignInResult.Refused(created.Errors.ToList());

        var added = await userManager.AddLoginAsync(user, new UserLoginInfo(LoginProvider, identity.Subject, LoginProvider));
        if (!added.Succeeded) return new GoogleSignInResult.Refused(added.Errors.ToList());

        outbox.Enqueue(user.Id, EmailKind.Welcome, user.Email!, AccountEmails.WelcomeConfirmed(user.UserName!, links.Home()));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new GoogleSignInResult.SignedIn(user, Created: true);
    }

    /// <summary>"Jean-Éric" gives "jean-eric", then "jean-eric-2" if taken: same rules as a shop slug (no accents, no spaces).</summary>
    private async Task<string> SuggestUserNameAsync(GoogleIdentity identity, CancellationToken ct)
    {
        var source = identity.GivenName ?? identity.Name ?? identity.Email.Split('@')[0];
        var baseName = ShopSlug.FromName(source);
        if (ShopSlug.Validate(baseName) is not null) baseName = "membre"; // too short, or a word the site keeps

        // One query: every user name that starts like the proposal (Identity compares user names ignoring case)
        var prefix = baseName.ToUpperInvariant();
        var taken = await db.Users.AsNoTracking()
            .Where(u => u.NormalizedUserName!.StartsWith(prefix))
            .Select(u => u.UserName!)
            .ToListAsync(ct);

        return ShopSlug.FirstFree(baseName, taken.Select(n => n.ToLowerInvariant()).ToHashSet());
    }
}
