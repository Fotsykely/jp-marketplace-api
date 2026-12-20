using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using JP.Api.Dtos;
using JP.Api.Entities;
using JP.Api.Services;

namespace JP.Api.Controllers;

// Routes are spelled out per action: offers are created/listed under an item,
// answered by id, and the buyer's own offers live under /users/me like favourites.
// The business rules live in OfferService; this controller only maps HTTP <-> service.
[ApiController]
[Authorize]
public class OffersController(IOfferService offers) : ApiControllerBase
{
    // POST /api/items/{itemId}/offers   { "amount": 35 }
    [EnableRateLimiting("writes")]
    [HttpPost("api/items/{itemId:guid}/offers")]
    public async Task<ActionResult<OfferDto>> Create(
        Guid itemId, CreateOfferRequest request, CancellationToken ct)
    {
        if (CurrentUserId is not Guid userId) return Unauthorized();

        var result = await offers.CreateAsync(itemId, userId, request.Amount, ct);
        return result.Error is null
            ? StatusCode(StatusCodes.Status201Created, result.Value)
            : ToError(result.Error.Value);
    }

    // POST /api/items/{itemId}/reserve   (no body: reserves at the asking price for 48 h)
    // Returns the offer created already accepted. The buyer then pays the seller in person.
    [EnableRateLimiting("writes")]
    [HttpPost("api/items/{itemId:guid}/reserve")]
    public async Task<ActionResult<OfferDto>> Reserve(Guid itemId, CancellationToken ct)
    {
        if (CurrentUserId is not Guid userId) return Unauthorized();

        var result = await offers.ReserveAsync(itemId, userId, ct);
        return result.Error is null
            ? StatusCode(StatusCodes.Status201Created, result.Value)
            : ToError(result.Error.Value);
    }

    // GET /api/items/{itemId}/contact   (the seller and the buyer of an active reservation only)
    // The OTHER person's phone, to arrange the handover. 403 for anyone else, 409 when nothing is reserved.
    [HttpGet("api/items/{itemId:guid}/contact")]
    public async Task<ActionResult<ContactDto>> GetContact(Guid itemId, CancellationToken ct)
    {
        if (CurrentUserId is not Guid userId) return Unauthorized();

        var result = await offers.GetContactAsync(itemId, userId, ct);
        return result.Error is null ? result.Value! : ToError(result.Error.Value);
    }

    // GET /api/items/{itemId}/offers   (seller only: offers received on this listing)
    [HttpGet("api/items/{itemId:guid}/offers")]
    public async Task<ActionResult<PagedResult<OfferDto>>> ListForItem(
        Guid itemId, [FromQuery] PageQuery query, CancellationToken ct)
    {
        if (CurrentUserId is not Guid userId) return Unauthorized();

        var result = await offers.ListForItemAsync(itemId, userId, query, ct);
        return result.Error is null ? result.Value! : ToError(result.Error.Value);
    }

    // GET /api/users/me/offers   (offers I made, most recent first)
    [HttpGet("api/users/me/offers")]
    public async Task<ActionResult<PagedResult<OfferDto>>> ListMine(
        [FromQuery] PageQuery query, CancellationToken ct)
    {
        if (CurrentUserId is not Guid userId) return Unauthorized();

        return await offers.ListMadeByAsync(userId, query, ct);
    }

    // GET /api/users/me/received-offers?status=Pending   (offers on all my items; the ones I must answer first)
    [HttpGet("api/users/me/received-offers")]
    public async Task<ActionResult<PagedResult<OfferDto>>> ListReceived(
        [FromQuery] OfferStatus? status, [FromQuery] PageQuery query, CancellationToken ct)
    {
        if (CurrentUserId is not Guid userId) return Unauthorized();

        return await offers.ListReceivedByAsync(userId, status, query, ct);
    }

    // POST /api/offers/{id}/accept   (the party who did NOT propose this price: the seller for an offer,
    // the buyer for a counter-offer)
    [EnableRateLimiting("writes")]
    [HttpPost("api/offers/{id:guid}/accept")]
    public async Task<ActionResult<OfferDto>> Accept(Guid id, CancellationToken ct)
    {
        if (CurrentUserId is not Guid userId) return Unauthorized();

        var result = await offers.AcceptAsync(id, userId, ct);
        return result.Error is null ? result.Value! : ToError(result.Error.Value);
    }

