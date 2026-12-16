using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using JP.Api.Data;
using JP.Api.Dtos;
using JP.Api.Entities;
using JP.Api.Services.Mailing;

namespace JP.Api.Services;

/// <summary>Why an offer operation was refused. The controller turns each one into an HTTP status.</summary>
public enum OfferError
{
    NotFound,
    NotSeller,        // only the seller of the item may do this
    NotYourTurn,      // only the party who did NOT propose this price may answer it
    OwnItem,          // a seller cannot bid on their own listing
    ItemUnavailable,
    ShopPaused,       // the shop is paused: it takes no new offers
    AmountTooHigh,    // offer must stay below the asking price
    CounterTooLow,    // a seller's counter-offer must be above the buyer's price
    CounterTooHigh,   // a buyer's answer to a counter-offer must be below the seller's price
    AlreadyPending,   // this buyer already has a pending offer on the item
    AlreadyAnswered,  // the offer is no longer pending
    EmailNotConfirmed,        // the person acting has not confirmed their e-mail address yet
    PhoneRequired,            // the person acting has not given a phone number yet
    OtherPartyPhoneMissing,   // the other person has none: the handover could not be arranged
    NotInvolved,              // only the seller and the buyer of the reservation may do this
    NotReserved,              // there is no active reservation on this item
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

    /// <summary>The OTHER person's phone, for the seller and the buyer of an active reservation only.</summary>
    Task<OfferOutcome<ContactDto>> GetContactAsync(Guid itemId, Guid userId, CancellationToken ct);

    /// <summary>"Réserver": the buyer takes the item at the asking price, no seller approval needed.</summary>
    Task<OfferOutcome<OfferDto>> ReserveAsync(Guid itemId, Guid buyerId, CancellationToken ct);
    Task<OfferOutcome<PagedResult<OfferDto>>> ListForItemAsync(Guid itemId, Guid sellerId, PageQuery query, CancellationToken ct);
    Task<PagedResult<OfferDto>> ListMadeByAsync(Guid buyerId, PageQuery query, CancellationToken ct);

    /// <summary>Offers received on all the seller's items, the ones waiting for their answer first.</summary>
    Task<PagedResult<OfferDto>> ListReceivedByAsync(Guid sellerId, OfferStatus? status, PageQuery query, CancellationToken ct);
    Task<OfferOutcome<OfferDto>> AcceptAsync(Guid offerId, Guid userId, CancellationToken ct);
    Task<OfferOutcome<OfferDto>> DeclineAsync(Guid offerId, Guid userId, CancellationToken ct);

    /// <summary>Answers a pending offer with another price: the old offer is Countered, a new one is Pending.</summary>
    Task<OfferOutcome<OfferDto>> CounterAsync(Guid offerId, Guid userId, decimal amount, CancellationToken ct);
}

