using System.Security.Cryptography;
using System.Text;
using SkiaSharp;
using Microsoft.Extensions.Caching.Memory;

namespace MomentBee.Api.Storage;

public sealed class GuestWatermarkService(R2PhotoStorage storage) : IDisposable
{
    private readonly SemaphoreSlim rendering = new(4, 4);
    private readonly SemaphoreSlim originalRendering = new(1, 1);
    private readonly MemoryCache knownObjects = new(new MemoryCacheOptions { SizeLimit = 20_000 });
    private static readonly Lazy<SKTypeface> WatermarkTypeface = new(() =>
    {
        using var stream = typeof(GuestWatermarkService).Assembly.GetManifestResourceStream("MomentBee.WatermarkFont.ttf")
            ?? throw new InvalidOperationException("Watermark font resource is missing.");
        return SKTypeface.FromStream(stream) ?? throw new InvalidOperationException("Watermark font could not be loaded.");
    });

    public async Task<string> GetOrCreateAsync(Guid eventId, Guid photoId, string sourceKey, string text, string variant, CancellationToken ct)
    {
        // Bump this version when watermark styling changes so cached images are regenerated.
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("v3-small-script-corners:" + text)))[..24].ToLowerInvariant();
        var key = $"events/{eventId:N}/watermarks/{hash}/{photoId:N}/{variant}.webp";
        if (knownObjects.TryGetValue(key, out _)) return key;
        var gate = variant == "original" ? originalRendering : rendering;
        await gate.WaitAsync(ct);
        try
        {
            if (knownObjects.TryGetValue(key, out _)) return key;
            if (await storage.GetMetadataAsync(key, ct) is not null)
            {
                Remember(key);
                return key;
            }
            var metadata = await storage.GetMetadataAsync(sourceKey, ct);
            if (metadata is null || metadata.SizeBytes is < 1 or > 25 * 1024 * 1024)
                throw new InvalidDataException("Watermark source is unavailable or too large.");
            using var input = new MemoryStream();
            await storage.CopyObjectToAsync(sourceKey, input, ct);
            input.Position = 0;
            using var codec = SKCodec.Create(input);
            if (codec is null || codec.Info.Width < 1 || codec.Info.Height < 1 ||
                (long)codec.Info.Width * codec.Info.Height > (variant == "original" ? 50_000_000 : 16_000_000))
                throw new InvalidDataException("Watermark source dimensions are invalid.");
            using var decoded = SKBitmap.Decode(codec) ?? throw new InvalidDataException("Could not decode watermark source.");
            using var oriented = variant == "original" && codec.EncodedOrigin != SKEncodedOrigin.TopLeft
                ? OrientOriginal(decoded, codec.EncodedOrigin) : null;
            var bitmap = oriented ?? decoded;
            using var canvas = new SKCanvas(bitmap);
            using var font = new SKFont(WatermarkTypeface.Value, Math.Max(10, bitmap.Width * .04f));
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
                canvas.DrawLine(x + offset, y + direction * arm + offset, x + offset, y + offset, lineShadow);
                canvas.DrawLine(x + offset, y + offset, x + direction * arm + offset, y + offset, lineShadow);
                canvas.DrawLine(x, y + direction * arm, x, y, line);
                canvas.DrawLine(x, y, x + direction * arm, y, line);
            }
            DrawCorner(inset, inset, 1);
            DrawCorner(bitmap.Width - inset, bitmap.Height - inset, -1);
            canvas.Flush();
            using var encoded = bitmap.Encode(SKEncodedImageFormat.Webp, 88)
                ?? throw new InvalidDataException("Could not encode watermark.");
            await storage.UploadWebpAsync(key, encoded.ToArray(), ct);
            Remember(key);
            return key;
        }
        finally { gate.Release(); }
    }

    private static SKBitmap OrientOriginal(SKBitmap source, SKEncodedOrigin orientation)
    {
        var (width, height) = PhotoProcessingWorker.GetOrientedSize(source.Width, source.Height, orientation);
        var result = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(result);
        canvas.Clear(SKColors.Transparent);
        canvas.SetMatrix(PhotoProcessingWorker.CreateTransform(orientation, source.Width, source.Height, 1));
        canvas.DrawBitmap(source, new SKRect(0, 0, source.Width, source.Height), new SKSamplingOptions(SKFilterMode.Nearest));
        canvas.Flush();
        return result;
    }
    private void Remember(string key) => knownObjects.Set(key, true, new MemoryCacheEntryOptions
    {
        Size = 1,
        AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(2)
    });

    public void Dispose()
    {
        knownObjects.Dispose();
        rendering.Dispose();
        originalRendering.Dispose();
    }
}

