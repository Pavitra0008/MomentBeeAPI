using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MomentBee.Api.Data;
using MomentBee.Api.Data.Entities;
using Npgsql;

namespace MomentBee.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/events/{eventId:guid}/folders")]
public sealed class EventFoldersController(MomentBeeDbContext db) : ControllerBase
{
    public sealed record FolderRequest(string Name);
    public sealed record FolderResponse(Guid Id, string Name, int PhotoCount);
    public sealed record AssignRequest(Guid? FolderId, Guid[] PhotoIds);

    private async Task<bool> OwnsEvent(Guid eventId, CancellationToken ct)
    {
        var subject = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        return Guid.TryParse(subject, out var owner) && await db.Events.AnyAsync(
            e => e.Id == eventId && e.PhotographerId == owner && e.Status != "deleted" && e.Status != "deleting", ct);
    }

    [HttpGet]
    public async Task<ActionResult<List<FolderResponse>>> List(Guid eventId, CancellationToken ct)
    {
        if (!await OwnsEvent(eventId, ct)) return NotFound();
        return Ok(await db.EventFolders.AsNoTracking().Where(f => f.EventId == eventId)
            .OrderBy(f => f.CreatedAt).ThenBy(f => f.Id)
            .Select(f => new FolderResponse(f.Id, f.Name, db.Photos.Count(p => p.EventId == eventId && p.FolderId == f.Id && p.Status == "ready")))
            .ToListAsync(ct));
    }

    [HttpPost]
    public async Task<ActionResult<FolderResponse>> Create(Guid eventId, FolderRequest request, CancellationToken ct)
    {
        if (!await OwnsEvent(eventId, ct)) return NotFound();
        var name = request.Name?.Trim();
        if (string.IsNullOrWhiteSpace(name) || name.Length > 80) return BadRequest(new { error = "Enter a folder name up to 80 characters." });
        var folder = new EventFolder { EventId = eventId, Name = name, NameKey = name.ToUpperInvariant() };
        db.EventFolders.Add(folder);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        { return Conflict(new { error = "A folder with this name already exists." }); }
        return Ok(new FolderResponse(folder.Id, folder.Name, 0));
    }

    [HttpPut("{folderId:guid}")]
    public async Task<IActionResult> Rename(Guid eventId, Guid folderId, FolderRequest request, CancellationToken ct)
    {
        if (!await OwnsEvent(eventId, ct)) return NotFound();
        var folder = await db.EventFolders.SingleOrDefaultAsync(f => f.Id == folderId && f.EventId == eventId, ct);
        if (folder is null) return NotFound();
        var name = request.Name?.Trim();
        if (string.IsNullOrWhiteSpace(name) || name.Length > 80) return BadRequest(new { error = "Enter a folder name up to 80 characters." });
        folder.Name = name;
        folder.NameKey = name.ToUpperInvariant();
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        { return Conflict(new { error = "A folder with this name already exists." }); }
        return NoContent();
    }

    [HttpDelete("{folderId:guid}")]
    public async Task<IActionResult> Delete(Guid eventId, Guid folderId, CancellationToken ct)
    {
        if (!await OwnsEvent(eventId, ct)) return NotFound();
        var folder = await db.EventFolders.SingleOrDefaultAsync(f => f.Id == folderId && f.EventId == eventId, ct);
        if (folder is null) return NotFound();
        var now = DateTimeOffset.UtcNow;
        await db.EventAccessLinks.Where(l => l.EventId == eventId && l.FolderId == folderId && l.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(l => l.RevokedAt, now), ct);
        db.EventFolders.Remove(folder); // The FK clears assignments and preserves photos.
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    [HttpPut("assign")]
    public async Task<IActionResult> Assign(Guid eventId, AssignRequest request, CancellationToken ct)
    {
        if (!await OwnsEvent(eventId, ct)) return NotFound();
        if (request.PhotoIds is null || request.PhotoIds.Length is < 1 or > 300)
            return BadRequest(new { error = "Select between 1 and 300 photos." });
        if (request.FolderId.HasValue && !await db.EventFolders.AnyAsync(f => f.Id == request.FolderId && f.EventId == eventId, ct))
            return NotFound(new { error = "Folder not found in this event." });
        var ids = request.PhotoIds.Distinct().ToArray();
        var count = await db.Photos.CountAsync(p => p.EventId == eventId && p.Status == "ready" && ids.Contains(p.Id), ct);
        if (count != ids.Length) return BadRequest(new { error = "Some photos are unavailable in this event." });
        await db.Photos.Where(p => p.EventId == eventId && p.Status == "ready" && ids.Contains(p.Id))
            .ExecuteUpdateAsync(update => update.SetProperty(p => p.FolderId, request.FolderId), ct);
        return NoContent();
    }
}
