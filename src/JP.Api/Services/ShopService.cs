using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;
using JP.Api.Data;
using JP.Api.Dtos;
using JP.Api.Entities;

namespace JP.Api.Services;

/// <summary>Why a shop operation was refused. The controller turns each one into an HTTP status.</summary>
public enum ShopError
{
    NotFound,
    NotOwner,      // only the owner of the shop may do this
    LimitReached,  // the user already owns the maximum number of shops
    SlugInvalid,
    SlugReserved,
    SlugTaken,
    HasSales       // an item is reserved or has had a payment: the shop can only be paused
}

/// <summary>Either a value or an error, same idea as <see cref="OfferOutcome{T}"/>.</summary>
public readonly record struct ShopOutcome<T>(T? Value, ShopError? Error)
{
    public static implicit operator ShopOutcome<T>(T value) => new(value, null);
    public static implicit operator ShopOutcome<T>(ShopError error) => new(default, error);
}

/// <summary>The two images of a shop.</summary>
public enum ShopImageKind { Logo, Banner }

public interface IShopService
{
    Task<ShopOutcome<ShopDto>> CreateAsync(Guid ownerId, CreateShopRequest req, CancellationToken ct);
    Task<ShopOutcome<PublicShopDto>> GetPublicAsync(string slug, CancellationToken ct);
    Task<PagedResult<ShopListItemDto>> ListPublicAsync(PageQuery query, CancellationToken ct);
    Task<SlugAvailabilityDto> CheckSlugAsync(string slug, CancellationToken ct);
    Task<MyShopsDto> GetMineAsync(Guid ownerId, CancellationToken ct);
    Task<ShopOutcome<ShopDto>> UpdateAsync(Guid shopId, Guid ownerId, UpdateShopRequest req, CancellationToken ct);

    /// <summary>Pauses or resumes a shop. Doing it twice is harmless.</summary>
    Task<ShopError?> SetStatusAsync(Guid shopId, Guid ownerId, ShopStatus status, CancellationToken ct);

    /// <summary>Deletes the shop and its available items, unless a sale is in progress or was paid.</summary>
    Task<ShopError?> DeleteAsync(Guid shopId, Guid ownerId, CancellationToken ct);

    /// <summary>Null when the shop exists and belongs to the user. Lets a caller refuse early, before reading an upload.</summary>
    Task<ShopError?> CheckOwnerAsync(Guid shopId, Guid ownerId, CancellationToken ct);

    /// <summary>Stores the image (already validated by the caller), replaces the previous one and returns its URL.</summary>
    Task<ShopOutcome<string>> SetImageAsync(
        Guid shopId, Guid ownerId, ShopImageKind kind, Stream content, string extension, CancellationToken ct);

    /// <summary>Removes the logo or banner. Harmless when there is none.</summary>
    Task<ShopError?> RemoveImageAsync(Guid shopId, Guid ownerId, ShopImageKind kind, CancellationToken ct);

    /// <summary>
    /// Every item of the shop, whatever its status and whatever the shop's status, newest first.
    /// Owner only: the public catalogue shows available items of active shops, nothing more.
    /// </summary>
    Task<ShopOutcome<PagedResult<ItemSummaryDto>>> ListItemsAsync(
        Guid shopId, Guid ownerId, PageQuery query, CancellationToken ct);
}

public class ShopService(AppDbContext db, IOptions<ShopOptions> options, IPhotoStorage photos) : IShopService
{
    // Name of the unique index on Shops.Slug: tells a slug clash apart from any other constraint error
    private const string SlugIndexName = "IX_Shops_Slug";

    // Entity -> DTO projections, so EF only reads the needed columns
    private static readonly Expression<Func<Shop, ShopDto>> ToDto = s => new ShopDto(
        s.Id, s.Name, s.Slug, s.Description, s.LogoUrl, s.BannerUrl, s.City, s.ContactPhone,
        s.Status, s.CreatedAt, s.UpdatedAt,
        s.Items.Count(i => i.Status == ItemStatus.Available));

