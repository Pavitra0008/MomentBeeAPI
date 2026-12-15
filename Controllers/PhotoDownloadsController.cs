using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MomentBee.Api.Data;
using MomentBee.Api.Data.Entities;
using MomentBee.Api.Storage;

namespace MomentBee.Api.Controllers;

public sealed record DownloadJobResponse(Guid JobId, string Status, int PhotoCount, string? DownloadUrl, DateTimeOffset? ExpiresAt);

[ApiController]
[Authorize]
[Route("api/events/{eventId:guid}/downloads")]
public sealed class PhotographerDownloadsController(
    MomentBeeDbContext db,
    R2PhotoStorage storage,
    ILogger<PhotographerDownloadsController> logger) : ControllerBase
{
    [HttpPost]
    public async Task<ActionResult<DownloadJobResponse>> Create(Guid eventId, CancellationToken cancellationToken)
    {
        if (!TryGetPhotographerId(out var photographerId)) return Unauthorized();
        if (!storage.IsConfigured) return StatusCode(503, new { error = "Photo storage is not configured yet." });
        var eventExists = await db.Events.AnyAsync(x => x.Id == eventId && x.PhotographerId == photographerId && x.Status != "deleted", cancellationToken);
        if (!eventExists) return NotFound();
        var photos = await db.Photos.Where(x => x.EventId == eventId && x.Status == "ready")
            .Select(x => x.Id).ToListAsync(cancellationToken);
        if (photos.Count == 0) return Conflict(new { error = "There are no ready photos to download yet." });

        var now = DateTimeOffset.UtcNow;
        var job = new DownloadJob
        {
            EventId = eventId, RequestedByPhotographerId = photographerId,
            Scope = "all_event", Status = "queued", PhotoCount = photos.Count,
            CreatedAt = now, UpdatedAt = now,
            Photos = photos.Select(photoId => new DownloadJobPhoto { PhotoId = photoId, CreatedAt = now }).ToList()
        };
        db.DownloadJobs.Add(job);
        await db.SaveChangesAsync(cancellationToken);
        logger.LogInformation("Photographer {PhotographerId} queued an all-photos archive for event {EventId} with {PhotoCount} photos", photographerId, eventId, photos.Count);
        return AcceptedAtAction(nameof(Get), new { eventId, jobId = job.Id }, new DownloadJobResponse(job.Id, job.Status, job.PhotoCount, null, null));
    }

    [HttpGet("{jobId:guid}")]
    public async Task<ActionResult<DownloadJobResponse>> Get(Guid eventId, Guid jobId, CancellationToken cancellationToken)
    {
        if (!TryGetPhotographerId(out var photographerId)) return Unauthorized();
        var job = await db.DownloadJobs.AsNoTracking().SingleOrDefaultAsync(
            x => x.Id == jobId && x.EventId == eventId && x.RequestedByPhotographerId == photographerId,
            cancellationToken);
        if (job is null) return NotFound();
        return Ok(ToResponse(job));
    }

    private DownloadJobResponse ToResponse(DownloadJob job)
    {
        var url = job.Status == "ready" && job.ArchiveObjectKey is not null && job.ExpiresAt > DateTimeOffset.UtcNow
            ? storage.CreateDownloadUrl(job.ArchiveObjectKey, $"MomentBee-event-{job.EventId:N}.zip")
            : null;
        return new DownloadJobResponse(job.Id, job.Status, job.PhotoCount, url, job.ExpiresAt);
    }

    private bool TryGetPhotographerId(out Guid id)
    {
        var subject = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        return Guid.TryParse(subject, out id);
    }
}

[ApiController]
[AllowAnonymous]
[Route("api/gallery/{token}/downloads")]
public sealed class GuestPhotoDownloadsController(
    MomentBeeDbContext db,
    R2PhotoStorage storage,
    ILogger<GuestPhotoDownloadsController> logger) : ControllerBase
{
    private const int MaxGuestPhotos = 300;
    public sealed record CreateGuestDownloadRequest(IReadOnlyList<Guid> PhotoIds);

    [HttpPost]
    public async Task<ActionResult<DownloadJobResponse>> Create(string token, CreateGuestDownloadRequest request, CancellationToken cancellationToken)
    {
        var link = await ResolveLinkAsync(token, cancellationToken);
        if (link is null) return NotFound();
        if (!storage.IsConfigured) return StatusCode(503, new { error = "Photo storage is not configured yet." });
        var selectedIds = request.PhotoIds.Distinct().ToArray();
        if (selectedIds.Length is < 1 or > MaxGuestPhotos)
            return BadRequest(new { error = $"Select between 1 and {MaxGuestPhotos} photos to download." });

        var photos = await db.Photos.Where(x => x.EventId == link.EventId && x.Status == "ready" && selectedIds.Contains(x.Id))
            .Select(x => x.Id).ToListAsync(cancellationToken);
        if (photos.Count != selectedIds.Length) return BadRequest(new { error = "One or more selected photos are unavailable." });

        var now = DateTimeOffset.UtcNow;
        var job = new DownloadJob
        {
            EventId = link.EventId, RequesterAccessLinkId = link.Id,
            Scope = "selected", Status = "queued", PhotoCount = photos.Count,
            CreatedAt = now, UpdatedAt = now,
            Photos = photos.Select(photoId => new DownloadJobPhoto { PhotoId = photoId, CreatedAt = now }).ToList()
        };
        db.DownloadJobs.Add(job);
        await db.SaveChangesAsync(cancellationToken);
        logger.LogInformation("Guest download queued for event {EventId}, share {AccessLinkId}, {PhotoCount} photos", link.EventId, link.Id, photos.Count);
        return AcceptedAtAction(nameof(Get), new { token, jobId = job.Id }, new DownloadJobResponse(job.Id, job.Status, job.PhotoCount, null, null));
    }

    [HttpGet("{jobId:guid}")]
    public async Task<ActionResult<DownloadJobResponse>> Get(string token, Guid jobId, CancellationToken cancellationToken)
    {
        var link = await ResolveLinkAsync(token, cancellationToken);
        if (link is null) return NotFound();
        var job = await db.DownloadJobs.AsNoTracking().SingleOrDefaultAsync(
            x => x.Id == jobId && x.EventId == link.EventId && x.RequesterAccessLinkId == link.Id,
            cancellationToken);
        if (job is null) return NotFound();
        var url = job.Status == "ready" && job.ArchiveObjectKey is not null && job.ExpiresAt > DateTimeOffset.UtcNow
            ? storage.CreateDownloadUrl(job.ArchiveObjectKey, $"MomentBee-photos-{job.EventId:N}.zip")
            : null;
        return Ok(new DownloadJobResponse(job.Id, job.Status, job.PhotoCount, url, job.ExpiresAt));
    }

    private async Task<EventAccessLink?> ResolveLinkAsync(string token, CancellationToken cancellationToken)
    {
        if (token.Length is < 32 or > 128) return null;
        var tokenHash = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(token)));
        var now = DateTimeOffset.UtcNow;
        return await db.EventAccessLinks.AsNoTracking().SingleOrDefaultAsync(
            x => x.TokenHash == tokenHash && x.RevokedAt == null && (x.ExpiresAt == null || x.ExpiresAt > now)
                && x.Event.Status == "active" && x.Event.GuestGalleryEnabled,
            cancellationToken);
    }
}
