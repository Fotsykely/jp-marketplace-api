namespace JP.Api.Entities;

/// <summary>
/// A price on the table for a listing, below the asking price. It starts as the buyer's offer; the seller
/// can answer with a counter-offer, the buyer with another one, and so on. Each proposal is its own row:
/// answering with a new price marks the previous one <c>Countered</c> and creates the next.
/// </summary>
public class Offer
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public decimal Amount { get; set; }
    public OfferStatus Status { get; set; } = OfferStatus.Pending;

    /// <summary>Who proposed this price. The OTHER party is the one who can accept, decline or counter it.</summary>
    public OfferParty ProposedBy { get; set; } = OfferParty.Buyer;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>When the other party answered (accepted, declined, countered). Null while pending.</summary>
    public DateTime? RespondedAt { get; set; }

    public Guid ItemId { get; set; }
    public Item Item { get; set; } = null!;

    /// <summary>The buyer of the negotiation, whoever proposed this price.</summary>
    public Guid BuyerId { get; set; }
    public User Buyer { get; set; } = null!;
}