    private static readonly Expression<Func<Shop, PublicShopDto>> ToPublicDto = s => new PublicShopDto(
        s.Id, s.Name, s.Slug, s.Description, s.LogoUrl, s.BannerUrl, s.City, s.ContactPhone,
        s.CreatedAt,
        s.Items.Count(i => i.Status == ItemStatus.Available));

    public async Task<ShopOutcome<ShopDto>> CreateAsync(Guid ownerId, CreateShopRequest req, CancellationToken ct)
    {
        switch (ShopSlug.Validate(req.Slug))
        {
            case SlugProblem.Invalid: return ShopError.SlugInvalid;
            case SlugProblem.Reserved: return ShopError.SlugReserved;
        }

        // One transaction, with a lock on the owner's row (SELECT ... FOR UPDATE, like a pessimistic
        // lock in JPA): two simultaneous requests from the same user run one after the other, so
        // they cannot both pass the limit check below.
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"""SELECT 1 FROM "AspNetUsers" WHERE "Id" = {ownerId} FOR UPDATE""", ct);

        if (await db.Shops.CountAsync(s => s.OwnerId == ownerId, ct) >= options.Value.MaxPerUser)
            return ShopError.LimitReached;
        if (await db.Shops.AnyAsync(s => s.Slug == req.Slug, ct))
            return ShopError.SlugTaken;

        var shop = new Shop
        {
            OwnerId = ownerId,
            Name = req.Name.Trim(),
            Slug = req.Slug,
            Description = Clean(req.Description),
            City = Clean(req.City)
                   ?? await db.Users.Where(u => u.Id == ownerId).Select(u => u.City).FirstOrDefaultAsync(ct),
            ContactPhone = Clean(req.ContactPhone)
        };
        db.Shops.Add(shop);

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (IsSlugClash(ex))
        {
            // Someone else took the slug between our check and our insert: the unique index caught it
            return ShopError.SlugTaken;
        }

