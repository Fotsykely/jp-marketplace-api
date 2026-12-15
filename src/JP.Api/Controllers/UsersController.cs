using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using JP.Api.Data;
using JP.Api.Dtos;
using JP.Api.Entities;
using JP.Api.Services;

namespace JP.Api.Controllers;

[ApiController]
[Route("api/users")]
public class UsersController(AppDbContext db, IShopService shops) : ApiControllerBase
{
    // GET /api/users/{id}  (public: no email, no private data)
    [HttpGet("{id:guid}")]
    public async Task<ActionResult<SellerProfileDto>> GetProfile(Guid id)
    {
        var profile = await db.Users
            .AsNoTracking()
            .Where(u => u.Id == id)
            .Select(u => new SellerProfileDto(
                u.Id, u.UserName!, u.City, u.CreatedAt,
                u.Items.Count(i => i.Status == ItemStatus.Available && i.Shop.Status == ShopStatus.Active),
                u.Shops.Where(s => s.Status == ShopStatus.Active)
                    .OrderBy(s => s.CreatedAt)
                    .Select(s => new ShopRefDto(s.Slug, s.Name, s.LogoUrl))
                    .ToList()))
            .FirstOrDefaultAsync();

        return profile is null ? NotFound() : profile;
    }

    // GET /api/users/me/shops   (all my shops, any status, with the limit and how many I use)
    [Authorize]
    [HttpGet("me/shops")]
    public async Task<ActionResult<MyShopsDto>> GetMyShops(CancellationToken ct)
    {
        if (CurrentUserId is not Guid userId) return Unauthorized();

        return await shops.GetMineAsync(userId, ct);
    }

    // GET /api/users/me/favorites?page=1&pageSize=20  (most recently saved first)
    // "me" never clashes with {id:guid} above: it is not a valid Guid.
    [Authorize]
    [HttpGet("me/favorites")]
    public async Task<ActionResult<PagedResult<ItemSummaryDto>>> GetMyFavorites(
        [FromQuery] PageQuery query, CancellationToken ct)
    {
        if (CurrentUserId is not Guid userId) return Unauthorized();

        var favorites = db.Favorites.AsNoTracking().Where(f => f.UserId == userId);

        var total = await favorites.CountAsync(ct);
        var page = await favorites
            .OrderByDescending(f => f.CreatedAt)
            .Skip((query.Page - 1) * query.PageSize)
            .Take(query.PageSize)
            .Select(f => new ItemSummaryDto(
                f.Item.Id, f.Item.Title, f.Item.Price, f.Item.Brand, f.Item.Size,
                f.Item.Condition, f.Item.Status,
                f.Item.Photos.OrderBy(p => p.Position).Select(p => p.Url).FirstOrDefault(),
                f.Item.Seller.UserName!,
                new ShopRefDto(f.Item.Shop.Slug, f.Item.Shop.Name, f.Item.Shop.LogoUrl),
                f.Item.CreatedAt))
            .ToListAsync(ct);

        return new PagedResult<ItemSummaryDto>(page, query.Page, query.PageSize, total);
    }
}
