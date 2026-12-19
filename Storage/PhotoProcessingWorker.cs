using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using MomentBee.Api.Data;
using MomentBee.Api.Data.Entities;
using SkiaSharp;

namespace MomentBee.Api.Storage;

public sealed class PhotoProcessingWorker(
    IServiceScopeFactory scopeFactory,
    R2PhotoStorage storage,
    IConfiguration configuration,
    ILogger<PhotoProcessingWorker> logger) : BackgroundService
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan ProcessingLease = TimeSpan.FromMinutes(15);
    private const int MaxAttempts = 3;
    private const int DisplayMaxEdge = 2560;
    private const int ThumbnailMaxEdge = 800;
    private const int DisplayWebpQuality = 88;
    private const int ThumbnailWebpQuality = 82;
    private const long MaxDownloadBytes = 25L * 1024 * 1024;
    private const long DefaultMaxPixels = 50_000_000;
    private DateTimeOffset nextStorageCleanupAt = DateTimeOffset.MinValue;
    private sealed record PhotoClaim(Guid PhotoId, bool IsLegacyReadyPhoto);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (!storage.IsConfigured)
                {
                    await Task.Delay(PollInterval, stoppingToken);
                    continue;
                }

                await RecoverExpiredLeasesAsync(stoppingToken);
                if (DateTimeOffset.UtcNow >= nextStorageCleanupAt)
                {
                    await CleanupUnneededR2ObjectsAsync(stoppingToken);
                    nextStorageCleanupAt = DateTimeOffset.UtcNow.AddSeconds(30);
                }
                var claim = await ClaimNextPhotoAsync(stoppingToken);
                if (claim is not null) await ProcessPhotoAsync(claim, stoppingToken);
                else await Task.Delay(PollInterval, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception exception)
            {
                logger.LogError(exception, "Photo processing worker iteration failed");
                await Task.Delay(PollInterval, stoppingToken);
            }
        }
    }

    private async Task<PhotoClaim?> ClaimNextPhotoAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MomentBeeDbContext>();
        var photoId = await db.Photos.AsNoTracking().Where(x => x.Status == "uploaded")
            .OrderBy(x => x.CreatedAt).Select(x => (Guid?)x.Id).FirstOrDefaultAsync(cancellationToken);
        var now = DateTimeOffset.UtcNow;
        if (photoId.HasValue)
        {
            var claimed = await db.Photos.Where(x => x.Id == photoId && x.Status == "uploaded")
                .ExecuteUpdateAsync(update => update
                    .SetProperty(x => x.Status, "processing")
                    .SetProperty(x => x.ProcessingStartedAt, now)
                    .SetProperty(x => x.ProcessingAttempts, x => x.ProcessingAttempts + 1)
                    .SetProperty(x => x.UpdatedAt, now), cancellationToken);
            if (claimed == 1) return new PhotoClaim(photoId.Value, false);
        }

        var legacyPhotoId = await db.Photos.AsNoTracking()
            .Where(x => x.Status == "ready" && x.GalleryObjectKey == null && x.ProcessingStartedAt == null && x.ProcessingAttempts < MaxAttempts)
            .OrderBy(x => x.CreatedAt).Select(x => (Guid?)x.Id).FirstOrDefaultAsync(cancellationToken);
        if (!legacyPhotoId.HasValue) return null;
        var legacyClaimed = await db.Photos.Where(x => x.Id == legacyPhotoId && x.Status == "ready"
                && x.GalleryObjectKey == null && x.ProcessingStartedAt == null)
            .ExecuteUpdateAsync(update => update
                .SetProperty(x => x.ProcessingStartedAt, now)
                .SetProperty(x => x.ProcessingAttempts, x => x.ProcessingAttempts + 1)
                .SetProperty(x => x.UpdatedAt, now), cancellationToken);
        return legacyClaimed == 1 ? new PhotoClaim(legacyPhotoId.Value, true) : null;
    }

    private async Task RecoverExpiredLeasesAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MomentBeeDbContext>();
        var expiredAt = DateTimeOffset.UtcNow - ProcessingLease;
        var now = DateTimeOffset.UtcNow;
        await db.Photos.Where(x => x.Status == "processing" && x.ProcessingStartedAt < expiredAt && x.ProcessingAttempts >= MaxAttempts)
            .ExecuteUpdateAsync(update => update.SetProperty(x => x.Status, "failed")
                .SetProperty(x => x.ProcessingStartedAt, (DateTimeOffset?)null)
                .SetProperty(x => x.UpdatedAt, now), cancellationToken);
        await db.Photos.Where(x => x.Status == "processing" && x.ProcessingStartedAt < expiredAt && x.ProcessingAttempts < MaxAttempts)
            .ExecuteUpdateAsync(update => update.SetProperty(x => x.Status, "uploaded")
                .SetProperty(x => x.ProcessingStartedAt, (DateTimeOffset?)null)
                .SetProperty(x => x.UpdatedAt, now), cancellationToken);
        await db.Photos.Where(x => x.Status == "ready" && x.GalleryObjectKey == null && x.ProcessingStartedAt < expiredAt)
            .ExecuteUpdateAsync(update => update.SetProperty(x => x.ProcessingStartedAt, (DateTimeOffset?)null)
                .SetProperty(x => x.UpdatedAt, now), cancellationToken);
    }

    private async Task ProcessPhotoAsync(PhotoClaim claim, CancellationToken cancellationToken)
    {
        var timer = Stopwatch.StartNew();
        var photoId = claim.PhotoId;
        var inProgressStatus = claim.IsLegacyReadyPhoto ? "ready" : "processing";
        var tempDirectory = Path.Combine(Path.GetTempPath(), "momentbee-photo-processing");
        Directory.CreateDirectory(tempDirectory);
        var sourcePath = Path.Combine(tempDirectory, $"{photoId:N}-source");
        var displayPath = Path.Combine(tempDirectory, $"{photoId:N}-display.webp");
        var thumbnailPath = Path.Combine(tempDirectory, $"{photoId:N}-thumbnail.webp");
        string? displayKey = null;
        string? thumbnailKey = null;

        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<MomentBeeDbContext>();
            var photo = await db.Photos.SingleAsync(x => x.Id == photoId && x.Status == inProgressStatus
                && x.ProcessingStartedAt != null, cancellationToken);
            var sourceObjectKey = photo.UploadObjectKey ?? photo.ObjectKey;
            await storage.DownloadObjectToFileAsync(sourceObjectKey, sourcePath, MaxDownloadBytes, cancellationToken);
            string contentHash;
            await using (var source = File.OpenRead(sourcePath))
                contentHash = await PhotoContentIdentity.HashAsync(source, cancellationToken);

            using var codec = SKCodec.Create(sourcePath);
            if (codec is null) throw new InvalidDataException("The uploaded file is not a decodable image.");
            if (codec.EncodedFormat is not (SKEncodedImageFormat.Jpeg or SKEncodedImageFormat.Png or SKEncodedImageFormat.Webp))
                throw new InvalidDataException("Only JPEG, PNG, and WebP images can be processed.");
            if (codec.FrameCount != 1 && codec.EncodedFormat != SKEncodedImageFormat.Png)
                throw new InvalidDataException("Only still images and animated PNG files are supported.");
            if (codec.FrameCount > 1)
                logger.LogInformation("Animated PNG detected for photo {PhotoId}; processing its first frame as a still image", photoId);

            var sourceWidth = codec.Info.Width;
            var sourceHeight = codec.Info.Height;
            var maxPixels = configuration.GetValue<long?>("Storage:ImageProcessing:MaxPixels") ?? DefaultMaxPixels;
            if (sourceWidth <= 0 || sourceHeight <= 0 || (long)sourceWidth * sourceHeight > maxPixels)
                throw new InvalidDataException("The image dimensions exceed the processing limit.");

            using var bitmap = SKBitmap.Decode(codec);
            if (bitmap is null || bitmap.Width != sourceWidth || bitmap.Height != sourceHeight)
                throw new InvalidDataException("The uploaded file could not be decoded completely.");

            var orientation = codec.EncodedOrigin;
            var (displayWidth, displayHeight) = GetOrientedSize(sourceWidth, sourceHeight, orientation);
            var displaySize = EncodeVariant(bitmap, orientation, displayPath, DisplayMaxEdge, DisplayWebpQuality);
            var thumbnailSize = EncodeVariant(bitmap, orientation, thumbnailPath, ThumbnailMaxEdge, ThumbnailWebpQuality);

            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            await LockPhotoAssetsAsync(db, photo.UploadedByPhotographerId, cancellationToken);
            var sameEvent = claim.IsLegacyReadyPhoto ? null : await db.Photos.AsNoTracking().FirstOrDefaultAsync(p =>
                p.EventId == photo.EventId && p.ContentHash == contentHash && p.Status == "ready", cancellationToken);
            if (sameEvent is not null)
            {
                if (sameEvent.OriginalObjectKey is null)
                {
                    var originalKey = $"{PhotoContentIdentity.SharedPrefix(photo.UploadedByPhotographerId, contentHash)}/original";
                    var contentType = OriginalContentType(codec.EncodedFormat);
                    await storage.UploadOriginalAsync(originalKey, sourcePath, contentType, cancellationToken);
                    await db.Photos.Where(p => p.UploadedByPhotographerId == photo.UploadedByPhotographerId
                            && p.ContentHash == contentHash && p.Status == "ready" && p.OriginalObjectKey == null)
                        .ExecuteUpdateAsync(update => update.SetProperty(p => p.OriginalObjectKey, originalKey), cancellationToken);
                }
                photo.Status = "duplicate";
                photo.ProcessingStartedAt = null;
                photo.UpdatedAt = DateTimeOffset.UtcNow;
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                logger.LogInformation("Skipped duplicate photo {PhotoId} in event {EventId}", photo.Id, photo.EventId);
                return; // Temporary upload is removed by the cleanup sweep.
            }
            var shared = !claim.IsLegacyReadyPhoto;
            var existing = shared ? await db.Photos.AsNoTracking().FirstOrDefaultAsync(p =>
                p.UploadedByPhotographerId == photo.UploadedByPhotographerId && p.ContentHash == contentHash && p.Status == "ready", cancellationToken) : null;
            var prefix = shared ? PhotoContentIdentity.SharedPrefix(photo.UploadedByPhotographerId, contentHash) : $"events/{photo.EventId:N}/photos/{photo.Id:N}";
            var targetDisplay = existing?.GalleryObjectKey ?? $"{prefix}/display.webp";
            var targetThumbnail = existing?.ThumbnailObjectKey ?? $"{prefix}/thumbnail.webp";
            var targetOriginal = existing?.OriginalObjectKey ?? $"{prefix}/original";
            var originalContentType = OriginalContentType(codec.EncodedFormat);
            if (existing?.OriginalObjectKey is null)
            {
                await storage.UploadOriginalAsync(targetOriginal, sourcePath, originalContentType, cancellationToken);
                // A previously optimized copy can gain its original when the same file is uploaded again.
                if (shared && existing is not null)
                    await db.Photos.Where(p => p.UploadedByPhotographerId == photo.UploadedByPhotographerId
                            && p.ContentHash == contentHash && p.Status == "ready" && p.OriginalObjectKey == null)
                        .ExecuteUpdateAsync(update => update.SetProperty(p => p.OriginalObjectKey, targetOriginal), cancellationToken);
            }
            if (existing is null)
            {
                // Only legacy, photo-owned keys may be deleted by the failure handler.
                if (!shared) { displayKey = targetDisplay; thumbnailKey = targetThumbnail; }
                await storage.UploadImageAsync(targetDisplay, displayPath, cancellationToken);
                await storage.UploadImageAsync(targetThumbnail, thumbnailPath, cancellationToken);
            }
            var finalDisplay = targetDisplay;
            var finalThumbnail = targetThumbnail;

            photo.GalleryObjectKey = finalDisplay;
            photo.ThumbnailObjectKey = finalThumbnail;
            photo.OriginalObjectKey = targetOriginal;
            photo.ContentType = originalContentType;
            photo.ObjectKey = finalDisplay;
            if (shared) photo.ContentHash = contentHash;
            photo.UploadObjectKey = sourceObjectKey;
            photo.GallerySizeBytes = displaySize;
            photo.ThumbnailSizeBytes = thumbnailSize;
            photo.Width = displayWidth;
            photo.Height = displayHeight;
            photo.Status = "ready";
            photo.ProcessingStartedAt = null;
            photo.UpdatedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            logger.LogInformation("Processed photo {PhotoId}: {Width}x{Height}, original {OriginalBytes} bytes, gallery {GalleryBytes} bytes, thumbnail {ThumbnailBytes} bytes in {ElapsedMs} ms",
                photo.Id, displayWidth, displayHeight, photo.SizeBytes, displaySize, thumbnailSize, timer.ElapsedMilliseconds);
            try
            {
                if (sourceObjectKey != targetOriginal)
                    await storage.DeleteObjectAsync(sourceObjectKey, cancellationToken);
                photo.UploadObjectKey = null;
                photo.UpdatedAt = DateTimeOffset.UtcNow;
                await db.SaveChangesAsync(cancellationToken);
                logger.LogInformation("Deleted temporary source image for photo {PhotoId}", photo.Id);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogWarning(exception, "Could not immediately delete temporary source image for photo {PhotoId}; background cleanup will retry", photo.Id);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception exception)
        {
            await TryDeleteVariantAsync(displayKey, photoId, cancellationToken);
            await TryDeleteVariantAsync(thumbnailKey, photoId, cancellationToken);
            await using var scope = scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<MomentBeeDbContext>();
            var photo = await db.Photos.SingleOrDefaultAsync(x => x.Id == photoId && x.Status == inProgressStatus, CancellationToken.None);
            if (photo is not null)
            {
                if (!claim.IsLegacyReadyPhoto)
                    photo.Status = exception is InvalidDataException || photo.ProcessingAttempts >= MaxAttempts ? "failed" : "uploaded";
                photo.ProcessingStartedAt = null;
                photo.UpdatedAt = DateTimeOffset.UtcNow;
                await db.SaveChangesAsync(CancellationToken.None);
            }
            logger.LogError(exception, "Failed to process photo {PhotoId}; attempt {Attempt}", photoId, photo?.ProcessingAttempts);
        }
        finally
        {
            TryDeleteFile(sourcePath);
            TryDeleteFile(displayPath);
            TryDeleteFile(thumbnailPath);
        }
    }

    internal static Task<int> LockPhotoAssetsAsync(MomentBeeDbContext db, Guid photographerId, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({photographerId.ToString()}, 0))", ct);

    private static string OriginalContentType(SKEncodedImageFormat format) => format switch
    {
        SKEncodedImageFormat.Jpeg => "image/jpeg",
        SKEncodedImageFormat.Png => "image/png",
        _ => "image/webp"
    };

    private async Task CleanupUnneededR2ObjectsAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MomentBeeDbContext>();
        var now = DateTimeOffset.UtcNow;
        var duplicates = await db.Photos.Where(x => x.Status == "duplicate" && x.UploadObjectKey != null)
            .OrderBy(x => x.UpdatedAt).Take(10).ToListAsync(cancellationToken);
        foreach (var photo in duplicates)
        {
            try
            {
                await storage.DeleteObjectAsync(photo.UploadObjectKey!, cancellationToken);
                photo.UploadObjectKey = null;
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            { logger.LogWarning(exception, "Could not remove duplicate temporary upload {PhotoId}", photo.Id); }
        }
        // Keep the short-lived status receipt long enough for clients to observe it.
        await db.Photos.Where(x => x.Status == "duplicate" && x.UploadObjectKey == null && x.UpdatedAt < now.AddDays(-1))
            .ExecuteDeleteAsync(cancellationToken);
        var abandonedUploads = await db.Photos
            .Where(x => x.Status == "uploading" && x.UploadObjectKey != null && x.UpdatedAt < now.AddMinutes(-30))
            .OrderBy(x => x.UpdatedAt).Take(10).ToListAsync(cancellationToken);

        foreach (var photo in abandonedUploads)
        {
            try
            {
                await storage.DeleteObjectAsync(photo.UploadObjectKey!, cancellationToken);
                photo.UploadObjectKey = null;
                photo.Status = "failed";
                photo.UpdatedAt = now;
                await db.SaveChangesAsync(cancellationToken);
                logger.LogInformation("Removed abandoned temporary upload for photo {PhotoId}", photo.Id);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogWarning(exception, "Could not remove abandoned temporary upload for photo {PhotoId}", photo.Id);
            }
        }

        var completedPhotos = await db.Photos
            .Where(x => x.Status == "ready" && x.GalleryObjectKey != null
                && (x.UploadObjectKey != null || x.ObjectKey != x.GalleryObjectKey))
            .OrderBy(x => x.UpdatedAt).Take(10).ToListAsync(cancellationToken);
        foreach (var photo in completedPhotos)
        {
            var unusedKey = photo.UploadObjectKey ?? (photo.ObjectKey != photo.GalleryObjectKey ? photo.ObjectKey : null);
            if (unusedKey is null) continue;
            try
            {
                if (unusedKey != photo.OriginalObjectKey)
                    await storage.DeleteObjectAsync(unusedKey, cancellationToken);
                if (photo.ObjectKey == unusedKey) photo.ObjectKey = photo.GalleryObjectKey!;
                if (photo.UploadObjectKey == unusedKey) photo.UploadObjectKey = null;
                photo.UpdatedAt = DateTimeOffset.UtcNow;
                await db.SaveChangesAsync(cancellationToken);
                logger.LogInformation("Deleted temporary or retained original for photo {PhotoId}; gallery copy is {GalleryObjectKey}", photo.Id, photo.GalleryObjectKey);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogWarning(exception, "Could not delete temporary or retained original for photo {PhotoId}", photo.Id);
            }
        }

        var failedPhotosWithOriginals = await db.Photos
            .Where(x => x.Status == "failed" && x.UploadObjectKey == null && x.GalleryObjectKey == null
                && EF.Functions.Like(x.ObjectKey, "%/original"))
            .OrderBy(x => x.UpdatedAt).Take(10).ToListAsync(cancellationToken);
        foreach (var photo in failedPhotosWithOriginals)
        {
            try
            {
                await storage.DeleteObjectAsync(photo.ObjectKey, cancellationToken);
                photo.ObjectKey = $"events/{photo.EventId:N}/photos/{photo.Id:N}/display.webp";
                photo.UpdatedAt = DateTimeOffset.UtcNow;
                await db.SaveChangesAsync(cancellationToken);
                logger.LogInformation("Deleted retained original for failed photo {PhotoId}", photo.Id);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogWarning(exception, "Could not delete retained original for failed photo {PhotoId}", photo.Id);
            }
        }

        var failedTemporaryUploads = await db.Photos
            .Where(x => x.Status == "failed" && x.UploadObjectKey != null)
            .OrderBy(x => x.UpdatedAt).Take(10).ToListAsync(cancellationToken);
        foreach (var photo in failedTemporaryUploads)
        {
            try
            {
                await storage.DeleteObjectAsync(photo.UploadObjectKey!, cancellationToken);
                photo.UploadObjectKey = null;
                photo.UpdatedAt = DateTimeOffset.UtcNow;
                await db.SaveChangesAsync(cancellationToken);
                logger.LogInformation("Deleted temporary upload for failed photo {PhotoId}", photo.Id);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogWarning(exception, "Could not delete temporary upload for failed photo {PhotoId}", photo.Id);
            }
        }
    }

    internal static long EncodeVariant(SKBitmap source, SKEncodedOrigin orientation, string outputPath, int maxEdge, int quality)
    {
        var (orientedWidth, orientedHeight) = GetOrientedSize(source.Width, source.Height, orientation);
        var scale = Math.Min(1d, maxEdge / (double)Math.Max(orientedWidth, orientedHeight));
        var width = Math.Max(1, (int)Math.Round(orientedWidth * scale));
        var height = Math.Max(1, (int)Math.Round(orientedHeight * scale));
        using var colorSpace = SKColorSpace.CreateSrgb();
        var outputInfo = new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul, colorSpace);
        using var output = new SKBitmap(outputInfo);
        using (var canvas = new SKCanvas(output))
        {
            canvas.Clear(SKColors.Transparent);
            canvas.SetMatrix(CreateTransform(orientation, source.Width, source.Height, scale));
            var sourceRect = new SKRect(0, 0, source.Width, source.Height);
            canvas.DrawBitmap(source, sourceRect, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
            canvas.Flush();
        }

        using var encoded = output.Encode(SKEncodedImageFormat.Webp, quality)
            ?? throw new InvalidDataException("WebP encoding failed for this image.");
        File.WriteAllBytes(outputPath, encoded.ToArray());
        return new FileInfo(outputPath).Length;
    }

    internal static SKMatrix CreateTransform(SKEncodedOrigin orientation, int width, int height, double scale)
    {
        var (a, b, c, d, e, f) = orientation switch
        {
            SKEncodedOrigin.TopRight => (-1f, 0f, (float)width, 0f, 1f, 0f),
            SKEncodedOrigin.BottomRight => (-1f, 0f, (float)width, 0f, -1f, (float)height),
            SKEncodedOrigin.BottomLeft => (1f, 0f, 0f, 0f, -1f, (float)height),
            SKEncodedOrigin.LeftTop => (0f, 1f, 0f, 1f, 0f, 0f),
            SKEncodedOrigin.RightTop => (0f, -1f, (float)height, 1f, 0f, 0f),
            SKEncodedOrigin.RightBottom => (0f, -1f, (float)height, -1f, 0f, (float)width),
            SKEncodedOrigin.LeftBottom => (0f, 1f, 0f, -1f, 0f, (float)width),
            _ => (1f, 0f, 0f, 0f, 1f, 0f)
        };
        var factor = (float)scale;
        return new SKMatrix(a * factor, b * factor, c * factor, d * factor, e * factor, f * factor, 0, 0, 1);
    }

    internal static (int Width, int Height) GetOrientedSize(int width, int height, SKEncodedOrigin orientation) =>
        orientation is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom
            ? (height, width)
            : (width, height);

    private async Task TryDeleteVariantAsync(string? key, Guid photoId, CancellationToken cancellationToken)
    {
        if (key is null) return;
        try { await storage.DeleteObjectAsync(key, cancellationToken); }
        catch (Exception exception) { logger.LogWarning(exception, "Could not remove partial image derivative for photo {PhotoId}", photoId); }
    }

    private void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception exception) { logger.LogWarning(exception, "Could not remove temporary photo processing file {Path}", path); }
    }
}
