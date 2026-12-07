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
    private static readonly DateTime Due = new(2027, 1, 15, 16, 59, 0, DateTimeKind.Utc);

    private sealed class Fixture
    {
        public readonly PanelForgeDbContext Db = InMemoryDb.Create();
        public readonly PassThroughUnitOfWork UnitOfWork = new();
        public readonly Mock<IChapterCastGate> Gate = new();
        public readonly Guid ProducerId = Guid.NewGuid();
        public readonly Guid WriterId = Guid.NewGuid();
        public readonly Guid Artist1Id = Guid.NewGuid();
        public readonly Guid Artist2Id = Guid.NewGuid();
        public readonly Chapter Chapter;
        public readonly Scene Scene;

        public Fixture(bool legacySubmittedVersion = false)
        {
            var studio = StudioWorkspace.Create("Studio", ProducerId);
            var series = DomainSeries.Create(studio.Id, "Series", ReadingDirection.LeftToRight);
            Chapter = Chapter.Create(series.Id, 1, "Chapter 1");
            Scene = Scene.Create(Chapter.Id, 1, "Scene");
            var pipeline = PipelineDefinition.Create(studio.Id, "Production", seriesId: series.Id);
            var pencil = pipeline.AddStage(
                "Pencil", "pencil", 1, allowedRole: WorkspaceRole.Artist, isInitial: true);
            var letter = pipeline.AddStage(
                "Lettering", "lettering", 2, allowedRole: WorkspaceRole.Letterer);

            Db.AddRange(studio, series, Chapter, Scene, pipeline, pencil, letter);
            Db.WorkspaceMembers.AddRange(
                WorkspaceMember.Create(studio.Id, WriterId, WorkspaceRole.Writer),
                WorkspaceMember.Create(studio.Id, Artist1Id, WorkspaceRole.Artist),
                WorkspaceMember.Create(studio.Id, Artist2Id, WorkspaceRole.Artist));
            // Spec D10: vai trò chuyên môn theo Series
            Db.SeriesMembers.AddRange(
                SeriesMember.Create(series.Id, WriterId, WorkspaceRole.Writer),
                SeriesMember.Create(series.Id, Artist1Id, WorkspaceRole.Artist),
                SeriesMember.Create(series.Id, Artist2Id, WorkspaceRole.Artist));
            for (var pageNumber = 1; pageNumber <= 4; pageNumber++)
                Db.Pages.Add(Page.CreateNew(Chapter.Id, pageNumber, LayoutFormat.StandardPage, 1200, 1800, 300));
            Db.ScriptLines.Add(ScriptLine.Create(Scene.Id, 1, stageDirection: "Opening action"));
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

        public StartChapterProductionCommand Command(
            IReadOnlyList<ProductionPageAssignmentRequest>? artists = null) =>
            new(Chapter.Id, ProducerId, artists ??
            [
                new(Artist1Id, 1, 2),
                new(Artist2Id, 3, 4)
            ], ExpectedSubmittedVersionId: Chapter.LastSubmittedVersionId);
    }

    [Fact]
    public async Task AiSeries_StartsWithoutArtistRanges_AndBuildsNoGrid_OtherSeriesStillNeedRanges()
    {
        var f = new Fixture();

        (await f.Handler.Handle(f.Command([]), default)).ErrorMessage.Should().Contain("Artist");

        // Q45: Series bật AI sinh ảnh, Editor làm ảnh trên AI Studio nên Gate 1 không ép giao Artist/Letterer
        f.Db.Series.Single().SetAiImageLevel(AiImageLevel.DraftPerStep);
        await f.Db.SaveChangesAsync();
        var result = await f.Handler.Handle(f.Command([]), default);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value!.Chapter.Status.Should().Be(ChapterStatus.InProduction);
        result.Value.Lots.Should().BeEmpty();
        f.Db.StageTasks.Should().BeEmpty("không sinh lưới: ô trống sẽ chặn duyệt chương");
    }

    [Fact]
    public async Task HappyPath_FreezesScript_BuildsGridLots_AndStartsProduction()
    {
        var f = new Fixture();

        var result = await f.Handler.Handle(f.Command(), default);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value!.Chapter.ScriptStatus.Should().Be(ScriptStatus.Frozen);
        result.Value.Chapter.Status.Should().Be(ChapterStatus.InProduction);
        // Gate 1 giao trên Lưới V3, không tạo Assignment V2.
        result.Value.Assignments.Should().BeEmpty();
        f.Db.Assignments.Should().BeEmpty();
        // Không giao Letterer phụ việc → Artist nhận cả Pencil lẫn Lettering trên dải trang của mình (BR-31)
        result.Value.Lots.Should().HaveCount(4);
        result.Value.Lots.Select(l => (l.AssigneeUserId, l.TaskCount))
            .Should().BeEquivalentTo([(f.Artist1Id, 2), (f.Artist1Id, 2), (f.Artist2Id, 2), (f.Artist2Id, 2)]);
        f.Db.StageTasks.Count(t => t.Status == StageTaskStatus.Assigned).Should().Be(8);
        // Người nhận lô vào SeriesMembers, nếu không mở chương sẽ bị 403.
        f.Db.SeriesMembers.Select(m => m.UserId).Should().Contain([f.Artist1Id, f.Artist2Id]);
        f.Db.AuditLogs.Should().ContainSingle(a => a.Action == "START_CHAPTER_PRODUCTION");
        f.UnitOfWork.ExecutionCount.Should().Be(1);
    }

    [Fact]
    public async Task FirstStageOnly_AssignsOnlyFirstArtistStage_KeepsExplicitLetterer()
    {
        var f = new Fixture();
        var pipelineId = f.Db.PipelineStages.First().PipelineDefinitionId;
        f.Db.Add(PipelineStage.Create(pipelineId, "Ink", "ink", 3, allowedRole: WorkspaceRole.Artist));
        var lettererId = Guid.NewGuid();
        f.Db.Add(WorkspaceMember.Create(f.Db.WorkspaceMembers.First().WorkspaceId, lettererId, WorkspaceRole.Letterer));
        f.Db.Add(SeriesMember.Create(f.Chapter.SeriesId, lettererId, WorkspaceRole.Letterer));
        f.Db.SaveChanges();
        var stageNames = f.Db.PipelineStages.ToDictionary(s => s.Id, s => s.Name);

        // N2: không Letterer → chỉ Pencil, bỏ nhánh Artist kiêm Lettering và các công đoạn Artist sau
        var onlyPencil = await f.Handler.Handle(f.Command() with { FirstStageOnly = true }, default);
        onlyPencil.IsSuccess.Should().BeTrue(onlyPencil.ErrorMessage);
        onlyPencil.Value!.Lots.Select(l => stageNames[l.PipelineStageId]).Should().OnlyContain(n => n == "Pencil").And.HaveCount(2);

        var g = new Fixture();
        g.Db.Add(WorkspaceMember.Create(g.Db.WorkspaceMembers.First().WorkspaceId, lettererId, WorkspaceRole.Letterer));
        g.Db.Add(SeriesMember.Create(g.Chapter.SeriesId, lettererId, WorkspaceRole.Letterer));
        g.Db.SaveChanges();
        var names = g.Db.PipelineStages.ToDictionary(s => s.Id, s => s.Name);
        var withLetterer = await g.Handler.Handle(
            g.Command([new(g.Artist1Id, 1, 4)]) with { LettererAssignments = [new(lettererId, 1, 4)], FirstStageOnly = true },
            default);
        withLetterer.IsSuccess.Should().BeTrue(withLetterer.ErrorMessage);
        withLetterer.Value!.Lots.Select(l => (names[l.PipelineStageId], l.AssigneeUserId))
            .Should().BeEquivalentTo([("Pencil", g.Artist1Id), ("Lettering", lettererId)]);
    }

    [Fact]
    public async Task ChapterWithGridGeneratedBeforeGate1_StillStartsProduction()
    {
        var f = new Fixture();
        // Producer sinh lưới trước khi bấm Start Production (trước đây làm chương kẹt ở PreProduction).
        (await new PanelForge.Application.Features.TaskGrid.Commands.GenerateStageTasks.GenerateStageTasksCommandHandler(f.Db)
            .Handle(new(f.Chapter.Id, f.ProducerId), default)).IsSuccess.Should().BeTrue();

        var result = await f.Handler.Handle(f.Command(), default);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        f.Chapter.Status.Should().Be(ChapterStatus.InProduction);
        result.Value!.Lots.Should().HaveCount(4);
    }

    [Fact]
    public async Task ArtistRangesCoverEveryArtistStage_AndLettererRangesTakeLettering()
    {
        var f = new Fixture();
        var pipelineId = f.Db.PipelineStages.First().PipelineDefinitionId;
        var ink = PipelineStage.Create(pipelineId, "Ink", "ink", 3, allowedRole: WorkspaceRole.Artist);
        var lettererId = Guid.NewGuid();
        var workspaceId = f.Db.WorkspaceMembers.First().WorkspaceId;
        f.Db.AddRange(ink, WorkspaceMember.Create(workspaceId, lettererId, WorkspaceRole.Letterer),
            SeriesMember.Create(f.Chapter.SeriesId, lettererId, WorkspaceRole.Letterer));
        f.Db.SaveChanges();

        var result = await f.Handler.Handle(
            f.Command([new(f.Artist1Id, 1, 4)]) with { LettererAssignments = [new(lettererId, 1, 4)] },
            default);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var stageNames = f.Db.PipelineStages.ToDictionary(s => s.Id, s => s.Name);
        result.Value!.Lots.Select(l => (stageNames[l.PipelineStageId], l.AssigneeUserId, l.TaskCount))
            .Should().BeEquivalentTo([("Pencil", f.Artist1Id, 4), ("Ink", f.Artist1Id, 4), ("Lettering", lettererId, 4)]);
    }

    [Fact]
    public async Task RangeAlreadyAssignedToSomeoneElseOnGrid_Returns409()
    {
        var f = new Fixture();
        (await new PanelForge.Application.Features.TaskGrid.Commands.GenerateStageTasks.GenerateStageTasksCommandHandler(f.Db)
            .Handle(new(f.Chapter.Id, f.ProducerId), default)).IsSuccess.Should().BeTrue();
        var pencilId = f.Db.PipelineStages.Single(s => s.Slug == "pencil").Id;
        var page1 = f.Db.Pages.Single(p => p.PageNumber == 1).Id;
        var cell = f.Db.StageTasks.Single(t => t.PipelineStageId == pencilId && t.PageId == page1);
        var lot = StageTaskLot.Create(f.Chapter.SeriesId, f.Chapter.Id, pencilId, f.Artist2Id, WorkspaceRole.Artist,
            f.ProducerId, null, null);
        f.Db.StageTaskLots.Add(lot);
        cell.AssignTo(lot.Id);
        f.Db.SaveChanges();

        var result = await f.Handler.Handle(f.Command([new(f.Artist1Id, 1, 4)]), default);

        result.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        result.ErrorMessage.Should().Contain("1-4");
    }

    [Fact]
    public async Task OverlappingRanges_Return409NamingBothRanges()
    {
        var f = new Fixture();
        var command = f.Command([
            new(f.Artist1Id, 1, 3),
            new(f.Artist2Id, 3, 4)
        ]);

        var result = await f.Handler.Handle(command, default);

        result.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        result.ErrorMessage.Should().Contain("1-3").And.Contain("3-4");
        f.Chapter.Status.Should().Be(ChapterStatus.PreProduction);
        f.Db.Assignments.Should().BeEmpty();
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
        f.Db.Assignments.Should().BeEmpty();
    }

    [Fact]
    public async Task OpenScriptComments_DoNotBlockStartProduction()
    {
        var f = new Fixture();
        f.Db.ScriptComments.Add(ScriptComment.Create(
            f.Chapter.Id, f.Scene.Id, null, null, "Please reconsider this line", f.ProducerId));
        await f.Db.SaveChangesAsync();

        var result = await f.Handler.Handle(f.Command(), default);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        f.Db.ScriptComments.Single().IsResolved.Should().BeFalse();
        f.Chapter.Status.Should().Be(ChapterStatus.InProduction);
    }

    [Fact]
    public async Task AssignmentStepFailure_LeavesAllGate1ChangesRolledBack()
    {
        var f = new Fixture();
        var nonMember = Guid.NewGuid();

        var result = await f.Handler.Handle(
            f.Command([new(nonMember, 1, 4)]), default);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(ResultErrorCodes.Validation);
        f.Chapter.ScriptStatus.Should().Be(ScriptStatus.InReview);
        f.Chapter.Status.Should().Be(ChapterStatus.PreProduction);
        f.Db.Assignments.Should().BeEmpty();
        f.Db.AuditLogs.Should().BeEmpty();
        f.UnitOfWork.ExecutionCount.Should().Be(1);
    }

    [Fact]
    public async Task ExpectedSubmittedVersionMatchesCurrent_ProceedsToStartProduction()
    {
        var f = new Fixture();

        var result = await f.Handler.Handle(
            f.Command() with { ExpectedSubmittedVersionId = f.Chapter.LastSubmittedVersionId }, default);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        f.Chapter.Status.Should().Be(ChapterStatus.InProduction);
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
        f.Db.StageTaskLots.Should().BeEmpty();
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
        f.Db.StageTaskLots.Should().BeEmpty();
        f.Db.StageTasks.Should().BeEmpty();
        f.Db.AuditLogs.Should().BeEmpty();
    }

    // ── D2: manifest lúc gửi duyệt ──

    /// <summary>Chương dùng Hero bản <paramref name="revisionId"/>; ghi manifest cho bản kịch bản đã gửi.</summary>
    private static async Task<ChapterBibleBinding> SubmitWithManifest(Fixture f, Guid heroId, Guid revisionId)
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

    // ─── ASG-09: giao theo từng công đoạn ───────────────────────────────────

    private static (Guid Pencil, Guid Ink, Guid Letter, Guid LettererId) AddInkAndLetterer(Fixture f)
    {
        var pipelineId = f.Db.PipelineStages.First().PipelineDefinitionId;
        var ink = PipelineStage.Create(pipelineId, "Ink", "ink", 3, allowedRole: WorkspaceRole.Artist);
        var lettererId = Guid.NewGuid();
        var workspaceId = f.Db.WorkspaceMembers.First().WorkspaceId;
        f.Db.AddRange(ink, WorkspaceMember.Create(workspaceId, lettererId, WorkspaceRole.Letterer),
            SeriesMember.Create(f.Chapter.SeriesId, lettererId, WorkspaceRole.Letterer));
        f.Db.SaveChanges();
        return (f.Db.PipelineStages.Single(s => s.Slug == "pencil").Id, ink.Id,
            f.Db.PipelineStages.Single(s => s.Slug == "lettering").Id, lettererId);
    }

    [Fact]
    public async Task StageAssignments_GiveEachStageItsOwnPeopleRangesAndDueDates()
    {
        var f = new Fixture();
        var (pencil, ink, letter, lettererId) = AddInkAndLetterer(f);
        var due1 = DateTime.UtcNow.Date.AddDays(3);
        var due2 = DateTime.UtcNow.Date.AddDays(6);

        // Mode Kết hợp: Pencil chia 2 người, Ink một người cả chương, Letter cho Letterer.
        var result = await f.Handler.Handle(
            new StartChapterProductionCommand(f.Chapter.Id, f.ProducerId, [], ExpectedSubmittedVersionId: f.Chapter.LastSubmittedVersionId, StageAssignments:
            [
                new(pencil, f.Artist1Id, 1, 2, due1),
                new(pencil, f.Artist2Id, 3, 4, due1),
                new(ink, f.Artist2Id, 1, 4, due2),
                new(letter, lettererId, 1, 4, due2),
            ]),
            default);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value!.Lots.Select(l => (l.PipelineStageId, l.AssigneeUserId, l.TaskCount, l.DueDate))
            .Should().BeEquivalentTo(new[]
            {
                (pencil, f.Artist1Id, 2, (DateTime?)due1),
                (pencil, f.Artist2Id, 2, (DateTime?)due1),
                (ink, f.Artist2Id, 4, (DateTime?)due2),
                (letter, lettererId, 4, (DateTime?)due2),
            });
        f.Chapter.Status.Should().Be(ChapterStatus.InProduction);
    }

    [Fact]
    public async Task StageAssignments_PageWithoutAssignee_IsAllowed_AndArtistMayTakeLettering()
    {
        var f = new Fixture();
        var (pencil, _, letter, _) = AddInkAndLetterer(f);

        // A5: trang 4 của Pencil chưa ai nhận chỉ là cảnh báo ở FE; A6: Artist được nhận Letter.
        var result = await f.Handler.Handle(
            new StartChapterProductionCommand(f.Chapter.Id, f.ProducerId, [], ExpectedSubmittedVersionId: f.Chapter.LastSubmittedVersionId, StageAssignments:
            [
                new(pencil, f.Artist1Id, 1, 3, Due),
                new(letter, f.Artist2Id, 1, 4, Due),
            ]),
            default);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value!.Lots.Select(l => (l.PipelineStageId, l.AssigneeUserId, l.TaskCount))
            .Should().BeEquivalentTo([(pencil, f.Artist1Id, 3), (letter, f.Artist2Id, 4)]);
        var page4 = f.Db.Pages.Single(p => p.PageNumber == 4).Id;
        f.Db.StageTasks.Single(t => t.PipelineStageId == pencil && t.PageId == page4)
            .Status.Should().Be(StageTaskStatus.Unassigned);
    }

    [Fact]
    public async Task StageAssignments_FirstStageOnly_KeepsOnlyFirstArtistStage()
    {
        var f = new Fixture();
        var (pencil, ink, letter, lettererId) = AddInkAndLetterer(f);

        var result = await f.Handler.Handle(
            new StartChapterProductionCommand(f.Chapter.Id, f.ProducerId, [], ExpectedSubmittedVersionId: f.Chapter.LastSubmittedVersionId, FirstStageOnly: true, StageAssignments:
            [
                new(pencil, f.Artist1Id, 1, 4, Due),
                new(ink, f.Artist2Id, 1, 4, Due),
                new(letter, lettererId, 1, 4, Due),
            ]),
            default);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value!.Lots.Should().ContainSingle().Which.PipelineStageId.Should().Be(pencil);
    }

    [Fact]
    public async Task StageAssignments_RangeWithoutDueDate_IsRejected_AndNothingStarts()
    {
        var f = new Fixture();
        var (pencil, ink, _, _) = AddInkAndLetterer(f);

        var result = await f.Handler.Handle(
            new StartChapterProductionCommand(f.Chapter.Id, f.ProducerId, [], ExpectedSubmittedVersionId: f.Chapter.LastSubmittedVersionId, StageAssignments:
                [new(pencil, f.Artist1Id, 1, 4, Due), new(ink, f.Artist2Id, 1, 4)], FirstStageOnly: true),
            default);

        result.ErrorCode.Should().Be(ResultErrorCodes.Validation);
        f.Chapter.Status.Should().Be(ChapterStatus.PreProduction);
    }

    [Fact]
    public async Task StageAssignments_ChapterLevelStage_IsRejected_AndNothingStarts()
    {
        var f = new Fixture();
        var pipelineId = f.Db.PipelineStages.First().PipelineDefinitionId;
        var review = PipelineStage.Create(pipelineId, "Review", "review", 3,
            allowedRole: WorkspaceRole.Editor, isApprovalGate: true);
        f.Db.Add(review);
        f.Db.SaveChanges();

        var result = await f.Handler.Handle(
            new StartChapterProductionCommand(f.Chapter.Id, f.ProducerId, [], ExpectedSubmittedVersionId: f.Chapter.LastSubmittedVersionId, StageAssignments:
                [new(review.Id, f.Artist1Id, 1, 4, Due)]),
            default);

        result.ErrorCode.Should().Be(ResultErrorCodes.Validation);
        f.Chapter.Status.Should().Be(ChapterStatus.PreProduction);
    }

    [Fact]
    public async Task StageAssignments_OverlapInsideOneStage_Returns409()
    {
        var f = new Fixture();
        var (pencil, _, _, _) = AddInkAndLetterer(f);

        var result = await f.Handler.Handle(
            new StartChapterProductionCommand(f.Chapter.Id, f.ProducerId, [], ExpectedSubmittedVersionId: f.Chapter.LastSubmittedVersionId, StageAssignments:
            [
                new(pencil, f.Artist1Id, 1, 3, Due),
                new(pencil, f.Artist2Id, 3, 4, Due),
            ]),
            default);

        result.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        result.ErrorMessage.Should().Contain("Pencil");
        f.Chapter.Status.Should().Be(ChapterStatus.PreProduction);
    }

    [Fact]
    public async Task StageAssignments_SaveWholePlanOnChapter_AndOptionallySeriesDefault()
    {
        var f = new Fixture();
        var (pencil, ink, _, _) = AddInkAndLetterer(f);

        // ASG-10: chỉ giao công đoạn đầu nhưng vẫn lưu Ink trong kế hoạch để R1 giao sau.
        var result = await f.Handler.Handle(
            new StartChapterProductionCommand(f.Chapter.Id, f.ProducerId, [], ExpectedSubmittedVersionId: f.Chapter.LastSubmittedVersionId, FirstStageOnly: true,
                StageAssignments: [new(pencil, f.Artist1Id, 1, 4, Due), new(ink, f.Artist2Id, 1, 4, Due)],
                SplitMode: ProductionSplitMode.ByStage, SaveSplitModeAsSeriesDefault: true),
            default);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        f.Chapter.SplitMode.Should().Be(ProductionSplitMode.ByStage);
        ChapterSplitPlan.Read(f.Chapter.SplitPlanJson).Select(a => (a.PipelineStageId, a.AssigneeId))
            .Should().BeEquivalentTo([(pencil, f.Artist1Id), (ink, f.Artist2Id)]);
        f.Db.Series.Single().DefaultSplitMode.Should().Be(ProductionSplitMode.ByStage);

        var g = new Fixture();
        var (gPencil, _, _, _) = AddInkAndLetterer(g);
        (await g.Handler.Handle(
            new StartChapterProductionCommand(g.Chapter.Id, g.ProducerId, [], ExpectedSubmittedVersionId: g.Chapter.LastSubmittedVersionId,
                StageAssignments: [new(gPencil, g.Artist1Id, 1, 4, Due)], SplitMode: ProductionSplitMode.Combined),
            default)).IsSuccess.Should().BeTrue();
        g.Db.Series.Single().DefaultSplitMode.Should().BeNull("không tích lưu mặc định");
    }
}
