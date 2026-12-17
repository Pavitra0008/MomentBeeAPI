using System.Security.Cryptography;
using System.Text;
using SkiaSharp;

namespace MomentBee.Api.Storage;

public sealed class GuestWatermarkService(R2PhotoStorage storage)
{
    private readonly SemaphoreSlim rendering = new(4, 4);
    private static readonly Lazy<SKTypeface> WatermarkTypeface = new(() =>
    {
        using var stream = typeof(GuestWatermarkService).Assembly.GetManifestResourceStream("MomentBee.WatermarkFont.ttf")
            ?? throw new InvalidOperationException("Watermark font resource is missing.");
        return SKTypeface.FromStream(stream) ?? throw new InvalidOperationException("Watermark font could not be loaded.");
    });

    public async Task<string> GetOrCreateAsync(Guid eventId, Guid photoId, string sourceKey, string text, string variant, CancellationToken ct)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("v1:" + text)))[..24].ToLowerInvariant();
        var key = $"events/{eventId:N}/watermarks/{hash}/{photoId:N}/{variant}.webp";
        if (await storage.GetMetadataAsync(key, ct) is not null) return key;
        await rendering.WaitAsync(ct);
        try
        {
            if (await storage.GetMetadataAsync(key, ct) is not null) return key;
            var metadata = await storage.GetMetadataAsync(sourceKey, ct);
            if (metadata is null || metadata.SizeBytes is < 1 or > 25 * 1024 * 1024)
                throw new InvalidDataException("Watermark source is unavailable or too large.");
            using var input = new MemoryStream();
            await storage.CopyObjectToAsync(sourceKey, input, ct);
            input.Position = 0;
            using var codec = SKCodec.Create(input);
            if (codec is null || codec.Info.Width < 1 || codec.Info.Height < 1 ||
                (long)codec.Info.Width * codec.Info.Height > 16_000_000)
                throw new InvalidDataException("Watermark source dimensions are invalid.");
            using var bitmap = SKBitmap.Decode(codec) ?? throw new InvalidDataException("Could not decode watermark source.");
            using var canvas = new SKCanvas(bitmap);
            var typeface = WatermarkTypeface.Value;
            using var font = new SKFont(typeface, Math.Max(12, bitmap.Width * .035f));
            using var foreground = new SKPaint { Color = SKColors.White.WithAlpha(175), IsAntialias = true };
            using var shadow = new SKPaint { Color = SKColors.Black.WithAlpha(135), IsAntialias = true };
            var margin = Math.Max(8, bitmap.Width * .025f);
            var width = font.MeasureText(text);
            if (width > bitmap.Width - 2 * margin)
            {
                font.Size *= (bitmap.Width - 2 * margin) / width;
                width = font.MeasureText(text);
            }
            var x = bitmap.Width - margin - width;
            var y = bitmap.Height - margin;
            canvas.DrawText(text, x + 1, y + 1, SKTextAlign.Left, font, shadow);
            canvas.DrawText(text, x, y, SKTextAlign.Left, font, foreground);
            canvas.Flush();
            using var encoded = bitmap.Encode(SKEncodedImageFormat.Webp, 88)
                ?? throw new InvalidDataException("Could not encode watermark.");
            await storage.UploadWebpAsync(key, encoded.ToArray(), ct);
            return key;
        }
        finally { rendering.Release(); }
    }
}