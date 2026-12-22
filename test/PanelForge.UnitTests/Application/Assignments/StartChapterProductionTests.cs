using FluentAssertions;
using Moq;
using PanelForge.Application.Common;
using PanelForge.Application.Features.Assignments.Commands.StartChapterProduction;
using PanelForge.Application.Features.Assignments.Common;
using PanelForge.Application.Features.Assignments.Models;
using PanelForge.Application.Features.Chapters.Common;
using PanelForge.Application.Features.Chapters.Queries.GetChapterCast;
using PanelForge.Application.Features.Chapters.Services;
using PanelForge.Application.Features.ScriptVersions;
using PanelForge.Application.Features.TaskGrid.Commands.GenerateStageTasks;
using PanelForge.Domain.Entities.Ai;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.UnitTests.Common;
using DomainSeries = PanelForge.Domain.Entities.Content.Series;

namespace PanelForge.UnitTests.Application.Assignments;

public sealed class StartChapterProductionTests
{
    private sealed class Fixture
    {
        public readonly PanelForgeDbContext Db = InMemoryDb.Create();
        public readonly PassThroughUnitOfWork UnitOfWork = new();
        public readonly Mock<IChapterCastGate> Gate = new();
        public readonly Guid ProducerId = Guid.NewGuid();
        public readonly Guid WriterId = Guid.NewGuid();
        public readonly Guid ArtistId = Guid.NewGuid();
        public readonly Chapter Chapter;

        public Fixture(bool legacySubmittedVersion = false, int pageCount = 4)
        {
            var studio = StudioWorkspace.Create("Studio", ProducerId);
            var series = DomainSeries.Create(studio.Id, "Series", ReadingDirection.LeftToRight);
            Chapter = Chapter.Create(series.Id, 1, "Chapter 1");
            var pipeline = PipelineDefinition.Create(studio.Id, "Production", seriesId: series.Id);
            var pencil = pipeline.AddStage(
                "Pencil", "pencil", 1, allowedRole: WorkspaceRole.Artist, isInitial: true);
            var letter = pipeline.AddStage(
                "Lettering", "lettering", 2, allowedRole: WorkspaceRole.Letterer);

            Db.AddRange(studio, series, Chapter, pipeline, pencil, letter);
            Db.WorkspaceMembers.AddRange(
                WorkspaceMember.Create(studio.Id, WriterId, WorkspaceRole.Writer),
                WorkspaceMember.Create(studio.Id, ArtistId, WorkspaceRole.Artist));
            Db.SeriesMembers.AddRange(
                SeriesMember.Create(series.Id, WriterId, WorkspaceRole.Writer),
                SeriesMember.Create(series.Id, ArtistId, WorkspaceRole.Artist));
            for (var pageNumber = 1; pageNumber <= pageCount; pageNumber++)
                Db.Pages.Add(Page.CreateNew(Chapter.Id, pageNumber, LayoutFormat.StandardPage, 1200, 1800, 300));
            Db.ScriptLines.Add(ScriptLine.Create(Chapter.Id, 1, stageDirection: "Opening action"));
            Db.SaveChanges();

            var snapshot = ScriptSnapshotBuilder.BuildAsync(Db, Chapter.Id, default).GetAwaiter().GetResult();
            var rowsJson = ScriptSnapshotBuilder.Serialize(snapshot.Rows);
            var version = ScriptVersion.Create(
                Chapter.Id, 1, "Submitted", WriterId, snapshot.Hash, rowsJson, snapshot.LineCount);
            version.MarkSubmitted(WriterId);
            Db.ScriptVersions.Add(version);
            Chapter.SubmitScript(WriterId, legacySubmittedVersion ? null : version.Id);
            Db.SaveChanges();

            Gate.Setup(g => g.EvaluateStartAsync(Chapter.Id, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new ChapterCastStartGateDto(true, []));
        }

        public StartChapterProductionCommandHandler Handler => new(Db, UnitOfWork, Gate.Object);

        public StartChapterProductionCommand Command() =>
            new(Chapter.Id, ProducerId, Chapter.LastSubmittedVersionId);
    }

