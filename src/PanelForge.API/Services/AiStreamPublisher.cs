using Microsoft.AspNetCore.SignalR;
using PanelForge.AI.Contracts;
using PanelForge.API.Hubs;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiAgents.Queries.CanJoinRunStream;

namespace PanelForge.API.Services;

public sealed class AiStreamPublisher(
    IHubContext<AiStreamHub> hub,
    AuthorizedHubSubscriptions<AiStreamHub> subscriptions,
    ILogger<AiStreamPublisher> logger) : IAiStreamPublisher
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
        });

    public Task PublishRunStatusChangedAsync(
        Guid runId, string status, string? errorCode = null, string? errorMessage = null, CancellationToken ct = default)
        => PublishAsync(runId, "RunStatusChanged", new { runId, status, errorCode, errorMessage });

    private async Task PublishAsync(Guid runId, string eventName, object payload)
    {
        // Bước AI đã lưu xong (như ChapterChangePublisher): gửi có giới hạn thời gian riêng, lỗi hub không làm hỏng lệnh gọi.
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            var recipients = await subscriptions.GetAuthorizedConnectionIdsAsync(
                AiStreamHub.RunGroup(runId), userId => new CanJoinRunStreamQuery(runId, userId), timeout.Token);
            if (recipients.Count > 0)
                await hub.Clients.Clients(recipients).SendAsync(eventName, payload, timeout.Token);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not publish {EventName} for AI run {RunId}", eventName, runId);
        }
    }
}
