using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Features.Series.Commands.UpdateSeries;
using PanelForge.Application.Features.Series.Models;
using PanelForge.Application.Features.SeriesPipeline.Commands.UpdatePipelineStage;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.UnitTests.Common;
using Xunit;
using DomainSeries = PanelForge.Domain.Entities.Content.Series;

namespace PanelForge.UnitTests.Application.SeriesTests;

/// <summary>TASK-36: đổi kiểu màu sau khi tạo Series, đồng bộ hai chiều với công đoạn Color (DbContext InMemory).</summary>
public class UpdateSeriesColorModeTests
{
    private readonly string _dbName = Guid.NewGuid().ToString();
    private readonly Guid _seriesId;
    private readonly Guid _colorStageId;
    private readonly List<Guid> _colorCellIds = new();

    public UpdateSeriesColorModeTests()
    {
        using var db = NewDb();
        var workspaceId = Guid.NewGuid();
        var series = DomainSeries.Create(workspaceId, "Series", ReadingDirection.RightToLeft);
        series.SetColorMode(SeriesColorMode.FullColor);
        var pipeline = PipelineDefinition.Create(workspaceId, "Pipeline", seriesId: series.Id);
        pipeline.AddStage("Pencil", "pencil", 1, null, WorkspaceRole.Artist, true, isInitial: true, isTerminal: false);
        pipeline.AddStage("Ink", "ink", 2, null, WorkspaceRole.Artist, false, isInitial: false, isTerminal: false).SetTrack("A");
        var color = pipeline.AddStage("Color", "color", 3, null, WorkspaceRole.Artist, false, isInitial: false, isTerminal: false);
        color.SetTrack("A");
        pipeline.AddStage("Letter", "letter", 4, null, WorkspaceRole.Letterer, true, isInitial: false, isTerminal: false).SetTrack("B");
        pipeline.AddStage("Approved", "approved", 5, null, WorkspaceRole.Editor, false, isInitial: false, isTerminal: true);
        pipeline.RebuildDefaultTransitions();
        series.SetPipelineDefinition(pipeline.Id);

        var chapterId = Guid.NewGuid();
        foreach (var number in new[] { 1, 2, 3 })
        {
            var page = Page.CreateNew(chapterId, number, LayoutFormat.StandardPage, 1200, 1800, 300);
            db.Pages.Add(page);
            var cell = StageTask.Create(series.Id, chapterId, color.Id, page.Id);
            db.StageTasks.Add(cell);
            _colorCellIds.Add(cell.Id);
        }

        db.Series.Add(series);
        db.PipelineDefinitions.Add(pipeline);
        db.SaveChanges();
        _seriesId = series.Id;
        _colorStageId = color.Id;
    }

    private PanelForgeDbContext NewDb() => InMemoryDb.Create(databaseName: _dbName);

    private async Task<Result<SeriesDto>> UpdateColor(SeriesColorMode mode, int? count = null)
    {
        await using var db = NewDb();
        return await new UpdateSeriesCommandHandler(db).Handle(new UpdateSeriesCommand(
            _seriesId, Guid.NewGuid(), "Series", null, ReadingDirection.RightToLeft, null,
            ColorMode: mode, ColorFirstPageCount: count), default);
    }

    private async Task<List<StageTaskStatus>> ColorCellStatuses()
    {
        await using var db = NewDb();
        var cells = await db.StageTasks.AsNoTracking().Where(t => _colorCellIds.Contains(t.Id)).ToListAsync();
        return _colorCellIds.Select(id => cells.Single(c => c.Id == id).Status).ToList();
    }

    [Fact]
    public async Task Monochrome_DisablesColorStage_AndCancelsUnassignedColorCells()
    {
        var result = await UpdateColor(SeriesColorMode.Monochrome);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value!.ColorMode.Should().Be(SeriesColorMode.Monochrome);
        await using var db = NewDb();
        (await db.PipelineStages.SingleAsync(s => s.Id == _colorStageId)).IsEnabled.Should().BeFalse();
        (await ColorCellStatuses()).Should().OnlyContain(s => s == StageTaskStatus.Cancelled);
    }

    [Fact]
    public async Task Monochrome_WhenColorCellAssigned_ReturnsConflictAndKeepsColor()
    {
        await using (var db = NewDb())
        {
            (await db.StageTasks.SingleAsync(t => t.Id == _colorCellIds[0])).AssignTo(Guid.NewGuid());
            await db.SaveChangesAsync();
        }

        var result = await UpdateColor(SeriesColorMode.Monochrome);

        result.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        await using var verify = NewDb();
        (await verify.Series.SingleAsync(s => s.Id == _seriesId)).ColorMode.Should().Be(SeriesColorMode.FullColor);
        (await verify.PipelineStages.SingleAsync(s => s.Id == _colorStageId)).IsEnabled.Should().BeTrue();
    }

    [Fact]
    public async Task ColorFirstPages_CancelsUnassignedColorOfPagesBeyondN()
    {
        var result = await UpdateColor(SeriesColorMode.ColorFirstPages, 2);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value!.ColorFirstPageCount.Should().Be(2);
        (await ColorCellStatuses()).Should().Equal(
            StageTaskStatus.Unassigned, StageTaskStatus.Unassigned, StageTaskStatus.Cancelled);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(101)]
    public async Task ColorFirstPages_WithoutValidPageCount_Fails(int? count)
    {
        var result = await UpdateColor(SeriesColorMode.ColorFirstPages, count);

        result.IsSuccess.Should().BeFalse();
        await using var db = NewDb();
        (await db.Series.SingleAsync(s => s.Id == _seriesId)).ColorMode.Should().Be(SeriesColorMode.FullColor);
    }

    [Fact]
    public async Task ColorMode_WhenPipelineHasNoColorStage_FailsForColor()
    {
        await using (var db = NewDb())
        {
            var series = await db.Series.SingleAsync(s => s.Id == _seriesId);
            series.SetPipelineDefinition(null);
            await db.SaveChangesAsync();
        }

        (await UpdateColor(SeriesColorMode.FullColor)).ErrorCode.Should().Be(ResultErrorCodes.Validation);
        (await UpdateColor(SeriesColorMode.Monochrome)).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task TogglingColorStage_InPipelineConfig_UpdatesSeriesColorMode()
    {
        async Task<SeriesColorMode> Toggle(bool enabled)
        {
            await using (var db = NewDb())
            {
                var result = await new UpdatePipelineStageCommandHandler(db).Handle(new UpdatePipelineStageCommand(
                    _seriesId, _colorStageId, "Color", null, WorkspaceRole.Artist, false, null, IsEnabled: enabled), default);
                result.IsSuccess.Should().BeTrue(result.ErrorMessage);
            }
            await using var verify = NewDb();
            return (await verify.Series.SingleAsync(s => s.Id == _seriesId)).ColorMode;
        }

        (await Toggle(false)).Should().Be(SeriesColorMode.Monochrome);
        (await Toggle(true)).Should().Be(SeriesColorMode.FullColor);
    }
}
