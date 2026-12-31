using System.Text.Json;
using FluentAssertions;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiImages.Common;
using PanelForge.Infrastructure.Exports;
using SkiaSharp;
using Xunit;

namespace PanelForge.UnitTests.Infrastructure;

public class SkiaPageFrameRendererTests
{
    private readonly IPageFrameRenderer _renderer = new SkiaPageFrameRenderer();
    private static readonly PageSlot Left = new(Guid.NewGuid(), 1, 0.05, 0.1, 0.4, 0.8);
    private static readonly PageSlot Right = new(Guid.NewGuid(), 2, 0.55, 0.1, 0.4, 0.8);
    private static readonly PageGeometry Page = new(600, 400, new(600, 600), [Left, Right]);

    private static byte[] Image(int width, int height, SKColor color, Action<SKBitmap>? draw = null)
    {
        using var bmp = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        bmp.Erase(color);
        draw?.Invoke(bmp);
        using var pixels = bmp.PeekPixels();
        using var data = pixels.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static CanvasTransform RoundTrip(CanvasTransform fit) =>
        JsonSerializer.Deserialize<CanvasTransform>(JsonSerializer.Serialize(fit))!;

    [Fact]
    public void Guide_centers_the_page_and_draws_only_inward_black_borders()
    {
        var (png, transform) = _renderer.RenderGuide(Page, Page.Canvas);
        transform.Y.Should().BeApproximately(1.0 / 6, 1e-9);
        transform.H.Should().BeApproximately(2.0 / 3, 1e-9);
        using var guide = SKBitmap.Decode(png);
        CheckPage(guide, 100, SKColors.White);
        var (wide, fit) = _renderer.RenderGuide(Page, new(800, 400));
        fit.X.Should().Be(0.125);
        using var wideGuide = SKBitmap.Decode(wide);
        wideGuide.GetPixel(129, 40).Should().Be(SKColors.White);
        wideGuide.GetPixel(130, 40).Should().Be(SKColors.Black);
    }

    [Fact]
    public void Both_edges_are_rounded_independently_before_the_inward_border()
    {
        var slot = new PageSlot(Guid.NewGuid(), 1, 0.101, 0.101, 0.601, 0.601);
        var geometry = new PageGeometry(400, 400, new(400, 400), [slot]);
        PageGeometry.PixelEdges(slot, 400, 400).Should().Be((40, 40, 281, 281));
        var fit = _renderer.RenderGuide(geometry, geometry.Canvas).Transform;
        using var page = SKBitmap.Decode(_renderer.Enforce(Image(400, 400, SKColors.Red), geometry, fit).Png);
        page.GetPixel(278, 278).Should().Be(SKColors.Red);
        page.GetPixel(279, 279).Should().Be(SKColors.Black);
        page.GetPixel(280, 280).Should().Be(SKColors.Black);
        page.GetPixel(281, 281).Should().Be(SKColors.White);
    }

    [Fact]
    public void Enforce_masks_misaligned_art_replacing_every_gutter_pixel_and_border()
    {
        var input = Image(600, 600, SKColors.Red);
        var transform = _renderer.RenderGuide(Page, Page.Canvas).Transform;
        var (png, stats) = _renderer.Enforce(input, Page, RoundTrip(transform));
        using var image = SKBitmap.Decode(png);
        image.Width.Should().Be(600);
        image.Height.Should().Be(400);
        CheckPage(image, 0, SKColors.Red);
        stats.Select(s => s.PanelId).Should().Equal(Left.PanelId, Right.PanelId);
        stats.Should().OnlyContain(s => s.ColorRatio == 1 && s.DetailRatio == 0 && !s.HasDividerLine);
    }

    // Vị trí kỳ vọng tính độc lập với PageGeometry.PixelEdges và renderer.
    private static void CheckPage(SKBitmap image, int dy, SKColor content)
    {
        for (var y = 0; y < image.Height; y++)
        for (var x = 0; x < image.Width; x++)
        {
            int u = x < 300 ? x - 30 : x - 330, v = y - dy - 40;
            var expected = u < 0 || u >= 240 || v < 0 || v >= 320 ? SKColors.White
                : u < 2 || u >= 238 || v < 2 || v >= 318 ? SKColors.Black : content;
            var actual = image.GetPixel(x, y);
            if (actual != expected) Assert.Fail($"({x},{y}) expected {expected}, got {actual}");
        }
    }

    [Theory]
    [InlineData(600)]
    [InlineData(614)]
    public void Inverse_transform_uses_actual_dimensions(int width)
    {
        var fit = _renderer.RenderGuide(Page, Page.Canvas).Transform;
        int x = (int)Math.Round(width * 0.75);
        var bytes = Image(width, 600, SKColors.White,
            bmp => bmp.Erase(SKColors.Blue, new SKRectI(x - 2, 298, x + 2, 302)));
        _renderer.MatchesAspect(bytes, fit).Should().BeTrue();
        using var result = SKBitmap.Decode(_renderer.Enforce(bytes, Page, fit).Png);
        result.GetPixel(450, 200).Should().Be(SKColors.Blue);
        result.GetPixel(454, 200).Should().Be(SKColors.White);
        result.GetPixel(450, 204).Should().Be(SKColors.White);
    }

    [Fact]
    public void Rejects_aspect_outside_four_percent()
    {
        var fit = _renderer.RenderGuide(Page, Page.Canvas).Transform;
        fit.MatchesAspect(104, 100).Should().BeTrue();
        fit.MatchesAspect(96, 100).Should().BeTrue();
        fit.MatchesAspect(95, 100).Should().BeFalse();
        var bytes = Image(105, 100, SKColors.Red);
        _renderer.MatchesAspect(bytes, fit).Should().BeFalse();
        Assert.Throws<InvalidImageException>(() => _renderer.Enforce(bytes, Page, fit));
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(4, false)] // trong dung sai 1%
    [InlineData(60, true)] // khung trái kéo dài quá cạnh dưới
    [InlineData(-60, true)]
    public void Flags_only_the_slot_whose_drawn_frame_misses_the_layout(int shift, bool mismatch)
    {
        var fit = _renderer.RenderGuide(Page, Page.Canvas).Transform;
        var bytes = Image(600, 600, SKColors.White, bmp =>
        {
            foreach (var (x, bottom) in new[] { (30, 460 + shift), (330, 460) })
            {
                bmp.Erase(new SKColor(120, 120, 120), new SKRectI(x, 140, x + 240, bottom));
                bmp.Erase(new SKColor(235, 235, 235), new SKRectI(x + 2, 142, x + 238, bottom - 2));
            }
        });
        _renderer.Enforce(bytes, Page, fit).SlotStats.Select(s => s.FrameMismatch).Should().Equal(mismatch, false);
    }

    [Fact]
    public void Solid_black_and_white_are_both_empty_excluding_borders()
    {
        var bytes = Image(600, 600, SKColors.White, bmp => bmp.Erase(SKColors.Black, new SKRectI(0, 0, 300, 600)));
        var fit = _renderer.RenderGuide(Page, Page.Canvas).Transform;
        var stats = _renderer.Enforce(bytes, Page, fit).SlotStats;
        stats.Should().HaveCount(2).And.OnlyContain(s => s.DetailRatio == 0 && s.ColorRatio == 0 && !s.HasDividerLine);
    }

    [Fact]
    public void Measures_strict_detail_and_chroma_thresholds_inside_each_slot()
    {
        var bytes = Image(600, 600, new SKColor(100, 100, 100), bmp =>
        {
            bmp.Erase(new SKColor(116, 116, 116), new SKRectI(42, 142, 91, 458));
            bmp.Erase(new SKColor(117, 117, 117), new SKRectI(91, 142, 150, 458));
            bmp.Erase(new SKColor(160, 100, 100), new SKRectI(332, 142, 391, 458));
            bmp.Erase(new SKColor(161, 100, 100), new SKRectI(391, 142, 450, 458));
        });
        var fit = _renderer.RenderGuide(Page, Page.Canvas).Transform;
        var stats = _renderer.Enforce(bytes, Page, fit).SlotStats;
        stats[0].DetailRatio.Should().Be(0.25);
        stats[0].ColorRatio.Should().Be(0);
        stats[1].ColorRatio.Should().Be(0.25);
    }

    [Fact]
    public void Divider_warning_detects_long_interior_lines_only()
    {
        var fit = _renderer.RenderGuide(Page, Page.Canvas).Transform;
        var bytes = Image(600, 600, SKColors.White, bmp =>
        {
            bmp.Erase(SKColors.Black, new SKRectI(32, 300, 268, 304));
            bmp.Erase(SKColors.Black, new SKRectI(440, 142, 444, 458));
        });
        _renderer.Enforce(bytes, Page, fit).SlotStats.Should().OnlyContain(s => s.HasDividerLine);
        var nearEdge = Image(600, 600, SKColors.White, bmp =>
        {
            bmp.Erase(SKColors.Black, new SKRectI(32, 144, 268, 147));
            bmp.Erase(SKColors.Black, new SKRectI(420, 180, 424, 400));
        });
        _renderer.Enforce(nearEdge, Page, fit).SlotStats.Should().OnlyContain(s => !s.HasDividerLine);
    }

    private static byte[] RawRgba(byte[] png, int width, int height)
    {
        using var stream = new SKMemoryStream(png);
        using var codec = SKCodec.Create(stream);
        (codec.Info.Width, codec.Info.Height).Should().Be((width, height));
        var info = new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        codec.GetPixels(info, out var pixels).Should().Be(SKCodecResult.Success);
        return pixels;
    }

    [Theory]
    [InlineData(80, 60)]
    [InlineData(2, 2)]
    [InlineData(398, 298)]
    public void Patch_preserves_every_byte_outside_inner_rect_including_translucent_border(int left, int top)
    {
        var slot = new PageSlot(Guid.NewGuid(), 1, left / 800d, top / 600d, 0.5, 0.5);
        var geometry = new PageGeometry(400, 300, new(400, 300), [slot]);
        var original = Image(800, 600, new SKColor(27, 101, 243, 107), bmp =>
        {
            var bytes = bmp.GetPixelSpan();
            for (var i = 0; i < bytes.Length; i += 4)
            {
                bytes[i] = (byte)(i / 4);
                bytes[i + 3] = (byte)(i / 16);
            }
            bmp.NotifyPixelsChanged();
        });
        var (guide, transform) = _renderer.CropForPatch(original, slot, geometry, [new(500, 400), new(400, 600)]);
        transform.Canvas.Should().Be(new PageCanvas(500, 400));
        using var crop = SKBitmap.Decode(guide);
        crop.Width.Should().Be(500);
        crop.Height.Should().Be(400);
        var replacement = Image(500, 400, SKColors.Red);
        var (png, changed) = _renderer.Patch(original, replacement, RoundTrip(transform), slot, geometry);
        changed.Should().Be(0);
        var before = RawRgba(original, 800, 600);
        var after = RawRgba(png, 800, 600);
        byte[] red = [255, 0, 0, 255];
        for (var y = 0; y < 600; y++)
        for (var x = 0; x < 800; x++)
        {
            var offset = (y * 800 + x) * 4;
            var inside = x >= left + 4 && x < left + 396 && y >= top + 4 && y < top + 296;
            var expected = inside ? red.AsSpan() : before.AsSpan(offset, 4);
            if (!after.AsSpan(offset, 4).SequenceEqual(expected)) Assert.Fail($"Wrong RGBA at ({x},{y})");
        }
    }

    [Fact]
    public void Patch_round_trip_restores_asymmetric_clipped_margin_and_ceil_border()
    {
        var slot = new PageSlot(Guid.NewGuid(), 1, 0.01, 0.1, 0.5, 0.5);
        var geometry = new PageGeometry(400, 320, new(400, 320), [slot]);
        var original = Image(500, 400, SKColors.White, bmp => bmp.Erase(SKColors.Blue, new SKRectI(100, 90, 125, 115)));
        // Ô [5,255) × [40,240), lề 20 px, vùng cắt [0,275) × [20,260).
        var (guide, fit) = _renderer.CropForPatch(original, slot, geometry, [new(550, 550)]);
        fit.H.Should().BeApproximately(240d / 275, 1e-9);
        using var crop = SKBitmap.Decode(guide);
        crop.GetPixel(220, 190).Should().Be(SKColors.Blue);
        var (png, changed) = _renderer.Patch(original, guide, RoundTrip(fit), slot, geometry);
        changed.Should().Be(0);
        using var restored = SKBitmap.Decode(png);
        restored.GetPixel(110, 100).Should().Be(SKColors.Blue);
        restored.GetPixel(110, 119).Should().Be(SKColors.White);
        using var red = SKBitmap.Decode(_renderer.Patch(original, Image(550, 550, SKColors.Red), fit, slot, geometry).Png);
        red.GetPixel(7, 100).Should().Be(SKColors.White);
        red.GetPixel(8, 100).Should().Be(SKColors.Red);
    }

    [Fact]
    public void Invalid_inputs_never_produce_blank_output()
    {
        var fit = _renderer.RenderGuide(Page, Page.Canvas).Transform;
        var image = Image(600, 400, SKColors.White);
        var bomb = image.ToArray();
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(bomb.AsSpan(16), 40_000);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(bomb.AsSpan(20), 40_000);
        Assert.Throws<InvalidImageException>(() => _renderer.Enforce([1, 2, 3], Page, fit));
        Assert.Throws<InvalidImageException>(() => _renderer.CropForPatch(bomb, Left, Page, [Page.Canvas]));
        Assert.Throws<InvalidImageException>(() => _renderer.Patch(image, [], fit, Left, Page));
        Assert.Throws<InvalidImageException>(() => _renderer.CropForPatch(image, Left, Page, []));
        Assert.Throws<InvalidImageException>(() => _renderer.RenderGuide(Page, new(40000, 40000)));
    }
}
