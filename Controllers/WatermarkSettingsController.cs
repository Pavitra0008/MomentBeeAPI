using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MomentBee.Api.Data;

namespace MomentBee.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/account/watermark")]
public sealed class WatermarkSettingsController(MomentBeeDbContext db) : ControllerBase
{
    public sealed record WatermarkSettings(bool Enabled, string? Text);
    private Guid? OwnerId => Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub"), out var id) ? id : null;

    [HttpGet]
    public async Task<ActionResult<WatermarkSettings>> Get(CancellationToken ct)
    {
        if (OwnerId is not Guid id) return Unauthorized();
        var owner = await db.Photographers.AsNoTracking().Where(x => x.Id == id)
            .Select(x => new WatermarkSettings(x.WatermarkEnabled, x.WatermarkText ?? x.StudioName ?? x.DisplayName))
            .SingleOrDefaultAsync(ct);
        return owner is null ? NotFound() : Ok(owner);
    }

    [HttpPut]
    public async Task<ActionResult<WatermarkSettings>> Update(WatermarkSettings request, CancellationToken ct)
    {
        if (OwnerId is not Guid id) return Unauthorized();
        var text = request.Text?.Trim();
        if (text?.Length > 80 || (text?.Any(char.IsControl) ?? false))
            return BadRequest(new { error = "Watermark text must be at most 80 characters without control characters." });
        var owner = await db.Photographers.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (owner is null) return NotFound();
        text = string.IsNullOrWhiteSpace(text) ? owner.StudioName ?? owner.DisplayName : text;
        if (request.Enabled && string.IsNullOrWhiteSpace(text)) return BadRequest(new { error = "Enter watermark text." });
        owner.WatermarkEnabled = request.Enabled;
        owner.WatermarkText = text;
        owner.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        return Ok(new WatermarkSettings(owner.WatermarkEnabled, owner.WatermarkText));
    }
}