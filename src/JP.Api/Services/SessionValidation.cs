using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using JP.Api.Data;

namespace JP.Api.Services;

/// <summary>
/// Runs after the JWT signature and expiry are valid (<c>JwtBearerEvents.OnTokenValidated</c>, a bit like a
/// Spring Security filter placed after the token check). A signed token is not enough: the account must still
/// exist and its security stamp must be the one the token was issued with, otherwise the session was revoked.
/// </summary>
public static class SessionValidation
{
    public static async Task ValidateAsync(TokenValidatedContext context)
    {
        var principal = context.Principal;
        var fingerprint = principal?.FindFirstValue(SecurityStampFingerprint.ClaimType);

        // A token without the claim was issued before sessions became revocable: log in again
        if (!Guid.TryParse(principal?.FindFirstValue(JwtRegisteredClaimNames.Sub), out var userId) || fingerprint is null)
        {
            context.Fail("Session invalide.");
            return;
        }

        var db = context.HttpContext.RequestServices.GetRequiredService<AppDbContext>();
        // An anonymous type, so "no such account" (null) is not confused with "an account whose stamp is null"
        var account = await db.Users.AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new { u.SecurityStamp })
            .FirstOrDefaultAsync(context.HttpContext.RequestAborted);

        if (account is null || !SecurityStampFingerprint.Matches(account.SecurityStamp, fingerprint))
            context.Fail("Session révoquée.");
    }
}
