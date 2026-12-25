using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.MemberWork.Common;
using PanelForge.Application.Features.MemberWork.Models;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Attention;

/// <summary>UHC-P5: phiếu sửa, bản dịch, thiết kế Bible còn mở mà người giữ không còn là thành viên đang hoạt động → nhắc Producer.</summary>
public sealed class OrphanWorkDetector(IPanelForgeDbContext db) : IAttentionDetector
{
    public IReadOnlyList<AttentionKind> Kinds => [AttentionKind.OrphanWork];

    public async Task<IReadOnlyList<AttentionCandidate>> DetectAsync(AttentionScanContext ctx, CancellationToken ct)
    {
        var items = await MemberWorkItems.NonCellsAsync(db, ctx.Series, null, ct);
        var workspaceOf = await ctx.Series.Select(s => new { s.Id, s.WorkspaceId }).ToDictionaryAsync(s => s.Id, s => s.WorkspaceId, ct);
        // Lúc gỡ thành viên Producer đã được báo một lần, nên chờ hết chu kỳ nhắc lại rồi mới nhắc tiếp
        var since = ctx.Now.AddHours(-ctx.Options.RenotifyHours);
        var reported = (await db.AuditLogs.AsNoTracking()
            .Where(a => a.Action == MemberWorkItems.ReleasedAction && a.TimestampUtc > since)
            .Select(a => new { a.WorkspaceId, a.EntityId }).ToListAsync(ct))
            .Select(a => (a.WorkspaceId, a.EntityId)).ToHashSet();

        var orphans = new List<MemberWorkItemDto>();
        foreach (var item in items)
            if (!(await ctx.ActiveUsersAsync(workspaceOf[item.SeriesId], item.SeriesId, ct)).Contains(item.HolderUserId))
                orphans.Add(item);

        var result = new List<AttentionCandidate>();
        foreach (var group in orphans.GroupBy(i => (WorkspaceId: workspaceOf[i.SeriesId], i.HolderUserId)))
        {
            List<Notification> notes = [];
            if (!reported.Contains((group.Key.WorkspaceId, group.Key.HolderUserId.ToString())))
            {
                var name = await MemberWorkRelease.NameAsync(db, group.Key.HolderUserId, ct);
                var summary = string.Join(" · ", MemberWorkRelease.Describe(MemberWorkCountsDto.From(group.ToList())));
                notes = (await ctx.ProducersAsync(group.Key.WorkspaceId, ct)).Where(id => id != group.Key.HolderUserId)
                    .Select(id => Notification.Create(id, NotificationType.MemberWorkUnassigned, "Việc còn đứng tên người đã rời",
                        $"{name} đã rời đội ngũ nhưng còn giữ: {summary}. Hãy giao cho người khác.")).ToList();
            }
            // Mỗi việc một mục theo dõi, nhưng mỗi người rời chỉ một thông báo gộp, gắn vào mục đầu theo thứ tự cố định.
            // ponytail: việc mồ côi phát sinh thêm sau đó được nhắc ở chu kỳ kế tiếp của mục đầu, không nhắc ngay.
            foreach (var (item, index) in group.OrderBy(i => i.ItemId).Select((item, index) => (item, index)))
                result.Add(new(new(AttentionKind.OrphanWork, SubjectTypeOf(item.ItemType), item.ItemId), group.Key.WorkspaceId,
                    item.SeriesId, item.ChapterId, AttentionSeverity.Warning, index == 0 ? notes : []));
        }
        return result;
    }

    private static string SubjectTypeOf(MemberWorkItemType type) => type switch
    {
        MemberWorkItemType.Edition => "ChapterEdition",
        MemberWorkItemType.TranslationPage => "PageTranslationReview",
        MemberWorkItemType.BibleRevision => "BibleEntryRevision",
        _ => type.ToString()
    };
}