        await tx.CommitAsync(ct);
        return await db.Shops.AsNoTracking().Where(s => s.Id == shop.Id).Select(ToDto).FirstAsync(ct);
    }

    public async Task<ShopOutcome<PublicShopDto>> GetPublicAsync(string slug, CancellationToken ct)
    {
        // A paused shop is answered exactly like an unknown one
        var shop = await db.Shops.AsNoTracking()
            .Where(s => s.Slug == slug && s.Status == ShopStatus.Active)
            .Select(ToPublicDto)
            .FirstOrDefaultAsync(ct);

        if (shop is null) return ShopError.NotFound;
        return shop;
    }

    public async Task<PagedResult<ShopListItemDto>> ListPublicAsync(PageQuery query, CancellationToken ct)
    {
        var active = db.Shops.AsNoTracking().Where(s => s.Status == ShopStatus.Active);

        var total = await active.CountAsync(ct);
        var page = await active
            .OrderBy(s => s.CreatedAt).ThenBy(s => s.Id) // a stable order, or pages could overlap
            .Skip((query.Page - 1) * query.PageSize)
            .Take(query.PageSize)
            .Select(s => new ShopListItemDto(s.Slug, s.Name, s.UpdatedAt ?? s.CreatedAt))
            .ToListAsync(ct);

        return new PagedResult<ShopListItemDto>(page, query.Page, query.PageSize, total);
    }

    public async Task<SlugAvailabilityDto> CheckSlugAsync(string slug, CancellationToken ct)
    {
        var problem = ShopSlug.Validate(slug);
        if (problem is null)
        {
            if (!await db.Shops.AnyAsync(s => s.Slug == slug, ct))
                return new SlugAvailabilityDto(true, null, null);
            problem = SlugProblem.Taken;
        }

        // Offer an alternative when one can be built: the text cleaned up if it was malformed,
        // otherwise the same slug with the first free suffix (mialy-2, mialy-3...)
        var baseSlug = problem == SlugProblem.Invalid ? ShopSlug.FromName(slug) : slug;
        var suggestion = baseSlug.Length == 0 ? null : await FirstFreeSlugAsync(baseSlug, ct);
        return new SlugAvailabilityDto(false, problem, suggestion);
    }

    public async Task<MyShopsDto> GetMineAsync(Guid ownerId, CancellationToken ct)
    {
        var mine = await db.Shops.AsNoTracking()
            .Where(s => s.OwnerId == ownerId)
            .OrderBy(s => s.CreatedAt)
            .Select(ToDto)
            .ToListAsync(ct);

        return new MyShopsDto(mine, options.Value.MaxPerUser, mine.Count);
    }

    public async Task<ShopOutcome<ShopDto>> UpdateAsync(
        Guid shopId, Guid ownerId, UpdateShopRequest req, CancellationToken ct)
    {
        var shop = await db.Shops.FirstOrDefaultAsync(s => s.Id == shopId, ct);
        if (shop is null) return ShopError.NotFound;
        // Authenticated is not enough: only the owner can change their shop (checked before anything else)
        if (shop.OwnerId != ownerId) return ShopError.NotOwner;

        // Only a slug that changes is checked: it is not the user's fault if a rule got stricter since
        if (req.Slug != shop.Slug)
        {
            switch (ShopSlug.Validate(req.Slug))
            {
                case SlugProblem.Invalid: return ShopError.SlugInvalid;
                case SlugProblem.Reserved: return ShopError.SlugReserved;
            }
            if (await db.Shops.AnyAsync(s => s.Slug == req.Slug, ct))
                return ShopError.SlugTaken;
        }

        shop.Name = req.Name.Trim();
        shop.Slug = req.Slug;
        shop.Description = Clean(req.Description);
        shop.City = Clean(req.City);
        shop.ContactPhone = Clean(req.ContactPhone);
        shop.UpdatedAt = DateTime.UtcNow;

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (IsSlugClash(ex))
        {
            return ShopError.SlugTaken;
        }

        return await db.Shops.AsNoTracking().Where(s => s.Id == shopId).Select(ToDto).FirstAsync(ct);
    }

    public async Task<ShopError?> SetStatusAsync(Guid shopId, Guid ownerId, ShopStatus status, CancellationToken ct)
    {
        var shop = await db.Shops.FirstOrDefaultAsync(s => s.Id == shopId, ct);
        if (shop is null) return ShopError.NotFound;
        if (shop.OwnerId != ownerId) return ShopError.NotOwner;

        // Only the shop changes: its items keep their own status, so a reservation or a payment in
        // progress carries on. The catalogue hides them through the shop's status (see ItemsController).
        if (shop.Status != status)
        {
            shop.Status = status;
            shop.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
        }
        return null;
    }

    public async Task<ShopError?> DeleteAsync(Guid shopId, Guid ownerId, CancellationToken ct)
    {
        var shop = await db.Shops.FirstOrDefaultAsync(s => s.Id == shopId, ct);
        if (shop is null) return ShopError.NotFound;
        if (shop.OwnerId != ownerId) return ShopError.NotOwner;

        // Refused while an item is reserved or sold, or if any payment (even an expired attempt) points to
        // one of the items: payment history must never disappear (same rule as deleting a single item).
        var hasSales = await db.Items.AnyAsync(i => i.ShopId == shopId
            && (i.Status != ItemStatus.Available || db.Payments.Any(p => p.ItemId == i.Id)), ct);
        if (hasSales) return ShopError.HasSales;

        // One transaction: either the items AND the shop go, or nothing does.
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        try
        {
            // The WHERE keeps the guard: only items still Available are removed. If one got reserved
            // since the check above, it stays, and the foreign key (Restrict) refuses to delete the shop.
            // Offers, favourites and photo rows of the removed items go with them (cascade).
            await db.Items.Where(i => i.ShopId == shopId && i.Status == ItemStatus.Available)
                .ExecuteDeleteAsync(ct);
            db.Shops.Remove(shop);
            await db.SaveChangesAsync(ct);
        }
        catch (Exception ex) when (IsForeignKeyViolation(ex))
        {
            return ShopError.HasSales;
        }
        await tx.CommitAsync(ct);

        // Database first: a leftover file is harmless, a row pointing to a missing file is not.
        // Only the shop's own images are removed: they always come from our upload endpoints.
        foreach (var url in new[] { shop.LogoUrl, shop.BannerUrl })
            if (url is not null) await photos.DeleteAsync(url, ct);
        return null;
    }

    public async Task<ShopError?> CheckOwnerAsync(Guid shopId, Guid ownerId, CancellationToken ct)
    {
        var shopOwnerId = await db.Shops.AsNoTracking()
            .Where(s => s.Id == shopId)
            .Select(s => (Guid?)s.OwnerId)
            .FirstOrDefaultAsync(ct);

        if (shopOwnerId is null) return ShopError.NotFound;
        return shopOwnerId == ownerId ? null : ShopError.NotOwner;
    }

    public async Task<ShopOutcome<string>> SetImageAsync(
        Guid shopId, Guid ownerId, ShopImageKind kind, Stream content, string extension, CancellationToken ct)
    {
        var shop = await db.Shops.FirstOrDefaultAsync(s => s.Id == shopId, ct);
        if (shop is null) return ShopError.NotFound;
        if (shop.OwnerId != ownerId) return ShopError.NotOwner;

        var previousUrl = GetImageUrl(shop, kind);
        var url = await photos.SaveAsync(content, extension, ct);
        SetImageUrl(shop, kind, url);
        shop.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);

        // Database first: a leftover file is harmless, a row pointing to a missing file is not
        if (previousUrl is not null) await photos.DeleteAsync(previousUrl, ct);
        return url;
    }

    public async Task<ShopError?> RemoveImageAsync(Guid shopId, Guid ownerId, ShopImageKind kind, CancellationToken ct)
    {
        var shop = await db.Shops.FirstOrDefaultAsync(s => s.Id == shopId, ct);
        if (shop is null) return ShopError.NotFound;
        if (shop.OwnerId != ownerId) return ShopError.NotOwner;

        var previousUrl = GetImageUrl(shop, kind);
        if (previousUrl is null) return null;

        SetImageUrl(shop, kind, null);
        shop.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        await photos.DeleteAsync(previousUrl, ct);
        return null;
    }

    public async Task<ShopOutcome<PagedResult<ItemSummaryDto>>> ListItemsAsync(
        Guid shopId, Guid ownerId, PageQuery query, CancellationToken ct)
    {
        var notAllowed = await CheckOwnerAsync(shopId, ownerId, ct);
        if (notAllowed is not null) return notAllowed.Value;

        var items = db.Items.AsNoTracking().Where(i => i.ShopId == shopId);

        var total = await items.CountAsync(ct);
        var page = await items
            .OrderByDescending(i => i.CreatedAt).ThenBy(i => i.Id) // a stable order, or pages could overlap
            .Skip((query.Page - 1) * query.PageSize)
            .Take(query.PageSize)
            .Select(ItemProjections.Summary)
            .ToListAsync(ct);

        return new PagedResult<ItemSummaryDto>(page, query.Page, query.PageSize, total);
    }

    private static string? GetImageUrl(Shop shop, ShopImageKind kind) =>
        kind == ShopImageKind.Logo ? shop.LogoUrl : shop.BannerUrl;

    private static void SetImageUrl(Shop shop, ShopImageKind kind, string? url)
    {
        if (kind == ShopImageKind.Logo) shop.LogoUrl = url;
        else shop.BannerUrl = url;
    }

    private async Task<string> FirstFreeSlugAsync(string baseSlug, CancellationToken ct)
    {
        // Every candidate (base, base-2...) starts with the beginning of the base, so one query
        // brings back all the slugs that could clash. Cut to 20 characters to keep the LIKE cheap.
        var prefix = baseSlug.Length > 20 ? baseSlug[..20] : baseSlug;
        var taken = await db.Shops.AsNoTracking()
            .Where(s => s.Slug.StartsWith(prefix))
            .Select(s => s.Slug)
            .ToListAsync(ct);

        return ShopSlug.FirstFree(baseSlug, taken.ToHashSet());
    }

    private static bool IsSlugClash(DbUpdateException ex) =>
        ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } pg
        && pg.ConstraintName == SlugIndexName;

    // A bulk delete throws the Postgres exception itself, a SaveChanges wraps it: look in both places
    private static bool IsForeignKeyViolation(Exception ex) =>
        (ex as PostgresException ?? ex.InnerException as PostgresException)
            is { SqlState: PostgresErrorCodes.ForeignKeyViolation };

    // Optional text fields: blank means "not provided"
    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
