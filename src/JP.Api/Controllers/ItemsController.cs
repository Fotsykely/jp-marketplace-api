using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using JP.Api.Data;
using JP.Api.Dtos;
using JP.Api.Entities;
using JP.Api.Services;
using JP.Api.Services.Mailing;

namespace JP.Api.Controllers;

[ApiController]
[Route("api/items")]
public class ItemsController(AppDbContext db, IPhotoStorage photos, INotificationService notifications) : ApiControllerBase
{
    private const int MaxPhotosPerItem = 8;
    private const long MaxPhotoBytes = 5 * 1024 * 1024; // 5 MB

    // GET /api/items?q=dress&categoryId=3&minPrice=10000&sort=price_asc&page=1
    [HttpGet]
    public async Task<PagedResult<ItemSummaryDto>> Search([FromQuery] ItemQuery query)
    {
        // Items of a paused shop are out of the catalogue
        var items = db.Items.AsNoTracking()
            .Where(i => i.Status == ItemStatus.Available && i.Shop.Status == ShopStatus.Active);

        if (!string.IsNullOrWhiteSpace(query.Q))
        {
            var pattern = $"%{query.Q.Trim()}%";
            items = items.Where(i => EF.Functions.ILike(i.Title, pattern)
                                  || (i.Brand != null && EF.Functions.ILike(i.Brand, pattern)));
        }
        if (query.CategoryId is int catId)
            items = items.Where(i => i.CategoryId == catId || i.Category.ParentId == catId);
        if (query.MinPrice is decimal min) items = items.Where(i => i.Price >= min);
        if (query.MaxPrice is decimal max) items = items.Where(i => i.Price <= max);
        if (query.Condition is ItemCondition cond) items = items.Where(i => i.Condition == cond);
        if (query.SellerId is Guid sellerId) items = items.Where(i => i.SellerId == sellerId);
        if (query.ShopId is Guid shopId) items = items.Where(i => i.ShopId == shopId);

        items = query.Sort switch
        {
            "price_asc" => items.OrderBy(i => i.Price),
            "price_desc" => items.OrderByDescending(i => i.Price),
            _ => items.OrderByDescending(i => i.CreatedAt)
        };

        var total = await items.CountAsync();
        var page = await items
            .Skip((query.Page - 1) * query.PageSize)
            .Take(query.PageSize)
            .Select(ItemProjections.Summary)
            .ToListAsync();

        return new PagedResult<ItemSummaryDto>(page, query.Page, query.PageSize, total);
    }

    // GET /api/items/{id}
    [HttpGet("{id:guid}")]
    public async Task<ActionResult<ItemDetailDto>> GetById(Guid id)
    {
        var item = await db.Items
            .AsNoTracking()
            .Where(i => i.Id == id)
            .Select(i => new ItemDetailDto(
                i.Id, i.Title, i.Description, i.Price, i.Brand, i.Size, i.Condition, i.Status,
                new CategoryDto(i.Category.Id, i.Category.Name, i.Category.Slug, i.Category.ParentId),
                new SellerDto(i.Seller.Id, i.Seller.UserName!, i.Seller.City),
                new ShopRefDto(i.Shop.Slug, i.Shop.Name, i.Shop.LogoUrl),
                i.Photos.OrderBy(p => p.Position).Select(p => p.Url).ToList(),
                i.CreatedAt, i.UpdatedAt))
            .FirstOrDefaultAsync();

        return item is null ? NotFound() : item;
    }

