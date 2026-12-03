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
        // IMP-0.4: chỉ Publisher đang được Studio này cấp quyền phát hành
        var systemPublisherIds = await db.StudioPublisherGrants.AsNoTracking()
            .Where(g => g.WorkspaceId == workspaceId && g.RevokedAt == null && g.PublisherUserId != producerUserId)
            .Join(db.Users.Where(u => u.Role == SystemRole.Publisher && u.IsActive), g => g.PublisherUserId, u => u.Id, (g, u) => u.Id)
            .ToListAsync(ct);
#pragma warning disable CS0618 // dữ liệu cũ: Publisher còn được ghi ở cấp Workspace
        var workspacePublisherIds = await ChapterReviewRules.MemberIdsAsync(db, workspaceId, WorkspaceRole.Publisher, producerUserId, ct);

        // Quyền phát hành xét vai trò trong Series: Publisher của Workspace chưa vào Series thì nhận thông báo mà bấm
        // Phát hành bị 403. Bàn giao là lúc Producer giao chương cho họ, nên thêm họ vào Series với vai trò Publisher.
        var seriesMemberIds = await db.SeriesMembers.Where(m => m.SeriesId == chapter.SeriesId).Select(m => m.UserId).ToListAsync(ct);
        foreach (var publisherId in workspacePublisherIds.Except(seriesMemberIds))
            db.SeriesMembers.Add(SeriesMember.Create(chapter.SeriesId, publisherId, WorkspaceRole.Publisher));
#pragma warning restore CS0618

        foreach (var publisherId in systemPublisherIds.Union(workspacePublisherIds).Distinct())
            db.Notifications.Add(ChapterReviewRules.Notify(publisherId, NotificationType.ChapterHandedOff, title, chapter));
    }
}
