using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using JP.Api.Data;
using JP.Api.Dtos;
using JP.Api.Entities;
using JP.Api.Services.Mailing;

namespace JP.Api.Services;

public interface IReservationService
{
    /// <summary>
    /// Puts back on sale every item reserved before <paramref name="cutoff"/>.
    /// Returns how many items were released.
    /// </summary>
    Task<int> ExpireStaleAsync(DateTime cutoff, CancellationToken ct);

    /// <summary>
    /// The user's reservations and sales, seen as the seller or as the buyer: items that are reserved
    /// (soonest to expire first), then sold (most recent first). Items still for sale are not listed.
    /// </summary>
    Task<PagedResult<ReservationDto>> ListAsync(
        Guid userId, ReservationRole role, ItemStatus? status, PageQuery query, CancellationToken ct);
}

public class ReservationService(
    AppDbContext db, IOptions<ReservationExpiryOptions> expiry, INotificationService notifications) : IReservationService
{
    public async Task<PagedResult<ReservationDto>> ListAsync(
        Guid userId, ReservationRole role, ItemStatus? status, PageQuery query, CancellationToken ct)
    {
        // A seller sees every item of theirs that left the catalogue (even one sold elsewhere, with no offer);
        // a buyer sees the items for which THEY hold the accepted offer.
        var items = role == ReservationRole.Seller
            ? db.Items.AsNoTracking().Where(i => i.SellerId == userId)
            : db.Items.AsNoTracking().Where(i => db.Offers.Any(o =>
                o.ItemId == i.Id && o.BuyerId == userId && o.Status == OfferStatus.Accepted));
        items = items.Where(i => i.Status != ItemStatus.Available);
        if (status is not null) items = items.Where(i => i.Status == status);

        var total = await items.CountAsync(ct);
        // Reserved first: UpdatedAt is the moment of the reservation, so the oldest ends first.
        // Then sold, the latest sale on top.
        var page = await items
            .OrderBy(i => i.Status == ItemStatus.Reserved ? 0 : 1)
            .ThenBy(i => i.Status == ItemStatus.Reserved ? i.UpdatedAt : null)
            .ThenByDescending(i => i.UpdatedAt)
            .Skip((query.Page - 1) * query.PageSize)
            .Take(query.PageSize)
            .Select(i => new
            {
                i.Id, i.Title, i.Price, i.Status, i.UpdatedAt, i.SellerId, SellerUserName = i.Seller.UserName,
                PhotoUrl = i.Photos.OrderBy(p => p.Position).Select(p => p.Url).FirstOrDefault()
            })
            .ToListAsync(ct);

        var ids = page.Select(p => p.Id).ToList();
        var accepted = await db.Offers.AsNoTracking()
            .Where(o => ids.Contains(o.ItemId) && o.Status == OfferStatus.Accepted)
            .Select(o => new { o.Id, o.ItemId, o.Amount, o.RespondedAt, o.BuyerId, BuyerUserName = o.Buyer.UserName })
            .ToDictionaryAsync(o => o.ItemId, ct);

        var rows = page.Select(i =>
        {
            accepted.TryGetValue(i.Id, out var offer);
            var reserved = i.Status == ItemStatus.Reserved;
            var (otherId, otherName) = role == ReservationRole.Seller
                ? (offer?.BuyerId, offer?.BuyerUserName)
                : ((Guid?)i.SellerId, i.SellerUserName);
            return new ReservationDto(
                i.Id, i.Title, i.PhotoUrl, i.Price, i.Status,
                offer?.Id, offer?.Amount, otherId, otherName,
                offer?.RespondedAt,
                reserved ? offer?.RespondedAt + expiry.Value.Duration : null,
                i.Status == ItemStatus.Sold ? i.UpdatedAt : null);
        }).ToList();

        return new PagedResult<ReservationDto>(rows, query.Page, query.PageSize, total);
    }

    public async Task<int> ExpireStaleAsync(DateTime cutoff, CancellationToken ct)
    {
        // The moment of the reservation is the moment the seller accepted the offer
        var stale = await db.Offers.AsNoTracking()
            .Where(o => o.Status == OfferStatus.Accepted
                        && o.RespondedAt < cutoff
                        && o.Item.Status == ItemStatus.Reserved)
            .Select(o => new { o.ItemId, o.BuyerId })
            .ToListAsync(ct);

        var released = 0;
        foreach (var (itemId, buyerId) in stale.Select(s => (s.ItemId, s.BuyerId)))
        {
            var now = DateTime.UtcNow;
            // One transaction per item: the item and its accepted offer change together
            await using var tx = await db.Database.BeginTransactionAsync(ct);

            // "WHERE Status = Reserved" is the guard: if the seller marked the item as sold
            // in the meantime, no row matches and we leave everything untouched.
            var updated = await db.Items
                .Where(i => i.Id == itemId && i.Status == ItemStatus.Reserved)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(i => i.Status, ItemStatus.Available)
                    .SetProperty(i => i.UpdatedAt, now), ct);
            if (updated == 0) continue; // disposing tx without commit = rollback

            await db.Offers
                .Where(o => o.ItemId == itemId && o.Status == OfferStatus.Accepted)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(o => o.Status, OfferStatus.Cancelled)
                    .SetProperty(o => o.RespondedAt, now), ct);

            // Seller and buyer are told in the same transaction: an item that was NOT released sends nothing
            await notifications.ReservationExpiredAsync(itemId, buyerId, ct);
            await db.SaveChangesAsync(ct);

            await tx.CommitAsync(ct);
            released++;
        }
        return released;
    }
}
