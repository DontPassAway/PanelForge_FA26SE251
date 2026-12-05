using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Chapters.Common;

/// <summary>Báo Publisher khi Producer bàn giao chương hoặc một ấn bản để phát hành.</summary>
internal static class PublisherHandoverNotifier
{
    public static async Task NotifyAsync(
        IPanelForgeDbContext db, Chapter chapter, Guid workspaceId, Guid producerUserId, string title, CancellationToken ct)
    {
        // Spec Q44: Publisher là thành viên Studio vai Publisher; quyền phủ mọi Series nên không cần thêm vào Series.
        var publisherIds = await ChapterReviewRules.MemberIdsAsync(db, workspaceId, WorkspaceRole.Publisher, producerUserId, ct);
        foreach (var publisherId in publisherIds)
            db.Notifications.Add(ChapterReviewRules.Notify(publisherId, NotificationType.ChapterHandedOff, title, chapter));
    }
}
