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
    public Task<ActionResult<ShareLinkResponse>> Create(Guid eventId, CreateShareLinkRequest request, CancellationToken cancellationToken)
        => CreateLink(eventId, null, request, cancellationToken);

    [HttpPost("/api/events/{eventId:guid}/folders/{folderId:guid}/share-link")]
    public Task<ActionResult<ShareLinkResponse>> CreateFolder(Guid eventId, Guid folderId, CreateShareLinkRequest request, CancellationToken cancellationToken)
        => CreateLink(eventId, folderId, request, cancellationToken);

    private async Task<ActionResult<ShareLinkResponse>> CreateLink(Guid eventId, Guid? folderId, CreateShareLinkRequest request, CancellationToken cancellationToken)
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
        if (folderId.HasValue && !await db.EventFolders.AnyAsync(f => f.Id == folderId && f.EventId == eventId, cancellationToken))
            return NotFound();

        var now = DateTimeOffset.UtcNow;
        var expiresAt = request.ExpiresInDays.HasValue ? now.AddDays(request.ExpiresInDays.Value) : (DateTimeOffset?)null;
        if (eventEntity.RetentionUntil.HasValue && (!expiresAt.HasValue || eventEntity.RetentionUntil < expiresAt))
            expiresAt = eventEntity.RetentionUntil;
        var activeLinks = await db.EventAccessLinks
            .Where(x => x.EventId == eventId && x.FolderId == folderId && x.RevokedAt == null)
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
            FolderId = folderId,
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
    public sealed record PublicPhoto(Guid Id, string? Filename, DateTimeOffset UploadedAt, string? ImageUrl, string? ThumbnailUrl, Guid? FolderId);
    public sealed record PublicFolder(Guid Id, string Name, int PhotoCount);
    public sealed record StudioBrand(string? Name, string? ContactEmail, string? Website, string? LogoUrl);
    public sealed record PublicGallery(Guid Id, string Name, string? Location, string? EventType, DateOnly? EventDate,
        string Timezone, IReadOnlyList<PublicPhoto> Photos, StudioBrand? Studio, string? CoverUrl,
        int PhotoCount, string? NextCursor, bool HasMore, IReadOnlyList<PublicFolder> Folders, Guid? SharedFolderId = null);

    [HttpGet("{token}")]
    public Task<ActionResult<PublicGallery>> Get(string token, [FromQuery] int? pageSize, [FromQuery] string? cursor, [FromQuery] Guid? folderId, CancellationToken ct)
        => ResolveGallery(null, token, pageSize, cursor, folderId, ct);

    [HttpGet("{eventId:guid}/{token}")]
    public Task<ActionResult<PublicGallery>> GetForEvent(Guid eventId, string token, [FromQuery] int? pageSize, [FromQuery] string? cursor, [FromQuery] Guid? folderId, CancellationToken ct)
        => ResolveGallery(eventId, token, pageSize, cursor, folderId, ct);

    private async Task<ActionResult<PublicGallery>> ResolveGallery(Guid? expectedEventId, string token, int? pageSize, string? cursor, Guid? folderId, CancellationToken ct)
    {
        if (token.Length is < 32 or > 128) return NotFound();
        if (pageSize is < 1 or > 100) return BadRequest(new { error = "pageSize must be between 1 and 100." });
        // Requests without pagination retain the original response for older deployed clients.
        int? limit = pageSize ?? (cursor is null ? null : 50);
        DateTimeOffset before = default;
        Guid beforeId = default;
        if (cursor is not null && !TryDecodeCursor(cursor, out before, out beforeId))
            return BadRequest(new { error = "The photo cursor is invalid." });

        var hash = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(token)));
        var now = DateTimeOffset.UtcNow;
        var link = await db.EventAccessLinks.AsNoTracking()
            .Where(x => x.TokenHash == hash && x.RevokedAt == null && (x.ExpiresAt == null || x.ExpiresAt > now))
            .Select(x => new { x.EventId, x.FolderId }).SingleOrDefaultAsync(ct);
        if (link is null || (expectedEventId.HasValue && expectedEventId != link.EventId)) return NotFound();

        var gallery = await db.Events.AsNoTracking()
            .Where(x => x.Id == link.EventId && x.Status == "active" && x.GuestGalleryEnabled)
            .Select(x => new { x.Id, x.Name, x.Location, x.EventType, x.EventDate, x.Timezone, x.CoverPhotoId,
                StudioId = x.PhotographerId, StudioName = x.Photographer.StudioName,
                StudioEmail = x.Photographer.StudioContactEmail, StudioWebsite = x.Photographer.StudioWebsite,
                HasStudioLogo = x.Photographer.StudioLogo != null, x.Photographer.WatermarkEnabled,
                StudioUpdatedAt = x.Photographer.UpdatedAt })
            .SingleOrDefaultAsync(ct);
        if (gallery is null) return NotFound();

        var allPhotos = db.Photos.AsNoTracking().Where(p => p.EventId == gallery.Id && p.Status == "ready");
        if (link.FolderId.HasValue)
        {
            if (!await db.EventFolders.AnyAsync(f => f.Id == link.FolderId && f.EventId == gallery.Id, ct)) return NotFound();
            allPhotos = allPhotos.Where(p => p.FolderId == link.FolderId);
            if (folderId.HasValue && folderId != link.FolderId) return NotFound();
        }
        var count = await allPhotos.CountAsync(ct);
        var query = allPhotos;
        if (folderId.HasValue)
        {
            if (!await db.EventFolders.AnyAsync(f => f.Id == folderId && f.EventId == gallery.Id, ct)) return NotFound();
            query = query.Where(p => p.FolderId == folderId);
        }
        var folders = await db.EventFolders.AsNoTracking().Where(f => f.EventId == gallery.Id && (!link.FolderId.HasValue || f.Id == link.FolderId))
            .OrderBy(f => f.CreatedAt).ThenBy(f => f.Id)
            .Select(f => new PublicFolder(f.Id, f.Name, db.Photos.Count(p => p.EventId == gallery.Id && p.FolderId == f.Id && p.Status == "ready")))
            .ToListAsync(ct);
        if (cursor is not null)
            query = query.Where(p => p.CreatedAt < before || (p.CreatedAt == before && p.Id.CompareTo(beforeId) < 0));
        query = query.OrderByDescending(p => p.CreatedAt).ThenByDescending(p => p.Id);
        if (limit.HasValue) query = query.Take(limit.Value + 1);
        var rows = await query.Select(p => new { p.Id, p.OriginalFilename, p.CreatedAt, p.ObjectKey, p.GalleryObjectKey, p.ThumbnailObjectKey, p.FolderId }).ToListAsync(ct);
        var hasMore = limit.HasValue && rows.Count > limit.Value;
        if (hasMore) rows.RemoveAt(rows.Count - 1);

        string? ImageUrl(Guid id, string key, string variant) =>
            !storage.IsConfigured ? null : gallery.WatermarkEnabled ? GuestWatermarkController.BuildUrl(token, id, variant) : storage.CreateDownloadUrl(key);

        var photos = rows.Select(p => new PublicPhoto(p.Id, p.OriginalFilename, p.CreatedAt,
            ImageUrl(p.Id, p.GalleryObjectKey ?? p.ObjectKey, "display"),
            ImageUrl(p.Id, p.ThumbnailObjectKey ?? p.GalleryObjectKey ?? p.ObjectKey, "thumbnail"), p.FolderId)).ToArray();
        string? coverUrl = null;
        if (gallery.CoverPhotoId.HasValue)
        {
            var cover = await allPhotos.Where(p => p.Id == gallery.CoverPhotoId.Value)
                .Select(p => new { p.Id, p.GalleryObjectKey, p.ObjectKey }).SingleOrDefaultAsync(ct);
            if (cover is not null) coverUrl = ImageUrl(cover.Id, cover.GalleryObjectKey ?? cover.ObjectKey, "display");
        }
        var next = hasMore && rows.Count > 0 ? EncodeCursor(rows[^1].CreatedAt, rows[^1].Id) : null;
        logger.LogInformation("Served guest gallery {EventId} with {PageCount} of {PhotoCount} photos", gallery.Id, photos.Length, count);
        return Ok(new PublicGallery(gallery.Id, gallery.Name, gallery.Location, gallery.EventType, gallery.EventDate,
            gallery.Timezone, photos, new StudioBrand(gallery.StudioName, gallery.StudioEmail, gallery.StudioWebsite,
                gallery.HasStudioLogo ? $"/api/branding/{gallery.StudioId}/logo?v={gallery.StudioUpdatedAt.ToUnixTimeMilliseconds()}" : null),
            coverUrl, count, next, hasMore, folders, link.FolderId));
    }

    private static string EncodeCursor(DateTimeOffset createdAt, Guid id) =>
        Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes($"{createdAt.UtcTicks}:{id:N}"))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static bool TryDecodeCursor(string cursor, out DateTimeOffset createdAt, out Guid id)
    {
        createdAt = default;
        id = default;
        try
        {
            var value = cursor.Replace('-', '+').Replace('_', '/');
            value += new string('=', (4 - value.Length % 4) % 4);
            var parts = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(value)).Split(':');
            return parts.Length == 2 && long.TryParse(parts[0], out var ticks)
                && (createdAt = new DateTimeOffset(ticks, TimeSpan.Zero)) != default
                && Guid.TryParseExact(parts[1], "N", out id);
        }
        catch (FormatException) { return false; }
        catch (ArgumentOutOfRangeException) { return false; }
    }
}
