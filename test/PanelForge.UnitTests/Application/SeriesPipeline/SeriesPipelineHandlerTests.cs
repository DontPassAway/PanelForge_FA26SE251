using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Features.SeriesPipeline.Queries.GetSeriesPipeline;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.UnitTests.Common;
using Xunit;
using DomainSeries = PanelForge.Domain.Entities.Content.Series;

namespace PanelForge.UnitTests.Application.SeriesPipeline;

/// <summary>UC-03 bước 3: API Producer cấu hình pipeline của Series (chạy trên DbContext InMemory thật).</summary>
public class SeriesPipelineHandlerTests
{
    private readonly string _dbName = Guid.NewGuid().ToString();
    private readonly Guid _seriesId;
    private readonly List<Guid> _stageIds;

    public SeriesPipelineHandlerTests()
    {
        using var db = NewDb();
        var workspaceId = Guid.NewGuid();
        var series = DomainSeries.Create(workspaceId, "Series", ReadingDirection.RightToLeft);
        var pipeline = PipelineDefinition.Create(workspaceId, "Pipeline", seriesId: series.Id);
        pipeline.InsertStage("Script", null, null, null, WorkspaceRole.Writer, false, null);
        pipeline.InsertStage("Pencil", null, null, null, WorkspaceRole.Artist, false, null);
        pipeline.InsertStage("Review", null, null, null, WorkspaceRole.Editor, true, null);
        pipeline.InsertStage("Approved", null, null, null, WorkspaceRole.Editor, false, null);
        pipeline.RebuildDefaultTransitions();
        series.SetPipelineDefinition(pipeline.Id);

        db.Series.Add(series);
        db.PipelineDefinitions.Add(pipeline);
        db.SaveChanges();

        _seriesId = series.Id;
        _stageIds = pipeline.GetOrderedStages().Select(s => s.Id).ToList();
    }

    private PanelForgeDbContext NewDb() => InMemoryDb.Create(databaseName: _dbName);

    [Fact]
    public async Task Get_ShouldReturnOrderedStagesAndTransitions()
    {
        await using var db = NewDb();

        var result = await new GetSeriesPipelineQueryHandler(db).Handle(new GetSeriesPipelineQuery(_seriesId), default);

        result.IsSuccess.Should().BeTrue();
        result.Value!.Stages.Select(s => s.Name).Should().Equal("Script", "Pencil", "Review", "Approved");
        result.Value.Transitions.Should().NotBeEmpty();
    }

    [Fact]
    public async Task Get_UnknownSeries_ShouldReturnNotFound()
    {
        await using var db = NewDb();

        var result = await new GetSeriesPipelineQueryHandler(db).Handle(new GetSeriesPipelineQuery(Guid.NewGuid()), default);

        result.ErrorCode.Should().Be(ResultErrorCodes.NotFound);
    }

    [Fact]
    public void ApplyDefaults_LeavesDisabledToolsOff()
    {
        var pipeline = PipelineDefinition.CreateDefaultMangaPipeline(Guid.NewGuid());

        PanelForge.Application.Features.SeriesPipeline.Common.AiImageStageRules.ApplyDefaults(pipeline.Stages, [AiImageTool.LineArt]);

        pipeline.Stages.Single(s => s.Slug == "ink").AiImageTool.Should().Be(AiImageTool.None);
        pipeline.Stages.Single(s => s.Slug == "color").AiImageTool.Should().Be(AiImageTool.FlatColor);
        pipeline.Stages.Single(s => s.Slug == "pencil").AiImageTool.Should().Be(AiImageTool.TextToImage);
    }

}
