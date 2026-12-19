using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MomentBee.Api.Data;
using MomentBee.Api.Storage;

namespace MomentBee.Api.Controllers;

[ApiController]
[AllowAnonymous]
[Route("api/gallery/{token}/photos/{photoId:guid}/watermarked")]
public sealed class GuestWatermarkController(
    MomentBeeDbContext db, R2PhotoStorage storage, GuestWatermarkService watermarks,
    ILogger<GuestWatermarkController> logger) : ControllerBase
{
    [HttpGet("{variant}")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Get(string token, Guid photoId, string variant, [FromQuery] bool download, CancellationToken ct)
    {
        if (token.Length is < 32 or > 128 || variant is not ("display" or "thumbnail" or "original")) return NotFound();
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
        var now = DateTimeOffset.UtcNow;
        var photo = await db.Photos.AsNoTracking()
            .Where(p => p.Id == photoId && p.Status == "ready" && p.Event.Status == "active" && p.Event.GuestGalleryEnabled
                && p.Event.AccessLinks.Any(l => l.TokenHash == hash && l.RevokedAt == null && (l.ExpiresAt == null || l.ExpiresAt > now)
                    && (l.FolderId == null || l.FolderId == p.FolderId))
                && p.Event.Photographer.WatermarkEnabled)
            .Select(p => new
            {
                p.EventId, p.ObjectKey, p.GalleryObjectKey, p.ThumbnailObjectKey, p.OriginalObjectKey, p.OriginalFilename,
                Text = p.Event.Photographer.WatermarkText ?? p.Event.Photographer.StudioName ?? p.Event.Photographer.DisplayName
            }).SingleOrDefaultAsync(ct);
        if (photo is null) return NotFound();
        if (!storage.IsConfigured) return StatusCode(503);
        try
        {
            if (variant == "original" && (!download || photo.OriginalObjectKey is null)) return NotFound();
            var source = variant == "original" ? photo.OriginalObjectKey!
                : variant == "thumbnail" ? photo.ThumbnailObjectKey ?? photo.GalleryObjectKey ?? photo.ObjectKey
                : photo.GalleryObjectKey ?? photo.ObjectKey;
            var key = await watermarks.GetOrCreateAsync(photo.EventId, photoId, source, photo.Text, variant, ct);
            var filename = download ? Path.ChangeExtension(Path.GetFileName((photo.OriginalFilename ?? $"photo-{photoId:N}").Replace('\\', '/')), ".webp") : null;
            return Redirect(storage.CreateDownloadUrl(key, filename, download ? "image/webp" : null));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Could not render guest watermark for photo {PhotoId}", photoId);
            return StatusCode(503, new { error = "The watermarked photo is temporarily unavailable." });
        }
    }

    internal static string BuildUrl(string token, Guid photoId, string variant, bool download = false) =>
        $"/api/gallery/{Uri.EscapeDataString(token)}/photos/{photoId}/watermarked/{variant}" + (download ? "?download=true" : "");
}
