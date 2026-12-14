using System.Security.Claims;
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
    private static readonly HashSet<string> AllowedTypes = ["image/jpeg", "image/png", "image/webp", "image/heic", "image/heif"];

    public sealed record UploadRequest(string Filename, string ContentType, long SizeBytes);
    public sealed record UploadResponse(Guid PhotoId, string UploadUrl, DateTimeOffset UploadUrlExpiresAt);

    [HttpPost("upload-url")]
    public async Task<ActionResult<UploadResponse>> CreateUploadUrl(Guid eventId, UploadRequest request, CancellationToken cancellationToken)
    {
        if (!TryGetPhotographerId(out var photographerId)) return Unauthorized();
        if (!storage.IsConfigured) return StatusCode(503, new { error = "Photo storage is not configured yet." });
        if (request.SizeBytes is < 1 or > MaxPhotoBytes || !AllowedTypes.Contains(request.ContentType.ToLowerInvariant()))
            return BadRequest(new { error = "Upload must be a supported image no larger than 25 MB." });

        var eventEntity = await db.Events.AsNoTracking().SingleOrDefaultAsync(
            x => x.Id == eventId && x.PhotographerId == photographerId && x.Status != "deleted" && x.Status != "archived", cancellationToken);
        if (eventEntity is null) return NotFound();

        var extension = Path.GetExtension(request.Filename);
        if (extension.Length > 12 || extension.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '.')) extension = ".jpg";
        var photo = new Photo
        {
            EventId = eventId, UploadedByPhotographerId = photographerId,
            ObjectKey = $"events/{eventId:N}/photos/{Guid.NewGuid():N}{extension.ToLowerInvariant()}",
            OriginalFilename = Path.GetFileName(request.Filename)[..Math.Min(Path.GetFileName(request.Filename).Length, 512)],
            ContentType = request.ContentType.ToLowerInvariant(), SizeBytes = request.SizeBytes,
            Status = "processing", CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow
        };
        db.Photos.Add(photo);
        await db.SaveChangesAsync(cancellationToken);
        try
        {
            var url = storage.CreateUploadUrl(photo.ObjectKey, photo.ContentType);
            logger.LogInformation("Issued R2 upload URL for photo {PhotoId} in event {EventId}", photo.Id, eventId);
            return Ok(new UploadResponse(photo.Id, url, DateTimeOffset.UtcNow.AddMinutes(10)));
        }
        catch (InvalidOperationException exception)
        {
            logger.LogError(exception, "R2 is unavailable while creating upload URL for event {EventId}", eventId);
            return StatusCode(503, new { error = "Photo storage is temporarily unavailable." });
        }
    }

    [HttpPost("{photoId:guid}/complete")]
    public async Task<IActionResult> Complete(Guid eventId, Guid photoId, CancellationToken cancellationToken)
    {
        if (!TryGetPhotographerId(out var photographerId)) return Unauthorized();
        var photo = await db.Photos.SingleOrDefaultAsync(x => x.Id == photoId && x.EventId == eventId && x.UploadedByPhotographerId == photographerId, cancellationToken);
        if (photo is null) return NotFound();
        if (photo.Status == "ready") return NoContent();
        if (photo.Status != "processing") return Conflict(new { error = "This photo cannot be completed." });
        try
        {
            var metadata = await storage.GetMetadataAsync(photo.ObjectKey, cancellationToken);
            if (metadata is null) return Conflict(new { error = "The uploaded image was not found in storage." });
            if (metadata.SizeBytes != photo.SizeBytes || metadata.ContentType is not null && !string.Equals(metadata.ContentType, photo.ContentType, StringComparison.OrdinalIgnoreCase))
            {
                photo.Status = "failed";
                photo.UpdatedAt = DateTimeOffset.UtcNow;
                await db.SaveChangesAsync(cancellationToken);
                return BadRequest(new { error = "Uploaded image details did not match the upload request." });
            }
            photo.Status = "ready";
            photo.UpdatedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(cancellationToken);
            logger.LogInformation("Photo {PhotoId} upload completed for event {EventId}; {SizeBytes} bytes", photo.Id, eventId, photo.SizeBytes);
            return NoContent();
        }
        catch (InvalidOperationException exception)
        {
            logger.LogError(exception, "R2 is unavailable while completing photo {PhotoId}", photoId);
            return StatusCode(503, new { error = "Photo storage is temporarily unavailable." });
        }
    }

    private bool TryGetPhotographerId(out Guid id)
    {
        var subject = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        return Guid.TryParse(subject, out id);
    }
}