    [Fact]
    public async Task HappyPath_FreezesScript_BuildsUnassignedGrid_AndAssignsNoOne()
    {
        var f = new Fixture();

        var result = await f.Handler.Handle(f.Command(), default);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value!.Chapter.ScriptStatus.Should().Be(ScriptStatus.Frozen);
        result.Value.Chapter.Status.Should().Be(ChapterStatus.InProduction);
        // Gate 1 (2026-12-09): chỉ chuyển trạng thái và sinh ô; Producer giao trên Lưới V3 sau đó.
        f.Db.StageTasks.Should().HaveCount(8).And.OnlyContain(t => t.Status == StageTaskStatus.Unassigned);
        f.Db.StageTaskLots.Should().BeEmpty();
        f.Db.AuditLogs.Should().ContainSingle(a => a.Action == "START_CHAPTER_PRODUCTION");
        f.UnitOfWork.ExecutionCount.Should().Be(1);
    }

    [Fact]
    public async Task AiSeries_BuildsTheSameGridAsAnyOtherSeries()
    {
        var f = new Fixture();
        f.Db.Series.Single().SetAiImageLevel(AiImageLevel.DraftPerStep);
        await f.Db.SaveChangesAsync();

        var result = await f.Handler.Handle(f.Command(), default);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value!.Chapter.Status.Should().Be(ChapterStatus.InProduction);
        var pencilId = f.Db.PipelineStages.Single(s => s.Slug == "pencil").Id;
        f.Db.StageTasks.Should().HaveCount(8).And.OnlyContain(t => t.Status == StageTaskStatus.Unassigned);
        f.Db.StageTasks.Where(t => t.PipelineStageId == pencilId).Select(t => t.PageId!.Value)
            .Should().BeEquivalentTo(f.Db.Pages.Select(p => p.Id), "Artist cần giữ ô mới dùng được AI vẽ trang");
    }

    /// <summary>Dòng nộp chương AI của luồng cũ chỉ khoá chương chưa có lưới; có lưới thì theo ô việc và cổng lưới.</summary>
    [Fact]
    public async Task AiSeries_OldSubmissionLocksOnlyWhileChapterHasNoGrid()
    {
        var f = new Fixture();
        var series = f.Db.Series.Single();
        series.SetAiImageLevel(AiImageLevel.DraftPerStep);
        f.Db.AiChapterSubmissions.Add(AiChapterSubmission.Create(series.WorkspaceId, series.Id, f.Chapter.Id,
            AiChapterSubmissionAction.Submitted, Guid.NewGuid()));
        await f.Db.SaveChangesAsync();
        var pageId = f.Db.Pages.Single(p => p.PageNumber == 1).Id;

        (await WorkScopeGuard.DenyAsync(f.Db, f.ArtistId, pageId, null, default))!.Code
            .Should().Be(ResultErrorCodes.AiChapterSubmitted, "chương AI cũ chưa có lưới vẫn khoá như trước");

        (await f.Handler.Handle(f.Command(), default)).IsSuccess.Should().BeTrue();
        var pencilId = f.Db.PipelineStages.Single(s => s.Slug == "pencil").Id;
        var cell = f.Db.StageTasks.Single(t => t.PipelineStageId == pencilId && t.PageId == pageId);
        var lot = StageTaskLot.Create(f.Chapter.SeriesId, f.Chapter.Id, pencilId, f.ArtistId, WorkspaceRole.Artist,
            f.ProducerId, null, null);
        f.Db.StageTaskLots.Add(lot);
        cell.AssignTo(lot.Id);
        cell.Start(true);
        await f.Db.SaveChangesAsync();

        (await WorkScopeGuard.DenyAsync(f.Db, f.ArtistId, pageId, null, default)).Should().BeNull("Artist đang giữ ô");
        var page2 = f.Db.Pages.Single(p => p.PageNumber == 2).Id;
        (await WorkScopeGuard.DenyAsync(f.Db, f.ArtistId, page2, null, default))!.Code
            .Should().Be(ResultErrorCodes.Forbidden, "trang chưa giao vẫn theo luật lưới");
        var gate = await ChapterLockGate.EvaluateAsync(f.Db, f.Chapter, default);
        gate.Should().Contain(i => i.Code == "TASK_GRID_NOT_APPROVED" && i.Blocking);
        gate.Should().NotContain(i => i.Code.StartsWith("AI_"));
    }

