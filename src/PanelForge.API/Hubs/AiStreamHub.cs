using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using PanelForge.Application.Features.AiAgents.Queries.CanJoinRunStream;

namespace PanelForge.API.Hubs;

/// <summary>
/// Phát tín hiệu tiến trình AI Workflow. Client tải kết quả từng bước qua GET run.
/// BR-07, BR-23: chỉ gửi cho thành viên Series của run.
/// </summary>
[Authorize]
public sealed class AiStreamHub(ISender mediator, AuthorizedHubSubscriptions<AiStreamHub> subscriptions)
    : AuthorizedHub<AiStreamHub>(subscriptions)
{
    public static string RunGroup(Guid runId) => $"run_{runId:D}";

    public async Task JoinRun(string runId)
    {
        if (!Guid.TryParse(runId, out var id))
            throw new HubException("Mã run không hợp lệ.");

        var userId = CurrentUserId();
        var allowed = await mediator.Send(new CanJoinRunStreamQuery(id, userId), Context.ConnectionAborted);
        if (!allowed)
            throw new HubException("Bạn không có quyền theo dõi run này.");

        Subscribe(RunGroup(id), userId);
    }

    public Task LeaveRun(string runId)
    {
        if (Guid.TryParse(runId, out var id)) Unsubscribe(RunGroup(id));
        return Task.CompletedTask;
    }
}
