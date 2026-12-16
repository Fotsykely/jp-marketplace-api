using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using JP.Api.Data;
using JP.Api.Dtos;
using JP.Api.Entities;

namespace JP.Api.Services;

/// <summary>Why an offer operation was refused. The controller turns each one into an HTTP status.</summary>
public enum OfferError
{
    NotFound,
    NotSeller,        // only the seller of the item may do this
    OwnItem,          // a seller cannot bid on their own listing
    ItemUnavailable,
    ShopPaused,       // the shop is paused: it takes no new offers
    AmountTooHigh,    // offer must stay below the asking price
    AlreadyPending,   // this buyer already has a pending offer on the item
    AlreadyAnswered,  // the offer is no longer pending
    TooManyReservations,      // the buyer who asks already holds the maximum number of reservations
    BuyerTooManyReservations  // the seller tries to accept an offer from a buyer who holds the maximum
}

/// <summary>Either a value or an error, so rules can be refused without exceptions.</summary>
public readonly record struct OfferOutcome<T>(T? Value, OfferError? Error)
{
    public static implicit operator OfferOutcome<T>(T value) => new(value, null);
    public static implicit operator OfferOutcome<T>(OfferError error) => new(default, error);
}

public interface IOfferService
{
    Task<OfferOutcome<OfferDto>> CreateAsync(Guid itemId, Guid buyerId, decimal amount, CancellationToken ct);

    /// <summary>"Réserver": the buyer takes the item at the asking price, no seller approval needed.</summary>
    Task<OfferOutcome<OfferDto>> ReserveAsync(Guid itemId, Guid buyerId, CancellationToken ct);
    Task<OfferOutcome<PagedResult<OfferDto>>> ListForItemAsync(Guid itemId, Guid sellerId, PageQuery query, CancellationToken ct);
    Task<PagedResult<OfferDto>> ListMadeByAsync(Guid buyerId, PageQuery query, CancellationToken ct);
    Task<OfferOutcome<OfferDto>> AcceptAsync(Guid offerId, Guid sellerId, CancellationToken ct);
    Task<OfferOutcome<OfferDto>> DeclineAsync(Guid offerId, Guid sellerId, CancellationToken ct);
}

public class OfferService(AppDbContext db, IOptions<ReservationLimitOptions> limits) : IOfferService
{
    // Entity -> DTO projection, so EF only reads the needed columns
    private static readonly Expression<Func<Offer, OfferDto>> ToDto = o => new OfferDto(
        o.Id, o.ItemId, o.Item.Title, o.Item.Price, o.BuyerId, o.Buyer.UserName!,
        o.Amount, o.Status, o.CreatedAt, o.RespondedAt);

    public async Task<OfferOutcome<OfferDto>> CreateAsync(
        Guid itemId, Guid buyerId, decimal amount, CancellationToken ct)
    {
        var item = await db.Items.AsNoTracking()
            .Where(i => i.Id == itemId)
            .Select(i => new { i.SellerId, i.Price, i.Status, ShopStatus = i.Shop.Status })
            .FirstOrDefaultAsync(ct);
        if (item is null) return OfferError.NotFound;
        if (item.SellerId == buyerId) return OfferError.OwnItem;
        if (item.Status != ItemStatus.Available) return OfferError.ItemUnavailable;
        // Offers already made and reservations in progress are left alone; only new offers are refused
        if (item.ShopStatus != ShopStatus.Active) return OfferError.ShopPaused;
        if (amount >= item.Price) return OfferError.AmountTooHigh;
        if (await db.Offers.AnyAsync(o => o.ItemId == itemId && o.BuyerId == buyerId
                                          && o.Status == OfferStatus.Pending, ct))
            return OfferError.AlreadyPending;

        var offer = new Offer { ItemId = itemId, BuyerId = buyerId, Amount = amount };
        db.Offers.Add(offer);
        await db.SaveChangesAsync(ct);

        return await GetDtoAsync(offer.Id, ct);
    }

    public async Task<OfferOutcome<PagedResult<OfferDto>>> ListForItemAsync(
        Guid itemId, Guid sellerId, PageQuery query, CancellationToken ct)
    {
        var itemSellerId = await db.Items.AsNoTracking()
            .Where(i => i.Id == itemId)
            .Select(i => (Guid?)i.SellerId)
            .FirstOrDefaultAsync(ct);
        if (itemSellerId is null) return OfferError.NotFound;
        if (itemSellerId != sellerId) return OfferError.NotSeller;

        return await PaginateAsync(db.Offers.AsNoTracking().Where(o => o.ItemId == itemId), query, ct);
    }

    public Task<PagedResult<OfferDto>> ListMadeByAsync(Guid buyerId, PageQuery query, CancellationToken ct) =>
        PaginateAsync(db.Offers.AsNoTracking().Where(o => o.BuyerId == buyerId), query, ct);

    // Reserving at the asking price: an offer that is born already accepted, so the 48 h expiry,
    // the cancellation and the "when did it start" (RespondedAt) work exactly like for a negotiated price.
    public async Task<OfferOutcome<OfferDto>> ReserveAsync(Guid itemId, Guid buyerId, CancellationToken ct)
    {
        var item = await db.Items.AsNoTracking()
            .Where(i => i.Id == itemId)
            .Select(i => new { i.SellerId, i.Price, i.Status, ShopStatus = i.Shop.Status })
            .FirstOrDefaultAsync(ct);
        if (item is null) return OfferError.NotFound;
        if (item.SellerId == buyerId) return OfferError.OwnItem;
        if (item.Status != ItemStatus.Available) return OfferError.ItemUnavailable;
        if (item.ShopStatus != ShopStatus.Active) return OfferError.ShopPaused;

        var reserved = await ReserveItemAsync(itemId, buyerId, item.Price, pendingOfferId: null, ct);
        if (reserved.Error is OfferError error) return error;

        return await GetDtoAsync(reserved.Value, ct);
    }

