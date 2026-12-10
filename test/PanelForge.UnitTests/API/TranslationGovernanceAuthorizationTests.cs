using System.Reflection;
using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using PanelForge.API.Common.Attributes;
using PanelForge.API.Controllers;
using PanelForge.Application.Features.Audit.Queries.ExportAuditLogs;
using PanelForge.Application.Features.Audit.Queries.GetAuditLogs;
using PanelForge.Domain.Entities.Audit;
using PanelForge.Domain.Enums;
using PanelForge.UnitTests.Common;

namespace PanelForge.UnitTests.API;

public sealed class TranslationGovernanceAuthorizationTests
{
    [Fact]
    public async Task HideSystemLogsFiltersListAndExportBeforePaging()
    {
        await using var db = InMemoryDb.Create();
        db.AuditLogs.AddRange(AuditLog.Create("HUMAN", "User", userId: Guid.NewGuid()), AuditLog.Create("MACHINE", "User"));
        await db.SaveChangesAsync();
        var query = new GetAuditLogsQuery(PageSize: 1, HideContent: true, HideSystemLogs: true);
        var page = (await new GetAuditLogsQueryHandler(db).Handle(query, default)).Value!;
        page.TotalCount.Should().Be(1);
        page.Items.Single().Action.Should().Be("HUMAN");
        var csv = (await new ExportAuditLogsQueryHandler(db).Handle(new(query), default)).Value!;
        System.Text.Encoding.UTF8.GetString(csv.Content).Should().Contain("HUMAN").And.NotContain("MACHINE");
    }

    [Fact]
    public async Task AdminAuditListAndExportRedactLegacyDialogueButKeepQuotaMetadata()
    {
        await using var db = InMemoryDb.Create();
        db.AuditLogs.AddRange(
            AuditLog.Create("UPDATE_SCRIPTLINE", "ScriptLine", changesJson: "{\"Text\":\"private-dialogue\"}",
                details: "private-dialogue"),
            AuditLog.Create("UPDATE_AIWORKFLOWRUN", "AiWorkflowRun", changesJson: "{\"Prompt\":\"private-dialogue\"}"),
            AuditLog.Create("UPDATE_WORKSPACEAICONFIG", "WorkspaceAiConfig", changesJson: "{\"MonthlyTranslationTokenQuota\":500}"));
        await db.SaveChangesAsync();

        var query = new GetAuditLogsQuery(HideContent: true);
        var logs = (await new GetAuditLogsQueryHandler(db).Handle(query, default)).Value!.Items;
        logs.Where(a => a.EntityName is "ScriptLine" or "AiWorkflowRun")
            .Should().OnlyContain(a => a.ChangesJson == null && a.Details == null);
        var csv = (await new ExportAuditLogsQueryHandler(db).Handle(new(query), default)).Value!;
        System.Text.Encoding.UTF8.GetString(csv.Content).Should().NotContain("private-dialogue")
            .And.Contain("MonthlyTranslationTokenQuota");
        var producer = (await new GetAuditLogsQueryHandler(db).Handle(new(EntityName: "ScriptLine"), default)).Value!.Items;
        producer.Single().ChangesJson.Should().Contain("private-dialogue");
    }

    [Theory]
    [InlineData(typeof(AdminController), nameof(AdminController.UpdateWorkspaceResources))]
    [InlineData(typeof(AdminController), nameof(AdminController.UpdateAiRoute))]
    public async Task ProducerCannotChangeQuotaOrProvider(Type controller, string method)
    {
        await using var services = new ServiceCollection().AddLogging().AddAuthorizationCore().BuildServiceProvider();
        var provider = services.GetRequiredService<IAuthorizationPolicyProvider>();
        var authorization = services.GetRequiredService<IAuthorizationService>();
        var metadata = controller.GetCustomAttributes<AuthorizeAttribute>()
            .Concat(controller.GetMethod(method)!.GetCustomAttributes<AuthorizeAttribute>());
        var policy = await AuthorizationPolicy.CombineAsync(provider, metadata);
        policy.Should().NotBeNull();
        var producer = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Role, "Producer")], "test"));
        (await authorization.AuthorizeAsync(producer, null, policy!)).Succeeded.Should().BeFalse();
    }

    [Fact]
    public void WorkspaceUsageRequiresProducerRole()
    {
        var attribute = typeof(WorkspacesController).GetMethod(nameof(WorkspacesController.GetUsage))!
            .GetCustomAttribute<RequireWorkspaceRoleAttribute>();
        attribute.Should().NotBeNull();
        ((WorkspaceRole[])attribute!.Arguments!.Single()).Should().Equal(WorkspaceRole.Producer);
    }
}
