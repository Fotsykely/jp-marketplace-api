using System.ComponentModel.DataAnnotations;
using JP.Api.Entities;
using JP.Api.Services;

namespace JP.Api.Dtos;

/// <summary>Validation rules shared by the create and update requests.</summary>
public static class ShopFieldRules
{
    /// <summary>Digits, spaces and the usual separators; an optional leading +. Empty is allowed (field is optional).</summary>
    public const string PhonePattern = @"^\+?[0-9 .()-]{6,30}$";
}

public record CreateShopRequest(
    [Required, StringLength(60, MinimumLength = 2)] string Name,
    [Required] string Slug,
    [StringLength(1000)] string? Description,
    [StringLength(100)] string? City, // left empty: the owner's city is used
    [StringLength(30), RegularExpression(ShopFieldRules.PhonePattern)] string? ContactPhone);

public record UpdateShopRequest(
    [Required, StringLength(60, MinimumLength = 2)] string Name,
    [Required] string Slug,
    [StringLength(1000)] string? Description,
    [StringLength(100)] string? City,
    [StringLength(30), RegularExpression(ShopFieldRules.PhonePattern)] string? ContactPhone);

/// <summary>A shop as its owner sees it (any status).</summary>
public record ShopDto(
    Guid Id, string Name, string Slug, string? Description, string? LogoUrl, string? BannerUrl,
    string? City, string? ContactPhone, ShopStatus Status, DateTime CreatedAt, DateTime? UpdatedAt,
    int AvailableItemsCount);

/// <summary>The public storefront. Id is there so the front can list the shop's items (GET /api/items?shopId=).</summary>
public record PublicShopDto(
    Guid Id, string Name, string Slug, string? Description, string? LogoUrl, string? BannerUrl,
    string? City, string? ContactPhone, DateTime CreatedAt, int AvailableItemsCount);

/// <summary>Enough to list or index the active storefronts (sitemap) without loading their content.</summary>
public record ShopListItemDto(string Slug, string Name, DateTime UpdatedAt);

/// <summary>The caller's shops (every status) with the limit, so a UI can show "1 / 2".</summary>
public record MyShopsDto(IReadOnlyList<ShopDto> Shops, int Limit, int Used);

/// <summary>Where a freshly uploaded logo or banner can be fetched.</summary>
public record ShopImageDto(string Url);

/// <summary>Answer to "can I use this slug?". Suggestion is the first free alternative, when there is one.</summary>
public record SlugAvailabilityDto(bool Available, SlugProblem? Reason, string? Suggestion);
