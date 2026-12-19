using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MomentBee.Api.Data;
using MomentBee.Api.Data.Entities;
using MomentBee.Api.Storage;

namespace MomentBee.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/events/{eventId:guid}/photos")]
public sealed class PhotosController(MomentBeeDbContext db, R2PhotoStorage storage, ILogger<PhotosController> logger) : ControllerBase
{
    private const long MaxPhotoBytes = 25 * 1024 * 1024;
    private const int DefaultPageSize = 30;
    private const int MaxPageSize = 100;
    private static readonly HashSet<string> AllowedTypes = ["image/jpeg", "image/png", "image/webp"];

    public sealed record UploadRequest(string Filename, string ContentType, long SizeBytes);
    public sealed record UploadResponse(Guid PhotoId, string UploadUrl, string ContentType, DateTimeOffset UploadUrlExpiresAt);
    public sealed record PhotoProcessingStatus(string Status, long? GallerySizeBytes);
    public sealed record PhotoResponse(Guid Id, string? Filename, string ContentType, long SizeBytes, long? GallerySizeBytes, DateTimeOffset UploadedAt, string ImageUrl, string ThumbnailUrl, Guid? FolderId);
    public sealed record PhotoPage(IReadOnlyList<PhotoResponse> Items, string? NextCursor, bool HasMore);

