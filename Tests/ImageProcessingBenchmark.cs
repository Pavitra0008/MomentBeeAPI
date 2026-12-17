using System.Diagnostics;
using MomentBee.Api.Storage;
using SkiaSharp;
using Xunit;
using Xunit.Abstractions;

namespace MomentBee.Tests;

public sealed class BenchmarkFactAttribute : FactAttribute
{
    public BenchmarkFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("MOMENTBEE_IMAGE_BENCHMARK") != "1")
            Skip = "Set MOMENTBEE_IMAGE_BENCHMARK=1 to run the synthetic image benchmark.";
    }
}

public sealed class ImageProcessingBenchmark(ITestOutputHelper output)
{
    [BenchmarkFact]
    public void EncodeBatchOfDisplayAndThumbnailVariants()
    {
        var directory = Directory.CreateTempSubdirectory("momentbee-benchmark-");
        var display = Path.Combine(directory.FullName, "display.webp");
        var thumbnail = Path.Combine(directory.FullName, "thumbnail.webp");
        try
        {
            using var source = new SKBitmap(4000, 3000);
            using (var canvas = new SKCanvas(source))
            {
                canvas.Clear(SKColors.CornflowerBlue);
                using var paint = new SKPaint { IsAntialias = true };
                var random = new Random(42);
                for (int i = 0; i < 12000; i++)
                {
                    paint.Color = new SKColor((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256));
                    canvas.DrawCircle(random.Next(4000), random.Next(3000), random.Next(2, 35), paint);
                }
            }
            var timer = Stopwatch.StartNew();
            long bytes = 0;
            for (int i = 0; i < 12; i++)
            {
                bytes += PhotoProcessingWorker.EncodeVariant(source, SKEncodedOrigin.TopLeft, display, 2560, 88);
                bytes += PhotoProcessingWorker.EncodeVariant(source, SKEncodedOrigin.TopLeft, thumbnail, 800, 82);
            }
            timer.Stop();
            Assert.True(bytes > 0);
            output.WriteLine($"12 synthetic 12MP images, two variants each: {timer.ElapsedMilliseconds} ms, average {bytes / 12} bytes per pair.");
        }
        finally
        {
            if (File.Exists(display)) File.Delete(display);
            if (File.Exists(thumbnail)) File.Delete(thumbnail);
            directory.Delete();
        }
    }
}
