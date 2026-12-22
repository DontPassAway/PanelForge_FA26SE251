using System.Text.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Features.AiImages.Common;
using PanelForge.Domain.Entities.Ai;
using PanelForge.Domain.Entities.Assets;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;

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
    public void Downloads_KeepTargetAndRequirePageAndStage()
    {
        foreach (var draft in new[] { PageDraft(), Patch(reference, panel) })
        {
            var download = AiImageDraftDownload.Create(draft, user);
            download.DraftId.Should().Be(draft.Id);
            download.PanelId.Should().BeNull();
            download.PageId.Should().Be(page);
            download.PipelineStageId.Should().Be(stage);
        }

        var bible = AiImageDraft.CreateForBibleEntry(workspace, series, Guid.NewGuid(), user, null, "prompt",
            "template", "[]", "[]", null, "provider", "model");
        Assert.Throws<InvalidOperationException>(() => AiImageDraftDownload.Create(bible, user))
            .Message.Should().Contain("không gắn với trang");
        var noStage = AiImageDraft.Create(workspace, series, chapter, page, panel, null, AiImageTool.TextToImage,
            AiImageDraftPurpose.Reference, false, user, null, "prompt", "template", "[]", "[]", null, null, "provider", "model");
        Assert.Throws<InvalidOperationException>(() => AiImageDraftDownload.Create(noStage, user))
            .Message.Should().Contain("không có bước");
    }

    [Fact]
    public void AssetReference_StartsUncheckedUntilHashCompared()
    {
        var artwork = AssetReference.Create(Guid.NewGuid(), workspace, chapter, page, stage, 1, null, "page.png", user);
        artwork.AiDraftHashChecked.Should().BeFalse();
        artwork.MarkAiDraftHashChecked();
        artwork.AiDraftHashChecked.Should().BeTrue();
    }

    [Fact]
    public async Task PanelReview_IgnoresUsedAndQueuedWholePageDrafts()
    {
        var options = new DbContextOptionsBuilder<PanelForgeDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new PanelForgeDbContext(options);
        var ch = Chapter.Create(series, 1m, "Chapter");
        var sheet = Page.CreateNew(ch.Id, 1, LayoutFormat.StandardPage, 1200, 1800, 300);
        db.AddRange(ch, sheet);
        void Choose(AiImageDraft draft)
        {
            draft.Start(null);
            draft.MarkReady(Guid.NewGuid(), "hash", "provider", "model");
            draft.MarkUsed(Guid.NewGuid(), user);
            db.Add(draft);
        }
        for (var i = 1; i <= 3; i++)
        {
            var cell = Panel.Create(sheet.Id, i, i);
            db.Add(cell);
            if (i <= 2)
                Choose(AiImageDraft.Create(workspace, series, ch.Id, sheet.Id, cell.Id, stage, AiImageTool.TextToImage,
                    AiImageDraftPurpose.Draft, false, user, null, "prompt", "template", "[]", "[]", null, null, "provider", "model"));
        }
        Choose(PageDraft(ch.Id, sheet.Id));
        await db.SaveChangesAsync();
        var status = (await AiPageReviewRules.EvaluateAsync(db, series, ch.Id, default)).Single();
        status.PanelsTotal.Should().Be(3);
        status.PanelsChosen.Should().Be(2);
        status.State.Should().Be(AiPageState.InProgress);

        db.Add(PageDraft(ch.Id, sheet.Id));
        await db.SaveChangesAsync();
        (await AiPageReviewRules.EvaluateAsync(db, series, ch.Id, default)).Single().Running.Should().Be(0);
    }

    [Fact]
    public void Reservation_AcceptsRunningAndRejectsFinishedDrafts()
    {
        var running = PageDraft();
        running.Start(null);
        running.HoldReservation(500);
        running.TakeReservation().Should().Be(500);
        var failed = PageDraft();
        failed.MarkFailed("error", null);
        var discarded = PageDraft();
        discarded.Discard(user);
        var ready = PageDraft();
        ready.Start(null);
        ready.MarkReady(Guid.NewGuid(), "hash", "provider", "model");
        foreach (var draft in new[] { ready, failed, discarded })
        {
            Assert.Throws<InvalidOperationException>(() => draft.HoldReservation(500));
            draft.ReservedTokens.Should().Be(0);
        }
        ready.MarkUsed(reference, user);
        Assert.Throws<InvalidOperationException>(() => ready.HoldReservation(500));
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
