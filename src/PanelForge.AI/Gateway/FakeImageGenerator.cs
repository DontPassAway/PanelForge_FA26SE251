using PanelForge.AI.Contracts;
using SkiaSharp;

namespace PanelForge.AI.Gateway;

/// <summary>Gateway demo Development. Chỉ dùng dữ liệu mẫu nhúng, không gọi nhà cung cấp.</summary>
public sealed class FakeImageGenerator : IImageGenerator
{
    private static int lastOffset = -1;

    public Task<ImageGenResponse> GenerateAsync(ImageGenRequest req, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var started = DateTime.UtcNow;
        var sample = req.Tool switch
        {
            "TextToImage" => "Pencil",
            "LineArt" => "Ink",
            "FlatColor" => "Color",
            _ => "Default"
        };
        using var stream = typeof(FakeImageGenerator).Assembly
            .GetManifestResourceStream($"PanelForge.AI.SampleData.{sample}.png")
            ?? throw new InvalidOperationException("Thiếu ảnh mẫu demo.");
        using var tile = SKBitmap.Decode(stream);
        var ratio = req.Provider == ImageProviders.Gemini
            ? ImageAspect.Ratio(ImageAspect.ForGemini(req.AspectRatio) ?? "1:1", ':')
            : ImageAspect.Ratio(ImageAspect.ForOpenAi(req.AspectRatio) ?? "1024x1024", 'x');
        const int edge = 1536;
        var width = (int)Math.Round(edge * Math.Min(1, ratio));
        var height = (int)Math.Round(edge / Math.Max(1, ratio));
        using var bitmap = new SKBitmap(width, height);
        using var canvas = new SKCanvas(bitmap);
        // Dịch cả lát mẫu để phần trong ô vẫn khác sau khi ép khung hoặc vá panel.
        int offset;
        do
        {
            offset = Random.Shared.Next(tile.Width * tile.Height);
        } while (Interlocked.Exchange(ref lastOffset, offset) == offset);
        var matrix = SKMatrix.CreateTranslation(offset % tile.Width, offset / tile.Width);
        using var shader = SKShader.CreateBitmap(tile, SKShaderTileMode.Repeat, SKShaderTileMode.Repeat, matrix);
        using var paint = new SKPaint { Shader = shader };
        canvas.DrawPaint(paint);

        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return Task.FromResult(ImageGen.Ok(started, png.ToArray(), "image/png", 100, 200));
    }
}
