using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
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

    // PUT /api/users/me/contact   { "phoneNumber": "034 12 345 67", "isWhatsApp": true }
    // The number is private: only the other party of an active reservation ever sees it.
    // It cannot be removed, so that a reservation always has a way to reach both people.
    [Authorize]
    [EnableRateLimiting("writes")]
    [HttpPut("me/contact")]
    public async Task<ActionResult<UserDto>> UpdateMyContact(UpdateContactRequest request, CancellationToken ct)
    {
        if (CurrentUserId is not Guid userId) return Unauthorized();

        // The pattern accepts "()()()": also require a number a phone could really have
        if (PhoneNumbers.ToInternational(request.PhoneNumber) is null)
            return InvalidField("phoneNumber", "Numéro invalide.");

        var user = await db.Users.FindAsync([userId], ct);
        if (user is null) return Unauthorized();

        user.PhoneNumber = request.PhoneNumber.Trim();
        user.PhoneIsWhatsApp = request.IsWhatsApp;
        await db.SaveChangesAsync(ct);
        return UserDto.From(user);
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