    // POST /api/offers/{id}/decline   (same party as accept)
    [EnableRateLimiting("writes")]
    [HttpPost("api/offers/{id:guid}/decline")]
    public async Task<ActionResult<OfferDto>> Decline(Guid id, CancellationToken ct)
    {
        if (CurrentUserId is not Guid userId) return Unauthorized();

        var result = await offers.DeclineAsync(id, userId, ct);
        return result.Error is null ? result.Value! : ToError(result.Error.Value);
    }

    // POST /api/offers/{id}/counter   { "amount": 45 }   (same party as accept)
    // Answers with another price: the offer becomes Countered, and the new proposal (Pending) is
    // for the other party to answer. Returns the NEW offer.
    [EnableRateLimiting("writes")]
    [HttpPost("api/offers/{id:guid}/counter")]
    public async Task<ActionResult<OfferDto>> Counter(
        Guid id, CounterOfferRequest request, CancellationToken ct)
    {
        if (CurrentUserId is not Guid userId) return Unauthorized();

        var result = await offers.CounterAsync(id, userId, request.Amount, ct);
        return result.Error is null
            ? StatusCode(StatusCodes.Status201Created, result.Value)
            : ToError(result.Error.Value);
    }

    // Single place that decides which HTTP status and message goes with each business error
    private ActionResult ToError(OfferError error) => error switch
    {
        OfferError.NotFound => NotFound(),
        OfferError.NotSeller => Forbid(),
        OfferError.NotYourTurn => Forbid(),
        OfferError.NotInvolved => Forbid(),
        OfferError.AmountTooHigh =>
            InvalidField("amount", "L'offre doit être inférieure au prix de l'article."),
        OfferError.CounterTooLow =>
            InvalidField("amount", "Votre contre-offre doit être supérieure à l'offre de l'acheteur."),
        OfferError.CounterTooHigh =>
            InvalidField("amount", "Votre proposition doit être inférieure à la contre-offre du vendeur."),
        OfferError.OwnItem =>
            Conflict(Message("Vous ne pouvez pas faire une offre sur votre propre annonce.")),
        OfferError.ItemUnavailable =>
            Conflict(Message("Cet article n'est plus disponible.")),
        OfferError.ShopPaused =>
            Conflict(Message("Cette boutique est en pause : elle n'accepte plus d'offres pour le moment.")),
        OfferError.AlreadyPending =>
            Conflict(Message("Vous avez déjà une offre en attente sur cet article.")),
        OfferError.AlreadyAnswered =>
            Conflict(Message("Cette offre a déjà reçu une réponse.")),
        OfferError.EmailNotConfirmed => EmailNotConfirmed(),
        // "code" lets the front end tell this refusal apart and send the user to the phone form
        OfferError.PhoneRequired =>
            Conflict(Message("Ajoutez votre numéro de téléphone pour continuer : il sera communiqué à l'autre personne une fois l'article réservé.", "phone_required")),
        OfferError.OtherPartyPhoneMissing =>
            Conflict(Message("L'autre personne n'a pas encore renseigné son numéro de téléphone : impossible de continuer pour le moment.", "other_phone_missing")),
        OfferError.NotReserved =>
            Conflict(Message("Les coordonnées ne sont visibles que pendant qu'un article est réservé.")),
        OfferError.TooManyReservations =>
            Conflict(Message("Vous avez déjà le maximum de réservations en cours. Annulez-en une, ou attendez la remise, pour en faire une nouvelle.", "too_many_reservations")),
        OfferError.BuyerTooManyReservations =>
            Conflict(Message("Cet acheteur a déjà atteint sa limite de réservations en cours : vous ne pouvez pas accepter son offre pour le moment.", "buyer_too_many_reservations")),
        _ => StatusCode(StatusCodes.Status500InternalServerError)
    };

    private static ProblemDetails Message(string title, string? code = null)
    {
        var problem = new ProblemDetails { Title = title };
        if (code is not null) problem.Extensions["code"] = code;
        return problem;
    }
}
