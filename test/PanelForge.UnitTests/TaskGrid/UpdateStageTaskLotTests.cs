using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Features.TaskGrid.Commands.UpdateStageTaskLot;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.UnitTests.Common;
using Xunit;
using DomainSeries = PanelForge.Domain.Entities.Content.Series;

namespace PanelForge.UnitTests.TaskGrid;

/// <summary>Plan 43 C3: dời hạn lô có tuỳ chọn đẩy hạn toàn bộ lô khâu sau trong một giao dịch và ghi audit từng lô.</summary>
public class UpdateStageTaskLotTests
{
    private static (PanelForgeDbContext Db, Guid Producer, Chapter Chapter, StageTaskLot PencilLot, StageTaskLot InkLot, DateTime PencilDue, DateTime InkDue) Setup()
    {
        var producer = Guid.NewGuid();
        var artist = Guid.NewGuid();
        var db = InMemoryDb.Create(new FakeCurrentUser(producer, "producer@panelforge.local"));
        var studio = StudioWorkspace.Create("Studio", producer);
        // Ngày tính theo giờ thật so với hôm nay, nên đếm cả cuối tuần để ca test không phụ thuộc thứ trong tuần (SWS-D18).
        studio.SetSchedule(StudioWorkspace.DefaultTimeZone, StudioWorkspace.DefaultDigestHour, skipWeekends: false);
        var series = DomainSeries.Create(studio.Id, "Manga", ReadingDirection.RightToLeft);
        var pipeline = PipelineDefinition.Create(studio.Id, "Standard", seriesId: series.Id);
        var pencil = pipeline.AddStage("Pencil", "pencil", 1, allowedRole: WorkspaceRole.Artist, estimatedDurationDays: 3);
        var ink = pipeline.AddStage("Ink", "ink", 2, allowedRole: WorkspaceRole.Artist, estimatedDurationDays: 3);
        var chapter = Chapter.Create(series.Id, 1).InProduction();
        var page = Page.CreateNew(chapter.Id, 1, LayoutFormat.StandardPage, 800, 1200, 300);

        var pencilDue = DateTime.UtcNow.AddDays(5);
        var inkDue = DateTime.UtcNow.AddDays(8);
        var pencilLot = StageTaskLot.Create(series.Id, chapter.Id, pencil.Id, artist, WorkspaceRole.Artist, producer, "Pencil", pencilDue);
        var inkLot = StageTaskLot.Create(series.Id, chapter.Id, ink.Id, artist, WorkspaceRole.Artist, producer, "Ink", inkDue);
        var pTask = StageTask.Create(series.Id, chapter.Id, pencil.Id, page.Id);
        pTask.AssignTo(pencilLot.Id, true);
        var iTask = StageTask.Create(series.Id, chapter.Id, ink.Id, page.Id);
        iTask.AssignTo(inkLot.Id, false);

        db.AddRange(studio, series, pipeline, chapter, page, pencilLot, inkLot, pTask, iTask);
        db.SaveChanges();
        return (db, producer, chapter, pencilLot, inkLot, pencilDue, inkDue);
    }

    [Fact]
    public async Task ShiftDownstreamTrue_MovesDownstreamLotBySameDays_AndAuditsEachMovedLot()
    {
        var (db, producer, chapter, pencilLot, inkLot, pencilDue, inkDue) = Setup();
        var newPencilDue = pencilDue.AddDays(2);

        var res = await new UpdateStageTaskLotCommandHandler(db).Handle(
            new UpdateStageTaskLotCommand(chapter.Id, pencilLot.Id, producer, null, newPencilDue, false, ShiftDownstream: true), default);

        res.IsSuccess.Should().BeTrue(res.ErrorMessage);
        pencilLot.DueDate.Should().Be(newPencilDue);
        inkLot.DueDate.Should().Be(inkDue.AddDays(2));

        var logs = await db.AuditLogs.Where(a => a.Action == "UPDATE_STAGETASKLOT").ToListAsync();
        logs.Select(a => a.EntityId).Should().BeEquivalentTo([pencilLot.Id.ToString(), inkLot.Id.ToString()]);
    }

    [Fact]
    public async Task ShiftDownstreamFalse_KeepsDownstreamLotDueDate()
    {
        var (db, producer, chapter, pencilLot, inkLot, pencilDue, inkDue) = Setup();
        var newPencilDue = pencilDue.AddDays(2);

        var res = await new UpdateStageTaskLotCommandHandler(db).Handle(
            new UpdateStageTaskLotCommand(chapter.Id, pencilLot.Id, producer, null, newPencilDue, false, ShiftDownstream: false), default);

        res.IsSuccess.Should().BeTrue(res.ErrorMessage);
        pencilLot.DueDate.Should().Be(newPencilDue);
        inkLot.DueDate.Should().Be(inkDue);

        var logs = await db.AuditLogs.Where(a => a.Action == "UPDATE_STAGETASKLOT").ToListAsync();
        logs.Select(a => a.EntityId).Should().BeEquivalentTo([pencilLot.Id.ToString()]);
    }
}
