using FluentAssertions;
using PanelForge.Application.Features.Progress.Queries.GetSeriesReviewStats;
using PanelForge.Application.Features.TaskGrid.Queries.GetTaskGridReviewQueue;
using PanelForge.Domain.Entities.Ai;
using PanelForge.Domain.Entities.Assets;
using PanelForge.Domain.Entities.Bible;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.UnitTests.Common;
using Xunit;
using DomainSeries = PanelForge.Domain.Entities.Content.Series;

namespace PanelForge.UnitTests.Application.Progress;

/// <summary>CF3: tổng quan duyệt của Series cho Editor.</summary>
public class SeriesReviewStatsTests
{
    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    private readonly DomainSeries _series;
    private readonly Chapter _chapter;
    private readonly Guid _artist = Guid.NewGuid();
    private readonly Guid _editor = Guid.NewGuid();

    public SeriesReviewStatsTests()
    {
        var studio = StudioWorkspace.Create("Studio", Guid.NewGuid());
        _series = DomainSeries.Create(studio.Id, "Moon", ReadingDirection.RightToLeft);
        _chapter = Chapter.Create(_series.Id, 1);
        _db.StudioWorkspaces.Add(studio);
        _db.Series.Add(_series);
        _db.Chapters.Add(_chapter);
        _db.SaveChanges();
    }

    /// <summary>Ô lưới đã nộp ở công đoạn có cổng duyệt, giao cho Artist qua <paramref name="lot"/>.</summary>
    private StageTask SubmittedCell(StageTaskLot lot)
    {
        var cell = StageTask.Create(_series.Id, _chapter.Id, lot.PipelineStageId, Guid.NewGuid());
        cell.AssignTo(lot.Id, prerequisitesApproved: true);
        cell.Start(prerequisitesApproved: true);
        cell.Submit(null, isApprovalGate: true);
        return cell;
    }