    [HttpGet]
    public async Task<ActionResult<PhotoPage>> GetPhotos(
        Guid eventId,
        [FromQuery] int pageSize = DefaultPageSize,
        [FromQuery] string? cursor = null,
        [FromQuery] Guid? folderId = null,
        [FromQuery] bool unfiled = false,
        CancellationToken cancellationToken = default)
    {
        if (!TryGetPhotographerId(out var photographerId)) return Unauthorized();
        if (pageSize is < 1 or > MaxPageSize) return BadRequest(new { error = $"pageSize must be between 1 and {MaxPageSize}." });
        if (unfiled && folderId.HasValue) return BadRequest(new { error = "Choose a folder or unfiled photos." });
        if (!storage.IsConfigured) return StatusCode(503, new { error = "Photo storage is not configured yet." });
        var ownsEvent = await db.Events.AnyAsync(x => x.Id == eventId && x.PhotographerId == photographerId && x.Status != "deleted", cancellationToken);
        if (!ownsEvent) return NotFound();

        DateTimeOffset? beforeCreatedAt = null;
        Guid beforeId = Guid.Empty;
        if (cursor is not null)
        {
            if (!TryDecodeCursor(cursor, out var createdAt, out beforeId)) return BadRequest(new { error = "The photo cursor is invalid." });
            beforeCreatedAt = createdAt;
        }

        var query = db.Photos.AsNoTracking().Where(x => x.EventId == eventId && x.Status == "ready");
        if (folderId.HasValue) query = query.Where(x => x.FolderId == folderId);
        else if (unfiled) query = query.Where(x => x.FolderId == null);
        if (beforeCreatedAt.HasValue)
        {
            var createdAt = beforeCreatedAt.Value;
            var id = beforeId;
            query = query.Where(x => x.CreatedAt < createdAt || (x.CreatedAt == createdAt && x.Id.CompareTo(id) < 0));
        }
        var rows = await query.OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id)
            .Take(pageSize + 1)
            .Select(x => new { x.Id, x.OriginalFilename, x.ContentType, x.SizeBytes, x.GallerySizeBytes, x.CreatedAt, x.ObjectKey, x.GalleryObjectKey, x.ThumbnailObjectKey, x.FolderId })
            .ToListAsync(cancellationToken);
        var hasMore = rows.Count > pageSize;
        if (hasMore) rows.RemoveAt(rows.Count - 1);
        var items = rows.Select(x => new PhotoResponse(x.Id, x.OriginalFilename, x.GalleryObjectKey is null ? x.ContentType : "image/webp", x.SizeBytes, x.GallerySizeBytes,
            x.CreatedAt, storage.CreateDownloadUrl(x.GalleryObjectKey ?? x.ObjectKey),
            storage.CreateDownloadUrl(x.ThumbnailObjectKey ?? x.GalleryObjectKey ?? x.ObjectKey), x.FolderId)).ToArray();
        var nextCursor = hasMore && rows.Count > 0 ? EncodeCursor(rows[^1].CreatedAt, rows[^1].Id) : null;
        return Ok(new PhotoPage(items, nextCursor, hasMore));
    }

    [HttpDelete("{photoId:guid}")]
    public async Task<IActionResult> Delete(Guid eventId, Guid photoId, CancellationToken cancellationToken)
    {
        if (!TryGetPhotographerId(out var photographerId)) return Unauthorized();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await LockUploadQuota(photographerId, cancellationToken);
        var photo = await db.Photos.SingleOrDefaultAsync(p => p.Id == photoId && p.EventId == eventId
            && p.Event.PhotographerId == photographerId && p.Event.Status != "deleted", cancellationToken);
        if (photo is null) return NotFound();
        if (photo.Status is "deleting" or "deleted") return NoContent();
        if (photo.Status != "ready") return Conflict(new { error = "Only completed photos can be deleted." });
        var now = DateTimeOffset.UtcNow;
        photo.Status = "deleting";
        photo.UpdatedAt = now;
        await db.Events.Where(e => e.Id == eventId && e.CoverPhotoId == photoId)
            .ExecuteUpdateAsync(update => update.SetProperty(e => e.CoverPhotoId, (Guid?)null)
                .SetProperty(e => e.UpdatedAt, now), cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return NoContent();
    }

    [HttpPost("upload-url")]
    public async Task<ActionResult<UploadResponse>> CreateUploadUrl(Guid eventId, UploadRequest request, CancellationToken cancellationToken)
    {
        if (!TryGetPhotographerId(out var photographerId)) return Unauthorized();
        if (!storage.IsConfigured)
        {
            logger.LogWarning("R2 photo storage is not configured in this API process. Missing settings: {MissingSettings}", string.Join(", ", storage.MissingSettings));
            return StatusCode(503, new { error = "Photo storage is not configured yet." });
        }
        var contentType = request.ContentType?.Trim().ToLowerInvariant();
        var filename = request.Filename?.Trim();
        if (request.SizeBytes is < 1 or > MaxPhotoBytes || contentType is null || !AllowedTypes.Contains(contentType)
            || string.IsNullOrWhiteSpace(filename) || filename.Length > 512)
            return BadRequest(new { error = "Upload must be a JPEG, PNG, or WebP image no larger than 25 MB." });

        // Serialize reservations and event deletion for this photographer.
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await LockUploadQuota(photographerId, cancellationToken);
        var eventExists = await db.Events.AsNoTracking().AnyAsync(
            x => x.Id == eventId && x.PhotographerId == photographerId && x.Status != "deleted" && x.Status != "archived", cancellationToken);
        if (!eventExists) return NotFound();
        var now = DateTimeOffset.UtcNow;
        var entitlement = await PhotoPlanUsage.ActivePlan(db, photographerId, now, cancellationToken);
        var limit = entitlement is null ? null : PhotoPlanLimits.AnnualPhotoLimit(entitlement.PlanCode);
        if (entitlement is null || limit is null)
            return StatusCode(StatusCodes.Status403Forbidden, new { error = "An active photo plan is required to upload photos." });

        var used = await PhotoPlanUsage.UsedPhotos(db, photographerId, entitlement.StartsAt, now, cancellationToken);
        if (used >= limit.Value)
            return StatusCode(StatusCodes.Status409Conflict, new
            {
                error = "Your current plan's photo limit has been reached.",
                planCode = entitlement.PlanCode, limit = limit.Value, used
            });

        var extension = Path.GetExtension(filename);
        if (extension.Length > 12 || extension.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '.')) extension = ".jpg";
        var safeFilename = Path.GetFileName(filename);
        var photoId = Guid.NewGuid();
        var photo = new Photo
        {
            Id = photoId,
            EventId = eventId, UploadedByPhotographerId = photographerId,
            ObjectKey = $"events/{eventId:N}/photos/{photoId:N}/display.webp",
            UploadObjectKey = $"events/{eventId:N}/uploads/{photoId:N}{extension.ToLowerInvariant()}",
            OriginalFilename = safeFilename[..Math.Min(safeFilename.Length, 512)],
            ContentType = contentType, SizeBytes = request.SizeBytes,
            Status = "uploading", CreatedAt = now, UpdatedAt = now
        };
        db.Photos.Add(photo);
        await db.SaveChangesAsync(cancellationToken);
        try
        {
            var url = storage.CreateUploadUrl(photo.UploadObjectKey, photo.ContentType);
            await transaction.CommitAsync(cancellationToken);
            logger.LogInformation("Issued R2 upload URL for photo {PhotoId} in event {EventId}", photo.Id, eventId);
            return Ok(new UploadResponse(photo.Id, url, photo.ContentType, DateTimeOffset.UtcNow.AddMinutes(10)));
        }
        catch (Exception exception) when (exception is InvalidOperationException or Amazon.S3.AmazonS3Exception)
        {
            logger.LogError(exception, "R2 is unavailable while creating upload URL for event {EventId}", eventId);
            photo.Status = "failed";
            photo.UpdatedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(cancellationToken);
            return StatusCode(503, new { error = "Photo storage is temporarily unavailable." });
        }
    }

    [HttpPost("{photoId:guid}/complete")]
    public async Task<IActionResult> Complete(Guid eventId, Guid photoId, CancellationToken cancellationToken)
    {
        if (!TryGetPhotographerId(out var photographerId)) return Unauthorized();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await LockUploadQuota(photographerId, cancellationToken);
        var photo = await db.Photos.SingleOrDefaultAsync(x => x.Id == photoId && x.EventId == eventId && x.UploadedByPhotographerId == photographerId, cancellationToken);
        if (photo is null) return NotFound();
        if (photo.Status is "uploaded" or "processing" or "ready") return NoContent();
        if (photo.Status != "uploading") return Conflict(new { error = "This photo cannot be completed." });
        if (photo.CreatedAt < DateTimeOffset.UtcNow - PhotoPlanUsage.ReservationLifetime)
            return Conflict(new { error = "The upload reservation expired. Please upload the photo again." });
        try
        {
            var uploadObjectKey = photo.UploadObjectKey ?? photo.ObjectKey;
            var metadata = await storage.GetMetadataAsync(uploadObjectKey, cancellationToken);
            if (metadata is null) return Conflict(new { error = "The uploaded image was not found in storage." });
            if (metadata.SizeBytes is < 1 or > MaxPhotoBytes || metadata.SizeBytes != photo.SizeBytes
                || metadata.ContentType is null || !string.Equals(metadata.ContentType, photo.ContentType, StringComparison.OrdinalIgnoreCase))
            {
                photo.Status = "failed";
                photo.UpdatedAt = DateTimeOffset.UtcNow;
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                try
                {
                    await storage.DeleteObjectAsync(uploadObjectKey, cancellationToken);
                }
                catch (Exception cleanupException)
                {
                    logger.LogWarning(cleanupException, "Could not remove rejected R2 object for photo {PhotoId}", photoId);
                }
                logger.LogWarning("Rejected uploaded object for photo {PhotoId}: actual size {ActualSizeBytes}, expected {ExpectedSizeBytes}, actual type {ActualContentType}, expected {ExpectedContentType}",
                    photoId, metadata.SizeBytes, photo.SizeBytes, metadata.ContentType, photo.ContentType);
                return BadRequest(new { error = "Uploaded image details did not match the upload request." });
            }
            photo.Status = "uploaded";
            photo.UpdatedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            logger.LogInformation("Photo {PhotoId} upload completed for event {EventId}; {SizeBytes} bytes", photo.Id, eventId, photo.SizeBytes);
            return NoContent();
        }
        catch (Exception exception) when (exception is InvalidOperationException or Amazon.S3.AmazonS3Exception)
        {
            logger.LogError(exception, "R2 is unavailable while completing photo {PhotoId}", photoId);
            return StatusCode(503, new { error = "Photo storage is temporarily unavailable." });
        }
    }

    [HttpGet("{photoId:guid}/status")]
    public async Task<ActionResult<PhotoProcessingStatus>> GetProcessingStatus(Guid eventId, Guid photoId, CancellationToken cancellationToken)
    {
        if (!TryGetPhotographerId(out var photographerId)) return Unauthorized();
        var photo = await db.Photos.AsNoTracking()
            .Where(x => x.Id == photoId && x.EventId == eventId && x.UploadedByPhotographerId == photographerId)
            .Select(x => new PhotoProcessingStatus(x.Status, x.GallerySizeBytes))
            .SingleOrDefaultAsync(cancellationToken);
        return photo is null ? NotFound() : Ok(photo);
    }

    private bool TryGetPhotographerId(out Guid id)
    {
        var subject = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        return Guid.TryParse(subject, out id);
    }

    private Task<int> LockUploadQuota(Guid photographerId, CancellationToken cancellationToken) =>
        db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({photographerId.ToString()}, 0))", cancellationToken);

    private static string EncodeCursor(DateTimeOffset createdAt, Guid id) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes($"{createdAt.UtcTicks}:{id:N}"))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static bool TryDecodeCursor(string cursor, out DateTimeOffset createdAt, out Guid id)
    {
        createdAt = default;
        id = default;
        try
        {
            var base64 = cursor.Replace('-', '+').Replace('_', '/');
            base64 += new string('=', (4 - base64.Length % 4) % 4);
            var parts = Encoding.UTF8.GetString(Convert.FromBase64String(base64)).Split(':');
            return parts.Length == 2 && long.TryParse(parts[0], out var ticks)
                && (createdAt = new DateTimeOffset(ticks, TimeSpan.Zero)) != default
                && Guid.TryParseExact(parts[1], "N", out id);
        }
        catch (FormatException) { return false; }
        catch (ArgumentOutOfRangeException) { return false; }
    }
}