    [Fact]
    public async Task AiSeries_ChapterWithoutGrid_LockGateTellsProducerToCreateIt()
    {
        var f = new Fixture();
        f.Db.Series.Single().SetAiImageLevel(AiImageLevel.DraftPerStep);
        await f.Db.SaveChangesAsync();

        (await ChapterLockGate.EvaluateAsync(f.Db, f.Chapter, default))
            .Should().ContainSingle(i => i.Code == "AI_CHAPTER_NOT_SUBMITTED" && i.Blocking)
            .Which.Message.Should().Contain("Producer tạo lưới việc");
    }

    [Fact]
    public async Task GridAssignedBeforeGate1_KeepsThoseAssignments()
    {
        var f = new Fixture();
        (await new GenerateStageTasksCommandHandler(f.Db)
            .Handle(new(f.Chapter.Id, f.ProducerId), default)).IsSuccess.Should().BeTrue();
        var pencilId = f.Db.PipelineStages.Single(s => s.Slug == "pencil").Id;
        var page1 = f.Db.Pages.Single(p => p.PageNumber == 1).Id;
        var cell = f.Db.StageTasks.Single(t => t.PipelineStageId == pencilId && t.PageId == page1);
        var lot = StageTaskLot.Create(f.Chapter.SeriesId, f.Chapter.Id, pencilId, f.ArtistId, WorkspaceRole.Artist,
            f.ProducerId, null, null);
        f.Db.StageTaskLots.Add(lot);
        cell.AssignTo(lot.Id);
        f.Db.SaveChanges();

        var result = await f.Handler.Handle(f.Command(), default);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        f.Chapter.Status.Should().Be(ChapterStatus.InProduction);
        f.Db.StageTasks.Single(t => t.Id == cell.Id).LotId.Should().Be(lot.Id);
        f.Db.StageTasks.Should().HaveCount(8);
    }

    [Fact]
    public async Task ChapterWithoutPages_IsRejected_AndFreezesNothing()
    {
        var f = new Fixture(pageCount: 0);

        var result = await f.Handler.Handle(f.Command(), default);

        result.ErrorCode.Should().Be(ResultErrorCodes.Validation);
        f.Chapter.Status.Should().Be(ChapterStatus.PreProduction);
        f.Chapter.ScriptStatus.Should().Be(ScriptStatus.InReview);
        f.Db.AuditLogs.Should().BeEmpty();
    }

