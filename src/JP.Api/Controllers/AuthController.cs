using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using JP.Api.Data;
using JP.Api.Dtos;
using JP.Api.Entities;
using JP.Api.Services;
using JP.Api.Services.GoogleSignIn;
using JP.Api.Services.Mailing;
using Microsoft.Extensions.Options;

namespace JP.Api.Controllers;

[ApiController]
[Route("api/auth")]
public class AuthController(
    UserManager<User> userManager,
    TokenService tokenService,
    AppDbContext db,
    IEmailOutbox outbox,
    AccountLinks links,
    GoogleSignInService googleSignIn,
    IOptions<GoogleOptions> google) : ControllerBase
{
    // POST /api/auth/register
    // Creates the account, queues the welcome mail (with the link that confirms the address) and logs in.
    // The account and the mail are saved together: no account without its mail, no mail without its account.
    [EnableRateLimiting("auth")]
    [HttpPost("register")]
    public async Task<ActionResult<AuthResponse>> Register(RegisterRequest req, CancellationToken ct)
    {
        var user = new User
        {
            UserName = req.UserName.Trim(),
            Email = req.Email.Trim(),
            City = req.City
        };

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        // Hashes the password, checks the rules (length, unique email...) and saves
        var result = await userManager.CreateAsync(user, req.Password);

        if (!result.Succeeded)
        {
            // Turn Identity's errors into a standard 400 (same shape as validation errors)
            foreach (var error in result.Errors)
                ModelState.AddModelError(error.Code, error.Description);
            return ValidationProblem(ModelState);
        }

        var token = await userManager.GenerateEmailConfirmationTokenAsync(user);
        outbox.Enqueue(user.Id, EmailKind.Welcome, user.Email!,
            AccountEmails.Welcome(user.UserName!, links.ConfirmEmail(user.Id, token)));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return StatusCode(StatusCodes.Status201Created, BuildAuthResponse(user));
    }

    // POST /api/auth/login
    [EnableRateLimiting("auth")]
    [HttpPost("login")]
    public async Task<ActionResult<AuthResponse>> Login(LoginRequest req)
    {
        var login = req.Login.Trim();
        var user = login.Contains('@')
            ? await userManager.FindByEmailAsync(login)
            : await userManager.FindByNameAsync(login);

        // Same answer for "unknown user", "wrong password" and "account locked": don't reveal which accounts exist
        // (nor that one is locked). A locked account refuses even the right password until the lockout ends,
        // or until its owner resets the password through the mailed link.
        if (user is null || await userManager.IsLockedOutAsync(user))
            return InvalidCredentials();

        if (!await userManager.CheckPasswordAsync(user, req.Password))
        {
            // Counts the failure; once the limit is reached the account gets locked
            await userManager.AccessFailedAsync(user);
            return InvalidCredentials();
        }

        await userManager.ResetAccessFailedCountAsync(user);
        return BuildAuthResponse(user);
    }

    // POST /api/auth/google   { "idToken": "...", "userName": "...", "city": "..." }
    // "Continue with Google". The front end did the OAuth dance with Google and sends the ID token it received;
    // WE check it (signature, audience, expiry): the front end is never trusted about who the person is.
    //   200 known person (Google already linked, or an account with the same address got linked)
    //   201 new account created (needs userName)
    //   409 username_required (+ suggestedUserName): a new person who has not chosen a user name yet
    //   401 invalid token / address not verified by Google, 400 refused user name, 404 when Google is not configured
    [EnableRateLimiting("auth")]
    [HttpPost("google")]
    public async Task<ActionResult<AuthResponse>> SignInWithGoogle(GoogleLoginRequest req, CancellationToken ct)
    {
        if (!google.Value.IsConfigured) return NotFound();

        var result = await googleSignIn.SignInAsync(req.IdToken, req.UserName, req.City, ct);
        switch (result)
        {
            case GoogleSignInResult.SignedIn signedIn:
                var response = BuildAuthResponse(signedIn.User);
                return signedIn.Created ? StatusCode(StatusCodes.Status201Created, response) : response;

            case GoogleSignInResult.UserNameRequired required:
                var problem = new ProblemDetails { Title = "Choisissez un pseudo pour finir de créer votre compte." };
                problem.Extensions["code"] = "username_required";
                problem.Extensions["suggestedUserName"] = required.Suggested;
                return Conflict(problem);

            case GoogleSignInResult.Refused refused:
                foreach (var error in refused.Errors)
                    ModelState.AddModelError(error.Code, error.Description);
                return ValidationProblem(ModelState);

            default:
                return Unauthorized(new ProblemDetails { Title = "Connexion avec Google impossible." });
        }
    }

    // GET /api/auth/me  (requires a valid token)
    [Authorize]
    [HttpGet("me")]
    public async Task<ActionResult<UserDto>> Me()
    {
        // "sub" is the user id we put in the token (see TokenService)
        var id = User.FindFirstValue(JwtRegisteredClaimNames.Sub);
        var user = id is null ? null : await userManager.FindByIdAsync(id);
        return user is null ? Unauthorized() : UserDto.From(user);
    }

    // POST /api/auth/forgot-password   { "email": "..." }
    // ALWAYS answers 204, whether the account exists or not: this endpoint must not tell who has an account.
    // If it exists, a mail with a one-time link goes to the outbox (at most one every 2 minutes per account).
    [EnableRateLimiting("auth")]
    [HttpPost("forgot-password")]
    public async Task<IActionResult> ForgotPassword(ForgotPasswordRequest req, CancellationToken ct)
    {
        var user = await userManager.FindByEmailAsync(req.Email.Trim());
        if (user is not null
            && !await outbox.QueuedRecentlyAsync(user.Id, EmailKind.PasswordReset, AccountEmails.ResendDelay, ct))
        {
            // The token is tied to the account's security stamp: it stops working as soon as the password changes
            var token = await userManager.GeneratePasswordResetTokenAsync(user);
            outbox.Enqueue(user.Id, EmailKind.PasswordReset, user.Email!,
                AccountEmails.PasswordReset(user.UserName!, links.ResetPassword(user.Id, token)));
            await db.SaveChangesAsync(ct);
        }
        return NoContent();
    }

    // POST /api/auth/reset-password   { "userId": "...", "token": "...", "newPassword": "..." }
    // userId and token are the two values of the link in the mail. On success the new password is saved,
    // every session of the account is cut (security stamp), and the address counts as confirmed
    // (only the owner of the mailbox could have used the link).
    [EnableRateLimiting("auth")]
    [HttpPost("reset-password")]
    public async Task<IActionResult> ResetPassword(ResetPasswordRequest req, CancellationToken ct)
    {
        var user = await userManager.FindByIdAsync(req.UserId.ToString());
        if (user is null || !AccountLinks.TryDecodeToken(req.Token, out var token))
            return InvalidLink();

        // The password change, the confirmation and the "password changed" mail are saved together or not at all
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var result = await userManager.ResetPasswordAsync(user, token, req.NewPassword);
        if (!result.Succeeded)
        {
            if (result.Errors.Any(e => e.Code == nameof(IdentityErrorDescriber.InvalidToken)))
                return InvalidLink();

            // Weak password: the token is not used up, the person can try again with the same link
            foreach (var error in result.Errors)
                ModelState.AddModelError(nameof(ResetPasswordRequest.NewPassword), error.Description);
            return ValidationProblem(ModelState);
        }

        user.EmailConfirmed = true;
        // Whoever owns the mailbox may get back in, even if the account was locked by a wave of wrong passwords
        user.AccessFailedCount = 0;
        user.LockoutEnd = null;
        outbox.Enqueue(user.Id, EmailKind.PasswordChanged, user.Email!,
            AccountEmails.PasswordChanged(user.UserName!, links.ForgotPasswordPage()));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return NoContent();
    }

    // POST /api/auth/confirm-email   { "userId": "...", "token": "..." }
    // The two values of the link in the welcome mail. Needs no login: the link is the proof, and people often
    // open it on their phone. Confirming an address does NOT change the security stamp, so sessions stay open.
    // Answering 204 for an address that is already confirmed makes a second click (or an old mail) harmless.
    [EnableRateLimiting("auth")]
    [HttpPost("confirm-email")]
    public async Task<IActionResult> ConfirmEmail(ConfirmEmailRequest req)
    {
        var user = await userManager.FindByIdAsync(req.UserId.ToString());
        if (user is null) return InvalidLink();
        if (user.EmailConfirmed) return NoContent();
        if (!AccountLinks.TryDecodeToken(req.Token, out var token)) return InvalidLink();

        var result = await userManager.ConfirmEmailAsync(user, token);
        return result.Succeeded ? NoContent() : InvalidLink();
    }

    // POST /api/auth/resend-confirmation  (requires a valid token)
    // A new mail with a fresh link, for someone who lost the first one. At most one every 2 minutes
    // (the welcome mail counts): 429 with Retry-After otherwise. Nothing to do when already confirmed.
    [Authorize]
    [HttpPost("resend-confirmation")]
    public async Task<IActionResult> ResendConfirmation(CancellationToken ct)
    {
        var id = User.FindFirstValue(JwtRegisteredClaimNames.Sub);
        var user = id is null ? null : await userManager.FindByIdAsync(id);
        if (user is null) return Unauthorized();
        if (user.EmailConfirmed) return NoContent();

        if (await outbox.QueuedRecentlyAsync(user.Id, [EmailKind.Welcome, EmailKind.ConfirmEmail], AccountEmails.ResendDelay, ct))
        {
            Response.Headers.RetryAfter = ((int)AccountEmails.ResendDelay.TotalSeconds).ToString();
            return Problem(
                title: "Un e-mail vient d'être envoyé. Patientez quelques minutes avant d'en demander un autre.",
                statusCode: StatusCodes.Status429TooManyRequests);
        }

        var token = await userManager.GenerateEmailConfirmationTokenAsync(user);
        outbox.Enqueue(user.Id, EmailKind.ConfirmEmail, user.Email!,
            AccountEmails.ConfirmEmail(user.UserName!, links.ConfirmEmail(user.Id, token)));
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    private UnauthorizedObjectResult InvalidCredentials() =>
        Unauthorized(new ProblemDetails { Title = "Identifiants invalides." });

    private ObjectResult InvalidLink() =>
        Problem(title: "Ce lien est invalide ou a expiré. Demande-en un nouveau.", statusCode: StatusCodes.Status400BadRequest);

    // POST /api/auth/logout-all  (requires a valid token)
    // Changing the security stamp makes every token issued before (this one included) fail
    // SessionValidation: the account is logged out on all its devices. Logging in again gives a new token.
    [Authorize]
    [HttpPost("logout-all")]
    public async Task<IActionResult> LogoutAll()
    {
        var id = User.FindFirstValue(JwtRegisteredClaimNames.Sub);
        var user = id is null ? null : await userManager.FindByIdAsync(id);
        if (user is null) return Unauthorized();

        var result = await userManager.UpdateSecurityStampAsync(user);
        return result.Succeeded ? NoContent() : StatusCode(StatusCodes.Status500InternalServerError);
    }

    // Shared by register and login: a fresh token plus the account details
    private AuthResponse BuildAuthResponse(User user)
    {
        var (token, expiresAt) = tokenService.CreateToken(user);
        return new AuthResponse(token, expiresAt, UserDto.From(user));
    }
}
