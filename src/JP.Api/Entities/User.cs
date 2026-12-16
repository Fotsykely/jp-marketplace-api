using Microsoft.AspNetCore.Identity;

namespace JP.Api.Entities;

/// <summary>
/// Member of the platform (seller and/or buyer).
/// Id, UserName, Email, PasswordHash... are inherited from IdentityUser.
/// The Guid type parameter keeps Guid identifiers, so Item.SellerId is unchanged.
/// </summary>
public class User : IdentityUser<Guid>
{
    public string? City { get; set; }

    // The phone number itself is IdentityUser.PhoneNumber. It is private: it is only shown to the
    // other party of an active reservation (GET /api/items/{id}/contact), never in a public DTO.
    /// <summary>Whether the phone number can be reached on WhatsApp.</summary>
    public bool PhoneIsWhatsApp { get; set; } = true;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public List<Item> Items { get; set; } = [];
    public List<Shop> Shops { get; set; } = [];
}
