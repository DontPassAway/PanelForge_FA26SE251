using FluentAssertions;
using PanelForge.Application.Features.Attention;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.UnitTests.Common;
using Xunit;
using DomainSeries = PanelForge.Domain.Entities.Content.Series;

namespace PanelForge.UnitTests.Attention;

/// <summary>SWS-D17: ngưỡng nhắc việc theo nhịp ra chương của Series.</summary>
public class AttentionThresholdsTests
{
    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    private readonly Guid _owner = Guid.NewGuid();
    private readonly Guid _editor = Guid.NewGuid();
    private readonly Guid _artist = Guid.NewGuid();
    private readonly DomainSeries _series;
    private readonly PipelineStage _ink;

    public AttentionThresholdsTests()
    {
        var studio = StudioWorkspace.Create("Studio", _owner);
        _series = DomainSeries.Create(studio.Id, "Weekly", ReadingDirection.RightToLeft);
        _series.SetSchedulePolicy(ReviewerLockPolicy.SeriesScoped, SlaPreset.Weekly);
        var pipeline = PipelineDefinition.Create(studio.Id, "Manga", seriesId: _series.Id);
        _ink = pipeline.AddStage("Ink", "ink", 1, allowedRole: WorkspaceRole.Artist, isApprovalGate: true);
        _db.AddRange(studio, _series, pipeline,
            WorkspaceMember.Create(studio.Id, _editor, WorkspaceRole.Member), TestSlot.Of(_series.Id, _editor, WorkspaceRole.Editor),
            WorkspaceMember.Create(studio.Id, _artist, WorkspaceRole.Member), TestSlot.Of(_series.Id, _artist, WorkspaceRole.Artist));
        _db.SaveChanges();
    }

    private static DateTime In(double hours) => DateTime.UtcNow.AddHours(hours);

    private Task<IReadOnlyList<AttentionCandidate>> Detect(IAttentionDetector detector, DateTime now) =>
        detector.DetectAsync(new AttentionScanContext(_db, null, now, new AttentionOptions()), default);

    private StageTask AddSubmittedCell(Chapter chapter)
    {
        var lot = StageTaskLot.Create(_series.Id, chapter.Id, _ink.Id, _artist, WorkspaceRole.Artist, _owner, "Ink", In(-1));
        var cell = StageTask.Create(_series.Id, chapter.Id, _ink.Id, Guid.NewGuid());
        cell.AssignTo(lot.Id, prerequisitesApproved: true);
        cell.Start(prerequisitesApproved: true);
        var submission = StageTaskSubmission.Create(cell.Id, chapter.Id, _artist, 1, null, autoApproved: false);
        cell.Submit(submission.Id, isApprovalGate: true);
        _db.AddRange(lot, cell, submission);
        _db.SaveChanges();
        return cell;
    }

    [Fact]
    public void For_ReturnsPresetValues()
    {
        var defaults = new AttentionOptions
        {
            ReviewLockHours = 30,
            ReviewQueueHours = 60,
            PreProductionIdleDays = 10,
            ScriptPoolDays = 9
        };

        AttentionThresholds.For(SlaPreset.Weekly, defaults).Should().Be(new AttentionThresholds(8, 12, 5, 5));
        AttentionThresholds.For(SlaPreset.BiWeekly, defaults).Should().Be(new AttentionThresholds(16, 24, 7, 7));
        AttentionThresholds.For(SlaPreset.Monthly, defaults).Should().Be(new AttentionThresholds(30, 60, 10, 9));
    }

    [Fact]
    public async Task ReviewLock_WeeklySeries_NotifiesAt8h()
    {
        var chapter = Chapter.Create(_series.Id, 1);
        chapter.InProduction();
        _db.Chapters.Add(chapter);
        var cell = AddSubmittedCell(chapter);
        cell.OpenReview(_editor);
        _db.SaveChanges();
        var detector = new ReviewLockDetector(_db);

        (await Detect(detector, In(7))).Should().BeEmpty();
        var first = (await Detect(detector, In(9))).Single();
        first.Notifications.Select(n => n.UserId).Should().BeEquivalentTo([_editor]);
        var escalated = (await Detect(detector, In(17))).Single();
        escalated.Notifications.Select(n => n.UserId).Should().BeEquivalentTo([_editor, _owner]);
    }

    [Fact]
    public async Task ReviewQueue_WeeklySeries_NotifiesAt12h()
    {
        var chapter = Chapter.Create(_series.Id, 1);
        chapter.InProduction();
        _db.Chapters.Add(chapter);
        AddSubmittedCell(chapter);
        var detector = new ReviewQueueDetector(_db);

        (await Detect(detector, In(11))).Should().BeEmpty();
        var first = (await Detect(detector, In(13))).Single();
        first.Notifications.Select(n => n.UserId).Should().BeEquivalentTo([_editor]);
        var escalated = (await Detect(detector, In(25))).Single();
        escalated.Notifications.Select(n => n.UserId).Should().BeEquivalentTo([_editor, _owner]);
    }

    [Fact]
    public async Task PreProductionIdle_WeeklySeries_NotifiesAt5Days()
    {
        var chapter = Chapter.Create(_series.Id, 1);
        _db.Chapters.Add(chapter);
        _db.ScriptLines.Add(ScriptLine.Create(chapter.Id, 1, "Line"));
        _db.SaveChanges();
        var detector = new PreProductionIdleDetector(_db);

        (await Detect(detector, In(24 * 4))).Should().BeEmpty();
        (await Detect(detector, In(24 * 6))).Single().Notifications.Select(n => n.UserId).Should().BeEquivalentTo([_owner]);
    }
}