    [Fact]
    public async Task BibleBlockers_Return409WithStructuredBlockerList()
    {
        var f = new Fixture();
        var blocker = new ChapterCastBlockerDto(Guid.NewGuid(), "Hero", null, "Canon chưa khóa");
        f.Gate.Setup(g => g.EvaluateStartAsync(f.Chapter.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ChapterCastStartGateDto(false, [blocker]));

        var result = await f.Handler.Handle(f.Command(), default);

        result.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        result.ErrorDetails.Should().BeEquivalentTo(new[] { blocker });
        f.Chapter.ScriptStatus.Should().Be(ScriptStatus.InReview);
        f.Db.StageTasks.Should().BeEmpty();
    }

    [Fact]
    public async Task OpenScriptComments_DoNotBlockStartProduction()
    {
        var f = new Fixture();
        f.Db.ScriptComments.Add(ScriptComment.Create(
            f.Chapter.Id, null, null, "Please reconsider this line", f.ProducerId, Guid.NewGuid()));
        await f.Db.SaveChangesAsync();

        var result = await f.Handler.Handle(f.Command(), default);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        f.Db.ScriptComments.Single().IsResolved.Should().BeFalse();
        f.Chapter.Status.Should().Be(ChapterStatus.InProduction);
    }

    [Fact]
    public async Task Gate1_MovesOpenAndReopenedComments_ToUnresolvedAtFreeze()
    {
        var f = new Fixture();
        var open = ScriptComment.Create(f.Chapter.Id, null, null, "Open", f.ProducerId, Guid.NewGuid());
        var reopened = ScriptComment.Create(f.Chapter.Id, null, null, "Reopened", f.ProducerId, Guid.NewGuid());
        reopened.Close(Guid.NewGuid(), ScriptCommentResolution.Kept, "No");
        reopened.Reopen(f.ProducerId, "Please look again");
        var closed = ScriptComment.Create(f.Chapter.Id, null, null, "Closed", f.ProducerId, Guid.NewGuid());
        closed.Close(Guid.NewGuid(), ScriptCommentResolution.Fixed);
        var withdrawn = ScriptComment.Create(f.Chapter.Id, null, null, "Withdrawn", f.ProducerId, Guid.NewGuid());
        withdrawn.Withdraw(f.ProducerId);
        f.Db.ScriptComments.AddRange(open, reopened, closed, withdrawn);
        await f.Db.SaveChangesAsync();

        var result = await f.Handler.Handle(f.Command(), default);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        open.Status.Should().Be(ScriptCommentStatus.UnresolvedAtFreeze);
        reopened.Status.Should().Be(ScriptCommentStatus.UnresolvedAtFreeze);
        closed.Status.Should().Be(ScriptCommentStatus.Resolved);
        withdrawn.Status.Should().Be(ScriptCommentStatus.Withdrawn);
        f.Db.ChangeTracker.HasChanges().Should().BeFalse("the marks are saved with the freeze");
    }

    [Fact]
    public async Task ExpectedSubmittedVersionMatchesLegacySubmission_PinsThatVersion()
    {
        var f = new Fixture(legacySubmittedVersion: true);
        var submittedVersionId = f.Db.ScriptVersions.Single().Id;

        var result = await f.Handler.Handle(
            f.Command() with { ExpectedSubmittedVersionId = submittedVersionId }, default);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        f.Chapter.FrozenScriptVersionId.Should().Be(submittedVersionId);
    }

    [Fact]
    public async Task ExpectedSubmittedVersionOutdated_Returns409WithCurrentVersion_AndFreezesNothing()
    {
        var f = new Fixture();
        var outdatedId = Guid.NewGuid();

        var result = await f.Handler.Handle(
            f.Command() with { ExpectedSubmittedVersionId = outdatedId }, default);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(ResultErrorCodes.ScriptVersionOutdated);
        result.ErrorDetails.Should().BeEquivalentTo(new ScriptVersionOutdatedDto(
            outdatedId, f.Chapter.LastSubmittedVersionId, 1));
        f.Chapter.Status.Should().Be(ChapterStatus.PreProduction);
        f.Chapter.ScriptStatus.Should().Be(ScriptStatus.InReview);
        f.Db.StageTasks.Should().BeEmpty();
        f.Db.AuditLogs.Should().BeEmpty();
        f.UnitOfWork.ExecutionCount.Should().Be(1);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public async Task MissingExpectedVersion_ReturnsValidation_WithoutStartingProduction(string? versionId)
    {
        var f = new Fixture();

        var command = f.Command() with { ExpectedSubmittedVersionId = versionId is null ? null : Guid.Parse(versionId) };
        var result = await f.Handler.Handle(command, default);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(ResultErrorCodes.Validation);
        f.Chapter.Status.Should().Be(ChapterStatus.PreProduction);
        f.Chapter.ScriptStatus.Should().Be(ScriptStatus.InReview);
        f.Db.StageTasks.Should().BeEmpty();
        f.Db.AuditLogs.Should().BeEmpty();
    }

    // ── D2: manifest lúc gửi duyệt ──

    /// <summary>Chương dùng Hero bản <paramref name="revisionId"/>; ghi manifest cho bản kịch bản đã gửi.</summary>
    private static async Task<ChapterBibleBinding> SubmitWithManifest(Fixture f, Guid heroId, Guid? revisionId)
    {
        var binding = ChapterBibleBinding.Create(f.Chapter.Id, heroId, revisionId, ChapterBibleBindingSource.Speaker);
        f.Db.ChapterBibleBindings.Add(binding);
        await f.Db.SaveChangesAsync();
        var version = f.Db.ScriptVersions.Single(v => v.Id == f.Chapter.LastSubmittedVersionId);
        f.Db.SubmittedScriptManifests.Add(
            await SubmittedScriptManifestBuilder.CreateAsync(f.Db, f.Chapter.Id, version, f.WriterId, default));
        await f.Db.SaveChangesAsync();
        return binding;
    }

    [Fact]
    public async Task BibleUnchangedSinceSubmit_StartsProduction()
    {
        var f = new Fixture();
        await SubmitWithManifest(f, Guid.NewGuid(), Guid.NewGuid());

        var result = await f.Handler.Handle(f.Command(), default);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        f.Chapter.Status.Should().Be(ChapterStatus.InProduction);
    }

    [Fact]
    public async Task BibleChangedSinceSubmit_Returns409WithChanges_AndFreezesNothing()
    {
        var f = new Fixture();
        var heroId = Guid.NewGuid();
        var v1 = Guid.NewGuid();
        var v2 = Guid.NewGuid();
        var binding = await SubmitWithManifest(f, heroId, v1);
        binding.UpdateBinding(v2, ChapterBibleBindingSource.Speaker, chosenByWriter: false); // chuỗi kế thừa đổi sau khi gửi
        await f.Db.SaveChangesAsync();

        var result = await f.Handler.Handle(f.Command(), default);

        result.ErrorCode.Should().Be(ResultErrorCodes.ScriptManifestOutdated);
        var details = result.ErrorDetails.Should().BeOfType<ScriptManifestOutdatedDto>().Subject;
        details.ScriptVersionId.Should().Be(f.Chapter.LastSubmittedVersionId!.Value);
        details.Changes.Should().ContainSingle(c => c.BibleEntryId == heroId && c.SubmittedRevisionId == v1 && c.CurrentRevisionId == v2);
        f.Chapter.Status.Should().Be(ChapterStatus.PreProduction);
        f.Chapter.ScriptStatus.Should().NotBe(ScriptStatus.Frozen);
        f.Db.StageTasks.Should().BeEmpty();
    }

    [Fact]
    public async Task EntryWithoutDesignAtSubmit_GetsFirstRevisionLater_StartsProduction()
    {
        var f = new Fixture();
        var heroId = Guid.NewGuid();
        // Nhân vật mới chỉ có tên lúc gửi: chưa có phiên bản nên manifest rỗng
        var binding = await SubmitWithManifest(f, heroId, revisionId: null);
        binding.UpdateBinding(Guid.NewGuid(), ChapterBibleBindingSource.Speaker, chosenByWriter: false);
        await f.Db.SaveChangesAsync();

        var result = await f.Handler.Handle(f.Command(), default);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        f.Chapter.Status.Should().Be(ChapterStatus.InProduction);
    }

    [Fact]
    public async Task BibleRevisionRemovedSinceSubmit_Returns409()
    {
        var f = new Fixture();
        var heroId = Guid.NewGuid();
        var v1 = Guid.NewGuid();
        var binding = await SubmitWithManifest(f, heroId, v1);
        binding.UpdateBinding(null, ChapterBibleBindingSource.Speaker, chosenByWriter: false);
        await f.Db.SaveChangesAsync();

        var result = await f.Handler.Handle(f.Command(), default);

        result.ErrorCode.Should().Be(ResultErrorCodes.ScriptManifestOutdated);
        result.ErrorDetails.Should().BeOfType<ScriptManifestOutdatedDto>().Subject.Changes
            .Should().ContainSingle(c => c.BibleEntryId == heroId && c.SubmittedRevisionId == v1 && c.CurrentRevisionId == null);
    }
}
