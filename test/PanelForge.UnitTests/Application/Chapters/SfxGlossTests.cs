using System.Text.Json;
using FluentAssertions;
using PanelForge.Application.Common;
using PanelForge.Application.Features.Chapters.Common;
using PanelForge.Application.Features.Pages.Models;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;
using PanelForge.Domain.Events;
using Xunit;

namespace PanelForge.UnitTests.Application.Chapters;

/// <summary>Plan 14 Q1 (TASK-14.3): chú thích nhỏ cho SFX giữ gốc trên lớp bản dịch.</summary>
public class SfxGlossTests
{
    private readonly Guid _userId = Guid.NewGuid();
    private readonly Page _page;
    private readonly Guid _sfxId;

    public SfxGlossTests()
    {
        _page = Page.CreateNew(Guid.NewGuid(), 1, default, 1200, 1800, 300);
        _page.AddElement("SOUND_EFFECT", 100, 100, 200, 120, 1, _userId, content: "ドン");
        _sfxId = _page.Elements.Keys.Single();
        _page.BranchTranslationLayer("en", _userId);
    }

    private ElementState Sfx => _page.ActiveTranslationLayer("en").Single();

    private void Keep(string? gloss, double? x = null, double? y = null) =>
        _page.UpsertTranslationElement("en", Sfx.ElementId, "SOUND_EFFECT", 100, 100, 200, 120, 0, 1, null, null, null,
            _userId, TranslationDisposition.KeepOriginal, "Giữ chữ vẽ tay", gloss: gloss, glossX: x, glossY: y);

    [Fact]
    public void KeepOriginal_StoresGlossAndPosition()
    {
        Keep("BOOM", 300, 260);

        Sfx.Gloss.Should().Be("BOOM");
        (Sfx.GlossX, Sfx.GlossY).Should().Be((300d, 260d));
        Sfx.Content.Should().Be("ドン", "giữ gốc thì chữ là chữ gốc");
    }

    [Fact]
    public void NullGloss_KeepsPrevious_EmptyGloss_Clears()
    {
        Keep("BOOM", 300, 260);
        Keep(null);
        Sfx.Gloss.Should().Be("BOOM");
        Sfx.GlossX.Should().Be(300);

        Keep("");
        Sfx.Gloss.Should().BeNull();
        Sfx.GlossX.Should().BeNull();
    }

    [Fact]
    public void Gloss_LongerThan40_IsRejected()
    {
        var act = () => Keep(new string('a', Page.MaxGlossLength + 1));
        act.Should().Throw<ArgumentException>().WithMessage("*40*");
    }

    [Fact]
    public void Gloss_OnTranslatedBalloon_IsRejected_AndSwitchingAwayClearsIt()
    {
        var act = () => _page.UpsertTranslationElement("en", Sfx.ElementId, "SOUND_EFFECT", 100, 100, 200, 120, 0, 1,
            "BAM", null, null, _userId, TranslationDisposition.Translated, gloss: "BOOM");
        act.Should().Throw<ArgumentException>();

        Keep("BOOM");
        _page.UpsertTranslationElement("en", Sfx.ElementId, "SOUND_EFFECT", 100, 100, 200, 120, 0, 1,
            "BAM", null, null, _userId, TranslationDisposition.Translated);
        Sfx.Gloss.Should().BeNull();
    }

    [Fact]
    public void OldEventWithoutGloss_StillReplays()
    {
        var id = Guid.NewGuid();
        var old = new TranslationElementUpsertedEvent(Guid.NewGuid(), DateTimeOffset.UtcNow, _page.Id, "en", id, _sfxId,
            "SOUND_EFFECT", 1, 100, 100, 200, 120, 0, "ドン", null, null, null, "ドン", null, _userId,
            TranslationDisposition.KeepOriginal, "Giữ");
        var json = JsonSerializer.Serialize(old).Replace(",\"Gloss\":null,\"GlossX\":null,\"GlossY\":null", "");
        json.Should().NotContain("Gloss");

        _page.Apply(JsonSerializer.Deserialize<TranslationElementUpsertedEvent>(json)!);

        _page.ActiveTranslationLayer("en").Single(e => e.ElementId == id).Gloss.Should().BeNull();
    }

    [Fact]
    public void DefaultAnchor_IsJustBelowSourceSfx_AndFontAtLeast14()
    {
        Keep("BOOM");
        SfxGloss.Anchor(Sfx).Should().Be((200d, 224d));
        SfxGloss.FontSize(600).Should().Be(SfxGloss.MinFontSize);
        SfxGloss.FontSize(1800).Should().Be(22);
    }

    [Fact]
    public void Submission_IsBlocked_WhenGlossOverlapsKeepOutZone()
    {
        Keep("BOOM");
        // Vùng cấm ngay dưới SFX (toạ độ chuẩn hoá 0..1)
        var zone = new KeepOutZoneDto(150 / 1200d, 225 / 1800d, 100 / 1200d, 40 / 1800d, "Mặt nhân vật", null);

        var blocked = EditionWorkGuard.ValidatePageSubmission(_page, "en", ReadingDirection.RightToLeft, 1, false, [zone]);
        blocked.IsSuccess.Should().BeFalse();
        blocked.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        blocked.ErrorMessage.Should().Contain("vùng cấm");

        Keep("BOOM", 900, 1500);
        EditionWorkGuard.ValidatePageSubmission(_page, "en", ReadingDirection.RightToLeft, 1, false, [zone])
            .IsSuccess.Should().BeTrue();
    }
}
