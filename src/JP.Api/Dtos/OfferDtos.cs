using System.ComponentModel.DataAnnotations;
using JP.Api.Entities;

namespace JP.Api.Dtos;

public record CreateOfferRequest([Range(0.01, 100_000_000)] decimal Amount);

/// <summary>A counter-offer: the other party's new price, strictly below the asking price.</summary>
public record CounterOfferRequest([Range(0.01, 100_000_000)] decimal Amount);

/// <summary><c>ProposedBy</c> tells who put this price: the other party is the one who has to answer.</summary>
public record OfferDto(
    Guid Id, Guid ItemId, string ItemTitle, decimal ItemPrice, ItemStatus ItemStatus, string? ItemPhotoUrl,
    Guid SellerId, string SellerUserName, Guid BuyerId, string BuyerUserName,
    decimal Amount, OfferStatus Status, DateTime CreatedAt, DateTime? RespondedAt,
    OfferParty ProposedBy);
