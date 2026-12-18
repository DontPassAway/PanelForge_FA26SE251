using PanelForge.AI.Contracts;
using SkiaSharp;

namespace PanelForge.AI.Gateway;

/// <summary>Gateway demo Development. Chỉ dùng dữ liệu mẫu nhúng, không gọi nhà cung cấp.</summary>
public sealed class FakeImageGenerator : IImageGenerator
{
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
        using var shader = SKShader.CreateBitmap(tile, SKShaderTileMode.Repeat, SKShaderTileMode.Repeat);
        using var paint = new SKPaint { Shader = shader };
        canvas.DrawPaint(paint);

        // Dấu riêng cho mỗi lượt để kho tài sản không gộp hai ảnh demo theo SHA-256.
        var stamp = Guid.NewGuid().ToByteArray();
        for (var i = 0; i < stamp.Length; i++)
            bitmap.SetPixel(i, 0, new SKColor(stamp[i], stamp[i], stamp[i]));

        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return Task.FromResult(ImageGen.Ok(started, png.ToArray(), "image/png", 100, 200));
    }
}
