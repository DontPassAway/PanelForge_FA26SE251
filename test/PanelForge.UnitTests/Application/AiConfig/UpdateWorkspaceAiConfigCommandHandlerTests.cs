using FluentAssertions;
using Moq;
using PanelForge.Application.Features.AiConfig.Commands.UpdateWorkspaceAiConfig;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Domain.Entities.Ai;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.UnitTests.Common;
using Xunit;

namespace PanelForge.UnitTests.Application.AiConfig;

/// <summary>Plan 24: ai-config của Studio chỉ còn bật/tắt và hạn mức; API do tuyến nền tảng quyết định.</summary>
public class UpdateWorkspaceAiConfigCommandHandlerTests
{
    private readonly Mock<IPanelForgeDbContext> _db = new();

    private UpdateWorkspaceAiConfigCommandHandler Setup(
        List<StudioWorkspace> workspaces, List<WorkspaceAiConfig> configs,
        List<AiProviderCredential>? creds = null, List<AiRoute>? routes = null)
    {
        _db.Setup(d => d.StudioWorkspaces).Returns(DbSetMockHelper.CreateDbSetMock(workspaces));
        _db.Setup(d => d.WorkspaceAiConfigs).Returns(DbSetMockHelper.CreateDbSetMock(configs));
        _db.Setup(d => d.AiProviderCredentials).Returns(DbSetMockHelper.CreateDbSetMock(creds ?? []));
        _db.Setup(d => d.AiRoutes).Returns(DbSetMockHelper.CreateDbSetMock(routes ?? []));
        _db.Setup(d => d.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);
        return new UpdateWorkspaceAiConfigCommandHandler(_db.Object);
    }

    [Fact]
    public async Task Handle_WhenWorkspaceNotFound_ShouldReturnFailure()
    {
        var handler = Setup([], []);

        var result = await handler.Handle(new UpdateWorkspaceAiConfigCommand(Guid.NewGuid(), true, 500000), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("không tồn tại");
        _db.Verify(d => d.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_NewConfig_SavesQuota_AndListsAllThreeRoutesEvenWhenUnset()
    {
        var workspace = StudioWorkspace.Create("Test Studio", Guid.NewGuid());
        var configs = new List<WorkspaceAiConfig>();
        var handler = Setup([workspace], configs);

        var result = await handler.Handle(new UpdateWorkspaceAiConfigCommand(workspace.Id, true, 750000), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value!.MonthlyTokenQuota.Should().Be(750000);
        result.Value.Routes.Select(r => r.Capability).Should().Equal(AiCapability.Text, AiCapability.Image, AiCapability.Translation);
        result.Value.Routes.Should().OnlyContain(r => r.Primary == null);
        configs.Should().ContainSingle();
    }

    [Fact]
    public async Task Handle_NullTokenQuota_KeepsQuotaSetOnResourcesScreen_OPS24()
    {
        var workspace = StudioWorkspace.Create("Test Studio", Guid.NewGuid());
        var config = WorkspaceAiConfig.Create(workspace.Id, monthlyTokenQuota: 321_000);
        var handler = Setup([workspace], [config]);

        var result = await handler.Handle(new UpdateWorkspaceAiConfigCommand(workspace.Id, false, null), CancellationToken.None);

        result.Value!.MonthlyTokenQuota.Should().Be(321_000);
        result.Value.IsEnabled.Should().BeFalse();
    }

    [Fact]
    public async Task Handle_ReportsPlatformRoute_WithoutAnyKey()
    {
        var workspace = StudioWorkspace.Create("Test Studio", Guid.NewGuid());
        var primary = AiProviderCredential.Create("Gemini chính", AiProviderCredential.Gemini, null, "ENC", "gemini-2.5-flash", null);
        var fallback = AiProviderCredential.Create("OpenAI dự phòng", AiProviderCredential.OpenAi, null, "ENC2", "gpt-4o-mini", null);
        var route = AiRoute.Create(AiCapability.Text, primary.Id, fallback.Id, null, DateTime.UtcNow);
        var handler = Setup([workspace], [WorkspaceAiConfig.Create(workspace.Id)], [primary, fallback], [route]);

        var result = await handler.Handle(new UpdateWorkspaceAiConfigCommand(workspace.Id, false, 2000000), CancellationToken.None);

        var text = result.Value!.Routes.Single(r => r.Capability == AiCapability.Text);
        text.Primary!.Name.Should().Be("Gemini chính");
        text.Fallback!.ProviderType.Should().Be(AiProviderCredential.OpenAi);
        result.Value.IsEnabled.Should().BeFalse();
        result.Value.MonthlyTokenQuota.Should().Be(2000000);
    }
}
