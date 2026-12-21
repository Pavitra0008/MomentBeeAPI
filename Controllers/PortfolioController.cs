using System.Net.Mail;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MomentBee.Api.Data;
using MomentBee.Api.Data.Entities;
using MomentBee.Api.Storage;

namespace MomentBee.Api.Controllers;

[ApiController]
[Route("api/portfolio")]
public sealed class PortfolioController(MomentBeeDbContext db, R2PhotoStorage storage) : ControllerBase
{
    public sealed record UpdateRequest(string? Name, string? Bio, string? ContactEmail, string? Location,
        bool Published, Guid[]? PhotoIds);
    public sealed record PortfolioImage(Guid Id, string? Name, string Url, string ThumbnailUrl);
    private Guid? OwnerId => Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub"), out var id) ? id : null;

    [Authorize]
    [HttpGet("mine")]
    public async Task<IActionResult> Mine(CancellationToken ct)
    {
        if (OwnerId is not Guid id) return Unauthorized();
        var owner = await db.Photographers.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
        if (owner is null) return NotFound();
        var selected = await db.PortfolioPhotos.AsNoTracking().Where(x => x.PhotographerId == id && x.Photo.Event.PhotographerId == id && x.Photo.Status == "ready" && x.Photo.Event.Status != "deleted" && x.Photo.Event.Status != "deleting")
            .OrderBy(x => x.Position).Select(x => new { x.Photo.Id, x.Photo.OriginalFilename, x.Photo.ObjectKey,
                x.Photo.GalleryObjectKey, x.Photo.ThumbnailObjectKey }).ToArrayAsync(ct);
        return Ok(new { owner.Id, name = owner.PortfolioName ?? owner.StudioName ?? owner.DisplayName,
            bio = owner.PortfolioBio, contactEmail = owner.PortfolioContactEmail, location = owner.PortfolioLocation,
            published = owner.PortfolioPublished, photoIds = selected.Select(x => x.Id),
            photos = storage.IsConfigured ? selected.Select(x => Image(x.Id, x.OriginalFilename, x.ObjectKey, x.GalleryObjectKey, x.ThumbnailObjectKey)).ToArray() : [] });
    }

    [Authorize]
    [HttpGet("mine/photos")]
    public async Task<IActionResult> Photos([FromQuery] int page = 0, CancellationToken ct = default)
    {
        if (OwnerId is not Guid id) return Unauthorized();
        if (page is < 0 or > 100000) return BadRequest();
        if (!storage.IsConfigured) return StatusCode(503, new { error = "Photo storage is unavailable." });
        var rows = await db.Photos.AsNoTracking().Where(x => x.Event.PhotographerId == id
            && x.Event.Status != "deleted" && x.Event.Status != "deleting" && x.Status == "ready")
            .OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id)
            .Skip(page * 30).Take(31)
            .Select(x => new { x.Id, x.OriginalFilename, x.ObjectKey, x.GalleryObjectKey, x.ThumbnailObjectKey })
            .ToListAsync(ct);
        var more = rows.Count > 30;
        if (more) rows.RemoveAt(30);
        return Ok(new { items = rows.Select(x => Image(x.Id, x.OriginalFilename, x.ObjectKey, x.GalleryObjectKey, x.ThumbnailObjectKey)), hasMore = more });
    }

    [Authorize]
    [HttpPut("mine")]
    public async Task<IActionResult> Update(UpdateRequest request, CancellationToken ct)
    {
        if (OwnerId is not Guid id) return Unauthorized();
        var name = request.Name?.Trim();
        var bio = request.Bio?.Trim();
        var email = request.ContactEmail?.Trim();
        var location = request.Location?.Trim();
        var ids = request.PhotoIds ?? [];
        if (string.IsNullOrWhiteSpace(name) || name.Length > 160 || bio?.Length > 1500 || email?.Length > 320
            || location?.Length > 160 || ids.Length > 30 || ids.Distinct().Count() != ids.Length)
            return BadRequest(new { error = "Enter a name and keep the portfolio within the field and photo limits." });
        if (!string.IsNullOrEmpty(email) && (!MailAddress.TryCreate(email, out var address) || address.Address != email))
            return BadRequest(new { error = "Enter a valid public contact email." });
        if (request.Published && (string.IsNullOrWhiteSpace(bio) || ids.Length == 0))
            return BadRequest(new { error = "Add a description and at least one photo before publishing." });
        var owner = await db.Photographers.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (owner is null) return NotFound();
        var validCount = await db.Photos.CountAsync(x => ids.Contains(x.Id) && x.Status == "ready"
            && x.Event.PhotographerId == id && x.Event.Status != "deleted" && x.Event.Status != "deleting", ct);
        if (validCount != ids.Length) return BadRequest(new { error = "One or more selected photos are unavailable." });
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        owner.PortfolioName = name;
        owner.PortfolioBio = bio;
        owner.PortfolioContactEmail = email;
        owner.PortfolioLocation = location;
        owner.PortfolioPublished = request.Published;
        owner.UpdatedAt = DateTimeOffset.UtcNow;
        await db.PortfolioPhotos.Where(x => x.PhotographerId == id && x.Photo.Event.PhotographerId == id && x.Photo.Status == "ready" && x.Photo.Event.Status != "deleted" && x.Photo.Event.Status != "deleting").ExecuteDeleteAsync(ct);
        db.PortfolioPhotos.AddRange(ids.Select((photoId, index) => new PortfolioPhoto { PhotographerId = id, PhotoId = photoId, Position = index }));
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return NoContent();
    }

    [AllowAnonymous]
    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Public(Guid id, CancellationToken ct)
    {
        var owner = await db.Photographers.AsNoTracking().Where(x => x.Id == id && x.PortfolioPublished)
            .Select(x => new { x.PortfolioName, x.PortfolioBio, x.PortfolioContactEmail, x.PortfolioLocation })
            .SingleOrDefaultAsync(ct);
        if (owner is null) return NotFound();
        if (!storage.IsConfigured) return StatusCode(503, new { error = "Photo storage is unavailable." });
        // Only explicitly selected, still-ready photos are exposed to the public.
        var rows = await db.PortfolioPhotos.AsNoTracking().Where(x => x.PhotographerId == id
            && x.Photo.Event.PhotographerId == id && x.Photo.Status == "ready" && x.Photo.Event.Status != "deleted" && x.Photo.Event.Status != "deleting")
            .OrderBy(x => x.Position).Select(x => new { x.Photo.Id, x.Photo.OriginalFilename, x.Photo.ObjectKey,
                x.Photo.GalleryObjectKey, x.Photo.ThumbnailObjectKey }).ToListAsync(ct);
        return Ok(new { name = owner.PortfolioName, bio = owner.PortfolioBio, contactEmail = owner.PortfolioContactEmail,
            location = owner.PortfolioLocation, photos = rows.Select(x => Image(x.Id, null, x.ObjectKey, x.GalleryObjectKey, x.ThumbnailObjectKey)) });
    }

    private PortfolioImage Image(Guid id, string? name, string key, string? gallery, string? thumbnail) =>
        new(id, name, storage.CreateDownloadUrl(gallery ?? key), storage.CreateDownloadUrl(thumbnail ?? gallery ?? key));
}