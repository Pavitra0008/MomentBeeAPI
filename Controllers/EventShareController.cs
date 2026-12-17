using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MomentBee.Api.Data;
using MomentBee.Api.Data.Entities;
using MomentBee.Api.Storage;

namespace MomentBee.Api.Controllers;

[ApiController]
[Route("api/events/{eventId:guid}/share-link")]
[Authorize]
public sealed class EventShareController(MomentBeeDbContext db, ILogger<EventShareController> logger) : ControllerBase
{
    public sealed record ShareLinkResponse(string Token, DateTimeOffset? ExpiresAt);
    public sealed record CreateShareLinkRequest(int? ExpiresInDays = 30);

    [HttpPost]
    public async Task<ActionResult<ShareLinkResponse>> Create(Guid eventId, CreateShareLinkRequest request, CancellationToken cancellationToken)
    {
        if (request.ExpiresInDays is < 1 or > 365)
        {
            logger.LogWarning("Rejected guest share-link request for event {EventId}; expiry days {ExpiresInDays} is invalid", eventId, request.ExpiresInDays);
            return BadRequest(new { error = "Link expiry must be between 1 and 365 days, or omitted for no expiry." });
        }
        var subject = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        if (!Guid.TryParse(subject, out var photographerId)) return Unauthorized();

        var eventEntity = await db.Events.SingleOrDefaultAsync(
            x => x.Id == eventId && x.PhotographerId == photographerId && x.Status != "deleted",
            cancellationToken);
        if (eventEntity is null)
        {
            logger.LogWarning("Guest share link was requested for missing or unauthorized event {EventId}", eventId);
            return NotFound();
        }
        if (eventEntity.Status is "archived" or "deleting")
        {
            logger.LogWarning("Guest share link was requested for unavailable event {EventId} with status {EventStatus}", eventId, eventEntity.Status);
            return Conflict(new { error = "Archived events cannot have an active guest link." });
        }

        var now = DateTimeOffset.UtcNow;
        var expiresAt = request.ExpiresInDays.HasValue ? now.AddDays(request.ExpiresInDays.Value) : (DateTimeOffset?)null;
        if (eventEntity.RetentionUntil.HasValue && (!expiresAt.HasValue || eventEntity.RetentionUntil < expiresAt))
            expiresAt = eventEntity.RetentionUntil;
        var activeLinks = await db.EventAccessLinks
            .Where(x => x.EventId == eventId && x.RevokedAt == null)
            .ToListAsync(cancellationToken);
        foreach (var link in activeLinks) link.RevokedAt = now;

        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
        var tokenHash = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(token)));
        var accessLink = new EventAccessLink
        {
            EventId = eventId,
            TokenHash = tokenHash,
            ExpiresAt = expiresAt,
            CreatedAt = now
        };

        eventEntity.GuestGalleryEnabled = true;
        eventEntity.Status = "active";
        eventEntity.UpdatedAt = now;
        db.EventAccessLinks.Add(accessLink);
        await db.SaveChangesAsync(cancellationToken);
        logger.LogInformation("Created guest share link for event {EventId}; expires at {ExpiresAt}", eventId, accessLink.ExpiresAt);

        return Ok(new ShareLinkResponse(token, accessLink.ExpiresAt));
    }
}

[ApiController]
[AllowAnonymous]
[Route("api/gallery")]
public sealed class PublicGalleryController(MomentBeeDbContext db, R2PhotoStorage storage, ILogger<PublicGalleryController> logger) : ControllerBase
{
    public sealed record PublicPhoto(Guid Id, string? Filename, DateTimeOffset UploadedAt, string? ImageUrl, string? ThumbnailUrl);
    public sealed record StudioBrand(string? Name, string? ContactEmail, string? Website, string? LogoUrl);
    public sealed record PublicGallery(Guid Id, string Name, string? Location, string? EventType, DateOnly? EventDate, string Timezone, IReadOnlyList<PublicPhoto> Photos, StudioBrand? Studio, string? CoverUrl);

    [HttpGet("{token}")]
    public async Task<ActionResult<PublicGallery>> Get(string token, CancellationToken cancellationToken)
        => await ResolveGallery(null, token, cancellationToken);

    [HttpGet("{eventId:guid}/{token}")]
    public async Task<ActionResult<PublicGallery>> GetForEvent(Guid eventId, string token, CancellationToken cancellationToken)
        => await ResolveGallery(eventId, token, cancellationToken);

