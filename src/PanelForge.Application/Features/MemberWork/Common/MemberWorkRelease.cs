using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.MemberWork.Models;
using PanelForge.Application.Features.SeriesWork.Common;
using PanelForge.Application.Features.TaskGrid.Common;
using PanelForge.Domain.Entities.Audit;
using PanelForge.Domain.Entities.Identity;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.MemberWork.Common;

internal static class MemberWorkRelease
{
    /// <summary>
    /// UHC-P3/P4: trả ô đang duyệt về hàng đợi, trả ô chưa nộp về chưa giao, rồi báo Producer và Owner một lần về mọi việc còn lại.
    /// Phiếu sửa, ấn bản và thiết kế Bible vẫn đứng tên người cũ để danh sách "việc chưa giao" tìm lại được. Chưa lưu: người gọi lưu.
    /// </summary>
    /// <returns>Số việc chưa ai nhận.</returns>
    public static async Task<int> ReleaseAsync(
        IPanelForgeDbContext db, Guid workspaceId, Guid userId, Guid? actorId, Guid? seriesId, int reassigned, CancellationToken ct)
    {
        var series = MemberWorkItems.SeriesOf(db, workspaceId, seriesId);
        var seriesIds = await series.Select(s => s.Id).ToListAsync(ct);
        if (seriesIds.Count == 0) return 0;

        var reviews = await TaskGridRules.ReleaseReviewerAsync(db, userId, seriesIds, ct);
        var cells = await TaskGridRules.ReleaseMemberCellsAsync(db, userId, workspaceId, seriesIds, ct);
        var left = MemberWorkCountsDto.From(await MemberWorkItems.NonCellsAsync(db, series, userId, ct)) with { StageTasks = cells.Count };
        if (left.Total == 0 && reviews == 0) return 0;

        AuditReleased(db, workspaceId, userId, actorId, new ReleasedWork(cells.Select(c => c.Id).ToList(), left, reviews, reassigned));

        var name = await NameAsync(db, userId, ct);
        var parts = Describe(left);
        if (reviews > 0) parts.Add($"{reviews} ô đang duyệt về lại hàng đợi");
        foreach (var recipient in await CoordinatorsAsync(db, workspaceId, userId, ct))
            db.Notifications.Add(Notification.Create(recipient, NotificationType.MemberWorkUnassigned,
                left.Total > 0 ? "Việc chưa giao sau khi thành viên rời" : "Ô chờ duyệt về lại hàng đợi",
                $"{name} đã rời đội ngũ: {string.Join(" · ", parts)}.", seriesId: seriesId));
        return left.Total;
    }

    /// <summary>UHC-P1: Editor đổi vai trong Series thì ô đang giữ để duyệt về hàng đợi. Chưa lưu.</summary>
    public static async Task ReleaseReviewLocksAsync(
        IPanelForgeDbContext db, Guid workspaceId, Guid seriesId, Guid userId, Guid actorId, CancellationToken ct)
    {
        var reviews = await TaskGridRules.ReleaseReviewerAsync(db, userId, [seriesId], ct);
        if (reviews == 0) return;

        AuditReleased(db, workspaceId, userId, actorId, new ReleasedWork([], ReviewsReturned: reviews));
        var name = await NameAsync(db, userId, ct);
        foreach (var recipient in await CoordinatorsAsync(db, workspaceId, userId, ct))
            db.Notifications.Add(Notification.Create(recipient, NotificationType.ReviewLockReleased, "Ô chờ duyệt về lại hàng đợi",
                $"{name} không còn là Editor của Series: {reviews} ô đang duyệt về lại hàng đợi.", seriesId: seriesId));
    }

    public static void AuditReleased(IPanelForgeDbContext db, Guid workspaceId, Guid userId, Guid? actorId, ReleasedWork work) =>
        db.AuditLogs.Add(AuditLog.Create(MemberWorkItems.ReleasedAction, nameof(User), userId.ToString(), workspaceId, actorId,
            changesJson: JsonSerializer.Serialize(work)));

    /// <summary>Producer của Studio và Owner còn hoạt động, trừ chính người rời.</summary>
    public static async Task<List<Guid>> CoordinatorsAsync(IPanelForgeDbContext db, Guid workspaceId, Guid? exceptUserId, CancellationToken ct)
    {
        var ids = (await SeriesCapabilities.StudioProducerIdsAsync(db, workspaceId, ct))
            .Union(await db.StudioWorkspaces.Where(w => w.Id == workspaceId).Select(w => w.OwnerId).ToListAsync(ct))
            .Where(id => id != exceptUserId).ToList();
        var deactivated = await db.Users.Where(u => ids.Contains(u.Id) && !u.IsActive).Select(u => u.Id).ToListAsync(ct);
        return ids.Except(deactivated).ToList();
    }

    public static List<string> Describe(MemberWorkCountsDto counts) =>
        new (int Count, string Label)[]
        {
            (counts.StageTasks, "ô việc"), (counts.ChangeRequests, "phiếu sửa"), (counts.Editions, "ấn bản dịch"),
            (counts.TranslationPages, "trang dịch"), (counts.BibleDesigns, "thiết kế Bible")
        }.Where(x => x.Count > 0).Select(x => $"{x.Count} {x.Label}").ToList();

    public static async Task<string> NameAsync(IPanelForgeDbContext db, Guid userId, CancellationToken ct) =>
        await db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => u.FullName).FirstOrDefaultAsync(ct) ?? "Một thành viên";
}
