using System.IO.Compression;
using Microsoft.EntityFrameworkCore;
using MomentBee.Api.Data;

namespace MomentBee.Api.Storage;

public sealed class DownloadArchiveWorker(
    IServiceScopeFactory scopeFactory,
    R2PhotoStorage storage,
    ILogger<DownloadArchiveWorker> logger) : BackgroundService
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ExpireOldArchivesAsync(stoppingToken);
                var jobId = await ClaimNextJobAsync(stoppingToken);
                if (jobId.HasValue) await BuildArchiveAsync(jobId.Value, stoppingToken);
                else await Task.Delay(PollInterval, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception exception)
            {
                logger.LogError(exception, "Download archive worker iteration failed");
                await Task.Delay(PollInterval, stoppingToken);
            }
        }
    }

    private async Task<Guid?> ClaimNextJobAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MomentBeeDbContext>();
        var jobId = await db.DownloadJobs.AsNoTracking().Where(x => x.Status == "queued")
            .OrderBy(x => x.CreatedAt).Select(x => (Guid?)x.Id).FirstOrDefaultAsync(cancellationToken);
        if (!jobId.HasValue) return null;
        var now = DateTimeOffset.UtcNow;
        var claimed = await db.DownloadJobs.Where(x => x.Id == jobId && x.Status == "queued")
            .ExecuteUpdateAsync(update => update.SetProperty(x => x.Status, "processing")
                .SetProperty(x => x.UpdatedAt, now), cancellationToken);
        return claimed == 1 ? jobId : null;
    }

    private async Task BuildArchiveAsync(Guid jobId, CancellationToken cancellationToken)
    {
        var tempPath = DownloadArchiveFileStore.PathFor(jobId);
        var archiveReady = false;
        try
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
            await using var scope = scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<MomentBeeDbContext>();
            var job = await db.DownloadJobs.SingleAsync(x => x.Id == jobId, cancellationToken);
            var photos = await db.DownloadJobPhotos.AsNoTracking()
                .Where(x => x.DownloadJobId == jobId && x.Photo.Status == "ready")
                .OrderBy(x => x.Photo.CreatedAt)
                .Select(x => new { x.Photo.ObjectKey, x.Photo.GalleryObjectKey, x.Photo.OriginalObjectKey, x.Photo.Id, x.Photo.OriginalFilename })
                .ToListAsync(cancellationToken);
            if (photos.Count == 0) throw new InvalidOperationException("The download job no longer contains ready photos.");

            await using (var file = new FileStream(tempPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 131072, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                using var archive = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: true);
                foreach (var photo in photos)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var original = Path.GetFileName(photo.OriginalFilename ?? string.Empty);
                    if (string.IsNullOrWhiteSpace(original)) original = $"photo-{photo.Id:N}.jpg";
                    var useGalleryDerivative = photo.OriginalObjectKey is null && photo.GalleryObjectKey is not null;
                    if (useGalleryDerivative) original = Path.ChangeExtension(original, ".webp");
                    var entry = archive.CreateEntry($"{photo.Id:N}-{original}", CompressionLevel.NoCompression);
                    await using var entryStream = entry.Open();
                    await storage.CopyObjectToAsync(photo.OriginalObjectKey ?? photo.GalleryObjectKey ?? photo.ObjectKey, entryStream, cancellationToken);
                }
            }

            var archiveSize = new FileInfo(tempPath).Length;
            job.ArchiveObjectKey = null;
            job.ArchiveSizeBytes = archiveSize;
            job.ExpiresAt = DateTimeOffset.UtcNow.AddHours(1);
            job.Status = "ready";
            job.UpdatedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(cancellationToken);
            archiveReady = true;
            logger.LogInformation("Download archive {JobId} is ready with {PhotoCount} photos ({SizeBytes} bytes)", jobId, photos.Count, archiveSize);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception exception)
        {
            logger.LogError(exception, "Failed to build download archive {JobId}", jobId);
            await using var scope = scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<MomentBeeDbContext>();
            var job = await db.DownloadJobs.SingleOrDefaultAsync(x => x.Id == jobId, CancellationToken.None);
            if (job is not null)
            {
                job.Status = "failed";
                job.UpdatedAt = DateTimeOffset.UtcNow;
                await db.SaveChangesAsync(CancellationToken.None);
            }
        }
        finally
        {
            try { if (!archiveReady && File.Exists(tempPath)) File.Delete(tempPath); }
            catch (Exception exception) { logger.LogWarning(exception, "Could not remove temporary archive for job {JobId}", jobId); }
        }
    }

    private async Task ExpireOldArchivesAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MomentBeeDbContext>();
        var now = DateTimeOffset.UtcNow;
        var expiredLocal = await db.DownloadJobs.Where(x => x.Status == "ready" && x.ExpiresAt <= now)
            .OrderBy(x => x.ExpiresAt).Take(10).ToListAsync(cancellationToken);
        foreach (var job in expiredLocal)
        {
            try
            {
                DownloadArchiveFileStore.Delete(job.Id);
                if (job.ArchiveObjectKey is not null && storage.IsConfigured)
                    await storage.DeleteObjectAsync(job.ArchiveObjectKey, cancellationToken);
                job.ArchiveObjectKey = null;
                job.Status = "expired";
                job.UpdatedAt = now;
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (Exception exception) { logger.LogWarning(exception, "Could not expire archive {JobId}", job.Id); }
        }

        if (!storage.IsConfigured) return;
        var legacyR2Archives = await db.DownloadJobs.Where(x => x.ArchiveObjectKey != null)
            .OrderBy(x => x.CreatedAt).Take(10).ToListAsync(cancellationToken);
        foreach (var job in legacyR2Archives)
        {
            try
            {
                await storage.DeleteObjectAsync(job.ArchiveObjectKey!, cancellationToken);
                job.ArchiveObjectKey = null;
                if (job.Status == "ready") job.Status = "expired";
                job.ExpiresAt = now;
                job.UpdatedAt = now;
                await db.SaveChangesAsync(cancellationToken);
                logger.LogInformation("Removed legacy R2 download archive for job {JobId}", job.Id);
            }
            catch (Exception exception) { logger.LogWarning(exception, "Could not remove legacy R2 download archive for job {JobId}", job.Id); }
        }
    }
}
