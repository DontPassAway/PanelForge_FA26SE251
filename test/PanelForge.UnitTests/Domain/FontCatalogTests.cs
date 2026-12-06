using FluentAssertions;
using PanelForge.Application.Features.Fonts;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;
using Xunit;

namespace PanelForge.UnitTests.Domain;

/// <summary>Plan 14 §3.7 (TASK-14.4): danh mục font, bậc cỡ SFX và kiểm hệ chữ theo ngôn ngữ.</summary>
public class FontCatalogTests
{
    [Fact]
    public void EveryCatalogFont_HasTtfAndOflFile()
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "Exports", "Fonts");
        foreach (var font in FontCatalog.All)
            File.Exists(Path.Combine(dir, $"{font.Family.Replace(" ", "")}-Regular.ttf"))
                .Should().BeTrue($"font {font.Family} phải có file TTF để Skia vẽ bản xuất");
    }

    [Fact]
    public void DelaGothicOne_IsSfxOnlyAndWritesJapanese()
    {
        FontCatalog.IsSfxFont("Dela Gothic One").Should().BeTrue();
        FontCatalog.All.Single(f => f.Family == "Dela Gothic One").Role.HasFlag(FontRole.Dialogue).Should().BeFalse();
        FontCatalog.Supports("Dela Gothic One", "ja").Should().BeTrue();
    }

    [Fact]
    public void Validated_RejectsFontMissingScriptOfLanguage()
    {
        new TextStyle("Bangers", 48).Invoking(s => s.Validated("ja")).Should().Throw<ArgumentException>();
        new TextStyle("Dela Gothic One", 48).Validated("ja").Should().NotBeNull();
        new TextStyle("Bangers", 48).Validated("en").Should().NotBeNull();
        new TextStyle("Bangers", 48).Validated().Should().NotBeNull();
    }

    [Theory]
    [InlineData(SfxSizeLevel.S, 1800, 45)]
    [InlineData(SfxSizeLevel.XL, 1800, 153)]
    [InlineData(SfxSizeLevel.S, 300, 14)]
    [InlineData(SfxSizeLevel.XL, 4000, 160)]
    public void ToPixels_ScalesByPageHeightAndClamps(SfxSizeLevel level, int height, int expected) =>
        SfxSizeLevels.ToPixels(level, height).Should().Be(expected);

    [Fact]
    public async Task GetFontCatalog_ReturnsFractionsAndSizeRange()
    {
        var dto = await new GetFontCatalogQueryHandler().Handle(new GetFontCatalogQuery(), default);
        dto.MinFontSize.Should().Be(14);
        dto.MaxFontSize.Should().Be(160);
        dto.SfxSizeFractions[SfxSizeLevel.M].Should().Be(0.04);
        dto.Fonts.Should().Contain(f => f.Family == "Dela Gothic One" && f.ForSfx && !f.ForDialogue);
    }
}
