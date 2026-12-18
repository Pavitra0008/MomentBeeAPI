using System.ComponentModel.DataAnnotations;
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
[Route("api/events")]
public sealed class EventsController(MomentBeeDbContext db, R2PhotoStorage storage) : ControllerBase
{
    private const int DefaultPageSize = 25;
    private const int MaxPageSize = 100;

    public sealed record CreateEventRequest(
        [param: Required, StringLength(200, MinimumLength = 1)] string Name,
        [param: StringLength(160)] string? Location,
        [param: StringLength(80)] string? EventType,
        DateOnly? EventDate,
        [param: Required, StringLength(64, MinimumLength = 1)] string Timezone,
        bool GuestGalleryEnabled = false);

    public sealed record UpdateEventRequest(
        [param: Required, StringLength(200, MinimumLength = 1)] string Name,
        [param: StringLength(160)] string? Location,
        [param: StringLength(80)] string? EventType,
        DateOnly? EventDate,
        [param: Required, StringLength(64, MinimumLength = 1)] string Timezone,
        bool GuestGalleryEnabled);

    public sealed record EventResponse(
        Guid Id, string Name, string? Location, string? EventType, DateOnly? EventDate, string Timezone, string Status,
        bool GuestGalleryEnabled, DateTimeOffset? RetentionUntil, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt,
        int PhotoCount, Guid? CoverPhotoId, string? CoverUrl);

    public sealed record EventPage(IReadOnlyList<EventResponse> Items, string? NextCursor, bool HasMore);

