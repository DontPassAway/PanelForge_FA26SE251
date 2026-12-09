using PanelForge.Application.Common.Interfaces.Services;
using SkiaSharp;

namespace PanelForge.Infrastructure.Exports;

public sealed class SkiaImageThumbnailer : IImageThumbnailer
{
    public byte[]? CreateWebp(Stream source, int maxWidth)
    {
        var bytes = ReadAll(source);
        if (!SkiaDecodeGuard.WithinLimit(bytes)) return null;
        using var original = SKBitmap.Decode(bytes);
        if (original is null) return null;

        var width = Math.Min(maxWidth, original.Width);
        var height = Math.Max(1, (int)Math.Round(original.Height * (double)width / original.Width));
        using var resized = original.Resize(new SKImageInfo(width, height), new SKSamplingOptions(SKCubicResampler.Mitchell));
        using var image = SKImage.FromBitmap(resized ?? original);
        using var data = image.Encode(SKEncodedImageFormat.Webp, 80);
        return data?.ToArray();
    }

    public double? ColorFraction(Stream source)
    {
        var bytes = ReadAll(source);
        if (!SkiaDecodeGuard.WithinLimit(bytes)) return null;
        using var original = SKBitmap.Decode(bytes);
        if (original is null) return null;
        // Thu về ~128px cạnh rộng là đủ để đếm, khỏi duyệt ảnh 1024²
        var width = Math.Min(128, original.Width);
        var height = Math.Max(1, (int)Math.Round(original.Height * (double)width / original.Width));
        using var small = original.Resize(new SKImageInfo(width, height, SKColorType.Rgba8888), new SKSamplingOptions(SKFilterMode.Linear));
        var bmp = small ?? original;
        int colored = 0, total = 0;
        for (var y = 0; y < bmp.Height; y++)
            for (var x = 0; x < bmp.Width; x++)
            {
                var c = bmp.GetPixel(x, y);
                if (c.Alpha < 128) continue;
                total++;
                var max = Math.Max(c.Red, Math.Max(c.Green, c.Blue));
                var min = Math.Min(c.Red, Math.Min(c.Green, c.Blue));
                // ponytail: ngưỡng chroma cố định 60/255; phác chì ngả sepia đậm có thể vượt, chỉnh nếu báo nhầm
                if (max - min > 60) colored++;
            }
        return total == 0 ? 0 : (double)colored / total;
    }

    private static byte[] ReadAll(Stream source)
    {
        if (source is MemoryStream ms && ms.Position == 0) return ms.ToArray();
        using var copy = new MemoryStream();
        source.CopyTo(copy);
        return copy.ToArray();
    }
}
