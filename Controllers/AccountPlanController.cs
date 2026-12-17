using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MomentBee.Api.Data;

namespace MomentBee.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/account/plan")]
public sealed class AccountPlanController(MomentBeeDbContext db) : ControllerBase
{
    public sealed record ScheduledPlanResponse(string PlanCode, DateTimeOffset StartsAt, DateTimeOffset? EndsAt);
    public sealed record PlanResponse(string PlanCode, string Status, DateTimeOffset StartsAt,
        DateTimeOffset? EndsAt, int? PhotoLimit, long PhotosUsed, long? PhotosRemaining,
        ScheduledPlanResponse? NextPlan);

    [HttpGet]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<ActionResult<PlanResponse>> GetPlan(CancellationToken cancellationToken)
    {
        var subject = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        if (!Guid.TryParse(subject, out var photographerId)) return Unauthorized();
        var now = DateTimeOffset.UtcNow;
        var plan = await PhotoPlanUsage.ActivePlan(db, photographerId, now, cancellationToken)
            ?? await db.PlanEntitlements.AsNoTracking().Where(x => x.PhotographerId == photographerId)
                .OrderByDescending(x => x.StartsAt).ThenByDescending(x => x.CreatedAt)
                .FirstOrDefaultAsync(cancellationToken);
        if (plan is null) return NoContent();

        var status = plan.Status == "active" && plan.ExpiresAt <= now ? "expired"
            : plan.Status == "active" && plan.StartsAt > now ? "scheduled" : plan.Status;
        var limit = PhotoPlanLimits.AnnualPhotoLimit(plan.PlanCode);
        var used = await PhotoPlanUsage.UsedPhotos(db, photographerId, plan.StartsAt, now, cancellationToken);
        var nextPlan = await db.PlanEntitlements.AsNoTracking()
            .Where(x => x.PhotographerId == photographerId && x.Status == "active" && x.StartsAt > now && x.Id != plan.Id)
            .OrderBy(x => x.StartsAt).ThenBy(x => x.CreatedAt)
            .Select(x => new ScheduledPlanResponse(x.PlanCode, x.StartsAt, x.ExpiresAt))
            .FirstOrDefaultAsync(cancellationToken);
        return Ok(new PlanResponse(plan.PlanCode, status, plan.StartsAt, plan.ExpiresAt,
            limit, used, limit.HasValue ? Math.Max(0L, limit.Value - used) : null, nextPlan));
    }
}
