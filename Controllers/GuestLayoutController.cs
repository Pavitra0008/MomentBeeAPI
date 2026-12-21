using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MomentBee.Api.Data;

namespace MomentBee.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/events/{eventId:guid}/gallery-layout")]
public sealed class GuestLayoutController(MomentBeeDbContext db) : ControllerBase
{
    public sealed record LayoutRequest(string Layout);
    private static readonly string[] Layouts = ["justified", "masonry", "mix", "feed"];

    [HttpGet]
    public async Task<IActionResult> Get(Guid eventId, CancellationToken ct)
    {
        if (!Guid.TryParse((User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub")), out var owner)) return Unauthorized();
        var layout = await db.Events.AsNoTracking().Where(e => e.Id == eventId && e.PhotographerId == owner && e.Status != "deleted" && e.Status != "deleting")
            .Select(e => e.GuestLayout).SingleOrDefaultAsync(ct);
        return layout is null ? NotFound() : Ok(new { layout });
    }

    [HttpPut]
    public async Task<IActionResult> Update(Guid eventId, LayoutRequest request, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var owner)) return Unauthorized();
        if (!Layouts.Contains(request.Layout)) return BadRequest(new { error = "Choose a supported gallery layout." });
        var entity = await db.Events.SingleOrDefaultAsync(e => e.Id == eventId && e.PhotographerId == owner && e.Status != "deleted" && e.Status != "deleting", ct);
        if (entity is null) return NotFound();
        entity.GuestLayout = request.Layout;
        entity.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        return Ok(new { layout = entity.GuestLayout });
    }
}