    [HttpGet]
    public async Task<ActionResult<EventPage>> List(
        [FromQuery] int pageSize = DefaultPageSize,
        [FromQuery] string? cursor = null,
        CancellationToken cancellationToken = default)
    {
        if (!TryGetPhotographerId(out var photographerId)) return Unauthorized();
        if (pageSize is < 1 or > MaxPageSize)
            return BadRequest(new { error = $"pageSize must be between 1 and {MaxPageSize}." });

        DateTimeOffset? beforeCreatedAt = null;
        Guid beforeId = Guid.Empty;
        if (cursor is not null)
        {
            if (!TryDecodeCursor(cursor, out var cursorDate, out beforeId))
                return BadRequest(new { error = "The event cursor is invalid." });
            beforeCreatedAt = cursorDate;
        }

        var query = db.Events.AsNoTracking().Where(x => x.PhotographerId == photographerId && x.Status != "deleted");
        if (beforeCreatedAt.HasValue)
        {
            var date = beforeCreatedAt.Value;
            var id = beforeId;
            query = query.Where(x => x.CreatedAt < date || (x.CreatedAt == date && x.Id.CompareTo(id) < 0));
        }

        var rows = await query.OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id)
            .Take(pageSize + 1).ToListAsync(cancellationToken);
        var hasMore = rows.Count > pageSize;
        if (hasMore) rows.RemoveAt(rows.Count - 1);
        var eventIds = rows.Select(x => x.Id).ToArray();
        var photoCounts = await db.Photos.AsNoTracking()
            .Where(x => eventIds.Contains(x.EventId) && x.Status == "ready")
            .GroupBy(x => x.EventId)
            .Select(group => new { EventId = group.Key, Count = group.Count() })
            .ToDictionaryAsync(x => x.EventId, x => x.Count, cancellationToken);
        var covers = await db.Photos.AsNoTracking()
            .Where(p => eventIds.Contains(p.EventId) && p.Status == "ready" && p.Event.CoverPhotoId == p.Id)
            .Select(p => new { p.EventId, Key = p.GalleryObjectKey ?? p.ObjectKey })
            .ToDictionaryAsync(p => p.EventId, p => p.Key, cancellationToken);
        var items = rows.Select(entity => ToResponse(entity, photoCounts.GetValueOrDefault(entity.Id),
            storage.IsConfigured && covers.TryGetValue(entity.Id, out var key) ? storage.CreateDownloadUrl(key) : null)).ToArray();
        var nextCursor = hasMore && rows.Count > 0 ? EncodeCursor(rows[^1].CreatedAt, rows[^1].Id) : null;
        return Ok(new EventPage(items, nextCursor, hasMore));
    }

    [HttpPost]
    public async Task<ActionResult<EventResponse>> Create(CreateEventRequest request, CancellationToken cancellationToken)
    {
        if (!TryGetPhotographerId(out var photographerId)) return Unauthorized();
        var timezone = request.Timezone.Trim();
        if (string.IsNullOrWhiteSpace(timezone)) return BadRequest(new { error = "Timezone is required." });

        var now = DateTimeOffset.UtcNow;
        var entity = new Event
        {
            PhotographerId = photographerId,
            Name = request.Name.Trim(),
            Location = request.Location?.Trim(),
            EventType = request.EventType?.Trim(),
            EventDate = request.EventDate,
            Timezone = timezone,
            GuestGalleryEnabled = request.GuestGalleryEnabled,
            Status = "draft",
            CreatedAt = now,
            UpdatedAt = now
        };
        db.Events.Add(entity);
        await db.SaveChangesAsync(cancellationToken);
        return CreatedAtAction(nameof(GetById), new { eventId = entity.Id }, ToResponse(entity));
    }

    [HttpGet("{eventId:guid}")]
    public async Task<ActionResult<EventResponse>> GetById(Guid eventId, CancellationToken cancellationToken)
    {
        if (!TryGetPhotographerId(out var photographerId)) return Unauthorized();
        var entity = await db.Events.AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == eventId && x.PhotographerId == photographerId && x.Status != "deleted", cancellationToken);
        return entity is null ? NotFound() : Ok(ToResponse(entity, coverUrl: await GetCoverUrlAsync(entity, cancellationToken)));
    }

    [HttpPut("{eventId:guid}")]
    public async Task<ActionResult<EventResponse>> Update(Guid eventId, UpdateEventRequest request, CancellationToken cancellationToken)
    {
        if (!TryGetPhotographerId(out var photographerId)) return Unauthorized();
        var entity = await db.Events.SingleOrDefaultAsync(x => x.Id == eventId && x.PhotographerId == photographerId && x.Status != "deleted", cancellationToken);
        if (entity is null) return NotFound();
        if (entity.Status == "archived" || entity.Status == "deleting")
            return Conflict(new { error = "Archived or deleting events cannot be edited." });

        entity.Name = request.Name.Trim();
        entity.Location = request.Location?.Trim();
        entity.EventType = request.EventType?.Trim();
        entity.EventDate = request.EventDate;
        entity.Timezone = request.Timezone.Trim();
        entity.GuestGalleryEnabled = request.GuestGalleryEnabled;
        entity.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(cancellationToken);
        return Ok(ToResponse(entity));
    }

    public sealed record RenameEventRequest([param: Required, StringLength(200, MinimumLength = 1)] string Name);

    [HttpPatch("{eventId:guid}/name")]
    public async Task<ActionResult<EventResponse>> Rename(Guid eventId, RenameEventRequest request, CancellationToken ct)
    {
        if (!TryGetPhotographerId(out var photographerId)) return Unauthorized();
        var name = request.Name?.Trim();
        if (string.IsNullOrWhiteSpace(name) || name.Length > 200)
            return BadRequest(new { error = "Enter an event name up to 200 characters." });
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({photographerId.ToString()}, 0))", ct);
        var entity = await db.Events.SingleOrDefaultAsync(
            x => x.Id == eventId && x.PhotographerId == photographerId && x.Status != "deleted", ct);
        if (entity is null) return NotFound();
        if (entity.Status is "archived" or "deleting") return Conflict(new { error = "This event cannot be edited." });
        entity.Name = name;
        entity.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Ok(ToResponse(entity));
    }

    public sealed record SetCoverRequest(Guid? PhotoId);

    [HttpPut("{eventId:guid}/cover")]
    public async Task<ActionResult<EventResponse>> SetCover(Guid eventId, SetCoverRequest request, CancellationToken ct)
    {
        if (!TryGetPhotographerId(out var photographerId)) return Unauthorized();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({photographerId.ToString()}, 0))", ct);
        var entity = await db.Events.SingleOrDefaultAsync(x => x.Id == eventId && x.PhotographerId == photographerId && x.Status != "deleted", ct);
        if (entity is null) return NotFound();
        if (entity.Status is "archived" or "deleting") return Conflict(new { error = "This event cannot be edited." });
        if (request.PhotoId.HasValue && !await db.Photos.AnyAsync(
            p => p.Id == request.PhotoId && p.EventId == eventId && p.Status == "ready", ct))
            return BadRequest(new { error = "Choose a ready photo from this event." });
        entity.CoverPhotoId = request.PhotoId;
        entity.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Ok(ToResponse(entity, coverUrl: await GetCoverUrlAsync(entity, ct)));
    }

    private async Task<string?> GetCoverUrlAsync(Event entity, CancellationToken ct)
    {
        if (!storage.IsConfigured || entity.CoverPhotoId is null) return null;
        var key = await db.Photos.AsNoTracking().Where(p => p.Id == entity.CoverPhotoId && p.EventId == entity.Id && p.Status == "ready")
            .Select(p => p.GalleryObjectKey ?? p.ObjectKey).SingleOrDefaultAsync(ct);
        return key is null ? null : storage.CreateDownloadUrl(key);
    }
    [HttpPost("{eventId:guid}/publish")]
    public Task<ActionResult<EventResponse>> Publish(Guid eventId, CancellationToken cancellationToken) =>
        SetStatus(eventId, "active", cancellationToken);

    [HttpPost("{eventId:guid}/archive")]
    public Task<ActionResult<EventResponse>> Archive(Guid eventId, CancellationToken cancellationToken) =>
        SetStatus(eventId, "archived", cancellationToken);

    public sealed record DeleteEventRequest(string Confirmation);

    [HttpDelete("{eventId:guid}")]
    public async Task<IActionResult> Delete(Guid eventId, [FromBody] DeleteEventRequest request, CancellationToken cancellationToken)
    {
        if (!TryGetPhotographerId(out var photographerId)) return Unauthorized();
        if (request.Confirmation != "delete") return BadRequest(new { error = "Type delete to confirm." });

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({photographerId.ToString()}, 0))", cancellationToken);
        var entity = await db.Events.SingleOrDefaultAsync(
            x => x.Id == eventId && x.PhotographerId == photographerId && x.Status != "deleted", cancellationToken);
        if (entity is null) return NotFound();

        var now = DateTimeOffset.UtcNow;
        entity.Status = "deleted";
        entity.GuestGalleryEnabled = false;
        entity.UpdatedAt = now;
        await db.EventAccessLinks.Where(x => x.EventId == eventId && x.RevokedAt == null)
            .ExecuteUpdateAsync(update => update.SetProperty(x => x.RevokedAt, now), cancellationToken);
        await db.Photos.Where(x => x.EventId == eventId && x.Status != "deleted")
            .ExecuteUpdateAsync(update => update.SetProperty(x => x.Status, "deleting")
                .SetProperty(x => x.UpdatedAt, now), cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return NoContent();
    }

    private async Task<ActionResult<EventResponse>> SetStatus(Guid eventId, string status, CancellationToken cancellationToken)
    {
        if (!TryGetPhotographerId(out var photographerId)) return Unauthorized();
        var entity = await db.Events.SingleOrDefaultAsync(x => x.Id == eventId && x.PhotographerId == photographerId && x.Status != "deleted", cancellationToken);
        if (entity is null) return NotFound();
        if (entity.Status == "deleting") return Conflict(new { error = "This event is being deleted." });
        entity.Status = status;
        entity.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(cancellationToken);
        return Ok(ToResponse(entity));
    }

    private bool TryGetPhotographerId(out Guid photographerId)
    {
        var subject = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        return Guid.TryParse(subject, out photographerId);
    }

    private static EventResponse ToResponse(Event entity, int photoCount = 0, string? coverUrl = null) => new(
        entity.Id, entity.Name, entity.Location, entity.EventType, entity.EventDate, entity.Timezone, entity.Status,
        entity.GuestGalleryEnabled, entity.RetentionUntil, entity.CreatedAt, entity.UpdatedAt, photoCount, entity.CoverPhotoId, coverUrl);

    private static string EncodeCursor(DateTimeOffset createdAt, Guid id) =>
        Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes($"{createdAt.UtcTicks}:{id:N}"))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static bool TryDecodeCursor(string cursor, out DateTimeOffset createdAt, out Guid id)
    {
        createdAt = default;
        id = default;
        try
        {
            var base64 = cursor.Replace('-', '+').Replace('_', '/');
            base64 += new string('=', (4 - base64.Length % 4) % 4);
            var parts = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(base64)).Split(':');
            return parts.Length == 2
                && long.TryParse(parts[0], out var ticks)
                && (createdAt = new DateTimeOffset(ticks, TimeSpan.Zero)) != default
                && Guid.TryParseExact(parts[1], "N", out id);
        }
        catch (FormatException) { return false; }
        catch (ArgumentOutOfRangeException) { return false; }
    }
}
