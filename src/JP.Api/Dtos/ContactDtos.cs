using System.ComponentModel.DataAnnotations;

namespace JP.Api.Dtos;

/// <summary>My phone number, asked the first time it is needed (reserve, offer, answer an offer).</summary>
public record UpdateContactRequest(
    [Required, StringLength(30), RegularExpression(ShopFieldRules.PhonePattern)] string PhoneNumber,
    bool IsWhatsApp = true);

/// <summary>
/// How to reach the OTHER person of a reservation, to arrange the handover.
/// Only the seller and the buyer of an active reservation can read it.
/// </summary>
/// <param name="PhoneNumber">As the person typed it, to display.</param>
/// <param name="PhoneInternational">"+261341234567": for <c>tel:</c> and <c>https://wa.me/</c> links.</param>
public record ContactDto(Guid UserId, string UserName, string PhoneNumber, string PhoneInternational, bool IsWhatsApp);
