using FluentAssertions;
using PanelForge.Application.Features.Attention;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Identity;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.UnitTests.Common;
using Xunit;
using DomainSeries = PanelForge.Domain.Entities.Content.Series;

namespace PanelForge.UnitTests.Attention;

/// <summary>Plan 43 C1: cảnh báo Producer khi khâu trước trễ làm khâu sau bị nén hạn hoặc quá hạn trước khi bắt đầu.</summary>
public class DownstreamSqueezeDetectorTests
{
    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    private readonly Guid _producer = Guid.NewGuid();
    private readonly Guid _pencilArtist = Guid.NewGuid();
    private readonly Guid _inkArtist = Guid.NewGuid();
    private readonly StageTaskLot _inkLot;

    public DownstreamSqueezeDetectorTests()
    {
        var studio = StudioWorkspace.Create("Studio", _producer);
        // Ngày tính theo giờ thật so với hôm nay, nên đếm cả cuối tuần để ca test không phụ thuộc thứ trong tuần (SWS-D18).
        studio.SetSchedule(StudioWorkspace.DefaultTimeZone, StudioWorkspace.DefaultDigestHour, skipWeekends: false);
        var series = DomainSeries.Create(studio.Id, "Manga", ReadingDirection.RightToLeft);
        var pipeline = PipelineDefinition.Create(studio.Id, "Standard", seriesId: series.Id);
        var pencil = pipeline.AddStage("Pencil", "pencil", 1, allowedRole: WorkspaceRole.Artist, estimatedDurationDays: 3);
        var ink = pipeline.AddStage("Ink", "ink", 2, allowedRole: WorkspaceRole.Artist, estimatedDurationDays: 3);
        var chapter = Chapter.Create(series.Id, 1).InProduction();
        var page = Page.CreateNew(chapter.Id, 1, LayoutFormat.StandardPage, 800, 1200, 300);

        var inkUser = User.Create("ha@panelforge.local", "Hà");
        typeof(User).GetProperty(nameof(User.Id))!.SetValue(inkUser, _inkArtist);

        var pencilDue = new DateTime(2027, 1, 10, 23, 59, 0, DateTimeKind.Utc);
        var inkDue = new DateTime(2027, 1, 13, 23, 59, 0, DateTimeKind.Utc);
        var pencilLot = StageTaskLot.Create(series.Id, chapter.Id, pencil.Id, _pencilArtist, WorkspaceRole.Artist, _producer, "Pencil", pencilDue);
        _inkLot = StageTaskLot.Create(series.Id, chapter.Id, ink.Id, _inkArtist, WorkspaceRole.Artist, _producer, "Ink", inkDue);
        var pencilCell = StageTask.Create(series.Id, chapter.Id, pencil.Id, page.Id);
        pencilCell.AssignTo(pencilLot.Id, prerequisitesApproved: true);
        var inkCell = StageTask.Create(series.Id, chapter.Id, ink.Id, page.Id);
        inkCell.AssignTo(_inkLot.Id, prerequisitesApproved: false);

        _db.AddRange(
            studio, series, pipeline, chapter, page, inkUser,
            WorkspaceMember.Create(studio.Id, _pencilArtist, WorkspaceRole.Member),
            WorkspaceMember.Create(studio.Id, _inkArtist, WorkspaceRole.Member),
            pencilLot, _inkLot, pencilCell, inkCell);
        _db.SaveChanges();
    }

    private Task<IReadOnlyList<AttentionCandidate>> Detect(DateTime now) =>
        new DownstreamSqueezeDetector(_db).DetectAsync(new AttentionScanContext(_db, null, now, new AttentionOptions()), default);

    [Fact]
    public async Task UpstreamOverdue_SqueezesDownstream_RaisesDownstreamSqueezed()
    {
        var now = new DateTime(2027, 1, 12, 23, 59, 0, DateTimeKind.Utc);
        var found = await Detect(now);

        var candidate = found.Should().ContainSingle().Subject;
        candidate.Key.Kind.Should().Be(AttentionKind.DownstreamSqueezed);
        candidate.Key.SubjectId.Should().Be(_inkLot.Id);
        candidate.Severity.Should().Be(AttentionSeverity.Warning);
        candidate.Notifications.Should().ContainSingle(n =>
            n.UserId == _producer && n.Title == "Pencil trễ 2 ngày. Ink của Hà còn 1/3 ngày.");
    }

    [Fact]
    public async Task UpstreamOverdue_PastDownstreamDue_RaisesDownstreamOverdue()
    {
        var now = new DateTime(2027, 1, 14, 23, 59, 0, DateTimeKind.Utc);
        var found = await Detect(now);

        var candidate = found.Should().ContainSingle().Subject;
        candidate.Key.Kind.Should().Be(AttentionKind.DownstreamOverdue);
        candidate.Key.SubjectId.Should().Be(_inkLot.Id);
        candidate.Severity.Should().Be(AttentionSeverity.Warning);
        candidate.Notifications.Should().ContainSingle(n =>
            n.UserId == _producer && n.Title == "Ink của Hà quá hạn khi chưa bắt đầu.");
    }

    [Fact]
    public async Task UpstreamNotOverdueYet_RaisesNothing()
    {
        var now = new DateTime(2027, 1, 9, 23, 59, 0, DateTimeKind.Utc);
        var found = await Detect(now);

        found.Should().BeEmpty();
    }
}
