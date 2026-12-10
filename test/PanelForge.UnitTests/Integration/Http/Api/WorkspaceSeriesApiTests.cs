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
