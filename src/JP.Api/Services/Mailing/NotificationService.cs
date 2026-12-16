using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using JP.Api.Data;
using JP.Api.Entities;

namespace JP.Api.Services.Mailing;

/// <summary>Why an offer that was waiting for an answer will never get one.</summary>
public enum OffersClosedReason
{
    ReservedByAnother,
    Sold
}

/// <summary>An offer that was pending and is now closed: who made it and for how much.</summary>
public record ClosedOffer(Guid BuyerId, decimal Amount);

/// <summary>
/// Tells people what happened to their offer or reservation, by e-mail. Every method tells the person who did NOT act,
/// and only when their address is confirmed.
/// <para>
/// Nothing is sent from here: each method puts the mail in the outbox <b>without saving</b>, so the caller's own
/// SaveChanges (inside its transaction) stores it together with the change it reports. A refused or rolled-back
/// action therefore never sends a mail. Call these methods last, once the change is certain.
/// </para>
/// </summary>
public interface INotificationService
{
    /// <summary>A buyer made an offer: tells the seller.</summary>
    Task OfferReceivedAsync(Guid itemId, Guid buyerId, decimal amount, CancellationToken ct);

    /// <summary>One party answered with another price: tells the other one (a seller's counter-offer goes to the buyer, and back).</summary>
    Task CounterOfferedAsync(Guid itemId, Guid buyerId, OfferParty counteredBy, decimal amount, CancellationToken ct);

    /// <summary>The item is reserved at a negotiated price: tells the party who proposed it.</summary>
    Task OfferAcceptedAsync(Guid itemId, Guid buyerId, OfferParty acceptedBy, decimal amount, CancellationToken ct);

    /// <summary>A price was refused: tells the party who proposed it.</summary>
    Task OfferDeclinedAsync(Guid itemId, Guid buyerId, OfferParty declinedBy, decimal amount, CancellationToken ct);

    /// <summary>A buyer reserved at the asking price, with nobody to answer: tells the seller.</summary>
    Task ReservedAtAskingPriceAsync(Guid itemId, Guid buyerId, decimal price, CancellationToken ct);

    /// <summary>Offers that were waiting for an answer are closed: tells each buyer.</summary>
    Task OffersClosedAsync(Guid itemId, IReadOnlyCollection<ClosedOffer> offers, OffersClosedReason reason, CancellationToken ct);

    /// <summary>A reservation was cancelled: tells the other party.</summary>
    Task ReservationCancelledAsync(Guid itemId, Guid buyerId, OfferParty cancelledBy, CancellationToken ct);

    /// <summary>Nobody concluded in time: tells the seller and the buyer.</summary>
    Task ReservationExpiredAsync(Guid itemId, Guid buyerId, CancellationToken ct);

    /// <summary>The seller closed the sale of a reserved item: tells the buyer.</summary>
    Task ItemSoldAsync(Guid itemId, Guid buyerId, CancellationToken ct);
}

