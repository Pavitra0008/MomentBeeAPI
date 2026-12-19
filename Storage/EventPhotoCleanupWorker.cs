using Microsoft.EntityFrameworkCore;
using MomentBee.Api.Data;

namespace MomentBee.Api.Storage;

public sealed class EventPhotoCleanupWorker(
    IServiceScopeFactory scopeFactory, R2PhotoStorage storage, ILogger<EventPhotoCleanupWorker> logger) : BackgroundService
{
    // Upload URLs last 10 minutes. Allow in-flight processing to finish before the final sweep.
    private static readonly TimeSpan FinalSweepDelay = TimeSpan.FromMinutes(16);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (storage.IsConfigured) await SweepAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception exception) { logger.LogError(exception, "Event photo cleanup iteration failed"); }

            try { await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
        }
    }

    private async Task SweepAsync(CancellationToken ct)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MomentBeeDbContext>();
        var shared = await db.Photos.AsNoTracking().Where(p => p.Status == "deleting" && p.ContentHash != null)
            .OrderBy(p => p.UpdatedAt).Take(20).Select(p => new { p.Id, p.UploadedByPhotographerId }).ToListAsync(ct);
        foreach (var item in shared)
        {
            try
            {
                await using var transaction = await db.Database.BeginTransactionAsync(ct);
                await PhotoProcessingWorker.LockPhotoAssetsAsync(db, item.UploadedByPhotographerId, ct);
                var photo = await db.Photos.SingleOrDefaultAsync(p => p.Id == item.Id && p.Status == "deleting", ct);
                if (photo is null) continue;
                var referenced = await db.Photos.AnyAsync(p => p.Id != photo.Id && p.UploadedByPhotographerId == photo.UploadedByPhotographerId
                    && p.ContentHash == photo.ContentHash && p.Status == "ready", ct);
                var keys = new[] { photo.ObjectKey, photo.GalleryObjectKey, photo.ThumbnailObjectKey, photo.UploadObjectKey, photo.OriginalObjectKey }
                    .Where(k => k != null && (!referenced || !k.StartsWith("shared/", StringComparison.Ordinal)));
                await storage.DeletePhotoObjectsAsync(photo.EventId, photo.Id, keys, ct);
                if (DateTimeOffset.UtcNow - photo.UpdatedAt >= FinalSweepDelay)
                    photo.Status = "deleted";
                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
                db.ChangeTracker.Clear();
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception exception) { db.ChangeTracker.Clear(); logger.LogWarning(exception, "Shared photo cleanup failed for {PhotoId}", item.Id); }
        }
        // Individual deletions remain hidden while storage cleanup is retried.
        var photos = await db.Photos.Where(p => p.Status == "deleting" && p.ContentHash == null && p.Event.Status != "deleted")
            .OrderBy(p => p.UpdatedAt).Take(20).ToListAsync(ct);
        foreach (var photo in photos)
        {
            try
            {
                await storage.DeletePhotoObjectsAsync(photo.EventId, photo.Id,
                    [photo.ObjectKey, photo.UploadObjectKey, photo.GalleryObjectKey, photo.ThumbnailObjectKey, photo.OriginalObjectKey], ct);
                if (DateTimeOffset.UtcNow - photo.UpdatedAt >= FinalSweepDelay)
                {
                    photo.Status = "deleted";
                    photo.UpdatedAt = DateTimeOffset.UtcNow;
                    await db.SaveChangesAsync(ct);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception exception) { logger.LogWarning(exception, "Photo cleanup failed for {PhotoId}", photo.Id); }
        }
        var events = await db.Events.AsNoTracking()
            .Where(e => e.Status == "deleted" && e.Photos.Any(p => p.Status == "deleting"))
            .Select(e => new { e.Id, e.UpdatedAt }).ToListAsync(ct);

        foreach (var item in events)
        {
            try
            {
                // Older photos may have been stored outside the current event prefix.
                var prefix = $"events/{item.Id:N}/";
                var legacyKeys = await db.Photos.AsNoTracking()
                                        .Where(p => p.EventId == item.Id && p.Status == "deleting" && p.ContentHash == null &&
                        (!p.ObjectKey.StartsWith(prefix) ||
                         (p.UploadObjectKey != null && !p.UploadObjectKey.StartsWith(prefix)) ||
                         (p.GalleryObjectKey != null && !p.GalleryObjectKey.StartsWith(prefix)) ||
                         (p.ThumbnailObjectKey != null && !p.ThumbnailObjectKey.StartsWith(prefix)) ||
                         (p.OriginalObjectKey != null && !p.OriginalObjectKey.StartsWith(prefix))))
                    .Select(p => new { p.ObjectKey, p.UploadObjectKey, p.GalleryObjectKey, p.ThumbnailObjectKey, p.OriginalObjectKey })
                    .ToListAsync(ct);
                var outsidePrefix = legacyKeys.SelectMany(p => new[] { p.ObjectKey, p.UploadObjectKey, p.GalleryObjectKey, p.ThumbnailObjectKey, p.OriginalObjectKey })
                    .Where(key => key != null && !key.StartsWith(prefix, StringComparison.Ordinal)).Distinct().ToArray();
                await Parallel.ForEachAsync(outsidePrefix, new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = ct },
                    async (key, token) => await storage.DeleteObjectAsync(key!, token));
                var empty = await storage.DeleteEventObjectsAsync(item.Id, ct);
                if (empty && DateTimeOffset.UtcNow - item.UpdatedAt >= FinalSweepDelay)
                {
                    var count = await db.Photos
                        .Where(p => p.EventId == item.Id && p.Status == "deleting" && p.ContentHash == null)
                        .ExecuteUpdateAsync(update => update.SetProperty(p => p.Status, "deleted")
                            .SetProperty(p => p.UpdatedAt, DateTimeOffset.UtcNow), ct);
                    logger.LogInformation("Finished R2 cleanup for event {EventId}, {PhotoCount} photo records", item.Id, count);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "R2 cleanup failed for event {EventId}; retrying", item.Id);
            }
        }
    }
}
