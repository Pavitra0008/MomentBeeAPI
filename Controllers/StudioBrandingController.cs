using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MomentBee.Api.Data;
using SkiaSharp;

namespace MomentBee.Api.Controllers;

[ApiController]
public sealed class StudioBrandingController(MomentBeeDbContext db) : ControllerBase
{
    public sealed record BrandingRequest(string? StudioName, string? ContactEmail, string? Website);
    public sealed record BrandingResponse(string? StudioName, string? ContactEmail, string? Website, bool HasLogo);

    private Guid? OwnerId => Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub"), out var id) ? id : null;

    [Authorize]
    [HttpGet("api/account/branding")]
    public async Task<IActionResult> Get(CancellationToken ct)
    {
        if (OwnerId is not Guid id) return Unauthorized();
        var result = await db.Photographers.AsNoTracking().Where(x => x.Id == id)
            .Select(x => new BrandingResponse(x.StudioName, x.StudioContactEmail, x.StudioWebsite, x.StudioLogo != null))
            .SingleOrDefaultAsync(ct);
        return result is null ? NotFound() : Ok(result);
    }

    [Authorize]
    [HttpPut("api/account/branding")]
    public async Task<IActionResult> Update(BrandingRequest request, CancellationToken ct)
    {
        if (OwnerId is not Guid id) return Unauthorized();
        var name = request.StudioName?.Trim();
        var email = request.ContactEmail?.Trim();
        var website = request.Website?.Trim();
        if (name?.Length > 160 || email?.Length > 320 || website?.Length > 500)
            return BadRequest(new { error = "One or more fields are too long." });
        if (!string.IsNullOrEmpty(email) && (!System.Net.Mail.MailAddress.TryCreate(email, out var address) || address.Address != email))
            return BadRequest(new { error = "Enter a valid contact email." });
        if (!string.IsNullOrEmpty(website) && (!Uri.TryCreate(website, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps || string.IsNullOrEmpty(uri.Host) || !string.IsNullOrEmpty(uri.UserInfo)))
            return BadRequest(new { error = "Enter a valid HTTPS website URL." });
        var owner = await db.Photographers.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (owner is null) return NotFound();
        owner.StudioName = string.IsNullOrEmpty(name) ? null : name;
        owner.StudioContactEmail = string.IsNullOrEmpty(email) ? null : email;
        owner.StudioWebsite = string.IsNullOrEmpty(website) ? null : website;
        owner.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        return Ok(new BrandingResponse(owner.StudioName, owner.StudioContactEmail, owner.StudioWebsite, owner.StudioLogo is not null));
    }

    [Authorize]
    [HttpPost("api/account/branding/logo")]
    [RequestSizeLimit(2 * 1024 * 1024 + 65536)]
    public async Task<IActionResult> UploadLogo(IFormFile file, CancellationToken ct)
    {
        if (OwnerId is not Guid id) return Unauthorized();
        if (file.Length is < 1 or > 2 * 1024 * 1024) return BadRequest(new { error = "Logo must be 2 MB or smaller." });
        using var stream = file.OpenReadStream();
        using var codec = SKCodec.Create(stream);
        if (codec is null || codec.EncodedFormat is not (SKEncodedImageFormat.Png or SKEncodedImageFormat.Jpeg or SKEncodedImageFormat.Webp))
            return BadRequest(new { error = "Use a PNG, JPEG or WebP logo." });
        var width = codec.Info.Width;
        var height = codec.Info.Height;
        if (width < 1 || height < 1 || width > 4096 || height > 4096 || (long)width * height > 16_000_000)
            return BadRequest(new { error = "Logo dimensions must be at most 4096 pixels per side." });
        using var bitmap = SKBitmap.Decode(codec);
        if (bitmap is null) return BadRequest(new { error = "The logo could not be decoded." });
        var scale = Math.Min(1d, 256d / Math.Max(width, height));
        using var output = new SKBitmap(new SKImageInfo(Math.Max(1, (int)Math.Round(width * scale)),
            Math.Max(1, (int)Math.Round(height * scale)), SKColorType.Rgba8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(output))
        {
            canvas.Clear(SKColors.Transparent);
            canvas.DrawBitmap(bitmap, new SKRect(0, 0, output.Width, output.Height), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        }
        using var encoded = output.Encode(SKEncodedImageFormat.Webp, 90);
        if (encoded is null) return BadRequest(new { error = "The logo could not be processed." });
        var owner = await db.Photographers.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (owner is null) return NotFound();
        owner.StudioLogo = encoded.ToArray();
        owner.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        return Ok();
    }

    [Authorize]
    [HttpDelete("api/account/branding/logo")]
    public async Task<IActionResult> DeleteLogo(CancellationToken ct)
    {
        if (OwnerId is not Guid id) return Unauthorized();
        var owner = await db.Photographers.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (owner is null) return NotFound();
        owner.StudioLogo = null;
        owner.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    [AllowAnonymous]
    [HttpGet("api/branding/{id:guid}/logo")]
    [ResponseCache(Duration = 300, Location = ResponseCacheLocation.Any)]
    public async Task<IActionResult> Logo(Guid id, CancellationToken ct)
    {
        var logo = await db.Photographers.AsNoTracking().Where(x => x.Id == id).Select(x => x.StudioLogo).SingleOrDefaultAsync(ct);
        return logo is null ? NotFound() : File(logo, "image/webp");
    }
}
