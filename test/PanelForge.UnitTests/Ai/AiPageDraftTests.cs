using System.Text.Json;
using FluentAssertions;
using PanelForge.Domain.Entities.Ai;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;

namespace PanelForge.UnitTests.Ai;

public class AiPageDraftTests
{
    private readonly Guid workspace = Guid.NewGuid(), series = Guid.NewGuid(), chapter = Guid.NewGuid(),
        page = Guid.NewGuid(), stage = Guid.NewGuid(), panel = Guid.NewGuid(), user = Guid.NewGuid(),
        reference = Guid.NewGuid();

    private AiImageDraft PageDraft(Guid? chapterId = null, Guid? pageId = null, Guid? stageId = null,
        string geometry = "{}", string hash = "hash") =>
        AiImageDraft.CreateForPage(workspace, series, chapterId ?? chapter, pageId ?? page, stageId ?? stage,
            AiImageTool.LineArt, user, null, "prompt", "template", "[]", "[]", null, null, "provider", "model",
            geometry, hash, [reference]);

    private AiImageDraft Patch(Guid baseId, Guid panelId) =>
        AiImageDraft.CreateForPatch(workspace, series, chapter, page, stage, baseId, panelId, AiImageTool.LineArt,
            user, null, "prompt", "template", "[]", "[]", reference, null, "provider", "model", "{}", "hash");

    [Fact]
    public void PageAndPatch_TargetThePageAndKeepInputProvenance()
    {
        var full = PageDraft();
        var patch = Patch(reference, panel);
        foreach (var draft in new[] { full, patch })
        {
            draft.CountsTowardTryLimit.Should().BeTrue();
            draft.ChapterId.Should().Be(chapter);
            draft.PageId.Should().Be(page);
            draft.PipelineStageId.Should().Be(stage);
            draft.PanelId.Should().BeNull();
            draft.BibleEntryId.Should().BeNull();
            draft.GeometrySnapshotJson.Should().Be("{}");
            draft.LayoutHash.Should().Be("hash");
            draft.Status.Should().Be(AiImageDraftStatus.Queued);
        }
        full.Kind.Should().Be(AiImageDraftKind.Page);
        full.InputAssetReferenceId.Should().BeNull();
        JsonSerializer.Deserialize<Guid[]>(full.InputSourceReferenceIdsJson).Should().Equal(reference);
        full.BaseReferenceId.Should().BeNull();
        full.PatchPanelId.Should().BeNull();
        patch.Kind.Should().Be(AiImageDraftKind.Patch);
        patch.BaseReferenceId.Should().Be(reference);
        patch.PatchPanelId.Should().Be(panel);
        patch.InputAssetReferenceId.Should().Be(reference);
        patch.InputSourceReferenceIdsJson.Should().Be("[]");
    }

    [Fact]
    public void Factories_RejectIncompleteTargetsAndMissingGeometry()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => PageDraft(chapterId: Guid.Empty));
        Assert.Throws<ArgumentOutOfRangeException>(() => PageDraft(pageId: Guid.Empty));
        Assert.Throws<ArgumentOutOfRangeException>(() => PageDraft(stageId: Guid.Empty));
        Assert.Throws<ArgumentException>(() => PageDraft(geometry: " "));
        Assert.Throws<ArgumentException>(() => PageDraft(hash: ""));
        Assert.Throws<ArgumentOutOfRangeException>(() => Patch(Guid.Empty, panel));
        Assert.Throws<ArgumentOutOfRangeException>(() => Patch(reference, Guid.Empty));
    }

    [Fact]
    public void PanelAndBible_HaveNoTryOrOutstandingReservation()
    {
        var oldPanel = AiImageDraft.Create(workspace, series, chapter, page, panel, stage, AiImageTool.TextToImage,
            AiImageDraftPurpose.Draft, false, user, null, "prompt", "template", "[]", "[]", null, null, "provider", "model");
        var bible = AiImageDraft.CreateForBibleEntry(workspace, series, Guid.NewGuid(), user, null, "prompt",
            "template", "[]", "[]", null, "provider", "model");
        oldPanel.Kind.Should().Be(AiImageDraftKind.Panel);
        bible.Kind.Should().Be(AiImageDraftKind.Bible);
        foreach (var draft in new[] { oldPanel, bible })
        {
            draft.CountsTowardTryLimit.Should().BeFalse();
            draft.ReservationSettled.Should().BeTrue();
            draft.TakeReservation().Should().Be(0);
        }
    }

    [Fact]
    public void Reservation_CanBeHeldAndTakenOnlyOnce()
    {
        var draft = PageDraft();
        Assert.Throws<ArgumentOutOfRangeException>(() => draft.HoldReservation(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => draft.HoldReservation(-1));
        draft.HoldReservation(800);
        draft.ReservationSettled.Should().BeFalse();
        Assert.Throws<InvalidOperationException>(() => draft.HoldReservation(900));
        draft.TakeReservation().Should().Be(800);
        draft.ReservationSettled.Should().BeTrue();
        draft.ReservedTokens.Should().Be(800);
        draft.TakeReservation().Should().Be(0);
        Assert.Throws<InvalidOperationException>(() => draft.HoldReservation(800));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Ready_OnlyBlockingErrorsPreventUse(bool blocked)
    {
        var draft = PageDraft();
        draft.Start(null);
        var issue = new AiImageCheckIssue("FRAME", "Kiểm khung", panel);
        draft.MarkReady(Guid.NewGuid(), "hash", "provider", "model", new(blocked ? [issue] : [], [issue]), "{}");
        draft.CanvasTransformJson.Should().Be("{}");
        draft.CheckResult!.Warnings.Should().Equal(issue);
        if (blocked)
        {
            Assert.Throws<InvalidOperationException>(() => draft.MarkUsed(reference, user));
            draft.Status.Should().Be(AiImageDraftStatus.Ready);
            draft.UsedAssetReferenceId.Should().BeNull();
        }
        else
        {
            draft.MarkUsed(reference, user);
            draft.Status.Should().Be(AiImageDraftStatus.Used);
        }
        draft.CountsTowardTryLimit.Should().BeTrue();
    }

    [Fact]
    public void Discard_OnlyCancelsQueuedTryAndPreservesExplicitExclusion()
    {
        var queued = PageDraft();
        queued.Discard(user);
        queued.CountsTowardTryLimit.Should().BeFalse();
        var ready = PageDraft();
        ready.Start(null);
        ready.MarkReady(Guid.NewGuid(), "hash", "provider", "model");
        ready.Discard(user);
        ready.CountsTowardTryLimit.Should().BeTrue();
        var failed = PageDraft();
        failed.MarkFailed("PROVIDER_ERROR", null);
        failed.ExcludeFromTryLimit();
        failed.Discard(user);
        failed.CountsTowardTryLimit.Should().BeFalse();
    }

    [Fact]
    public void Series_LimitsTriesToOneThroughFifty()
    {
        var title = Series.Create(workspace, "test", ReadingDirection.RightToLeft);
        title.AiTriesPerPageStage.Should().Be(5);
        var timestamp = title.UpdatedAt;
        title.SetAiTriesPerPageStage(5);
        title.UpdatedAt.Should().Be(timestamp);
        title.SetAiTriesPerPageStage(1);
        title.AiTriesPerPageStage.Should().Be(1);
        title.SetAiTriesPerPageStage(50);
        Assert.Throws<ArgumentOutOfRangeException>(() => title.SetAiTriesPerPageStage(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => title.SetAiTriesPerPageStage(51));
        title.AiTriesPerPageStage.Should().Be(50);
    }
}
