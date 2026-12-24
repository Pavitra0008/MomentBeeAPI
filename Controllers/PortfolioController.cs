using System.Net.Mail;
using System.Text.Json;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MomentBee.Api.Data;
using MomentBee.Api.Data.Entities;
using MomentBee.Api.Storage;
using SkiaSharp;

namespace MomentBee.Api.Controllers;

[ApiController]
[Route("api/portfolio")]
public sealed class PortfolioController(MomentBeeDbContext db, R2PhotoStorage storage) : ControllerBase
{
    public sealed record UpdateRequest(string? Name, string? Bio, string? ContactEmail, string? Location,
        bool Published, Guid[]? PhotoIds, int? CoverX = null, int? CoverY = null, string? Layout = null,
        StudioDetails? Details = null, string? WhatsAppNumber = null);
    public sealed record StudioPackage(string Name, string? Price, string? Description);
    public sealed record StudioReview(string Author, string Quote, string? Context);
    public sealed record StudioDetails(string? Tagline, string[]? Highlights, StudioPackage[]? Packages, StudioReview[]? Reviews);
    private static readonly JsonSerializerOptions DetailsJson = new(JsonSerializerDefaults.Web);
    private static StudioDetails? ReadDetails(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<StudioDetails>(json, DetailsJson); }
        catch (JsonException) { return null; }
    }
    public sealed record PortfolioImage(Guid Id, string? Name, string Url, string ThumbnailUrl);
    private Guid? OwnerId => Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub"), out var id) ? id : null;

    [Authorize]
    [HttpGet("mine")]
    public async Task<IActionResult> Mine(CancellationToken ct)
    {
        if (OwnerId is not Guid id) return Unauthorized();
        var owner = await db.Photographers.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
        if (owner is null) return NotFound();
        var selected = await db.PortfolioPhotos.AsNoTracking().Where(x => x.PhotographerId == id && x.Photo.Event.PhotographerId == id && x.Photo.Status == "ready" && x.Photo.Event.Status != "deleted" && x.Photo.Event.Status != "deleting")
            .OrderBy(x => x.Position).Select(x => new { x.Photo.Id, x.Photo.OriginalFilename, x.Photo.ObjectKey,
                x.Photo.GalleryObjectKey, x.Photo.ThumbnailObjectKey }).ToArrayAsync(ct);
        var uploads = await db.PortfolioUploads.AsNoTracking().Where(x => x.PhotographerId == id).OrderBy(x => x.CreatedAt).ToListAsync(ct);
        return Ok(new { owner.Id, name = owner.PortfolioName ?? owner.StudioName ?? owner.DisplayName,
            bio = owner.PortfolioBio, contactEmail = owner.PortfolioContactEmail, location = owner.PortfolioLocation,
            whatsappNumber = owner.PortfolioWhatsAppNumber,
            published = owner.PortfolioPublished, details = ReadDetails(owner.PortfolioDetailsJson), layout = owner.PortfolioLayout, coverX = owner.PortfolioCoverX, coverY = owner.PortfolioCoverY, photoIds = (await db.PortfolioPhotos.AsNoTracking().Where(x => x.PhotographerId == id).Select(x => new { x.PhotoId, x.Position }).ToListAsync(ct)).Where(x => selected.Any(p => p.Id == x.PhotoId)).Select(x => new { Id = x.PhotoId, x.Position }).Concat(uploads.Where(x => x.Position.HasValue).Select(x => new { x.Id, Position = x.Position!.Value })).OrderBy(x => x.Position).Select(x => x.Id).ToArray(),
            uploads = storage.IsConfigured ? uploads.Select(x => Image(x.Id, x.Name, x.ObjectKey, x.ObjectKey, x.ThumbnailKey)).ToArray() : [],
            photos = storage.IsConfigured ? selected.Select(x => Image(x.Id, x.OriginalFilename, x.ObjectKey, x.GalleryObjectKey, x.ThumbnailObjectKey)).ToArray() : [] });
    }

    [Authorize]
    [HttpPost("mine/uploads")]
    [RequestSizeLimit(11 * 1024 * 1024)]
    public async Task<IActionResult> Upload(IFormFile file, CancellationToken ct)
    {
        if (OwnerId is not Guid id) return Unauthorized();
        if (!storage.IsConfigured) return StatusCode(503, new { error = "Photo storage is unavailable." });
        if (file.Length is < 1 or > 10 * 1024 * 1024) return BadRequest(new { error = "Choose an image up to 10 MB." });
        if (await db.PortfolioUploads.CountAsync(x => x.PhotographerId == id, ct) >= 30)
            return BadRequest(new { error = "Your direct upload library is full (30 images)." });
        using var stream = file.OpenReadStream();
        using var codec = SKCodec.Create(stream);
        if (codec is null || codec.EncodedFormat is not (SKEncodedImageFormat.Png or SKEncodedImageFormat.Jpeg or SKEncodedImageFormat.Webp)
            || codec.Info.Width < 1 || codec.Info.Height < 1 || (long)codec.Info.Width * codec.Info.Height > 40_000_000
            || codec.Info.Width > 12000 || codec.Info.Height > 12000)
            return BadRequest(new { error = "Choose a valid JPEG, PNG or WebP image within 40 megapixels." });
        using var bitmap = SKBitmap.Decode(codec);
        if (bitmap is null) return BadRequest(new { error = "The image could not be decoded." });
        byte[] Resize(int max)
        {
            var scale = Math.Min(1d, (double)max / Math.Max(bitmap.Width, bitmap.Height));
            using var output = new SKBitmap(new SKImageInfo(Math.Max(1, (int)Math.Round(bitmap.Width * scale)),
                Math.Max(1, (int)Math.Round(bitmap.Height * scale)), SKColorType.Rgba8888, SKAlphaType.Premul));
            using (var canvas = new SKCanvas(output))
            {
                canvas.Clear(SKColors.Transparent);
                canvas.DrawBitmap(bitmap, new SKRect(0, 0, output.Width, output.Height), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
            }
            using var data = output.Encode(SKEncodedImageFormat.Webp, 85);
            return data.ToArray();
        }
        var uploadId = Guid.NewGuid();
        var prefix = $"portfolios/{id:N}/{uploadId:N}";
        var upload = new PortfolioUpload { Id = uploadId, PhotographerId = id, ObjectKey = prefix + "/display.webp",
            ThumbnailKey = prefix + "/thumbnail.webp", Name = Path.GetFileName(file.FileName)[..Math.Min(200, Path.GetFileName(file.FileName).Length)] };
        var display = Resize(2400);
        var thumbnail = Resize(480);
        try
        {
            await storage.UploadWebpAsync(upload.ObjectKey, display, ct);
            await storage.UploadWebpAsync(upload.ThumbnailKey, thumbnail, ct);
            db.PortfolioUploads.Add(upload);
            await db.SaveChangesAsync(ct);
        }
        catch
        {
            await storage.DeleteObjectAsync(upload.ObjectKey, CancellationToken.None);
            await storage.DeleteObjectAsync(upload.ThumbnailKey, CancellationToken.None);
            throw;
        }
        return Ok(Image(upload.Id, upload.Name, upload.ObjectKey, upload.ObjectKey, upload.ThumbnailKey));
    }

    [Authorize]
    [HttpDelete("mine/uploads/{uploadId:guid}")]
    public async Task<IActionResult> DeleteUpload(Guid uploadId, CancellationToken ct)
    {
        if (OwnerId is not Guid id) return Unauthorized();
        if (!storage.IsConfigured) return StatusCode(503, new { error = "Photo storage is unavailable." });
        var upload = await db.PortfolioUploads.SingleOrDefaultAsync(x => x.Id == uploadId && x.PhotographerId == id, ct);
        if (upload is null) return NotFound();
        if (upload.Position.HasValue) return Conflict(new { error = "Remove this photo from your published selection and save first." });
        await storage.DeleteObjectAsync(upload.ObjectKey, ct);
        await storage.DeleteObjectAsync(upload.ThumbnailKey, ct);
        db.PortfolioUploads.Remove(upload);
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    [Authorize]
    [HttpGet("mine/photos")]
    public async Task<IActionResult> Photos([FromQuery] int page = 0, CancellationToken ct = default)
    {
        if (OwnerId is not Guid id) return Unauthorized();
        if (page is < 0 or > 100000) return BadRequest();
        if (!storage.IsConfigured) return StatusCode(503, new { error = "Photo storage is unavailable." });
        var rows = await db.Photos.AsNoTracking().Where(x => x.Event.PhotographerId == id
            && x.Event.Status != "deleted" && x.Event.Status != "deleting" && x.Status == "ready")
            .OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id)
            .Skip(page * 30).Take(31)
            .Select(x => new { x.Id, x.OriginalFilename, x.ObjectKey, x.GalleryObjectKey, x.ThumbnailObjectKey })
            .ToListAsync(ct);
        var more = rows.Count > 30;
        if (more) rows.RemoveAt(30);
        return Ok(new { items = rows.Select(x => Image(x.Id, x.OriginalFilename, x.ObjectKey, x.GalleryObjectKey, x.ThumbnailObjectKey)), hasMore = more });
    }

    [Authorize]
    [HttpPut("mine")]
    public async Task<IActionResult> Update(UpdateRequest request, CancellationToken ct)
    {
        if (OwnerId is not Guid id) return Unauthorized();
        var details = request.Details;
        if (details is not null && (details.Tagline?.Length > 240
            || (details.Highlights?.Length ?? 0) > 4 || (details.Highlights?.Any(x => string.IsNullOrWhiteSpace(x) || x.Length > 100) ?? false)
            || (details.Packages?.Length ?? 0) > 6 || (details.Packages?.Any(x => x is null || string.IsNullOrWhiteSpace(x.Name) || x.Name.Length > 100 || x.Price?.Length > 60 || x.Description?.Length > 500) ?? false)
            || (details.Reviews?.Length ?? 0) > 8 || (details.Reviews?.Any(x => x is null || string.IsNullOrWhiteSpace(x.Author) || x.Author.Length > 100 || string.IsNullOrWhiteSpace(x.Quote) || x.Quote.Length > 800 || x.Context?.Length > 120) ?? false)))
            return BadRequest(new { error = "Check the portfolio highlights, packages and reviews for missing or overly long details." });
        if (request.Layout is not null && request.Layout is not ("justified" or "masonry" or "mix" or "feed"))
            return BadRequest(new { error = "Choose a supported portfolio photo layout." });
        if (request.CoverX is < 0 or > 100 || request.CoverY is < 0 or > 100)
            return BadRequest(new { error = "Cover position must be between 0 and 100." });
        var name = request.Name?.Trim();
        var bio = request.Bio?.Trim();
        var email = request.ContactEmail?.Trim();
        var whatsAppInput = request.WhatsAppNumber?.Trim();
        var whatsAppNumber = string.IsNullOrEmpty(whatsAppInput) ? null : new string(whatsAppInput.Where(char.IsAsciiDigit).ToArray());
        var location = request.Location?.Trim();
        var ids = request.PhotoIds ?? [];
        if (string.IsNullOrWhiteSpace(name) || name.Length > 160 || bio?.Length > 1500 || email?.Length > 320
            || location?.Length > 160 || ids.Length > 30 || ids.Distinct().Count() != ids.Length)
            return BadRequest(new { error = "Enter a name and keep the portfolio within the field and photo limits." });
        if (!string.IsNullOrEmpty(email) && (!MailAddress.TryCreate(email, out var address) || address.Address != email))
            return BadRequest(new { error = "Enter a valid public contact email." });
        if (!string.IsNullOrEmpty(whatsAppInput) && (whatsAppInput.Any(c => !char.IsAsciiDigit(c) && c is not ('+' or ' ' or '-' or '(' or ')'))
            || whatsAppNumber is null || whatsAppNumber.Length is < 8 or > 15 || whatsAppNumber[0] == '0'))
            return BadRequest(new { error = "Enter a WhatsApp number with country code, using 8 to 15 digits." });
        if (request.Published && (string.IsNullOrWhiteSpace(bio) || ids.Length == 0))
            return BadRequest(new { error = "Add a description and at least one photo before publishing." });
        var owner = await db.Photographers.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (owner is null) return NotFound();
        var validCount = await db.Photos.CountAsync(x => ids.Contains(x.Id) && x.Status == "ready"
            && x.Event.PhotographerId == id && x.Event.Status != "deleted" && x.Event.Status != "deleting", ct);
        var uploads = await db.PortfolioUploads.Where(x => x.PhotographerId == id).ToListAsync(ct);
        var uploadIds = uploads.Select(x => x.Id).ToHashSet();
        if (validCount + ids.Count(uploadIds.Contains) != ids.Length) return BadRequest(new { error = "One or more selected photos are unavailable." });
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        owner.PortfolioName = name;
        owner.PortfolioBio = bio;
        owner.PortfolioContactEmail = email;
        if (request.WhatsAppNumber is not null) owner.PortfolioWhatsAppNumber = whatsAppNumber;
        owner.PortfolioLocation = location;
        owner.PortfolioLayout = request.Layout ?? owner.PortfolioLayout;
        owner.PortfolioCoverX = request.CoverX ?? owner.PortfolioCoverX;
        owner.PortfolioCoverY = request.CoverY ?? owner.PortfolioCoverY;
        owner.PortfolioDetailsJson = details is null ? null : JsonSerializer.Serialize(details, DetailsJson);
        owner.PortfolioPublished = request.Published;
        owner.UpdatedAt = DateTimeOffset.UtcNow;
        await db.PortfolioPhotos.Where(x => x.PhotographerId == id).ExecuteDeleteAsync(ct);
        foreach (var upload in uploads)
        {
            var index = Array.IndexOf(ids, upload.Id);
            upload.Position = index < 0 ? null : index;
        }
        db.PortfolioPhotos.AddRange(ids.Select((photoId, index) => new { photoId, index }).Where(x => !uploadIds.Contains(x.photoId))
            .Select(x => new PortfolioPhoto { PhotographerId = id, PhotoId = x.photoId, Position = x.index }));
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return NoContent();
    }

    [AllowAnonymous]
    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Public(Guid id, CancellationToken ct)
    {
        var owner = await db.Photographers.AsNoTracking().Where(x => x.Id == id && x.PortfolioPublished)
            .Select(x => new { x.PortfolioName, x.PortfolioBio, x.PortfolioContactEmail, x.PortfolioWhatsAppNumber, x.PortfolioLocation, x.PortfolioCoverX, x.PortfolioCoverY, x.PortfolioLayout, x.PortfolioDetailsJson })
            .SingleOrDefaultAsync(ct);
        if (owner is null) return NotFound();
        if (!storage.IsConfigured) return StatusCode(503, new { error = "Photo storage is unavailable." });
        // Only explicitly selected, still-ready photos are exposed to the public.
        var rows = await db.PortfolioPhotos.AsNoTracking().Where(x => x.PhotographerId == id
            && x.Photo.Event.PhotographerId == id && x.Photo.Status == "ready" && x.Photo.Event.Status != "deleted" && x.Photo.Event.Status != "deleting")
            .OrderBy(x => x.Position).Select(x => new { x.Photo.Id, x.Photo.OriginalFilename, x.Photo.ObjectKey,
                x.Photo.GalleryObjectKey, x.Photo.ThumbnailObjectKey }).ToListAsync(ct);
        var positions = await db.PortfolioPhotos.AsNoTracking().Where(x => x.PhotographerId == id).ToDictionaryAsync(x => x.PhotoId, x => x.Position, ct);
        var uploads = await db.PortfolioUploads.AsNoTracking().Where(x => x.PhotographerId == id && x.Position.HasValue).ToListAsync(ct);
        var images = rows.Select(x => new { Position = positions[x.Id], Image = Image(x.Id, null, x.ObjectKey, x.GalleryObjectKey, x.ThumbnailObjectKey) })
            .Concat(uploads.Select(x => new { Position = x.Position!.Value, Image = Image(x.Id, null, x.ObjectKey, x.ObjectKey, x.ThumbnailKey) }))
            .OrderBy(x => x.Position).Select(x => x.Image);
        return Ok(new { name = owner.PortfolioName, bio = owner.PortfolioBio, contactEmail = owner.PortfolioContactEmail,
            whatsappNumber = owner.PortfolioWhatsAppNumber,
            location = owner.PortfolioLocation, details = ReadDetails(owner.PortfolioDetailsJson), coverX = owner.PortfolioCoverX, coverY = owner.PortfolioCoverY, layout = owner.PortfolioLayout, photos = images });
    }

    private PortfolioImage Image(Guid id, string? name, string key, string? gallery, string? thumbnail) =>
        new(id, name, storage.CreateDownloadUrl(gallery ?? key), storage.CreateDownloadUrl(thumbnail ?? gallery ?? key));
}
