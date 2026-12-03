using System.Text.Json;
using FluentAssertions;
using PanelForge.Domain.Entities.Content;
using Xunit;

namespace PanelForge.UnitTests.Domain;

/// <summary>Plan 14 §3.2 (TASK-14.2): dáng chữ SFX chạy cùng bộ vector với FE (`src/shared/lib/lettering/sfxWarp.test.ts`).</summary>
public class SfxWarpTests
{
    private sealed record Glyph(double U, double Dy, double AngleDeg, double Scale);
    private sealed record Case(string Warp, double Amount, double Taper, List<Glyph> Glyphs);
    private sealed record Vectors(double Width, double Room, List<Case> Cases);

    public static IEnumerable<object[]> Cases()
    {
        var json = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "TestData", "sfx-warp-vectors.json"));
        var v = JsonSerializer.Deserialize<Vectors>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        return v.Cases.Select(c => new object[] { c.Warp, v.Width, v.Room, c });
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Formula_MatchesSharedVectors(string warp, double w, double room, object raw)
    {
        var c = (Case)raw;
        foreach (var g in c.Glyphs)
        {
            var t = SfxWarp.At(warp, c.Amount, c.Taper, g.U, w, room);
            t.Dy.Should().BeApproximately(g.Dy, 0.5, $"{warp} u={g.U}");
            t.AngleDeg.Should().BeApproximately(g.AngleDeg, 0.5, $"{warp} u={g.U}");
            t.Scale.Should().BeApproximately(g.Scale, 0.005, $"{warp} u={g.U}");
        }
    }

    [Fact]
    public void NoWarp_KeepsGlyphsStraight() =>
        SfxWarp.At(null, 1, 0, 0.3, 400, 100).Should().Be(new SfxWarp.GlyphTransform(0, 0, 1));

    [Fact]
    public void ShortWord_BendsWithinWidthAndRoom()
    {
        // "BÙM" 60px trong hộp còn 80px trống mỗi phía: độ cong chặn ở 0.1·w = 6px, góc tâm chữ đầu dưới 30°
        foreach (var u in new[] { 1 / 6.0, 0.5, 5 / 6.0 })
        {
            var t = SfxWarp.At("arc", 1, 0, u, 60, 80);
            Math.Abs(t.Dy).Should().BeLessThanOrEqualTo(6);
            Math.Abs(t.AngleDeg).Should().BeLessThan(30);
        }
        SfxWarp.At("arc", 1, 0, 0.5, 60, 80).Dy.Should().BeNegative("arc A > 0 cong lên");
        SfxWarp.At("wave", 1, 0, 0.25, 400, 0).Should().Be(new SfxWarp.GlyphTransform(0, 0, 1));
    }

    [Theory]
    [InlineData("twist", 0.5, null, null, null)]
    [InlineData("arc", 1.5, null, null, null)]
    [InlineData(null, null, 45.0, null, null)]
    [InlineData(null, null, null, 0.6, null)]
    [InlineData(null, null, null, null, 2.0)]
    public void Validated_RejectsOutOfRange(string? warp, double? amount, double? skew, double? spacing, double? taper)
    {
        var style = new TextStyle("Bangers", 48, Warp: warp, WarpAmount: amount, Skew: skew, LetterSpacing: spacing, Taper: taper);
        style.Invoking(s => s.Validated()).Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Validated_HollowTextNeedsStroke()
    {
        new TextStyle("Bangers", 48, TextOpacity: 0).Invoking(s => s.Validated()).Should().Throw<ArgumentException>();
        new TextStyle("Bangers", 48, TextOpacity: 0, StrokeColor: "#000000", StrokeWidth: 3).Validated().Should().NotBeNull();
    }
}
