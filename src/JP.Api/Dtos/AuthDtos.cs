using System.ComponentModel.DataAnnotations;
using JP.Api.Entities;

namespace JP.Api.Dtos;

public record RegisterRequest(
    [Required, StringLength(50, MinimumLength = 3)] string UserName,
    [Required, EmailAddress, StringLength(255)] string Email,
    [Required] string Password,
    [StringLength(100)] string? City);

/// <summary>Login accepts either the user name or the email.</summary>
public record LoginRequest(
    [Required] string Login,
    [Required] string Password);

public record ForgotPasswordRequest([Required, EmailAddress, StringLength(255)] string Email);

/// <summary>The values of the link in the mail: the account id and the token, exactly as they were put in it.</summary>
public record ResetPasswordRequest(Guid UserId, [Required] string Token, [Required] string NewPassword);

/// <summary>The two values of the link in the confirmation mail.</summary>
public record ConfirmEmailRequest(Guid UserId, [Required] string Token);

public record AuthResponse(string AccessToken, DateTime ExpiresAt, UserDto User);

/// <summary>What we return about an account. Never the password or its hash.</summary>
public record UserDto(
    Guid Id, string UserName, string Email, string? City, string? PhoneNumber, bool PhoneIsWhatsApp, bool EmailConfirmed)
{
    public static UserDto From(User u) =>
        new(u.Id, u.UserName!, u.Email!, u.City, u.PhoneNumber, u.PhoneIsWhatsApp, u.EmailConfirmed);
}