    // POST /api/items
    [Authorize]
    [EnableRateLimiting("writes")]
    [HttpPost]
    public async Task<ActionResult<ItemDetailDto>> Create(CreateItemRequest req)
    {
        // The seller is the logged-in user: "sub" claim of the token, never the request body
        if (CurrentUserId is not Guid sellerId) return Unauthorized();

        // Selling needs a reachable person: the address must be confirmed first
        if (!await db.Users.AsNoTracking().AnyAsync(u => u.Id == sellerId && u.EmailConfirmed))
            return EmailNotConfirmed();

        if (!await db.Categories.AnyAsync(c => c.Id == req.CategoryId))
            return InvalidField(nameof(req.CategoryId), "Catégorie inconnue");

        var shop = await db.Shops.AsNoTracking()
            .Where(s => s.Id == req.ShopId)
            .Select(s => new { s.OwnerId, s.Status })
            .FirstOrDefaultAsync();
        if (shop is null) return InvalidField(nameof(req.ShopId), "Boutique inconnue");
        // Authenticated is not enough: you can only publish from your own shop
        if (shop.OwnerId != sellerId) return Forbid();
        if (shop.Status != ShopStatus.Active)
            return Conflict(new ProblemDetails { Title = "Cette boutique est en pause : reprenez-la pour y publier un article." });

        var item = new Item
        {
            Title = req.Title.Trim(),
            Description = req.Description.Trim(),
            Price = req.Price,
            Brand = req.Brand,
            Size = req.Size,
            Condition = req.Condition,
            CategoryId = req.CategoryId,
            ShopId = req.ShopId,
            SellerId = shop.OwnerId, // always the shop's owner, so the existing ownership checks keep working
            Photos = (req.PhotoUrls ?? [])
                .Select((url, idx) => new ItemPhoto { Url = url, Position = idx })
                .ToList()
        };

        db.Items.Add(item);
        await db.SaveChangesAsync();

        var created = (await GetById(item.Id)).Value!;
        return CreatedAtAction(nameof(GetById), new { id = item.Id }, created);
    }

