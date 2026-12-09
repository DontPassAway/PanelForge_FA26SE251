using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using PanelForge.Application.Features.Chapters.Queries.CanJoinChapterStream;

namespace PanelForge.API.Hubs;

/// <summary>
/// Sự kiện ChapterChanged báo màn sản xuất tải lại dữ liệu qua REST.
/// Kết nối phải có quyền thành viên Series của chương khi đăng ký và khi nhận sự kiện.
/// </summary>
[Authorize]
public sealed class ProductionHub(ISender mediator, AuthorizedHubSubscriptions<ProductionHub> subscriptions)
    : AuthorizedHub<ProductionHub>(subscriptions)
{
    public static string ChapterGroup(Guid chapterId) => $"chapter_{chapterId:D}";

    public async Task JoinChapter(string chapterId)
    {
        if (!Guid.TryParse(chapterId, out var id))
            throw new HubException("Mã chương không hợp lệ.");

        var userId = CurrentUserId();
        var allowed = await mediator.Send(new CanJoinChapterStreamQuery(id, userId), Context.ConnectionAborted);
        if (!allowed)
            throw new HubException("Bạn không có quyền theo dõi chương này.");

        Subscribe(ChapterGroup(id), userId);
    }

    public Task LeaveChapter(string chapterId)
    {
        if (Guid.TryParse(chapterId, out var id)) Unsubscribe(ChapterGroup(id));
        return Task.CompletedTask;
    }
}
