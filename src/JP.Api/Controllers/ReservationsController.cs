using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using JP.Api.Dtos;
using JP.Api.Entities;
using JP.Api.Services;

namespace JP.Api.Controllers;

[ApiController]
[Authorize]
public class ReservationsController(IReservationService reservations) : ApiControllerBase
{
    // GET /api/users/me/reservations?role=Seller|Buyer&status=Reserved|Sold&page=1
    // The seller's dashboard (role=Seller) and the buyer's purchases (role=Buyer): reserved items
    // with the time left, then sold ones. Items still for sale are not listed.
    [HttpGet("api/users/me/reservations")]
    public async Task<ActionResult<PagedResult<ReservationDto>>> List(
        [FromQuery] ReservationRole? role, [FromQuery] ItemStatus? status,
        [FromQuery] PageQuery query, CancellationToken ct)
    {
        if (CurrentUserId is not Guid userId) return Unauthorized();
        if (role is null) return InvalidField("role", "Précisez le rôle : Seller ou Buyer.");
        if (status == ItemStatus.Available) return InvalidField("status", "Seuls les statuts Reserved et Sold existent ici.");

        return await reservations.ListAsync(userId, role.Value, status, query, ct);
    }
}