    // PUT /api/items/{id}
    [Authorize]
    [EnableRateLimiting("writes")]
    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, UpdateItemRequest req)
    {
        if (CurrentUserId is not Guid userId) return Unauthorized();

        var item = await db.Items.FindAsync(id);
        if (item is null) return NotFound();
        // Authenticated is not enough: only the seller can edit their own item
        if (item.SellerId != userId) return Forbid();
        if (item.Status != ItemStatus.Available)
            return Conflict(new ProblemDetails { Title = "Un article réservé ou vendu ne peut plus être modifié." });
        if (!await db.Categories.AnyAsync(c => c.Id == req.CategoryId))
            return InvalidField(nameof(req.CategoryId), "Catégorie inconnue");

        // Moving the item to another shop. Only reachable while it is Available (checked above):
        // a reserved or sold item stays where it is, because its sale is tied to that shop.
        if (req.ShopId is Guid newShopId && newShopId != item.ShopId)
        {
            var shop = await db.Shops.AsNoTracking()
                .Where(s => s.Id == newShopId)
                .Select(s => new { s.OwnerId, s.Status })
                .FirstOrDefaultAsync();
            if (shop is null) return InvalidField(nameof(req.ShopId), "Boutique inconnue");
            if (shop.OwnerId != userId) return Forbid(); // one's items only move between one's own shops
            if (shop.Status != ShopStatus.Active)
                return Conflict(new ProblemDetails { Title = "Cette boutique est en pause : reprenez-la pour y déplacer un article." });
            item.ShopId = newShopId;
        }

        item.Title = req.Title.Trim();
        item.Description = req.Description.Trim();
        item.Price = req.Price;
        item.Brand = req.Brand;
        item.Size = req.Size;
        item.Condition = req.Condition;
        item.CategoryId = req.CategoryId;
        item.UpdatedAt = DateTime.UtcNow;

        await db.SaveChangesAsync();
        return NoContent();
    }

    // DELETE /api/items/{id}
    [Authorize]
    [EnableRateLimiting("writes")]
    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id)
    {
        if (CurrentUserId is not Guid userId) return Unauthorized();

        var item = await db.Items.FindAsync(id);
        if (item is null) return NotFound();
        // Authenticated is not enough: only the seller can delete their own item
        if (item.SellerId != userId) return Forbid();
        // A reserved item has an accepted offer behind it: cancel the reservation first
        if (item.Status == ItemStatus.Reserved)
            return Conflict(new ProblemDetails { Title = "Annulez d'abord la réservation avant de supprimer l'article." });
        // Payment history is kept (FK Restrict): an item that was paid, or had a payment attempt, stays
        if (await db.Payments.AnyAsync(p => p.ItemId == id))
            return Conflict(new ProblemDetails { Title = "Un article ayant fait l'objet d'un paiement ne peut pas être supprimé." });

        db.Items.Remove(item);
        await db.SaveChangesAsync();
        return NoContent();
    }

    // POST /api/items/{id}/cancel-reservation   (the seller, or the buyer of the accepted offer)
    // Reserved -> Available, and the accepted offer is marked Cancelled so that an item
    // never carries two accepted offers. One SaveChanges = one transaction.
    // A buyer who cannot make it frees the item at once, and one of their reservation slots.
    [Authorize]
    [EnableRateLimiting("writes")]
    [HttpPost("{id:guid}/cancel-reservation")]
    public async Task<IActionResult> CancelReservation(Guid id, CancellationToken ct)
    {
        if (CurrentUserId is not Guid userId) return Unauthorized();

        var item = await db.Items.FindAsync([id], ct);
        if (item is null) return NotFound();
        var accepted = await db.Offers
            .FirstOrDefaultAsync(o => o.ItemId == id && o.Status == OfferStatus.Accepted, ct);
        // Authenticated is not enough: only the two people behind the reservation may end it
        if (item.SellerId != userId && accepted?.BuyerId != userId) return Forbid();
        if (!item.TryTransitionTo(ItemStatus.Available))
            return Conflict(new ProblemDetails { Title = "Seul un article réservé peut voir sa réservation annulée." });

        if (accepted is not null)
        {
            accepted.Status = OfferStatus.Cancelled;
            accepted.RespondedAt = DateTime.UtcNow;
            // The other party is told by the same SaveChanges that stores the cancellation
            var cancelledBy = item.SellerId == userId ? OfferParty.Seller : OfferParty.Buyer;
            await notifications.ReservationCancelledAsync(id, accepted.BuyerId, cancelledBy, ct);
        }

        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    // POST /api/items/{id}/mark-sold   (seller only)
    // "Vente conclue": the seller closes the sale. From Reserved it is the handover to the buyer
    // who reserved; from Available it is a sale made elsewhere (Facebook, a friend...) that the
    // seller reports so the listing stops being offered. Sold is final.
    [Authorize]
    [EnableRateLimiting("writes")]
    [HttpPost("{id:guid}/mark-sold")]
    public async Task<IActionResult> MarkSold(Guid id, CancellationToken ct)
    {
        if (CurrentUserId is not Guid userId) return Unauthorized();

        var item = await db.Items.AsNoTracking()
            .Where(i => i.Id == id)
            .Select(i => new { i.SellerId, i.Status })
            .FirstOrDefaultAsync(ct);
        if (item is null) return NotFound();
        if (item.SellerId != userId) return Forbid();
        if (item.Status == ItemStatus.Sold)
            return Conflict(new ProblemDetails { Title = "Cet article est déjà vendu." });

        var now = DateTime.UtcNow;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // "Status != Sold" is the guard against a double click or a request racing this one
        var sold = await db.Items
            .Where(i => i.Id == id && i.Status != ItemStatus.Sold)
            .ExecuteUpdateAsync(s => s
                .SetProperty(i => i.Status, ItemStatus.Sold)
                .SetProperty(i => i.UpdatedAt, now), ct);
        if (sold == 0) return Conflict(new ProblemDetails { Title = "Cet article est déjà vendu." });

        // Who is to be told, read before the offers change: the buyer who held the reservation, and the buyers still waiting
        var buyerId = await db.Offers.AsNoTracking()
            .Where(o => o.ItemId == id && o.Status == OfferStatus.Accepted)
            .Select(o => (Guid?)o.BuyerId)
            .FirstOrDefaultAsync(ct);
        var closed = await db.Offers.AsNoTracking()
            .Where(o => o.ItemId == id && o.Status == OfferStatus.Pending)
            .Select(o => new ClosedOffer(o.BuyerId, o.Amount))
            .ToListAsync(ct);

        // Offers still waiting for an answer will never get one: close them
        await db.Offers
            .Where(o => o.ItemId == id && o.Status == OfferStatus.Pending)
            .ExecuteUpdateAsync(s => s
                .SetProperty(o => o.Status, OfferStatus.Declined)
                .SetProperty(o => o.RespondedAt, now), ct);

        if (buyerId is Guid reservedFor) await notifications.ItemSoldAsync(id, reservedFor, ct);
        await notifications.OffersClosedAsync(id, closed, OffersClosedReason.Sold, ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return NoContent();
    }

    // POST /api/items/{id}/photos   (multipart/form-data, field name: "file")
    [Authorize]
    [EnableRateLimiting("writes")]
    [HttpPost("{id:guid}/photos")]
    [RequestSizeLimit(MaxPhotoBytes + 100_000)] // the file plus some multipart overhead
    public async Task<ActionResult<PhotoDto>> AddPhoto(Guid id, IFormFile file, CancellationToken ct)
    {
        if (CurrentUserId is not Guid userId) return Unauthorized();

        var item = await db.Items.Include(i => i.Photos).FirstOrDefaultAsync(i => i.Id == id, ct);
        if (item is null) return NotFound();
        if (item.SellerId != userId) return Forbid();
        if (item.Status != ItemStatus.Available)
            return Conflict(new ProblemDetails { Title = "Un article réservé ou vendu ne peut plus être modifié." });
        if (item.Photos.Count >= MaxPhotosPerItem)
            return InvalidField(nameof(file), $"Maximum {MaxPhotosPerItem} photos par annonce");

        if (file.Length is 0 or > MaxPhotoBytes)
            return InvalidField(nameof(file), "La photo doit faire entre 1 octet et 5 Mo");

        // The file name and Content-Type come from the client, so we don't trust them:
        // the real format is read from the first bytes of the file.
        await using var stream = file.OpenReadStream();
        var extension = await ImageFormat.DetectAsync(stream, file.Length, ct);
        if (extension is null)
            return InvalidField(nameof(file), "Format non supporté (JPEG, PNG ou WebP uniquement)");

        var url = await photos.SaveAsync(stream, extension, ct);
        var photo = new ItemPhoto
        {
            Url = url,
            Position = item.Photos.Count == 0 ? 0 : item.Photos.Max(p => p.Position) + 1
        };
        item.Photos.Add(photo);
        item.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);

        return CreatedAtAction(nameof(GetById), new { id }, new PhotoDto(photo.Id, photo.Url, photo.Position));
    }

    // GET /api/items/{id}/photos
    [HttpGet("{id:guid}/photos")]
    public async Task<ActionResult<List<PhotoDto>>> GetPhotos(Guid id, CancellationToken ct)
    {
        if (!await db.Items.AnyAsync(i => i.Id == id, ct)) return NotFound();

        return await db.ItemPhotos
            .AsNoTracking()
            .Where(p => p.ItemId == id)
            .OrderBy(p => p.Position)
            .Select(p => new PhotoDto(p.Id, p.Url, p.Position))
            .ToListAsync(ct);
    }

    // DELETE /api/items/{id}/photos/{photoId}
    [Authorize]
    [EnableRateLimiting("writes")]
    [HttpDelete("{id:guid}/photos/{photoId:int}")]
    public async Task<IActionResult> DeletePhoto(Guid id, int photoId, CancellationToken ct)
    {
        if (CurrentUserId is not Guid userId) return Unauthorized();

        var item = await db.Items.Include(i => i.Photos).FirstOrDefaultAsync(i => i.Id == id, ct);
        if (item is null) return NotFound();
        if (item.SellerId != userId) return Forbid();
        if (item.Status != ItemStatus.Available)
            return Conflict(new ProblemDetails { Title = "Un article réservé ou vendu ne peut plus être modifié." });

        var photo = item.Photos.FirstOrDefault(p => p.Id == photoId);
        if (photo is null) return NotFound();

        // Database first: a leftover file is harmless, a row pointing to a missing file is not
        db.ItemPhotos.Remove(photo);
        item.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        await photos.DeleteAsync(photo.Url, ct);

        return NoContent();
    }

    // POST /api/items/{id}/favorite   (idempotent: already a favourite -> still 204)
    [Authorize]
    [EnableRateLimiting("writes")]
    [HttpPost("{id:guid}/favorite")]
    public async Task<IActionResult> AddFavorite(Guid id, CancellationToken ct)
    {
        if (CurrentUserId is not Guid userId) return Unauthorized();

        var item = await db.Items.AsNoTracking()
            .Where(i => i.Id == id)
            .Select(i => new { i.SellerId })
            .FirstOrDefaultAsync(ct);
        if (item is null) return NotFound();
        if (item.SellerId == userId)
            return Conflict(new ProblemDetails { Title = "Vous ne pouvez pas mettre votre propre annonce en favori." });

        if (!await db.Favorites.AnyAsync(f => f.UserId == userId && f.ItemId == id, ct))
        {
            db.Favorites.Add(new Favorite { UserId = userId, ItemId = id });
            await db.SaveChangesAsync(ct);
        }
        return NoContent();
    }

    // DELETE /api/items/{id}/favorite   (idempotent: not a favourite -> still 204)
    [Authorize]
    [EnableRateLimiting("writes")]
    [HttpDelete("{id:guid}/favorite")]
    public async Task<IActionResult> RemoveFavorite(Guid id, CancellationToken ct)
    {
        if (CurrentUserId is not Guid userId) return Unauthorized();

        await db.Favorites
            .Where(f => f.UserId == userId && f.ItemId == id)
            .ExecuteDeleteAsync(ct);
        return NoContent();
    }
}
