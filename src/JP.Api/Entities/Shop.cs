namespace JP.Api.Entities;

/// <summary>
/// A storefront owned by one user, with its own public page (/b/{slug}). Every item is listed from a shop.
/// </summary>
public class Shop
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid OwnerId { get; set; }
    public User Owner { get; set; } = null!;

    public required string Name { get; set; }

    /// <summary>Public identifier in the URL. Unique on the whole site, see <c>ShopSlug</c> for the rules.</summary>
    public required string Slug { get; set; }

    public string? Description { get; set; }

    /// <summary>URLs produced by <c>IPhotoStorage</c>.</summary>
    public string? LogoUrl { get; set; }
    public string? BannerUrl { get; set; }

    public string? City { get; set; }

    /// <summary>Shown publicly on the storefront. Optional.</summary>
    public string? ContactPhone { get; set; }

    public ShopStatus Status { get; set; } = ShopStatus.Active;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }

    public List<Item> Items { get; set; } = [];
}
