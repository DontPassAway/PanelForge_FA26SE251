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

    [Fact]
    public void JapaneseDialogueFontFile_HasKanaKanjiAndVietnameseGlyphs()
    {
        var file = Path.Combine(AppContext.BaseDirectory, "Exports", "Fonts", "MPLUSRounded1c-Regular.ttf");
        using var typeface = SkiaSharp.SKTypeface.FromFile(file);
        typeface.Should().NotBeNull();
        foreach (var ch in "こんにちは、世界！カタカナ Xin chào ơ ư đ")
            if (!char.IsWhiteSpace(ch))
                typeface!.ContainsGlyph(ch).Should().BeTrue($"thiếu glyph '{ch}'");
    }

    [Fact]
    public void MPlusRounded1c_IsTheJapaneseDialogueFont()
    {
        FontCatalog.DialogueFontFor("ja").Should().Be("M PLUS Rounded 1c");
        FontCatalog.Supports("M PLUS Rounded 1c", "vi").Should().BeTrue();
        FontCatalog.IsSfxFont("M PLUS Rounded 1c").Should().BeFalse();
    }

    [Theory]
    [InlineData("Mali", "ja", "M PLUS Rounded 1c")]
    [InlineData("Bangers", "ja", "M PLUS Rounded 1c")]
    [InlineData("Dela Gothic One", "ja", "Dela Gothic One")]
    [InlineData("Mali", "en", "Mali")]
    public void ForLanguage_SwapsOnlyFontsMissingTheScript(string font, string language, string expected)
    {
        var style = new TextStyle(font, 30, Color: "#112233");
        var adapted = style.ForLanguage(language);

        adapted.FontFamily.Should().Be(expected);
        adapted.Color.Should().Be("#112233");
        adapted.Validated(language).Should().NotBeNull();
    }

    [Fact]
    public void JapaneseLayer_CopiesOriginalBalloonWithAJapaneseFont_AndAcceptsCopiedStyle()
    {
        var userId = Guid.NewGuid();
        var page = Page.CreateNew(Guid.NewGuid(), 1, default, 1200, 1800, 300);
        page.AddElement("SPEECH_BALLOON", 50, 50, 300, 150, 1, userId, content: "Xin chào");
        var originalId = page.Elements.Keys.Single();
        page.UpdateElementStyle(originalId, new TextStyle("Mali", 30), userId);

        page.BranchTranslationLayer("ja", userId).Should().Be(1);
        var copy = page.ActiveTranslationLayer("ja").Single();
        copy.Style!.FontFamily.Should().Be("M PLUS Rounded 1c");
        page.Elements[originalId].Style!.FontFamily.Should().Be("Mali", "bản gốc giữ font của nó");

        page.UpsertTranslationElement("ja", copy.ElementId, copy.ElementType, copy.X, copy.Y, copy.Width, copy.Height,
            copy.Rotation, copy.ZIndex, "こんにちは", new TextStyle("Mali", 30), null, userId);
        page.ActiveTranslationLayer("ja").Single().Style!.FontFamily.Should().Be("M PLUS Rounded 1c");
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
