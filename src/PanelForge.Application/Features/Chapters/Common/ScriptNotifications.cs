using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Features.SeriesWork.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Chapters.Common;

/// <summary>
/// D12: báo Writer những gì xảy ra với kịch bản họ đã gửi (góp ý mới, bắt đầu sản xuất, mở lại).
/// Người nhận: Writer đã gửi duyệt nếu có, cộng mọi Writer của Workspace (studio thường chỉ một Writer); trừ người gây ra.
/// </summary>
internal static class ScriptNotifications
{
    /// <summary>MK-5, MK-7: thông báo cùng người nhận, cùng loại, cùng chương, chưa đọc trong khoảng này thì gộp làm một.</summary>
    public static readonly TimeSpan GroupWindow = TimeSpan.FromMinutes(5);

    public static async Task NotifyWritersAsync(
        IPanelForgeDbContext db, Chapter chapter, Guid actorUserId, string title, string message, CancellationToken ct,
        NotificationType type = NotificationType.AssignmentUpdated)
    {
        foreach (var userId in await WriterRecipientsAsync(db, chapter, actorUserId, ct))
        {
            db.Notifications.Add(Notification.Create(
                userId, type, title, message, chapterId: chapter.Id));
        }
    }

    public static async Task<List<Guid>> WriterRecipientsAsync(
        IPanelForgeDbContext db, Chapter chapter, Guid actorUserId, CancellationToken ct)
    {
        var workspaceId = await db.Series.AsNoTracking()
            .Where(s => s.Id == chapter.SeriesId).Select(s => (Guid?)s.WorkspaceId).FirstOrDefaultAsync(ct);
        if (workspaceId is null) return [];

        // D10: Writer của Series
        var writers = await SeriesCapabilities.UserIdsWithRoleAsync(db, workspaceId.Value, chapter.SeriesId, WorkspaceRole.Writer, ct);
        if (chapter.ScriptSubmittedById is { } submitter) writers.Add(submitter);
        return writers.Where(id => id != actorUserId).Distinct().ToList();
    }

    /// <summary>Thông báo đang mở để gộp vào, hoặc null thì tạo mới.</summary>
    public static Task<Notification?> FindGroupAsync(
        IPanelForgeDbContext db, Guid userId, NotificationType type, Guid chapterId, DateTime now, CancellationToken ct)
    {
        var since = now - GroupWindow;
        return db.Notifications
            .Where(n => n.UserId == userId && n.Type == type && n.ChapterId == chapterId && n.AssignmentId == null
                && n.ReadAt == null && n.CreatedAt > since)
            .OrderByDescending(n => n.CreatedAt)
            .FirstOrDefaultAsync(ct);
    }

    public static async Task AddOrRefreshAsync(
        IPanelForgeDbContext db, Guid userId, NotificationType type, Guid chapterId, string title, string message, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        if (await FindGroupAsync(db, userId, type, chapterId, now, ct) is { } group)
            group.Refresh(title, message, now);
        else
            db.Notifications.Add(Notification.Create(userId, type, title, message, chapterId: chapterId));
    }
}