public class OfferService(AppDbContext db, IOptions<ReservationLimitOptions> limits, INotificationService notifications)
    : IOfferService
{
    // Entity -> DTO projection, so EF only reads the needed columns
    private static readonly Expression<Func<Offer, OfferDto>> ToDto = o => new OfferDto(
        o.Id, o.ItemId, o.Item.Title, o.Item.Price, o.Item.Status,
        o.Item.Photos.OrderBy(p => p.Position).Select(p => p.Url).FirstOrDefault(),
        o.Item.SellerId, o.Item.Seller.UserName!, o.BuyerId, o.Buyer.UserName!,
        o.Amount, o.Status, o.CreatedAt, o.RespondedAt, o.ProposedBy);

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
        // Only the buyer's own number is needed now: the seller must have one to answer
        if (await CheckPartiesAsync(buyerId, item.SellerId, requireOther: false, ct) is OfferError partyError)
            return partyError;
        if (await db.Offers.AnyAsync(o => o.ItemId == itemId && o.BuyerId == buyerId
                                          && o.Status == OfferStatus.Pending, ct))
            return OfferError.AlreadyPending;

        var offer = new Offer { ItemId = itemId, BuyerId = buyerId, Amount = amount };
        db.Offers.Add(offer);
        // The seller's mail is stored by the same SaveChanges as the offer: no offer, no mail
        await notifications.OfferReceivedAsync(itemId, buyerId, amount, ct);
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

    // Seller counter-offers waiting for the buyer's answer come first
    public Task<PagedResult<OfferDto>> ListMadeByAsync(Guid buyerId, PageQuery query, CancellationToken ct) =>
        PaginateAsync(db.Offers.AsNoTracking().Where(o => o.BuyerId == buyerId), query, answeredBy: OfferParty.Buyer, ct);

    // Buyers' offers waiting for the seller's answer come first
    public Task<PagedResult<OfferDto>> ListReceivedByAsync(
        Guid sellerId, OfferStatus? status, PageQuery query, CancellationToken ct)
    {
        var received = db.Offers.AsNoTracking().Where(o => o.Item.SellerId == sellerId);
        if (status is not null) received = received.Where(o => o.Status == status);
        return PaginateAsync(received, query, answeredBy: OfferParty.Seller, ct);
    }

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
        // Nobody answers a reservation, so both numbers must already be there for the handover
        if (await CheckPartiesAsync(buyerId, item.SellerId, requireOther: true, ct) is OfferError partyError)
            return partyError;

        var reserved = await ReserveItemAsync(itemId, buyerId, item.Price, pendingOfferId: null, acceptedBy: null, ct);
        if (reserved.Error is OfferError error) return error;

        return await GetDtoAsync(reserved.Value, ct);
    }

    // Accepting reserves the item and declines the other pending offers on it.
    // The seller accepts the buyer's offers, the buyer accepts the seller's counter-offers.
    public async Task<OfferOutcome<OfferDto>> AcceptAsync(Guid offerId, Guid userId, CancellationToken ct)
    {
        var offer = await FindForAnswerAsync(offerId, ct);
        if (offer is null) return OfferError.NotFound;
        if (offer.ResponderId != userId) return OfferError.NotYourTurn;
        if (offer.Status != OfferStatus.Pending) return OfferError.AlreadyAnswered;
        if (await CheckPartiesAsync(userId, offer.ProposerId, requireOther: true, ct) is OfferError partyError)
            return partyError;

        var acceptedBy = userId == offer.BuyerId ? OfferParty.Buyer : OfferParty.Seller;
        var reserved = await ReserveItemAsync(offer.ItemId, offer.BuyerId, offer.Amount, offerId, acceptedBy, ct);
        if (reserved.Error is OfferError error)
        {
            // The same limit reads differently for the buyer ("you") and for the seller ("this buyer")
            var sellerAccepting = userId != offer.BuyerId;
            return error == OfferError.TooManyReservations && sellerAccepting
                ? OfferError.BuyerTooManyReservations
                : error;
        }

        return await GetDtoAsync(offerId, ct);
    }

    /// <summary>
    /// The ONLY place where an item becomes Reserved, whoever triggers it (buyer or seller):
    /// the limit per buyer, the reservation, the accepted offer and the declined ones change together or not at all.
    /// Pass <paramref name="pendingOfferId"/> to accept an existing offer, or null to create one at <paramref name="amount"/>.
    /// <paramref name="acceptedBy"/> says who accepted (null: the buyer reserved at the asking price, nobody answered).
    /// The people concerned are told by e-mail in the same transaction. Returns the id of the accepted offer.
    /// </summary>
    private async Task<OfferOutcome<Guid>> ReserveItemAsync(
        Guid itemId, Guid buyerId, decimal amount, Guid? pendingOfferId, OfferParty? acceptedBy, CancellationToken ct)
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

        // The other buyers are about to lose their pending offer: read who they are BEFORE it changes, to tell them.
        // (The buyer's own pending offer is closed too, but they are the one acting: no mail for that.)
        var closed = await db.Offers.AsNoTracking()
            .Where(o => o.ItemId == itemId && o.Id != acceptedId && o.Status == OfferStatus.Pending && o.BuyerId != buyerId)
            .Select(o => new ClosedOffer(o.BuyerId, o.Amount))
            .ToListAsync(ct);

        // Everybody else who was waiting for an answer is told no (the buyer's own pending offer included)
        await db.Offers
            .Where(o => o.ItemId == itemId && o.Id != acceptedId && o.Status == OfferStatus.Pending)
            .ExecuteUpdateAsync(s => s
                .SetProperty(o => o.Status, OfferStatus.Declined)
                .SetProperty(o => o.RespondedAt, now), ct);

        // The mails are stored by the SaveChanges below, in this very transaction: if anything above gave up, none exists
        if (acceptedBy is OfferParty accepter)
            await notifications.OfferAcceptedAsync(itemId, buyerId, accepter, amount, ct);
        else
            await notifications.ReservedAtAskingPriceAsync(itemId, buyerId, amount, ct);
        await notifications.OffersClosedAsync(itemId, closed, OffersClosedReason.ReservedByAnother, ct);
        await db.SaveChangesAsync(ct);

        await tx.CommitAsync(ct);
        return acceptedId;
    }

    public async Task<OfferOutcome<OfferDto>> DeclineAsync(Guid offerId, Guid userId, CancellationToken ct)
    {
        var offer = await FindForAnswerAsync(offerId, ct);
        if (offer is null) return OfferError.NotFound;
        if (offer.ResponderId != userId) return OfferError.NotYourTurn;
        if (offer.Status != OfferStatus.Pending) return OfferError.AlreadyAnswered;

        // The change and the mail to the person who proposed the price go in one transaction
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // "WHERE Status = Pending": if an accept or a counter got there first, this one loses
        var declined = await db.Offers
            .Where(o => o.Id == offerId && o.Status == OfferStatus.Pending)
            .ExecuteUpdateAsync(s => s
                .SetProperty(o => o.Status, OfferStatus.Declined)
                .SetProperty(o => o.RespondedAt, DateTime.UtcNow), ct);
        if (declined == 0) return OfferError.AlreadyAnswered; // leaving without commit = rollback

        await notifications.OfferDeclinedAsync(offer.ItemId, offer.BuyerId, offer.ResponderParty, offer.Amount, ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return await GetDtoAsync(offerId, ct);
    }

    // Counter-offer: the party who has to answer proposes another price instead.
    // The offer on the table becomes Countered and a new Pending offer, proposed by the answering party,
    // takes its place (still one pending offer per buyer and item). Prices must converge:
    // the seller goes up from the buyer's price (never to the asking price), the buyer goes down from the seller's.
    public async Task<OfferOutcome<OfferDto>> CounterAsync(
        Guid offerId, Guid userId, decimal amount, CancellationToken ct)
    {
        var offer = await FindForAnswerAsync(offerId, ct);
        if (offer is null) return OfferError.NotFound;
        if (offer.ResponderId != userId) return OfferError.NotYourTurn;
        if (offer.Status != OfferStatus.Pending) return OfferError.AlreadyAnswered;
        if (offer.ItemStatus != ItemStatus.Available) return OfferError.ItemUnavailable;
        // A counter-offer is a new proposal: a paused shop takes none, like it takes no new offers
        if (offer.ShopStatus != ShopStatus.Active) return OfferError.ShopPaused;
        if (await CheckPartiesAsync(userId, offer.ProposerId, requireOther: true, ct) is OfferError partyError)
            return partyError;
        if (amount >= offer.ItemPrice) return OfferError.AmountTooHigh;

        var sellerCounters = userId == offer.SellerId;
        if (sellerCounters && amount <= offer.Amount) return OfferError.CounterTooLow;
        if (!sellerCounters && amount >= offer.Amount) return OfferError.CounterTooHigh;

        var now = DateTime.UtcNow;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var countered = await db.Offers
            .Where(o => o.Id == offerId && o.Status == OfferStatus.Pending)
            .ExecuteUpdateAsync(s => s
                .SetProperty(o => o.Status, OfferStatus.Countered)
                .SetProperty(o => o.RespondedAt, now), ct);
        if (countered == 0) return OfferError.AlreadyAnswered; // leaving without commit = rollback

        // Only after the old offer stopped being Pending: the unique index allows one Pending per buyer and item
        var next = new Offer
        {
            ItemId = offer.ItemId, BuyerId = offer.BuyerId, Amount = amount,
            ProposedBy = sellerCounters ? OfferParty.Seller : OfferParty.Buyer
        };
        db.Offers.Add(next);
        await notifications.CounterOfferedAsync(offer.ItemId, offer.BuyerId, next.ProposedBy, amount, ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return await GetDtoAsync(next.Id, ct);
    }

    /// <summary>What is needed to decide who may answer an offer and whether the item still allows it.</summary>
    private sealed record AnswerContext(
        Guid ItemId, Guid BuyerId, Guid SellerId, decimal Amount, OfferStatus Status, OfferParty ProposedBy,
        decimal ItemPrice, ItemStatus ItemStatus, ShopStatus ShopStatus)
    {
        /// <summary>The party who did NOT propose the price: the only one who can accept, decline or counter it.</summary>
        public Guid ResponderId => ProposedBy == OfferParty.Buyer ? SellerId : BuyerId;

        public Guid ProposerId => ProposedBy == OfferParty.Buyer ? BuyerId : SellerId;

        /// <summary>Which side answers: the one that did NOT propose the price.</summary>
        public OfferParty ResponderParty => ProposedBy == OfferParty.Buyer ? OfferParty.Seller : OfferParty.Buyer;
    }

    private Task<AnswerContext?> FindForAnswerAsync(Guid offerId, CancellationToken ct) =>
        db.Offers.AsNoTracking()
            .Where(o => o.Id == offerId)
            .Select(o => new AnswerContext(
                o.ItemId, o.BuyerId, o.Item.SellerId, o.Amount, o.Status, o.ProposedBy,
                o.Item.Price, o.Item.Status, o.Item.Shop.Status))
            .FirstOrDefaultAsync(ct);

    public async Task<OfferOutcome<ContactDto>> GetContactAsync(Guid itemId, Guid userId, CancellationToken ct)
    {
        var item = await db.Items.AsNoTracking()
            .Where(i => i.Id == itemId)
            .Select(i => new { i.SellerId, i.Status })
            .FirstOrDefaultAsync(ct);
        if (item is null) return OfferError.NotFound;

        var buyerId = await db.Offers.AsNoTracking()
            .Where(o => o.ItemId == itemId && o.Status == OfferStatus.Accepted)
            .Select(o => (Guid?)o.BuyerId)
            .FirstOrDefaultAsync(ct);

        var isSeller = item.SellerId == userId;
        var isBuyer = buyerId == userId;
        if (!isSeller && !isBuyer) return OfferError.NotInvolved;
        // The numbers are shared for the handover only: not before a reservation, not after it ended
        if (item.Status != ItemStatus.Reserved || buyerId is null) return OfferError.NotReserved;

        var otherId = isSeller ? buyerId.Value : item.SellerId;
        var other = await db.Users.AsNoTracking()
            .Where(u => u.Id == otherId)
            .Select(u => new { u.UserName, u.PhoneNumber, u.PhoneIsWhatsApp })
            .FirstAsync(ct);
        var international = PhoneNumbers.ToInternational(other.PhoneNumber);
        if (other.PhoneNumber is null || international is null) return OfferError.OtherPartyPhoneMissing;

        return new ContactDto(otherId, other.UserName!, other.PhoneNumber, international, other.PhoneIsWhatsApp);
    }

    /// <summary>
    /// What the person acting must have done before negotiating or reserving: confirmed their e-mail address
    /// (so the other party deals with a reachable person, and notifications go to a real mailbox), then given a
    /// phone number. A reservation ends with the two people arranging the handover by phone, so when
    /// <paramref name="requireOther"/> the other person must have a number too.
    /// </summary>
    private async Task<OfferError?> CheckPartiesAsync(Guid actorId, Guid otherId, bool requireOther, CancellationToken ct)
    {
        var people = await db.Users.AsNoTracking()
            .Where(u => u.Id == actorId || u.Id == otherId)
            .Select(u => new { u.Id, u.EmailConfirmed, HasPhone = u.PhoneNumber != null && u.PhoneNumber != "" })
            .ToListAsync(ct);
        var actor = people.FirstOrDefault(p => p.Id == actorId);
        var other = people.FirstOrDefault(p => p.Id == otherId);

        if (actor?.EmailConfirmed != true) return OfferError.EmailNotConfirmed;
        if (actor.HasPhone != true) return OfferError.PhoneRequired;
        if (requireOther && other?.HasPhone != true) return OfferError.OtherPartyPhoneMissing;
        return null;
    }

    private Task<OfferDto> GetDtoAsync(Guid id, CancellationToken ct) =>
        db.Offers.AsNoTracking().Where(o => o.Id == id).Select(ToDto).FirstAsync(ct);

    private static async Task<PagedResult<OfferDto>> PaginateAsync(
        IQueryable<Offer> offers, PageQuery query, CancellationToken ct) =>
        await PaginateAsync(offers, query, answeredBy: null, ct);

    /// <summary>
    /// Newest first. With <paramref name="answeredBy"/>, the pending offers THAT party has to answer
    /// (proposed by the other one) come before everything else.
    /// </summary>
    private static async Task<PagedResult<OfferDto>> PaginateAsync(
        IQueryable<Offer> offers, PageQuery query, OfferParty? answeredBy, CancellationToken ct)
    {
        var total = await offers.CountAsync(ct);
        var page = await offers
            .OrderBy(o => answeredBy != null && o.Status == OfferStatus.Pending && o.ProposedBy != answeredBy ? 0 : 1)
            .ThenByDescending(o => o.CreatedAt)
            .Skip((query.Page - 1) * query.PageSize)
            .Take(query.PageSize)
            .Select(ToDto)
            .ToListAsync(ct);
        return new PagedResult<OfferDto>(page, query.Page, query.PageSize, total);
    }
}
