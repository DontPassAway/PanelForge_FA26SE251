using Microsoft.AspNetCore.SignalR;
using PanelForge.AI.Contracts;
using PanelForge.API.Hubs;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiAgents.Queries.CanJoinRunStream;

namespace PanelForge.API.Services;

public sealed class AiStreamPublisher(
    IHubContext<AiStreamHub> hub, AuthorizedHubSubscriptions<AiStreamHub> subscriptions) : IAiStreamPublisher
{
    public Task PublishStepRecordedAsync(Guid runId, AgentStepReport report, string runStatus, CancellationToken ct = default)
        => PublishAsync(runId, "StepRecorded", new
        {
            runId,
            stepIndex = report.StepIndex,
            agent = report.Agent,
            round = report.Round,
            succeeded = report.Succeeded,
            runStatus
        }, ct);

    public Task PublishRunStatusChangedAsync(
        Guid runId, string status, string? errorCode = null, string? errorMessage = null, CancellationToken ct = default)
        => PublishAsync(runId, "RunStatusChanged", new { runId, status, errorCode, errorMessage }, ct);

    private async Task PublishAsync(Guid runId, string eventName, object payload, CancellationToken ct)
    {
        var recipients = await subscriptions.GetAuthorizedConnectionIdsAsync(
            AiStreamHub.RunGroup(runId), userId => new CanJoinRunStreamQuery(runId, userId), ct);
        if (recipients.Count > 0)
            await hub.Clients.Clients(recipients).SendAsync(eventName, payload, ct);
    }
}
