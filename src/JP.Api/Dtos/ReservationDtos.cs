using JP.Api.Entities;

namespace JP.Api.Dtos;

/// <summary>Which side of the reservations a user wants to see.</summary>
public enum ReservationRole
{
    Seller, // my items that are reserved, or sold
    Buyer   // the items I reserved, or bought
}

/// <summary>
/// A reservation, or a sale made from one, as a row of the seller's dashboard or the buyer's purchases.
/// An item the seller reported as sold elsewhere has no offer behind it: price, other party and
/// reservation dates are null.
/// </summary>
/// <param name="AgreedPrice">The accepted price, null for an item sold elsewhere.</param>
/// <param name="OtherPartyId">The buyer when I am the seller, the seller when I am the buyer.</param>
/// <param name="ReservedAt">When the offer was accepted (the start of the 48 h).</param>
/// <param name="ExpiresAt">When the reservation ends by itself. Null once the item is sold.</param>
/// <param name="SoldAt">When the sale was closed. Null while the item is reserved.</param>
public record ReservationDto(
    Guid ItemId, string ItemTitle, string? ItemPhotoUrl, decimal ItemPrice, ItemStatus ItemStatus,
    Guid? OfferId, decimal? AgreedPrice, Guid? OtherPartyId, string? OtherPartyUserName,
    DateTime? ReservedAt, DateTime? ExpiresAt, DateTime? SoldAt);
