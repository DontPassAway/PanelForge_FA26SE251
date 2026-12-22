using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using PanelForge.Application.Features.AiConfig.Queries.GetWorkspaceAiConfig;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.UnitTests.Common;
using Xunit;

namespace PanelForge.UnitTests.Application.AiConfig;

/// <summary>GET /api/workspaces/{id}/ai-config tạo cấu hình khi đọc lần đầu: các request đầu tiên đồng thời không được trả 500.</summary>
public class GetWorkspaceAiConfigConcurrencyTests
{
    private readonly string _dbName = Guid.NewGuid().ToString();

    private async Task<Guid> SeedWorkspaceAsync()
    {
        await using var db = InMemoryDb.Create(databaseName: _dbName);
        var workspace = StudioWorkspace.Create("Studio", Guid.NewGuid());
        db.StudioWorkspaces.Add(workspace);
        await db.SaveChangesAsync();
        return workspace.Id;
    }

    [Fact]
    public async Task LosingFirstRequest_ReturnsConfigCreatedByTheOther()
    {
        var workspaceId = await SeedWorkspaceAsync();
        await using var winner = InMemoryDb.Create(databaseName: _dbName);
        var existing = WorkspaceAiConfig.Create(workspaceId, monthlyTokenQuota: 123_456);
        await using var loser = FailingInsertInterceptor.CreateDb(_dbName, new(
            PostgresErrorCodes.UniqueViolation, "ix_workspace_ai_configs_workspace_id", async () =>
            {
                winner.WorkspaceAiConfigs.Add(existing);
                await winner.SaveChangesAsync();
            }));

        var result = await new GetWorkspaceAiConfigQueryHandler(loser)
            .Handle(new GetWorkspaceAiConfigQuery(workspaceId), default);

        result.IsSuccess.Should().BeTrue();
        result.Value!.Id.Should().Be(existing.Id);
        result.Value.MonthlyTokenQuota.Should().Be(123_456);
        loser.ChangeTracker.HasChanges().Should().BeFalse();
        (await winner.WorkspaceAiConfigs.CountAsync(c => c.WorkspaceId == workspaceId)).Should().Be(1);
    }

    [Theory]
    [InlineData(PostgresErrorCodes.ForeignKeyViolation, "fk_workspace_ai_configs_studio_workspaces_workspace_id")]
    [InlineData(PostgresErrorCodes.UniqueViolation, "pk_workspace_ai_configs")]
    [InlineData(PostgresErrorCodes.UniqueViolation, "ix_workspace_ai_configs_workspace_id")] // trùng khoá nhưng không có bản để đọc lại
    public async Task OtherSaveErrors_AreNotSwallowed(string sqlState, string constraint)
    {
        var workspaceId = await SeedWorkspaceAsync();
        await using var db = FailingInsertInterceptor.CreateDb(_dbName, new(sqlState, constraint));

        var act = () => new GetWorkspaceAiConfigQueryHandler(db)
            .Handle(new GetWorkspaceAiConfigQuery(workspaceId), default);

        await act.Should().ThrowAsync<DbUpdateException>();
    }
}
