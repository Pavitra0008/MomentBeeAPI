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
        // Include the design version so previously cached watermarks are regenerated.
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("v2-script-corners:" + text)))[..24].ToLowerInvariant();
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
            using var font = new SKFont(WatermarkTypeface.Value, Math.Max(12, bitmap.Width * .07f));
            using var foreground = new SKPaint { Color = SKColors.White.WithAlpha(210), IsAntialias = true };
            using var shadow = new SKPaint { Color = SKColors.Black.WithAlpha(155), IsAntialias = true };
            float inset = Math.Max(5, Math.Min(bitmap.Width, bitmap.Height) * .025f);
            float padding = inset * 1.7f;
            float width = font.MeasureText(text);
            float maxWidth = bitmap.Width * .72f;
            if (width > maxWidth && width > 0)
            {
                font.Size *= maxWidth / width;
                width = font.MeasureText(text);
            }
            var metrics = font.Metrics;
            float topBaseline = padding - metrics.Ascent;
            float bottomBaseline = bitmap.Height - padding - metrics.Descent;
            float bottomX = bitmap.Width - padding - width;
            float offset = Math.Max(1, font.Size / 30);
            void DrawLabel(float x, float y)
            {
                canvas.DrawText(text, x + offset, y + offset, SKTextAlign.Left, font, shadow);
                canvas.DrawText(text, x, y, SKTextAlign.Left, font, foreground);
            }
            DrawLabel(padding, topBaseline);
            DrawLabel(bottomX, bottomBaseline);

            using var line = new SKPaint { Color = SKColors.White.WithAlpha(210), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = Math.Max(1, inset / 4), StrokeCap = SKStrokeCap.Round };
            using var lineShadow = new SKPaint { Color = SKColors.Black.WithAlpha(145), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = line.StrokeWidth + offset, StrokeCap = SKStrokeCap.Round };
            float arm = Math.Min(Math.Min(bitmap.Width, bitmap.Height) * .16f, 100);
            void DrawCorner(float x, float y, float direction)
            {
                using var path = new SKPath();
                path.MoveTo(x, y + direction * arm);
                path.LineTo(x, y);
                path.LineTo(x + direction * arm, y);
                canvas.DrawPath(path, lineShadow);
                canvas.DrawPath(path, line);
            }
            DrawCorner(inset, inset, 1);
            DrawCorner(bitmap.Width - inset, bitmap.Height - inset, -1);
            canvas.Flush();
            using var encoded = bitmap.Encode(SKEncodedImageFormat.Webp, 88)
                ?? throw new InvalidDataException("Could not encode watermark.");
            await storage.UploadWebpAsync(key, encoded.ToArray(), ct);
            return key;
        }
        finally { rendering.Release(); }
    }
}