    // Accepting reserves the item and declines the other pending offers on it.
    public async Task<OfferOutcome<OfferDto>> AcceptAsync(Guid offerId, Guid sellerId, CancellationToken ct)
    {
        var offer = await db.Offers.AsNoTracking()
            .Where(o => o.Id == offerId)
            .Select(o => new { o.ItemId, o.BuyerId, o.Amount, o.Status, o.Item.SellerId })
            .FirstOrDefaultAsync(ct);
        if (offer is null) return OfferError.NotFound;
        if (offer.SellerId != sellerId) return OfferError.NotSeller;
        if (offer.Status != OfferStatus.Pending) return OfferError.AlreadyAnswered;

        var reserved = await ReserveItemAsync(offer.ItemId, offer.BuyerId, offer.Amount, offerId, ct);
        if (reserved.Error is OfferError error)
            return error == OfferError.TooManyReservations ? OfferError.BuyerTooManyReservations : error;

        return await GetDtoAsync(offerId, ct);
    }

    /// <summary>
    /// The ONLY place where an item becomes Reserved, whoever triggers it (buyer or seller):
    /// the limit per buyer, the reservation, the accepted offer and the declined ones change together or not at all.
    /// Pass <paramref name="pendingOfferId"/> to accept an existing offer, or null to create one at <paramref name="amount"/>.
    /// Returns the id of the accepted offer.
    /// </summary>
    private async Task<OfferOutcome<Guid>> ReserveItemAsync(
        Guid itemId, Guid buyerId, decimal amount, Guid? pendingOfferId, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        // One reservation at a time per buyer: without this lock, two parallel requests could both
        // count "2 active" and both succeed, and a script could get past the limit.
        // The lock is released by itself when the transaction ends.
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({buyerId.ToString()}, 0))", ct);

        var active = await db.Offers.CountAsync(o => o.BuyerId == buyerId
                                                     && o.Status == OfferStatus.Accepted
                                                     && o.Item.Status == ItemStatus.Reserved, ct);
        if (active >= limits.Value.MaxActivePerBuyer) return OfferError.TooManyReservations;

        // "WHERE Status = Available" is the database-level form of Item.CanTransitionTo(Reserved):
        // if someone else reserved the item a millisecond ago, no row matches and we stop here.
        var locked = await db.Items
            .Where(i => i.Id == itemId && i.Status == ItemStatus.Available)
            .ExecuteUpdateAsync(s => s
                .SetProperty(i => i.Status, ItemStatus.Reserved)
                .SetProperty(i => i.UpdatedAt, now), ct);
        if (locked == 0) return OfferError.ItemUnavailable;

        Guid acceptedId;
        if (pendingOfferId is Guid existing)
        {
            // Same guard on the offer: a decline that arrived first wins
            var accepted = await db.Offers
                .Where(o => o.Id == existing && o.Status == OfferStatus.Pending)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(o => o.Status, OfferStatus.Accepted)
                    .SetProperty(o => o.RespondedAt, now), ct);
            if (accepted == 0) return OfferError.AlreadyAnswered; // leaving without commit = rollback
            acceptedId = existing;
        }
        else
        {
            var offer = new Offer
            {
                ItemId = itemId, BuyerId = buyerId, Amount = amount,
                Status = OfferStatus.Accepted, RespondedAt = now
            };
            db.Offers.Add(offer);
            await db.SaveChangesAsync(ct);
            acceptedId = offer.Id;
        }

        // Everybody else who was waiting for an answer is told no (the buyer's own pending offer included)
        await db.Offers
            .Where(o => o.ItemId == itemId && o.Id != acceptedId && o.Status == OfferStatus.Pending)
            .ExecuteUpdateAsync(s => s
                .SetProperty(o => o.Status, OfferStatus.Declined)
                .SetProperty(o => o.RespondedAt, now), ct);

        await tx.CommitAsync(ct);
        return acceptedId;
    }

    public async Task<OfferOutcome<OfferDto>> DeclineAsync(Guid offerId, Guid sellerId, CancellationToken ct)
    {
        var offer = await db.Offers.Include(o => o.Item).FirstOrDefaultAsync(o => o.Id == offerId, ct);
        if (offer is null) return OfferError.NotFound;
        if (offer.Item.SellerId != sellerId) return OfferError.NotSeller;
        if (offer.Status != OfferStatus.Pending) return OfferError.AlreadyAnswered;

        offer.Status = OfferStatus.Declined;
        offer.RespondedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);

        return await GetDtoAsync(offerId, ct);
    }

    private Task<OfferDto> GetDtoAsync(Guid id, CancellationToken ct) =>
        db.Offers.AsNoTracking().Where(o => o.Id == id).Select(ToDto).FirstAsync(ct);

    private static async Task<PagedResult<OfferDto>> PaginateAsync(
        IQueryable<Offer> offers, PageQuery query, CancellationToken ct)
    {
        var total = await offers.CountAsync(ct);
        var page = await offers
            .OrderByDescending(o => o.CreatedAt)
            .Skip((query.Page - 1) * query.PageSize)
            .Take(query.PageSize)
            .Select(ToDto)
            .ToListAsync(ct);
        return new PagedResult<OfferDto>(page, query.Page, query.PageSize, total);
    }
}
