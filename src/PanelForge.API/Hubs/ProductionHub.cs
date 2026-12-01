using System.Security.Claims;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using PanelForge.Application.Features.Chapters.Queries.CanJoinChapterStream;

namespace PanelForge.API.Hubs;

/// <summary>
/// ASG-05: SignalR hub báo thay đổi sản xuất của chương (giao việc, nộp/duyệt, trả sửa, ảnh mới, bóng thoại) để
/// Kanban và bàn vẽ tự tải lại. Sự kiện <c>ChapterChanged</c> chỉ mang id chương và loại thay đổi, không mang nội dung;
/// client tải lại dữ liệu qua REST nên quyền đọc vẫn do API kiểm. Join phải là thành viên Series của chương.
/// </summary>
[Authorize]
public sealed class ProductionHub : Hub
{
    private readonly ISender _mediator;

    public ProductionHub(ISender mediator) => _mediator = mediator;

    public static string ChapterGroup(Guid chapterId) => $"chapter_{chapterId:D}";

    public async Task JoinChapter(string chapterId)
    {
        if (!Guid.TryParse(chapterId, out var id))
            throw new HubException("Mã chương không hợp lệ.");

        var allowed = await _mediator.Send(new CanJoinChapterStreamQuery(id, CurrentUserId()), Context.ConnectionAborted);
        if (!allowed)
            throw new HubException("Bạn không có quyền theo dõi chương này.");

        await Groups.AddToGroupAsync(Context.ConnectionId, ChapterGroup(id));
    }

    public async Task LeaveChapter(string chapterId)
    {
        if (Guid.TryParse(chapterId, out var id))
            await Groups.RemoveFromGroupAsync(Context.ConnectionId, ChapterGroup(id));
    }

    private Guid CurrentUserId()
    {
        var claim = Context.User?.FindFirstValue(ClaimTypes.NameIdentifier) ?? Context.User?.FindFirstValue("sub");
        return Guid.TryParse(claim, out var id) ? id : Guid.Empty;
    }
}
