using FluentAssertions;
using Moq;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Assignments.Commands.StartChapterProduction;
using PanelForge.Application.Features.Chapters.Common;
using PanelForge.Application.Features.Chapters.Queries.GetChapterCast;
using PanelForge.Application.Features.Chapters.Services;
using PanelForge.Application.Features.ScriptPool;
using PanelForge.Application.Features.ScriptVersions;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Story;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.UnitTests.Common;
using Xunit;
using DomainSeries = PanelForge.Domain.Entities.Content.Series;

namespace PanelForge.UnitTests.Application.ScriptPool;

/// <summary>STY-12 / STY-13 / MK-3 (spec V3 §5.3–5.4): Kho kịch bản, luật Gate 1 mới và số ngày nhắc.</summary>
public sealed class ScriptPoolTests
{
    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    private readonly Mock<IWorkspaceAuthorizationService> _auth = new();
    private readonly Mock<IChapterCastGate> _gate = new();
    private readonly DomainSeries _series;
    private readonly Guid _producerId = Guid.NewGuid();
    private readonly Guid _writerId = Guid.NewGuid();
    private readonly Guid _editorId = Guid.NewGuid();
    private readonly Guid _artistId = Guid.NewGuid();

    public ScriptPoolTests()
    {
        var studio = StudioWorkspace.Create("Studio", _producerId);
        _series = DomainSeries.Create(studio.Id, "Series", ReadingDirection.LeftToRight);
        var pipeline = PipelineDefinition.Create(studio.Id, "Production", seriesId: _series.Id);
        var pencil = pipeline.AddStage("Pencil", "pencil", 1, allowedRole: WorkspaceRole.Artist, isInitial: true);
        _db.AddRange(studio, _series, pipeline, pencil);
        _db.SeriesMembers.Add(SeriesMember.Create(_series.Id, _artistId, WorkspaceRole.Artist));
        _db.SaveChanges();

        foreach (var (user, role) in new[]
                 {
                     (_producerId, WorkspaceRole.Producer), (_writerId, WorkspaceRole.Writer),
                     (_editorId, WorkspaceRole.Editor), (_artistId, WorkspaceRole.Artist)
                 })
            _auth.Setup(a => a.GetSeriesMemberRoleAsync(user, _series.Id, It.IsAny<CancellationToken>())).ReturnsAsync(role);

        _gate.Setup(g => g.EvaluateStartAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ChapterCastStartGateDto(true, []));
    }

    private Chapter AddChapter(decimal number, int pages = 20, bool submit = true)
    {
        var chapter = Chapter.Create(_series.Id, number, $"Chương {number}");
        _db.Chapters.Add(chapter);
        for (var n = 1; n <= pages; n++)
            _db.Pages.Add(Page.CreateNew(chapter.Id, n, LayoutFormat.StandardPage, 1200, 1800, 300));
        _db.ScriptLines.Add(ScriptLine.Create(chapter.Id, 1, stageDirection: "Opening"));
        _db.SaveChanges();
        if (!submit) return chapter;

        var snapshot = ScriptSnapshotBuilder.BuildAsync(_db, chapter.Id, default).GetAwaiter().GetResult();
        var version = ScriptVersion.Create(chapter.Id, 1, "Submitted", _writerId, snapshot.Hash,
            ScriptSnapshotBuilder.Serialize(snapshot.Rows), snapshot.LineCount);
        version.MarkSubmitted(_writerId);
        _db.ScriptVersions.Add(version);
        chapter.SubmitScript(_writerId, version.Id);
        _db.SaveChanges();
        return chapter;
    }

