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
public sealed record CreateSelectedDownloadRequest(IReadOnlyList<Guid> PhotoIds);

[ApiController]
[Authorize]
[Route("api/events/{eventId:guid}/downloads")]
public sealed class PhotographerDownloadsController(
    MomentBeeDbContext db,
    R2PhotoStorage storage,
    DownloadFileTickets fileTickets,
    ILogger<PhotographerDownloadsController> logger) : ControllerBase
{
    private const int MaxSelectedPhotos = 300;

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

    [HttpPost("selected")]
    public async Task<ActionResult<DownloadJobResponse>> CreateSelected(Guid eventId, CreateSelectedDownloadRequest request, CancellationToken cancellationToken)
    {
        if (!TryGetPhotographerId(out var photographerId)) return Unauthorized();
        if (!storage.IsConfigured) return StatusCode(503, new { error = "Photo storage is not configured yet." });
        var eventExists = await db.Events.AnyAsync(x => x.Id == eventId && x.PhotographerId == photographerId && x.Status != "deleted", cancellationToken);
        if (!eventExists) return NotFound();
        var selectedIds = request.PhotoIds.Distinct().ToArray();
        if (selectedIds.Length is < 1 or > MaxSelectedPhotos)
            return BadRequest(new { error = $"Select between 1 and {MaxSelectedPhotos} photos to download." });

        var photoIds = await db.Photos.Where(x => x.EventId == eventId && x.Status == "ready" && selectedIds.Contains(x.Id))
            .Select(x => x.Id).ToListAsync(cancellationToken);
        if (photoIds.Count != selectedIds.Length) return BadRequest(new { error = "One or more selected photos are unavailable." });

        var now = DateTimeOffset.UtcNow;
        var job = new DownloadJob
        {
            EventId = eventId, RequestedByPhotographerId = photographerId,
            Scope = "selected", Status = "queued", PhotoCount = photoIds.Count,
            CreatedAt = now, UpdatedAt = now,
            Photos = photoIds.Select(photoId => new DownloadJobPhoto { PhotoId = photoId, CreatedAt = now }).ToList()
        };
        db.DownloadJobs.Add(job);
        await db.SaveChangesAsync(cancellationToken);
        logger.LogInformation("Photographer {PhotographerId} queued a selected-photo archive for event {EventId} with {PhotoCount} photos", photographerId, eventId, photoIds.Count);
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

    [HttpGet("{jobId:guid}/file")]
    [AllowAnonymous]
    public async Task<IActionResult> DownloadFile(Guid eventId, Guid jobId, [FromQuery] string? ticket, CancellationToken cancellationToken)
    {
        var job = await db.DownloadJobs.AsNoTracking().SingleOrDefaultAsync(
            x => x.Id == jobId && x.EventId == eventId && x.RequestedByPhotographerId != null,
            cancellationToken);
        if (job is null) return NotFound();
        if (!fileTickets.IsValid(ticket, jobId, eventId, job.ExpiresAt ?? DateTimeOffset.MinValue)) return NotFound();
        if (job.Status != "ready" || job.ExpiresAt <= DateTimeOffset.UtcNow) return StatusCode(StatusCodes.Status410Gone);
        var path = DownloadArchiveFileStore.PathFor(jobId);
        if (!System.IO.File.Exists(path)) return StatusCode(StatusCodes.Status410Gone);
        return PhysicalFile(path, "application/zip", $"MomentBee-event-{eventId:N}.zip", enableRangeProcessing: true);
    }

    private DownloadJobResponse ToResponse(DownloadJob job)
    {
        var hasLocalArchive = job.Status == "ready" && job.ExpiresAt > DateTimeOffset.UtcNow && DownloadArchiveFileStore.Exists(job.Id);
        var url = hasLocalArchive ? Url.Action(nameof(DownloadFile), new
        {
            eventId = job.EventId,
            jobId = job.Id,
            ticket = fileTickets.Create(job.Id, job.EventId, job.ExpiresAt!.Value)
        }) : null;
        return new DownloadJobResponse(job.Id, hasLocalArchive ? "ready" : job.Status == "ready" ? "expired" : job.Status, job.PhotoCount, url, job.ExpiresAt);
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
        var hasLocalArchive = job.Status == "ready" && job.ExpiresAt > DateTimeOffset.UtcNow && DownloadArchiveFileStore.Exists(job.Id);
        var url = hasLocalArchive ? Url.Action(nameof(DownloadFile), new { token, jobId = job.Id }) : null;
        var status = hasLocalArchive ? "ready" : job.Status == "ready" ? "expired" : job.Status;
        return Ok(new DownloadJobResponse(job.Id, status, job.PhotoCount, url, job.ExpiresAt));
    }

    [HttpGet("{jobId:guid}/file")]
    public async Task<IActionResult> DownloadFile(string token, Guid jobId, CancellationToken cancellationToken)
    {
        var link = await ResolveLinkAsync(token, cancellationToken);
        if (link is null) return NotFound();
        var job = await db.DownloadJobs.AsNoTracking().SingleOrDefaultAsync(
            x => x.Id == jobId && x.EventId == link.EventId && x.RequesterAccessLinkId == link.Id,
            cancellationToken);
        if (job is null) return NotFound();
        if (job.Status != "ready" || job.ExpiresAt <= DateTimeOffset.UtcNow) return StatusCode(StatusCodes.Status410Gone);
        var path = DownloadArchiveFileStore.PathFor(jobId);
        if (!System.IO.File.Exists(path)) return StatusCode(StatusCodes.Status410Gone);
        return PhysicalFile(path, "application/zip", $"MomentBee-photos-{job.EventId:N}.zip", enableRangeProcessing: true);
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
