using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Entities.Workspaces;
using DomainSeries = PanelForge.Domain.Entities.Content.Series;
using PanelForge.Application.Features.Panels.Commands.AssignPanelScriptLines;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.UnitTests.Common;
using Xunit;

namespace PanelForge.UnitTests.Application.Panels;

/// <summary>ScriptLine thuộc chương và neo tối đa một Panel cùng chương.</summary>
public class PanelScriptLineAnchorTests
{
    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    private readonly Guid _chapterId = Guid.NewGuid();
    private readonly Guid _user = Guid.NewGuid();

    private async Task<(Panel Panel, ScriptLine Line)> SeedAsync()
    {
        var page = Page.CreateNew(_chapterId, 1, LayoutFormat.StandardPage, 1000, 1500, 300);
        _db.Pages.Add(page);
        var panel = Panel.Create(page.Id, 1, 1);
        var line = ScriptLine.Create(_chapterId, 1, "Xin chào");
        _db.Panels.Add(panel);
        _db.ScriptLines.Add(line);
        await _db.SaveChangesAsync();
        return (panel, line);
    }

    [Fact]
    public async Task AssignScriptLines_ReplacesSet_AndMovesLineBetweenPanels()
    {
        var (panel, line) = await SeedAsync();
        var page2 = Page.CreateNew(_chapterId, 2, LayoutFormat.StandardPage, 1000, 1500, 300);
        _db.Pages.Add(page2);
        var panel2 = Panel.Create(page2.Id, 1, 1);
        _db.Panels.Add(panel2);
        await _db.SaveChangesAsync();
        var handler = new AssignPanelScriptLinesCommandHandler(_db);

        (await handler.Handle(new AssignPanelScriptLinesCommand(panel.Id, [line.Id], _user), default)).IsSuccess.Should().BeTrue();
        (await _db.ScriptLines.SingleAsync()).PanelId.Should().Be(panel.Id);

        // Phân trang lại: dòng chuyển sang panel khác, nội dung giữ nguyên
        await handler.Handle(new AssignPanelScriptLinesCommand(panel2.Id, [line.Id], _user), default);
        (await _db.ScriptLines.SingleAsync()).PanelId.Should().Be(panel2.Id);

        // Tập rỗng nhả dòng
        await handler.Handle(new AssignPanelScriptLinesCommand(panel2.Id, [], _user), default);
        (await _db.ScriptLines.SingleAsync()).PanelId.Should().BeNull();
    }

    [Fact]
    public async Task AssignScriptLines_CannotTakeLineOffAnApprovedPage()
    {
        var studio = StudioWorkspace.Create("Studio", _user);
        var series = DomainSeries.Create(studio.Id, "Lantern", ReadingDirection.RightToLeft);
        var chapter = Chapter.Create(series.Id, 1, "Lá thư");
        var def = PipelineDefinition.Create(studio.Id, "Pipeline", seriesId: series.Id);
        var pencil = PipelineStage.Create(def.Id, "Pencil", "pencil", 1, allowedRole: WorkspaceRole.Artist);
        var page1 = Page.CreateNew(chapter.Id, 1, LayoutFormat.StandardPage, 1000, 1500, 300);
        var page2 = Page.CreateNew(chapter.Id, 2, LayoutFormat.StandardPage, 1000, 1500, 300);
        var target = Panel.Create(page1.Id, 1, 1);
        var source = Panel.Create(page2.Id, 1, 1);
        var line = ScriptLine.Create(chapter.Id, 1, "Xin chào");
        line.AssignToPanel(source.Id);
        var approvedCell = StageTask.Create(series.Id, chapter.Id, pencil.Id, page2.Id);
        approvedCell.AssignTo(Guid.NewGuid());
        approvedCell.Start(prerequisitesApproved: true);
        approvedCell.Submit(null, isApprovalGate: false);
        _db.AddRange(studio, series, chapter, def, pencil, page1, page2, target, source, line, approvedCell);
        await _db.SaveChangesAsync();

        var result = await new AssignPanelScriptLinesCommandHandler(_db)
            .Handle(new AssignPanelScriptLinesCommand(target.Id, [line.Id], _user), default);

        result.ErrorCode.Should().Be(ResultErrorCodes.PageApproved);
        (await _db.ScriptLines.SingleAsync()).PanelId.Should().Be(source.Id);
    }

    [Fact]
    public async Task AssignScriptLines_RejectsLineFromOtherChapter()
    {
        var (panel, _) = await SeedAsync();
        var foreignLine = ScriptLine.Create(Guid.NewGuid(), 1, "Khác chapter");
        _db.ScriptLines.Add(foreignLine);
        await _db.SaveChangesAsync();

        var result = await new AssignPanelScriptLinesCommandHandler(_db)
            .Handle(new AssignPanelScriptLinesCommand(panel.Id, [foreignLine.Id], _user), default);

        result.IsSuccess.Should().BeFalse();
    }
}
