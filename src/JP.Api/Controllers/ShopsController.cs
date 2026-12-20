using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using JP.Api.Dtos;
using JP.Api.Entities;
using JP.Api.Services;

namespace JP.Api.Controllers;

[ApiController]
[Route("api/shops")]
public class ShopsController(IShopService shops, IOptions<ShopOptions> options) : ApiControllerBase
{
    private const long MaxLogoBytes = 2 * 1024 * 1024;   // 2 MB
    private const long MaxBannerBytes = 5 * 1024 * 1024; // 5 MB
    private const long MultipartOverhead = 100_000;      // the file plus some multipart framing

    // GET /api/shops?page=1&pageSize=50   (public: the active storefronts, e.g. for the sitemap)
    [HttpGet]
    public Task<PagedResult<ShopListItemDto>> List([FromQuery] PageQuery query, CancellationToken ct) =>
        shops.ListPublicAsync(query, ct);

    // GET /api/shops/slug-available?slug=mialy   (public: lets a form check while the user types)
    // The literal segment wins over {slug} below, which is also why "slug-available" is a reserved word.
    [HttpGet("slug-available")]
    public Task<SlugAvailabilityDto> SlugAvailable([FromQuery] string slug, CancellationToken ct) =>
        shops.CheckSlugAsync(slug, ct);

    // GET /api/shops/{slug}   (public storefront; 404 when unknown or paused)
    [HttpGet("{slug}")]
    public async Task<ActionResult<PublicShopDto>> GetBySlug(string slug, CancellationToken ct)
    {
        var result = await shops.GetPublicAsync(slug, ct);
        return result.Error is null ? result.Value! : ToError(result.Error.Value);
    }

    // POST /api/shops
    [Authorize]
    [EnableRateLimiting("writes")]
    [HttpPost]
    public async Task<ActionResult<ShopDto>> Create(CreateShopRequest req, CancellationToken ct)
    {
        if (CurrentUserId is not Guid userId) return Unauthorized();

        var result = await shops.CreateAsync(userId, req, ct);
        if (result.Error is not null) return ToError(result.Error.Value);

        var created = result.Value!;
        return CreatedAtAction(nameof(GetBySlug), new { slug = created.Slug }, created);
    }

    // PUT /api/shops/{id}   (owner only; name, slug, description, city, phone)
    [Authorize]
    [EnableRateLimiting("writes")]
    [HttpPut("{id:guid}")]
    public async Task<ActionResult<ShopDto>> Update(Guid id, UpdateShopRequest req, CancellationToken ct)
    {
        if (CurrentUserId is not Guid userId) return Unauthorized();

        var result = await shops.UpdateAsync(id, userId, req, ct);
        return result.Error is null ? result.Value! : ToError(result.Error.Value);
    }

    // POST /api/shops/{id}/pause   (owner only)
    [Authorize]
    [EnableRateLimiting("writes")]
    [HttpPost("{id:guid}/pause")]
    public Task<IActionResult> Pause(Guid id, CancellationToken ct) => SetStatus(id, ShopStatus.Paused, ct);

    // POST /api/shops/{id}/resume   (owner only)
    [Authorize]
    [EnableRateLimiting("writes")]
    [HttpPost("{id:guid}/resume")]
    public Task<IActionResult> Resume(Guid id, CancellationToken ct) => SetStatus(id, ShopStatus.Active, ct);

    // DELETE /api/shops/{id}   (owner only; 409 while an item is reserved or was paid)
    [Authorize]
    [EnableRateLimiting("writes")]
    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        if (CurrentUserId is not Guid userId) return Unauthorized();