    private void BlockBible(Chapter chapter, string name = "Hero") =>
        _gate.Setup(g => g.EvaluateStartAsync(chapter.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ChapterCastStartGateDto(false, [new ChapterCastBlockerDto(Guid.NewGuid(), name, null, "chưa khoá Canon")]));

    private async Task<ScriptPoolDto> Pool(Guid userId)
    {
        var result = await new GetSeriesScriptPoolQueryHandler(_db, _auth.Object, _gate.Object)
            .Handle(new GetSeriesScriptPoolQuery(_series.Id, userId), default);
        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        return result.Value!;
    }

    [Fact]
    public async Task Pool_SortsInReviewChaptersIntoTiers_WriterFailuresWinOverBible()
    {
        var ready = AddChapter(1);
        var waitingBible = AddChapter(2);
        BlockBible(waitingBible);
        var both = AddChapter(3, pages: 0);
        BlockBible(both);
        var edited = AddChapter(4);
        _db.ScriptLines.Add(ScriptLine.Create(edited.Id, 2, stageDirection: "Edited after submit"));
        AddChapter(5, submit: false);
        await _db.SaveChangesAsync();

        var pool = await Pool(_producerId);

        pool.Chapters.Select(c => c.ChapterNumber).Should().Equal(1m, 2m, 3m, 4m);
        pool.Chapters.Single(c => c.ChapterId == ready.Id).Tier.Should().Be(ScriptPoolTier.Ready);
        var bibleRow = pool.Chapters.Single(c => c.ChapterId == waitingBible.Id);
        bibleRow.Tier.Should().Be(ScriptPoolTier.WaitingBible);
        bibleRow.FailedChecks.Should().ContainSingle(f => f.Code == ScriptPoolCheckCodes.BibleCanonLocked && f.Reason.Contains("Hero"));
        pool.Chapters.Single(c => c.ChapterId == both.Id).Tier.Should().Be(ScriptPoolTier.NeedsWriter);
        pool.Chapters.Single(c => c.ChapterId == both.Id).FailedChecks.Select(f => f.Code)
            .Should().BeEquivalentTo(ScriptPoolCheckCodes.ChapterPagesReady, ScriptPoolCheckCodes.BibleCanonLocked);
        var editedRow = pool.Chapters.Single(c => c.ChapterId == edited.Id);
        editedRow.Tier.Should().Be(ScriptPoolTier.NeedsWriter);
        editedRow.FailedChecks.Select(f => f.Code).Should().Equal(ScriptPoolCheckCodes.ScriptHashSynced);
        editedRow.LastSubmittedVersionNumber.Should().Be(1);
        pool.OutsidePool.Should().BeNull("only the Writer gets the outside-pool block");
        pool.ReminderDays.Should().Be(7);
    }

    [Fact]
    public async Task Pool_ManifestDriftSinceSubmit_FailsManifestInSync()
    {
        var chapter = AddChapter(1);
        var heroId = Guid.NewGuid();
        var binding = ChapterBibleBinding.Create(chapter.Id, heroId, Guid.NewGuid(), ChapterBibleBindingSource.Speaker);
        _db.ChapterBibleBindings.Add(binding);
        await _db.SaveChangesAsync();
        var version = _db.ScriptVersions.Single(v => v.Id == chapter.LastSubmittedVersionId);
        _db.SubmittedScriptManifests.Add(await SubmittedScriptManifestBuilder.CreateAsync(_db, chapter.Id, version, _writerId, default));
        binding.UpdateBinding(Guid.NewGuid(), ChapterBibleBindingSource.Speaker, chosenByWriter: false);
        await _db.SaveChangesAsync();

        var row = (await Pool(_producerId)).Chapters.Single();

        row.Tier.Should().Be(ScriptPoolTier.NeedsWriter);
        row.FailedChecks.Should().ContainSingle(f => f.Code == ScriptPoolCheckCodes.ManifestInSync);
        row.BibleTotal.Should().Be(1);
        row.BibleLocked.Should().Be(1);
    }

    [Fact]
    public async Task Pool_RowCarriesArcsCommentsOutOfOrderAndGate1Warnings()
    {
        var frozenFive = AddChapter(5);
        frozenFive.StartProduction(_producerId, "hash");
        AddChapter(5.5m, submit: false);
        var archived = AddChapter(4, submit: false);
        archived.Archive(_producerId, DateTime.UtcNow);
        var six = AddChapter(6, pages: 2);
        var arc = StoryArc.Create(_series.Id, "Arc A", null, 1);
        _db.StoryArcs.Add(arc);
        _db.StoryArcChapters.Add(arc.Link(six));
        _db.ScriptComments.Add(ScriptComment.Create(six.Id, null, null, "Fix", _editorId, six.LastSubmittedVersionId!.Value));
        await _db.SaveChangesAsync();

        var pool = await Pool(_editorId);

        pool.CrewMissingArtist.Should().BeFalse();
        pool.CrewMissingLetterer.Should().BeTrue();
        var row = pool.Chapters.Single();
        row.Arcs.Should().ContainSingle(a => a.Title == "Arc A");
        row.OpenCommentCount.Should().Be(1);
        row.OutOfOrderChapterNumbers.Should().Equal(5.5m);
        row.PageCount.Should().Be(2);
        row.TargetPageCount.Should().Be(20);
        row.PageCountOffTarget.Should().BeTrue();
        row.Gate1Warnings.Select(w => w.Code).Should().Equal(
            "CREW_MISSING_ARTIST_OR_LETTERER", "OPEN_SCRIPT_COMMENTS", "PAGE_COUNT_OFF_TARGET");
        row.Gate1Warnings.Last().Message.Should().Be("Chương có 2 trang, mục tiêu 20 trang.");
    }

    [Fact]
    public async Task Pool_WriterGetsDraftAndFrozenOutsidePool()
    {
        AddChapter(1);
        var draft = AddChapter(2, submit: false);
        var frozen = AddChapter(3);
        frozen.StartProduction(_producerId, "hash");
        await _db.SaveChangesAsync();

        var pool = await Pool(_writerId);

        pool.OutsidePool!.Select(c => (c.ChapterId, c.ScriptStatus))
            .Should().Equal((draft.Id, ScriptStatus.Draft), (frozen.Id, ScriptStatus.Frozen));
    }

    [Fact]
    public async Task Pool_ArtistIsForbidden()
    {
        var result = await new GetSeriesScriptPoolQueryHandler(_db, _auth.Object, _gate.Object)
            .Handle(new GetSeriesScriptPoolQuery(_series.Id, _artistId), default);

        result.ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
    }

    [Theory]
    [InlineData(5.5, new double[] { 5 }, new ScriptStatus[] { ScriptStatus.Frozen }, new double[0])]
    [InlineData(6, new double[] { 5.5 }, new ScriptStatus[] { ScriptStatus.InReview }, new double[] { 5.5 })]
    [InlineData(6, new double[] { 5, 7 }, new ScriptStatus[] { ScriptStatus.Draft, ScriptStatus.Draft }, new double[] { 5 })]
    public void OutOfOrder_ComparesDecimalNumbers(double number, double[] others, ScriptStatus[] statuses, double[] expected)
    {
        var rows = others.Select((n, i) => new ScriptPoolRules.ChapterOrderRow((decimal)n, ChapterStatus.PreProduction, statuses[i]));

        ScriptPoolRules.OutOfOrder((decimal)number, rows).Should().Equal(expected.Select(e => (decimal)e));
    }

    [Fact]
    public void OutOfOrder_IgnoresArchivedChapters() =>
        ScriptPoolRules.OutOfOrder(6, [new(5, ChapterStatus.Archived, ScriptStatus.Draft)]).Should().BeEmpty();

    [Theory]
    [InlineData(0)]
    [InlineData(30)]
    [InlineData(365)]
    public async Task ReminderDays_ProducerSetsValueInRange(int days)
    {
        var result = await new SetScriptPoolReminderDaysCommandHandler(_db, _auth.Object)
            .Handle(new SetScriptPoolReminderDaysCommand(_series.Id, _producerId, days), default);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        _db.Series.Single().ScriptPoolReminderDays.Should().Be(days);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(366)]
    public async Task ReminderDays_OutOfRange_IsValidationError(int days)
    {
        var result = await new SetScriptPoolReminderDaysCommandHandler(_db, _auth.Object)
            .Handle(new SetScriptPoolReminderDaysCommand(_series.Id, _producerId, days), default);

        result.ErrorCode.Should().Be(ResultErrorCodes.Validation);
        _db.Series.Single().ScriptPoolReminderDays.Should().Be(7);
    }

    [Theory]
    [InlineData(WorkspaceRole.Writer)]
    [InlineData(WorkspaceRole.Editor)]
    public async Task ReminderDays_NonProducer_IsForbidden(WorkspaceRole role)
    {
        var userId = role == WorkspaceRole.Writer ? _writerId : _editorId;
        var result = await new SetScriptPoolReminderDaysCommandHandler(_db, _auth.Object)
            .Handle(new SetScriptPoolReminderDaysCommand(_series.Id, userId, 3), default);

        result.ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
    }

    // ── Gate 1 (STY-13) ──

    private StartChapterProductionCommandHandler Gate1 => new(_db, new PassThroughUnitOfWork(), _gate.Object);

    [Fact]
    public async Task Gate1_OutOfOrderWithoutReason_Is400AndFreezesNothing()
    {
        AddChapter(5.5m, submit: false);
        var six = AddChapter(6);

        var result = await Gate1.Handle(new StartChapterProductionCommand(six.Id, _producerId, six.LastSubmittedVersionId, "  "), default);

        result.ErrorCode.Should().Be(ResultErrorCodes.Validation);
        six.ScriptStatus.Should().Be(ScriptStatus.InReview);
        _db.AuditLogs.Should().BeEmpty();
    }

    [Fact]
    public async Task Gate1_ReasonOver500_Is400()
    {
        var one = AddChapter(1);

        var result = await Gate1.Handle(
            new StartChapterProductionCommand(one.Id, _producerId, one.LastSubmittedVersionId, new string('x', 501)), default);

        result.ErrorCode.Should().Be(ResultErrorCodes.Validation);
        one.ScriptStatus.Should().Be(ScriptStatus.InReview);
    }

    [Fact]
    public async Task Gate1_OutOfOrderWithReason_StartsAndAuditsReason_ActivatesPlannedArcs_ReturnsWarnings()
    {
        AddChapter(5.5m, submit: false);
        var six = AddChapter(6, pages: 2);
        var planned = StoryArc.Create(_series.Id, "Planned", null, 1);
        var active = StoryArc.Create(_series.Id, "Active", null, 2);
        active.Activate();
        _db.StoryArcs.AddRange(planned, active);
        _db.StoryArcChapters.AddRange(planned.Link(six), active.Link(six));
        _db.ScriptComments.Add(ScriptComment.Create(six.Id, null, null, "Fix", _editorId, six.LastSubmittedVersionId!.Value));
        await _db.SaveChangesAsync();

        var result = await Gate1.Handle(
            new StartChapterProductionCommand(six.Id, _producerId, six.LastSubmittedVersionId, "Launch event tie-in"), default);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        six.Status.Should().Be(ChapterStatus.InProduction);
        planned.Status.Should().Be(StoryArcStatus.Active);
        active.Status.Should().Be(StoryArcStatus.Active);
        _db.AuditLogs.Single(a => a.Action == "START_CHAPTER_PRODUCTION").ChangesJson
            .Should().Contain("Launch event tie-in").And.Contain("5.5");
        result.Value!.Warnings.Select(w => w.Code).Should().Equal(
            "CREW_MISSING_ARTIST_OR_LETTERER", "OPEN_SCRIPT_COMMENTS", "PAGE_COUNT_OFF_TARGET");
    }

    [Fact]
    public async Task Gate1_InOrder_NeedsNoReason()
    {
        var five = AddChapter(5);
        five.StartProduction(_producerId, "hash");
        var fiveHalf = AddChapter(5.5m);
        await _db.SaveChangesAsync();

        var result = await Gate1.Handle(new StartChapterProductionCommand(fiveHalf.Id, _producerId, fiveHalf.LastSubmittedVersionId), default);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
    }

    [Fact]
    public void StoryArc_Activate_OnlyMovesPlanned()
    {
        var arc = StoryArc.Create(Guid.NewGuid(), "Arc", null, 1);

        arc.Activate().Should().BeTrue();
        arc.Status.Should().Be(StoryArcStatus.Active);
        arc.Activate().Should().BeFalse();
    }
}
