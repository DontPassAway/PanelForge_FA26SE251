using FluentAssertions;
using PanelForge.Application.Features.TaskGrid.Queries.PreviewLotDueChange;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.UnitTests.Common;
using Xunit;
using DomainSeries = PanelForge.Domain.Entities.Content.Series;

namespace PanelForge.UnitTests.TaskGrid;

/// <summary>Plan 43 C3: xem trước tác động lên khâu sau và ngày phát hành khi dời hạn lô.</summary>
public class PreviewLotDueChangeTests
{
    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    private readonly Guid _producer = Guid.NewGuid();
    private readonly Guid _artist = Guid.NewGuid();
    private readonly DomainSeries _series;
    private readonly PipelineStage _pencil;
    private readonly PipelineStage _ink;

    public PreviewLotDueChangeTests()
    {
        var studio = StudioWorkspace.Create("Studio", _producer);
        // Ngày tính theo giờ thật so với hôm nay, nên đếm cả cuối tuần để ca test không phụ thuộc thứ trong tuần (SWS-D18).
        studio.SetSchedule(StudioWorkspace.DefaultTimeZone, StudioWorkspace.DefaultDigestHour, skipWeekends: false);
        _series = DomainSeries.Create(studio.Id, "Manga", ReadingDirection.RightToLeft);
        var pipeline = PipelineDefinition.Create(studio.Id, "Standard", seriesId: _series.Id);
        _pencil = pipeline.AddStage("Pencil", "pencil", 1, allowedRole: WorkspaceRole.Artist, estimatedDurationDays: 3);
        _ink = pipeline.AddStage("Ink", "ink", 2, allowedRole: WorkspaceRole.Artist, estimatedDurationDays: 3);
        _db.AddRange(studio, _series, pipeline);
        _db.SaveChanges();
    }

    [Fact]
    public async Task Preview_MovePencilPlus2Days_ListsInkSqueezed_AndChecksRelease()
    {
        var chapter = Chapter.Create(_series.Id, 1, targetReleaseDate: new DateOnly(2027, 1, 14)).InProduction();
        var pencilDue = new DateTime(2027, 1, 10, 23, 59, 0, DateTimeKind.Utc);
        var inkDue = new DateTime(2027, 1, 13, 23, 59, 0, DateTimeKind.Utc);
        var pencilLot = StageTaskLot.Create(_series.Id, chapter.Id, _pencil.Id, _artist, WorkspaceRole.Artist, _producer, "Pencil", pencilDue);
        var inkLot = StageTaskLot.Create(_series.Id, chapter.Id, _ink.Id, _artist, WorkspaceRole.Artist, _producer, "Ink", inkDue);

        var pages = new[] { 3, 4, 5, 8 }.Select(n => Page.CreateNew(chapter.Id, n, LayoutFormat.StandardPage, 800, 1200, 300)).ToList();
        _db.AddRange(chapter, pencilLot, inkLot);
        _db.AddRange(pages);
        foreach (var page in pages)
        {
            var pTask = StageTask.Create(_series.Id, chapter.Id, _pencil.Id, page.Id);
            pTask.AssignTo(pencilLot.Id, prerequisitesApproved: true);
            var iTask = StageTask.Create(_series.Id, chapter.Id, _ink.Id, page.Id);
            iTask.AssignTo(inkLot.Id, prerequisitesApproved: false);
            _db.AddRange(pTask, iTask);
        }
        _db.SaveChanges();

        var handler = new PreviewLotDueChangeQueryHandler(_db);
        var newDue = pencilDue.AddDays(2);
        var res = await handler.Handle(new PreviewLotDueChangeQuery(chapter.Id, pencilLot.Id, newDue), default);

        res.IsSuccess.Should().BeTrue(res.ErrorMessage);
        var preview = res.Value!;
        var inkImpact = preview.Downstream.Should().ContainSingle().Subject;
        inkImpact.LotId.Should().Be(inkLot.Id);
        inkImpact.StageName.Should().Be("Ink");
        inkImpact.CurrentDue.Should().Be(inkDue);
        inkImpact.AvailableDaysAfter.Should().Be(1);
        inkImpact.Squeezed.Should().BeTrue();
        inkImpact.Pages.Should().Equal(3, 4, 5, 8);
        preview.ProjectedFinish.Should().Be(new DateOnly(2027, 1, 15));
        preview.PassesRelease.Should().BeFalse();

        // Không có ngày phát hành dự kiến -> PassesRelease = true
        var noReleaseChapter = Chapter.Create(_series.Id, 2, targetReleaseDate: null).InProduction();
        var nrPencilLot = StageTaskLot.Create(_series.Id, noReleaseChapter.Id, _pencil.Id, _artist, WorkspaceRole.Artist, _producer, "Pencil", pencilDue);
        var nrInkLot = StageTaskLot.Create(_series.Id, noReleaseChapter.Id, _ink.Id, _artist, WorkspaceRole.Artist, _producer, "Ink", inkDue);
        var nrPage = Page.CreateNew(noReleaseChapter.Id, 1, LayoutFormat.StandardPage, 800, 1200, 300);
        var nrPTask = StageTask.Create(_series.Id, noReleaseChapter.Id, _pencil.Id, nrPage.Id);
        nrPTask.AssignTo(nrPencilLot.Id, true);
        var nrITask = StageTask.Create(_series.Id, noReleaseChapter.Id, _ink.Id, nrPage.Id);
        nrITask.AssignTo(nrInkLot.Id, false);
        _db.AddRange(noReleaseChapter, nrPencilLot, nrInkLot, nrPage, nrPTask, nrITask);
        _db.SaveChanges();

        var noRelRes = await handler.Handle(new PreviewLotDueChangeQuery(noReleaseChapter.Id, nrPencilLot.Id, newDue), default);
        noRelRes.IsSuccess.Should().BeTrue();
        noRelRes.Value!.PassesRelease.Should().BeTrue();
    }
}