    private async Task<ActionResult<PublicGallery>> ResolveGallery(Guid? expectedEventId, string token, CancellationToken cancellationToken)
    {
        if (token.Length is < 32 or > 128)
        {
            logger.LogWarning("Rejected guest gallery request with invalid token length");
            return NotFound();
        }
        var tokenHash = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(token)));
        var now = DateTimeOffset.UtcNow;
        var accessLink = await db.EventAccessLinks.AsNoTracking()
            .Where(x => x.TokenHash == tokenHash && x.RevokedAt == null && (x.ExpiresAt == null || x.ExpiresAt > now))
            .Select(x => new { x.EventId })
            .SingleOrDefaultAsync(cancellationToken);
        if (accessLink is null)
        {
            logger.LogWarning("Guest gallery request used an invalid, expired, or revoked token");
            return NotFound();
        }
        if (expectedEventId.HasValue && accessLink.EventId != expectedEventId.Value)
        {
            logger.LogWarning("Guest share URL event {RequestedEventId} did not match token event {ResolvedEventId}", expectedEventId, accessLink.EventId);
            return NotFound();
        }

        var galleryData = await db.Events.AsNoTracking()
            .Where(x => x.Id == accessLink.EventId && x.Status == "active" && x.GuestGalleryEnabled)
            .Select(x => new
            {
                x.Id,
                x.Name,
                x.Location,
                x.EventType,
                x.EventDate,
                x.Timezone,
                x.CoverPhotoId,
                StudioId = x.PhotographerId,
                StudioName = x.Photographer.StudioName,
                StudioEmail = x.Photographer.StudioContactEmail,
                StudioWebsite = x.Photographer.StudioWebsite,
                HasStudioLogo = x.Photographer.StudioLogo != null,
                x.Photographer.WatermarkEnabled,
                StudioUpdatedAt = x.Photographer.UpdatedAt,
                Photos = x.Photos.Where(photo => photo.Status == "ready")
                    .OrderByDescending(photo => photo.CreatedAt)
                    .Select(photo => new { photo.Id, photo.OriginalFilename, photo.CreatedAt, photo.ObjectKey, photo.GalleryObjectKey, photo.ThumbnailObjectKey })
                    .ToArray()
            })
            .SingleOrDefaultAsync(cancellationToken);
        if (galleryData is null)
        {
            logger.LogWarning("Guest gallery link resolved to unavailable event {EventId}", accessLink.EventId);
            return NotFound();
        }
        var gallery = new PublicGallery(galleryData.Id, galleryData.Name, galleryData.Location, galleryData.EventType,
            galleryData.EventDate, galleryData.Timezone,
            galleryData.Photos.Select(photo => new PublicPhoto(photo.Id, photo.OriginalFilename, photo.CreatedAt,
                galleryData.WatermarkEnabled ? GuestWatermarkController.BuildUrl(token, photo.Id, "display") :
                    storage.IsConfigured ? storage.CreateDownloadUrl(photo.GalleryObjectKey ?? photo.ObjectKey) : null,
                galleryData.WatermarkEnabled ? GuestWatermarkController.BuildUrl(token, photo.Id, "thumbnail") :
                    storage.IsConfigured ? storage.CreateDownloadUrl(photo.ThumbnailObjectKey ?? photo.GalleryObjectKey ?? photo.ObjectKey) : null)).ToArray(),
            new StudioBrand(galleryData.StudioName, galleryData.StudioEmail, galleryData.StudioWebsite,
                galleryData.HasStudioLogo ? $"/api/branding/{galleryData.StudioId}/logo?v={galleryData.StudioUpdatedAt.ToUnixTimeMilliseconds()}" : null),
            storage.IsConfigured && galleryData.Photos.FirstOrDefault(p => p.Id == galleryData.CoverPhotoId) is { } cover
                ? galleryData.WatermarkEnabled ? GuestWatermarkController.BuildUrl(token, cover.Id, "display")
                    : storage.CreateDownloadUrl(cover.GalleryObjectKey ?? cover.ObjectKey) : null);
        logger.LogInformation("Served guest gallery metadata for event {EventId} with {PhotoCount} ready photos", gallery.Id, gallery.Photos.Count);
        return Ok(gallery);
    }
}