public class NotificationService(
    AppDbContext db,
    IEmailOutbox outbox,
    AccountLinks links,
    IOptions<StripeOptions> stripe,
    IOptions<ReservationExpiryOptions> expiry) : INotificationService
{
    private sealed record Person(Guid Id, string UserName, string? Email, bool EmailConfirmed);

    private sealed record ItemInfo(Guid Id, string Title, Guid SellerId, decimal Price);

    /// <summary>An item with its seller and the people who dealt with it, read once.</summary>
    private sealed record Context(ItemInfo Item, Person Seller, IReadOnlyDictionary<Guid, Person> People);

    /// <summary>The usual case: one item, its seller and one buyer.</summary>
    private sealed record Deal(ItemInfo Item, Person Seller, Person Buyer);

    private string Money(decimal amount) => MoneyFormat.Format(amount, stripe.Value.Currency);

    public async Task OfferReceivedAsync(Guid itemId, Guid buyerId, decimal amount, CancellationToken ct)
    {
        if (await LoadDealAsync(itemId, buyerId, ct) is not { } deal) return;
        Send(deal.Seller, EmailKind.OfferReceived, NegotiationEmails.OfferReceived(
            deal.Seller.UserName, deal.Buyer.UserName, deal.Item.Title, Money(amount), Money(deal.Item.Price), links.MySales()));
    }

    public async Task CounterOfferedAsync(Guid itemId, Guid buyerId, OfferParty counteredBy, decimal amount, CancellationToken ct)
    {
        if (await LoadDealAsync(itemId, buyerId, ct) is not { } deal) return;
        if (counteredBy == OfferParty.Seller)
            Send(deal.Buyer, EmailKind.OfferCountered, NegotiationEmails.CounterOfferToBuyer(
                deal.Buyer.UserName, deal.Seller.UserName, deal.Item.Title, Money(amount), links.MyOffers()));
        else
            Send(deal.Seller, EmailKind.OfferCountered, NegotiationEmails.CounterOfferToSeller(
                deal.Seller.UserName, deal.Buyer.UserName, deal.Item.Title, Money(amount), links.MySales()));
    }

    public async Task OfferAcceptedAsync(Guid itemId, Guid buyerId, OfferParty acceptedBy, decimal amount, CancellationToken ct)
    {
        if (await LoadDealAsync(itemId, buyerId, ct) is not { } deal) return;
        // The seller accepted the buyer's offer: the buyer is told. The buyer accepted the seller's counter-offer: the seller is told.
        if (acceptedBy == OfferParty.Seller)
            Send(deal.Buyer, EmailKind.OfferAccepted, NegotiationEmails.OfferAcceptedToBuyer(
                deal.Buyer.UserName, deal.Seller.UserName, deal.Item.Title, Money(amount), expiry.Value.Duration,
                links.MyOffers("reservations")));
        else
            Send(deal.Seller, EmailKind.OfferAccepted, NegotiationEmails.CounterAcceptedToSeller(
                deal.Seller.UserName, deal.Buyer.UserName, deal.Item.Title, Money(amount), expiry.Value.Duration,
                links.MySales("reservations")));
    }

    public async Task OfferDeclinedAsync(Guid itemId, Guid buyerId, OfferParty declinedBy, decimal amount, CancellationToken ct)
    {
        if (await LoadDealAsync(itemId, buyerId, ct) is not { } deal) return;
        if (declinedBy == OfferParty.Seller)
            Send(deal.Buyer, EmailKind.OfferDeclined, NegotiationEmails.OfferDeclinedToBuyer(
                deal.Buyer.UserName, deal.Seller.UserName, deal.Item.Title, Money(amount), links.Item(deal.Item.Id)));
        else
            Send(deal.Seller, EmailKind.OfferDeclined, NegotiationEmails.CounterDeclinedToSeller(
                deal.Seller.UserName, deal.Buyer.UserName, deal.Item.Title, Money(amount), links.MySales()));
    }

    public async Task ReservedAtAskingPriceAsync(Guid itemId, Guid buyerId, decimal price, CancellationToken ct)
    {
        if (await LoadDealAsync(itemId, buyerId, ct) is not { } deal) return;
        Send(deal.Seller, EmailKind.ItemReserved, NegotiationEmails.ReservedAtAskingPrice(
            deal.Seller.UserName, deal.Buyer.UserName, deal.Item.Title, Money(price), expiry.Value.Duration,
            links.MySales("reservations")));
    }

    public async Task OffersClosedAsync(Guid itemId, IReadOnlyCollection<ClosedOffer> offers, OffersClosedReason reason, CancellationToken ct)
    {
        if (offers.Count == 0) return;
        if (await LoadAsync(itemId, offers.Select(o => o.BuyerId), ct) is not { } context) return;

        foreach (var offer in offers)
        {
            if (!context.People.TryGetValue(offer.BuyerId, out var buyer)) continue;
            Send(buyer, EmailKind.OffersClosed, reason == OffersClosedReason.Sold
                ? NegotiationEmails.OfferClosedBecauseSold(buyer.UserName, context.Item.Title, Money(offer.Amount), links.Catalogue())
                : NegotiationEmails.OfferClosedBecauseReserved(
                    buyer.UserName, context.Item.Title, Money(offer.Amount), links.Item(context.Item.Id)));
        }
    }

    public async Task ReservationCancelledAsync(Guid itemId, Guid buyerId, OfferParty cancelledBy, CancellationToken ct)
    {
        if (await LoadDealAsync(itemId, buyerId, ct) is not { } deal) return;
        if (cancelledBy == OfferParty.Seller)
            Send(deal.Buyer, EmailKind.ReservationCancelled, NegotiationEmails.ReservationCancelledToBuyer(
                deal.Buyer.UserName, deal.Seller.UserName, deal.Item.Title, links.Item(deal.Item.Id)));
        else
            Send(deal.Seller, EmailKind.ReservationCancelled, NegotiationEmails.ReservationCancelledToSeller(
                deal.Seller.UserName, deal.Buyer.UserName, deal.Item.Title, links.MySales()));
    }

    public async Task ReservationExpiredAsync(Guid itemId, Guid buyerId, CancellationToken ct)
    {
        if (await LoadDealAsync(itemId, buyerId, ct) is not { } deal) return;
        var heldFor = expiry.Value.Duration;
        Send(deal.Seller, EmailKind.ReservationExpired, NegotiationEmails.ReservationExpiredToSeller(
            deal.Seller.UserName, deal.Buyer.UserName, deal.Item.Title, heldFor, links.MySales()));
        Send(deal.Buyer, EmailKind.ReservationExpired, NegotiationEmails.ReservationExpiredToBuyer(
            deal.Buyer.UserName, deal.Item.Title, heldFor, links.Item(deal.Item.Id)));
    }

    public async Task ItemSoldAsync(Guid itemId, Guid buyerId, CancellationToken ct)
    {
        if (await LoadDealAsync(itemId, buyerId, ct) is not { } deal) return;
        Send(deal.Buyer, EmailKind.ItemSold, NegotiationEmails.ItemSold(
            deal.Buyer.UserName, deal.Seller.UserName, deal.Item.Title, links.MyOffers("achats")));
    }

    private async Task<Deal?> LoadDealAsync(Guid itemId, Guid buyerId, CancellationToken ct)
    {
        var context = await LoadAsync(itemId, [buyerId], ct);
        return context is not null && context.People.TryGetValue(buyerId, out var buyer)
            ? new Deal(context.Item, context.Seller, buyer)
            : null;
    }

    /// <summary>The item, its seller and the buyers named. Null when the item or its seller has vanished: nobody to tell.</summary>
    private async Task<Context?> LoadAsync(Guid itemId, IEnumerable<Guid> buyerIds, CancellationToken ct)
    {
        var item = await db.Items.AsNoTracking()
            .Where(i => i.Id == itemId)
            .Select(i => new ItemInfo(i.Id, i.Title, i.SellerId, i.Price))
            .FirstOrDefaultAsync(ct);
        if (item is null) return null;

        var ids = buyerIds.Append(item.SellerId).Distinct().ToList();
        var people = await db.Users.AsNoTracking()
            .Where(u => ids.Contains(u.Id))
            .Select(u => new Person(u.Id, u.UserName!, u.Email, u.EmailConfirmed))
            .ToDictionaryAsync(u => u.Id, ct);

        return people.TryGetValue(item.SellerId, out var seller) ? new Context(item, seller, people) : null;
    }

    /// <summary>Only to an address the person confirmed: a mail to an unverified address is spam to a stranger.</summary>
    private void Send(Person to, EmailKind kind, EmailContent content)
    {
        if (!to.EmailConfirmed || string.IsNullOrWhiteSpace(to.Email)) return;
        outbox.Enqueue(to.Id, kind, to.Email, content);
    }
}
