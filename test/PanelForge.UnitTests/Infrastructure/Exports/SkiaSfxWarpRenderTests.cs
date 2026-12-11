using FluentAssertions;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Domain.Entities.Content;
using PanelForge.Infrastructure.Exports;
using SkiaSharp;
using Xunit;

namespace PanelForge.UnitTests.Infrastructure.Exports;

/// <summary>Plan 14 §3.2 (TASK-14.2): ảnh xuất vẽ SFX có dáng theo từng grapheme.</summary>
public class SkiaSfxWarpRenderTests
{
    private readonly SkiaPageLetteringCompositor _sut = new();

    private static ExportPageImage WhitePage()
    {
        using var bmp = new SKBitmap(600, 900);
        bmp.Erase(SKColors.White);
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        return new ExportPageImage(1, data.ToArray(), "image/png");
    }

    private static TextStyle Sfx(string? warp = null, double? amount = null, double? skew = null, double? taper = null,
        double? opacity = null, double? spacing = null, int stroke = 0) =>
        new("Bangers", 60, Color: "#000000", StrokeColor: stroke > 0 ? "#000000" : null, StrokeWidth: stroke,
            BalloonShape: "none", FillOpacity: 0, BorderWidth: 0,
            Warp: warp, WarpAmount: amount, Skew: skew, TextOpacity: opacity, LetterSpacing: spacing, Taper: taper);

    private static byte[] Render(SkiaPageLetteringCompositor sut, TextStyle style) =>
        sut.Compose(WhitePage(), 1200, 1800, [new ExportLetteringElement("SOUND_EFFECT", 200, 200, 800, 400, 0, 1, "BOOOOM", style)]).Content;

    private static int InkRows(byte[] png, out int top, out int bottom)
    {
        using var bmp = SKBitmap.Decode(png);
        top = int.MaxValue; bottom = -1;
        var count = 0;
        for (var x = 0; x < bmp.Width; x++)
        for (var y = 0; y < bmp.Height; y++)
        {
            var c = bmp.GetPixel(x, y);
            if (c.Red >= 128) continue;
            count++;
            top = Math.Min(top, y); bottom = Math.Max(bottom, y);
        }
        return count;
    }

    [Theory]
    [InlineData("arc")]
    [InlineData("arch")]
    [InlineData("wave")]
    [InlineData("flag")]
    [InlineData("rise")]
    [InlineData("bulge")]
    public void EveryWarp_RendersInkThatDiffersFromStraightText(string warp)
    {
        var straight = Render(_sut, Sfx());
        var warped = Render(_sut, Sfx(warp, 0.8));

        InkRows(warped, out _, out _).Should().BeGreaterThan(0);
        warped.Should().NotEqual(straight);
    }

    [Fact]
    public void Arc_SpreadsInkTallerThanStraightLine()
    {
        InkRows(Render(_sut, Sfx()), out var t0, out var b0);
        InkRows(Render(_sut, Sfx("arc", 1)), out var t1, out var b1);
        (b1 - t1).Should().BeGreaterThan(b0 - t0 + 10);
    }

    [Fact]
    public void HollowText_KeepsOnlyOutline()
    {
        var solid = InkRows(Render(_sut, Sfx(skew: 12, stroke: 2)), out _, out _);
        var hollow = InkRows(Render(_sut, Sfx(skew: 12, opacity: 0, stroke: 2)), out _, out _);
        hollow.Should().BeGreaterThan(0).And.BeLessThan(solid);
    }

    [Fact]
    public void Graphemes_KeepCombiningMarksTogether()
    {
        SkiaPageLetteringCompositor.Graphemes("Ầm!").Should().HaveCount(3);
        SkiaPageLetteringCompositor.Graphemes("A\u0300m").Should().Equal("A\u0300", "m");
    }

    [Fact]
    public void MaxScale_CountsTaperAndPositiveBulge()
    {
        SkiaPageLetteringCompositor.GlyphMaxScale(Sfx(taper: -1)).Should().Be(1.5);
        SkiaPageLetteringCompositor.GlyphMaxScale(Sfx("bulge", 1, taper: 0.5)).Should().Be(1.25 * 1.5);
        SkiaPageLetteringCompositor.GlyphMaxScale(Sfx("bulge", -1)).Should().Be(1);
    }
}
