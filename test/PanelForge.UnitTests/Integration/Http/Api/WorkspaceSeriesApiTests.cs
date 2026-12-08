using System.Net;
using System.Text.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Features.Series.Models;
using PanelForge.Application.Features.SeriesPipeline.Models;
using PanelForge.Application.Features.Workspaces.Models;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;

namespace PanelForge.UnitTests.Integration.Http.Api;

[Collection(ApiTestCollection.Name)]
public sealed class WorkspaceSeriesApiTests(ApiTestSuiteFixture fx)
{
    [Fact]
    public async Task TC_F01_06_InvitePlatformAdminAsMember_Returns400_AndCreatesNoMembership()
    {
        var studio = await fx.SeedStudioAsync();

        var response = await ApiTestSuiteFixture.PostJsonAsync(
            fx.ProducerClient,
            $"/api/workspaces/{studio.Id}/members",
            new AddWorkspaceMemberRequest { Email = fx.Admin.Email, Role = WorkspaceRole.Member });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var raw = await response.Content.ReadAsStringAsync();
        raw.Should().Contain("Administrator");
        using (var doc = JsonDocument.Parse(raw))
        {
            doc.RootElement.TryGetProperty("code", out _).Should().BeFalse("oracle yêu cầu 400 không có error code");
        }

        var created = await fx.WithDbAsync(db =>
            db.WorkspaceMembers.AnyAsync(m => m.WorkspaceId == studio.Id && m.UserId == fx.Admin.Id));
        created.Should().BeFalse();
    }

    [Fact]
    public async Task TC_F01_07_NonProducerInviteMember_Returns403_AndCreatesNoMembership()
    {
        var studio = await fx.SeedStudioAsync();

        var response = await ApiTestSuiteFixture.PostJsonAsync(
            fx.WriterClient,
            $"/api/workspaces/{studio.Id}/members",
            new AddWorkspaceMemberRequest { Email = fx.Outsider.Email, Role = WorkspaceRole.Member });

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var created = await fx.WithDbAsync(db =>
            db.WorkspaceMembers.AnyAsync(m => m.WorkspaceId == studio.Id && m.UserId == fx.Outsider.Id));
        created.Should().BeFalse();
    }

    [Fact]
    public async Task TC_F02_06_DeletePipelineStageWithTask_Returns409_AndKeepsAllFourStages()
    {
        Guid stage2Id = Guid.Empty;
        var (_, series) = await fx.SeedStudioAndSeriesAsync(extra: (db, studio, s) =>
        {
            var pipeline = PipelineDefinition.Create(studio.Id, "Pipeline 4 Stages", seriesId: s.Id);
            pipeline.InsertStage("Script", null, null, null, WorkspaceRole.Writer, false, null);
            var stage2 = pipeline.InsertStage("Pencil", null, null, null, WorkspaceRole.Artist, false, null);
            pipeline.InsertStage("Review", null, null, null, WorkspaceRole.Editor, true, null);
            pipeline.InsertStage("Approved", null, null, null, WorkspaceRole.Editor, false, null);
            pipeline.RebuildDefaultTransitions();
            s.SetPipelineDefinition(pipeline.Id);

            var chapter = Chapter.Create(s.Id, 1, "Chương 1");
            var page = Page.CreateNew(chapter.Id, 1, LayoutFormat.StandardPage, 1200, 1800, 300);

            db.PipelineDefinitions.Add(pipeline);
            db.Chapters.Add(chapter);
            db.Pages.Add(page);
            db.StageTasks.Add(StageTask.Create(s.Id, chapter.Id, stage2.Id, page.Id));
            stage2Id = stage2.Id;
        });

        var response = await fx.ProducerClient.DeleteAsync($"/api/series/{series.Id}/pipeline/stages/{stage2Id}");

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);

        var getResponse = await fx.ProducerClient.GetAsync($"/api/series/{series.Id}/pipeline");
        getResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var pipelineDto = await ApiTestSuiteFixture.ReadJsonAsync<SeriesPipelineDto>(getResponse);
        pipelineDto!.Stages.Should().HaveCount(4);

        var dbCount = await fx.WithDbAsync(db =>
            db.PipelineStages.CountAsync(st => st.PipelineDefinition!.SeriesId == series.Id));
        dbCount.Should().Be(4);
    }

    [Fact]
    public async Task TC_F02_07_WriterCreateSeries_Returns403WithProducerMessage_AndCreatesNoSeries()
    {
        var studio = await fx.SeedStudioAsync();

        var response = await ApiTestSuiteFixture.PostJsonAsync(
            fx.WriterClient,
            $"/api/workspaces/{studio.Id}/series",
            new CreateSeriesRequest("Series Trái Quyền", Format: "MANGA"));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await response.Content.ReadAsStringAsync()).Should().Contain("Producer");

        var count = await fx.WithDbAsync(db => db.Series.CountAsync(s => s.WorkspaceId == studio.Id));
        count.Should().Be(0);
    }
}