    [Fact]
    public async Task ReviewStats_CountsQueueChangeRequestsFindingsAndDecisions()
    {
        var pencil = PipelineStage.Create(Guid.NewGuid(), "Pencil", "pencil", 1, allowedRole: WorkspaceRole.Artist, isApprovalGate: true);
        var lot = StageTaskLot.Create(_series.Id, _chapter.Id, pencil.Id, _artist, WorkspaceRole.Artist, _editor, "Vẽ", null);
        var waiting = SubmittedCell(lot);
        var reviewing = SubmittedCell(lot);
        reviewing.OpenReview(_editor);
        _db.AddRange(pencil, lot, waiting, reviewing);
        var page = Page.CreateNew(_chapter.Id, 1, LayoutFormat.StandardPage, 1200, 1800, 300);
        page.MarkContentReady(_editor);
        _db.AddRange(page, ChapterEdition.Create(_chapter.Id, "en"));

        var open = ChangeRequest.CreateForStageTask(waiting.Id, _chapter.Id, _artist, _editor, "Sửa mắt", dueDate: DateTime.UtcNow.AddDays(-1));
        var resolved = ChangeRequest.CreateForStageTask(waiting.Id, _chapter.Id, _artist, _editor, "Sửa tóc");
        resolved.Resolve("đã sửa");
        _db.ChangeRequests.AddRange(open, resolved);

        _db.ConsistencyFindings.AddRange(
            ConsistencyFinding.Create(_chapter.Id, "SPEAKER_MISSING", ConsistencyFindingSeverity.Blocking, "Thiếu người nói", "fp-1"),
            ConsistencyFinding.Create(_chapter.Id, "RULE_PATTERN", ConsistencyFindingSeverity.Warning, "Sai tên", "fp-2"));

        var firstPass = StageTaskSubmission.Create(Guid.NewGuid(), _chapter.Id, _artist, 1, null, autoApproved: false);
        firstPass.Approve(_editor);
        var rejected = StageTaskSubmission.Create(Guid.NewGuid(), _chapter.Id, _artist, 1, null, autoApproved: false);
        rejected.Reject(_editor, "Sai bố cục");
        var selfApproved = StageTaskSubmission.Create(Guid.NewGuid(), _chapter.Id, _artist, 1, null, autoApproved: true);
        var pending = StageTaskSubmission.Create(waiting.Id, _chapter.Id, _artist, 1, null, autoApproved: false);
        _db.StageTaskSubmissions.AddRange(firstPass, rejected, selfApproved, pending);
        _chapter.UpdateDetails("Launch", DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-2)));
        await _db.SaveChangesAsync();

        var result = await new GetSeriesReviewStatsQueryHandler(_db).Handle(new GetSeriesReviewStatsQuery(_series.Id), default);

        result.IsSuccess.Should().BeTrue();
        var c = result.Value!.Chapters.Should().ContainSingle().Subject;
        (c.WaitingReview, c.InReview).Should().Be((1, 1));
        (c.OpenChangeRequests, c.ResolvedChangeRequests, c.OverdueChangeRequests).Should().Be((1, 1, 1));
        (c.OpenFindings, c.BlockingFindings).Should().Be((2, 1));
        (c.Approved, c.Rejected, c.FirstPassApproved).Should().Be((1, 1, 1), "lần tự duyệt không tính");
        result.Value.Quality.Should().Be(new ReviewQualityDto(1, 2, 1, 0, 0, 0, 1));
        result.Value.Schedule!.Overdue.Should().Be(1);
        result.Value.WeeklyPages!.Should().HaveCount(8);
        result.Value.WeeklyPages!.Last().Count.Should().Be(1);
        result.Value.Reasons!.Single().Count.Should().Be(2);
        result.Value.StageLoads!.Single().Waiting.Should().Be(2);
        result.Value.EditionProgress!.Single().Should().Be(
            new EditionProgressDto(_chapter.Id, "en", "Draft", 0, 1, 0, 0));
        result.Value.Decisions.Should().HaveCount(GetSeriesReviewStatsQueryHandler.WindowDays);
        result.Value.Decisions.Last().Should().Be(new ReviewDecisionPointDto(DateOnly.FromDateTime(DateTime.UtcNow), 1, 1));
        result.Value.AvgReviewHours.Should().NotBeNull();
        (c.TasksTotal, c.TasksApproved, c.TasksInProgress).Should().Be((2, 0, 0), "2 việc đã nộp, chưa duyệt");
    }

    [Fact]
    public async Task ReviewStats_CountsEnabledSubmittedAndInReviewCells_MatchingReviewQueue()
    {
        // Ô Submitted/UnderReview ở công đoạn đang bật đều là việc chờ Editor; công đoạn đã tắt (IsEnabled = false) thì không tính.
        var pencil = PipelineStage.Create(Guid.NewGuid(), "Pencil", "pencil", 1, allowedRole: WorkspaceRole.Artist, isApprovalGate: true);
        var ink = PipelineStage.Create(pencil.PipelineDefinitionId, "Ink", "ink", 2, allowedRole: WorkspaceRole.Artist, isApprovalGate: false);
        var disabled = PipelineStage.Create(pencil.PipelineDefinitionId, "Color", "color", 3, allowedRole: WorkspaceRole.Artist, isApprovalGate: false);
        disabled.SetEnabled(false);
        _db.PipelineStages.AddRange(pencil, ink, disabled);
        StageTask Submitted(PipelineStage stage)
        {
            var cell = StageTask.Create(_series.Id, _chapter.Id, stage.Id, Guid.NewGuid());
            cell.AssignTo(Guid.NewGuid(), prerequisitesApproved: true);
            cell.Start(prerequisitesApproved: true);
            cell.Submit(null, isApprovalGate: true);
            return cell;
        }
        var reviewing = Submitted(pencil);
        reviewing.OpenReview(_editor);
        _db.StageTasks.AddRange(Submitted(pencil), reviewing, Submitted(ink), Submitted(disabled));
        await _db.SaveChangesAsync();

        var result = await new GetSeriesReviewStatsQueryHandler(_db).Handle(new GetSeriesReviewStatsQuery(_series.Id), default);
        var queue = await new GetTaskGridReviewQueueQueryHandler(_db).Handle(
            new GetTaskGridReviewQueueQuery(_series.WorkspaceId, _series.Id), default);

        var c = result.Value!.Chapters.Should().ContainSingle().Subject;
        (c.WaitingReview, c.InReview).Should().Be((2, 1));
        c.WaitingReview.Should().Be(queue.Value!.Count(x => x.Status == StageTaskStatus.Submitted));
        c.InReview.Should().Be(queue.Value!.Count(x => x.Status == StageTaskStatus.UnderReview));
    }

    [Fact]
    public async Task ReviewStats_CountsCellsHeldForAiAtNonGateStages()
    {
        // Luật 2 (quyết định 2026-12-17): mọi ô Submitted/UnderReview ở công đoạn không cổng đều đang chờ Editor
        // (kể cả khi khai DeclineDownloadedAi hoặc nháp AI đã bị bỏ), khớp GetTaskGridReviewQueueQuery.
        var ink = PipelineStage.Create(Guid.NewGuid(), "Ink", "ink", 2, allowedRole: WorkspaceRole.Artist, isApprovalGate: false);
        _db.PipelineStages.Add(ink);
        Guid usedPage = Guid.NewGuid(), downloadedPage = Guid.NewGuid(), manualPage = Guid.NewGuid(), discardedDraftPage = Guid.NewGuid();
        StageTask Held(Guid pageId)
        {
            var cell = StageTask.Create(_series.Id, _chapter.Id, ink.Id, pageId);
            cell.AssignTo(Guid.NewGuid(), prerequisitesApproved: true);
            cell.Start(prerequisitesApproved: true);
            cell.Submit(null, isApprovalGate: true);
            return cell;
        }
        var reviewing = Held(downloadedPage);
        reviewing.OpenReview(_editor);
        _db.StageTasks.AddRange(Held(usedPage), reviewing, Held(manualPage), Held(discardedDraftPage));
        var discardedDraft = AiImageDraft.CreateForPage(_series.WorkspaceId, _series.Id, _chapter.Id, discardedDraftPage, ink.Id,
            AiImageTool.LineArt, _artist, null, "p", "page-line-art@1", "[]", "[]", null, null, "Gemini", "m", "{}", "h");
        discardedDraft.Start(Guid.NewGuid());
        discardedDraft.MarkReady(Guid.NewGuid(), "sha", "Gemini", "m");
        discardedDraft.Discard(_artist);
        _db.AiImageDrafts.Add(discardedDraft);
        _db.AssetReferences.AddRange(
            AssetReference.Create(Guid.NewGuid(), _series.WorkspaceId, _chapter.Id, usedPage, ink.Id, 1, null, "ai.png", _artist,
                sourceAiImageDraftId: Guid.NewGuid()),
            AssetReference.Create(Guid.NewGuid(), _series.WorkspaceId, _chapter.Id, downloadedPage, ink.Id, 1, null, "sua.png", _artist,
                aiDownloadDraftIds: [Guid.NewGuid()]),
            AssetReference.Create(Guid.NewGuid(), _series.WorkspaceId, _chapter.Id, manualPage, ink.Id, 1, null, "tay.png", _artist,
                aiDownloadDraftIds: [Guid.NewGuid()], aiDownloadDeclined: true));
        await _db.SaveChangesAsync();

        var result = await new GetSeriesReviewStatsQueryHandler(_db).Handle(new GetSeriesReviewStatsQuery(_series.Id), default);
        var queue = await new GetTaskGridReviewQueueQueryHandler(_db).Handle(
            new GetTaskGridReviewQueueQuery(_series.WorkspaceId, _series.Id), default);

        var c = result.Value!.Chapters.Should().ContainSingle().Subject;
        (c.WaitingReview, c.InReview).Should().Be((3, 1));
        c.WaitingReview.Should().Be(queue.Value!.Count(x => x.Status == StageTaskStatus.Submitted));
        c.InReview.Should().Be(queue.Value!.Count(x => x.Status == StageTaskStatus.UnderReview));
    }

    [Fact]
    public async Task ReviewStats_CountsUnreviewedAiMarksSeparately()
    {
        // TASK-425.22: chế độ PassWithMark, ô Ink đã qua bước kèm dấu AI mà Editor chưa xác nhận: đếm riêng, không vào Bàn duyệt
        var ink = PipelineStage.Create(Guid.NewGuid(), "Ink", "ink", 2, allowedRole: WorkspaceRole.Artist, isApprovalGate: false);
        _db.PipelineStages.Add(ink);
        StageTaskSubmission Passed()
        {
            var cell = StageTask.Create(_series.Id, _chapter.Id, ink.Id, Guid.NewGuid());
            cell.AssignTo(_artist, prerequisitesApproved: true);
            cell.Start(prerequisitesApproved: true);
            var submission = StageTaskSubmission.Create(cell.Id, _chapter.Id, _artist, 1, null, autoApproved: true, aiMarked: true);
            cell.Submit(submission.Id, isApprovalGate: false);
            _db.StageTasks.Add(cell);
            _db.StageTaskSubmissions.Add(submission);
            return submission;
        }
        Passed();
        Passed().AcknowledgeAi(_editor);
        await _db.SaveChangesAsync();

        var result = await new GetSeriesReviewStatsQueryHandler(_db).Handle(new GetSeriesReviewStatsQuery(_series.Id), default);

        var c = result.Value!.Chapters.Should().ContainSingle().Subject;
        (c.WaitingReview, c.InReview, c.AiMarksPending).Should().Be((0, 0, 1), "bản đã xác nhận không còn chờ");
    }

    [Fact]
    public async Task ReviewStats_SummarizesBibleByLatestRevision()
    {
        var bible = SeriesBible.Create(_series.Id, _series.WorkspaceId, "Bible");
        var locked = BibleEntry.Create(bible.Id, BibleEntryCategory.Character, "Goku", "Saiyan");
        var submitted = BibleEntry.Create(bible.Id, BibleEntryCategory.Character, "Vegeta", "Hoàng tử");
        _db.SeriesBibles.Add(bible);
        _db.BibleEntries.AddRange(locked, submitted);
        _db.BibleEntryRevisions.AddRange(
            BibleEntryRevision.Create(locked.Id, 1, "v1", "{}", "h1", reviewStatus: BibleRevisionStatus.ConceptSubmitted),
            BibleEntryRevision.Create(locked.Id, 2, "v2", "{}", "h2", reviewStatus: BibleRevisionStatus.CanonLocked),
            BibleEntryRevision.Create(submitted.Id, 1, "v1", "{}", "h3", reviewStatus: BibleRevisionStatus.ConceptSubmitted));
        await _db.SaveChangesAsync();

        var result = await new GetSeriesReviewStatsQueryHandler(_db).Handle(new GetSeriesReviewStatsQuery(_series.Id), default);

        result.Value!.Bible.Should().Be(new BibleReviewSummaryDto(2, 0, 1, 0, 1));
    }

    [Fact]
    public async Task ReviewStats_CountsEditionsWaitingForEditorAndProducer()
    {
        var inReview = ChapterEdition.Create(_chapter.Id, "en");
        inReview.SubmitTranslation(_artist);
        var editorApproved = ChapterEdition.Create(_chapter.Id, "vi");
        editorApproved.SubmitTranslation(_artist);
        editorApproved.ReviewApprove();
        _db.ChapterEditions.AddRange(inReview, editorApproved);
        await _db.SaveChangesAsync();

        var result = await new GetSeriesReviewStatsQueryHandler(_db).Handle(new GetSeriesReviewStatsQuery(_series.Id), default);

        var row = result.Value!.Chapters.Single();
        row.EditionsInReview.Should().Be(1);
        row.EditionsEditorApproved.Should().Be(1);
    }

    [Fact]
    public async Task ReviewStats_UnknownSeries_ReturnsNotFound()
    {
        var result = await new GetSeriesReviewStatsQueryHandler(_db).Handle(new GetSeriesReviewStatsQuery(Guid.NewGuid()), default);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(PanelForge.Application.Common.ResultErrorCodes.NotFound);
    }
}
