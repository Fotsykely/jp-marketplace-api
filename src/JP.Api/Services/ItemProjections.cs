using System.Linq.Expressions;
using JP.Api.Dtos;
using JP.Api.Entities;

namespace JP.Api.Services;

/// <summary>Entity -> DTO projections shared by several queries, so EF only reads the needed columns.</summary>
public static class ItemProjections
{
    /// <summary>The card of an item in a list: cover photo, seller and shop included.</summary>
    public static readonly Expression<Func<Item, ItemSummaryDto>> Summary = i => new ItemSummaryDto(
        i.Id, i.Title, i.Price, i.Brand, i.Size, i.Condition, i.Status,
        i.Photos.OrderBy(p => p.Position).Select(p => p.Url).FirstOrDefault(),
        i.Seller.UserName!, new ShopRefDto(i.Shop.Slug, i.Shop.Name, i.Shop.LogoUrl), i.CreatedAt);
}