        var error = await shops.DeleteAsync(id, userId, ct);
        return error is null ? NoContent() : ToError(error.Value);
    }

    // GET /api/shops/{id}/items?page=1&pageSize=20   (owner only; every status, even when the shop is paused)
    [Authorize]
    [HttpGet("{id:guid}/items")]
    public async Task<ActionResult<PagedResult<ItemSummaryDto>>> GetItems(
        Guid id, [FromQuery] PageQuery query, CancellationToken ct)
    {
        if (CurrentUserId is not Guid userId) return Unauthorized();

        var result = await shops.ListItemsAsync(id, userId, query, ct);
        return result.Error is null ? result.Value! : ToError(result.Error.Value);
    }

    // POST /api/shops/{id}/logo   (multipart/form-data, field name: "file"; JPEG/PNG/WebP, 2 MB)
    [Authorize]
    [EnableRateLimiting("writes")]
    [HttpPost("{id:guid}/logo")]
    [RequestSizeLimit(MaxLogoBytes + MultipartOverhead)]
    public Task<ActionResult<ShopImageDto>> UploadLogo(Guid id, IFormFile file, CancellationToken ct) =>
        UploadImage(id, ShopImageKind.Logo, MaxLogoBytes, "2 Mo", file, ct);

    // POST /api/shops/{id}/banner   (multipart/form-data, field name: "file"; JPEG/PNG/WebP, 5 MB)
    [Authorize]
    [EnableRateLimiting("writes")]
    [HttpPost("{id:guid}/banner")]
    [RequestSizeLimit(MaxBannerBytes + MultipartOverhead)]
    public Task<ActionResult<ShopImageDto>> UploadBanner(Guid id, IFormFile file, CancellationToken ct) =>
        UploadImage(id, ShopImageKind.Banner, MaxBannerBytes, "5 Mo", file, ct);

    // DELETE /api/shops/{id}/logo
    [Authorize]
    [EnableRateLimiting("writes")]
    [HttpDelete("{id:guid}/logo")]
    public Task<IActionResult> DeleteLogo(Guid id, CancellationToken ct) => RemoveImage(id, ShopImageKind.Logo, ct);

    // DELETE /api/shops/{id}/banner
    [Authorize]
    [EnableRateLimiting("writes")]
    [HttpDelete("{id:guid}/banner")]
    public Task<IActionResult> DeleteBanner(Guid id, CancellationToken ct) => RemoveImage(id, ShopImageKind.Banner, ct);

    private async Task<ActionResult<ShopImageDto>> UploadImage(
        Guid id, ShopImageKind kind, long maxBytes, string maxLabel, IFormFile file, CancellationToken ct)
    {
        if (CurrentUserId is not Guid userId) return Unauthorized();

        // Ownership first: a stranger gets 403 whatever the file is, and learns nothing about what we accept
        var notAllowed = await shops.CheckOwnerAsync(id, userId, ct);
        if (notAllowed is not null) return ToError(notAllowed.Value);

        if (file.Length == 0 || file.Length > maxBytes)
            return InvalidField(nameof(file), $"L'image doit faire entre 1 octet et {maxLabel}");

        // Same check as item photos: the real format is read from the first bytes, not from the file name
        await using var stream = file.OpenReadStream();
        var extension = await ImageFormat.DetectAsync(stream, file.Length, ct);
        if (extension is null)
            return InvalidField(nameof(file), "Format non supporté (JPEG, PNG ou WebP uniquement)");

        var result = await shops.SetImageAsync(id, userId, kind, stream, extension, ct);
        if (result.Error is not null) return ToError(result.Error.Value);
        return new ShopImageDto(result.Value!);
    }

    private async Task<IActionResult> RemoveImage(Guid id, ShopImageKind kind, CancellationToken ct)
    {
        if (CurrentUserId is not Guid userId) return Unauthorized();

        var error = await shops.RemoveImageAsync(id, userId, kind, ct);
        return error is null ? NoContent() : ToError(error.Value);
    }

    private async Task<IActionResult> SetStatus(Guid id, ShopStatus status, CancellationToken ct)
    {
        if (CurrentUserId is not Guid userId) return Unauthorized();

        var error = await shops.SetStatusAsync(id, userId, status, ct);
        return error is null ? NoContent() : ToError(error.Value);
    }

    // Single place that decides which HTTP status and message goes with each business error
    private ActionResult ToError(ShopError error) => error switch
    {
        ShopError.NotFound => NotFound(),
        ShopError.NotOwner => Forbid(),
        ShopError.LimitReached =>
            Conflict(Message($"Vous avez atteint la limite de {options.Value.MaxPerUser} boutiques.")),
        ShopError.SlugInvalid =>
            InvalidField("slug", "Le slug doit faire de 3 à 40 caractères : minuscules, chiffres et tirets (jamais en début, en fin ou doublés)."),
        ShopError.SlugReserved =>
            InvalidField("slug", "Ce mot est réservé, choisissez-en un autre."),
        ShopError.SlugTaken =>
            Conflict(Message("Ce slug est déjà pris.")),
        ShopError.HasSales =>
            Conflict(Message("Cette boutique a un article réservé ou déjà payé : elle ne peut pas être supprimée. Mettez-la plutôt en pause.")),
        _ => StatusCode(StatusCodes.Status500InternalServerError)
    };

    private static ProblemDetails Message(string title) => new() { Title = title };
}
