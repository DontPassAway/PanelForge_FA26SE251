using FluentAssertions;
using PanelForge.Application.Features.CanvasElements.Common;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;
using Xunit;

namespace PanelForge.UnitTests.Application.CanvasElements;

/// <summary>Plan 14 §3.2 (TASK-14.2 #4): SFX có dáng kiểm TEXT_OVERFLOW bằng hộp bao grapheme sau biến đổi.</summary>
public class SfxWarpedOverflowTests
{
    private static List<ElementWarningDto> Warn(TextStyle style, string text = "BÙM", double w = 200, double h = 120) =>
        LetteringWarningRules.Evaluate(
            [new ElementState { ElementId = Guid.NewGuid(), ElementType = "SOUND_EFFECT", Width = w, Height = h, Content = text, Style = style }],
            ReadingDirection.LeftToRight, new Dictionary<Guid, (int, int)>());

    private static TextStyle Sfx(string? warp = null, double? amount = null, double? skew = null, double? taper = null) =>
        new("Bangers", 48, Warp: warp, WarpAmount: amount, Skew: skew, Taper: taper);

    [Fact]
    public void GentleArc_StaysInsideBox() =>
        Warn(Sfx("arc", 0.1)).Should().NotContain(w => w.Code == LetteringWarningRules.TextOverflow);

    [Fact]
    public void StrongArc_PushesMiddleGlyphOutOfBox() =>
        Warn(Sfx("arc", 1)).Should().ContainSingle(w => w.Code == LetteringWarningRules.TextOverflow);

    [Fact]
    public void ShortTextWithinCharLimit_StillOverflowsWhenRiseIsSteep()
    {
        // Chữ ngắn nằm dưới giới hạn ký tự, nhưng dốc lên mạnh đẩy hai đầu ra ngoài hộp thấp
        Warn(Sfx("rise", 1), "RẦM", w: 200, h: 30).Should().ContainSingle(w => w.Code == LetteringWarningRules.TextOverflow);
    }

    [Fact]
    public void LongStraightText_KeepsCharCountCheck() =>
        Warn(Sfx(), new string('A', 200), w: 80, h: 40).Should().ContainSingle(w => w.Code == LetteringWarningRules.TextOverflow);

    [Fact]
    public void GlyphBounds_SlantWidensBoxSideways()
    {
        var straight = SfxWarp.GlyphBounds(["AAA"], Sfx(), 20, 10, 24, 200, 100);
        var slanted = SfxWarp.GlyphBounds(["AAA"], Sfx(skew: 30), 20, 10, 24, 200, 100);
        (slanted.Right - slanted.Left).Should().BeGreaterThan(straight.Right - straight.Left);
        slanted.Top.Should().BeApproximately(straight.Top, 0.001);
    }

    [Fact]
    public void GlyphBounds_StraightLineIsCentred()
    {
        var b = SfxWarp.GlyphBounds(["AAAA"], Sfx(), 20, 10, 24, 200, 100);
        b.Should().Be((80d, 40d, 120d, 60d));
    }
}
