using Microsoft.EntityFrameworkCore;
using MomentBee.Api.Data.Entities;

namespace MomentBee.Api.Data;

public static class PhotoPlanUsage
{
    public static readonly TimeSpan ReservationLifetime = TimeSpan.FromMinutes(15);

    public static Task<PlanEntitlement?> ActivePlan(MomentBeeDbContext db, Guid photographerId, DateTimeOffset now, CancellationToken cancellationToken) =>
        db.PlanEntitlements.AsNoTracking()
            .Where(x => x.PhotographerId == photographerId && x.Status == "active"
                && x.StartsAt <= now && (x.ExpiresAt == null || x.ExpiresAt > now))
            .OrderByDescending(x => x.StartsAt).ThenByDescending(x => x.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);

    public static Task<long> UsedPhotos(MomentBeeDbContext db, Guid photographerId, DateTimeOffset startsAt, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var cutoff = now - ReservationLifetime;
        return db.Photos.LongCountAsync(x => x.Event.PhotographerId == photographerId && x.CreatedAt >= startsAt
            && x.Status != "failed" && x.Status != "duplicate" && (x.Status != "uploading" || x.CreatedAt >= cutoff), cancellationToken);
    }
}
