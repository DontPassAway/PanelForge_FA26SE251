using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Consistency.Commands;
using PanelForge.Application.Features.SeriesWork.Common;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Consistency.Common;

/// <summary>
/// Mục Bible đổi bản mà một chương đang dùng (Editor khoá canon bản mới, Writer đổi bản cho chương): kiểm lại kịch bản các
/// chương chưa duyệt/phát hành đó (code, không AI), chuyển lỗi ảnh Vision cũ của mục sang Stale vì thiết kế đã đổi,
/// rồi báo Writer + Editor của series một thông báo tóm tắt. Không có gì đổi thì không báo.
/// Gọi sau SaveChanges của thay đổi Bible, trong cùng transaction (lượt kiểm khoá chương).
/// </summary>
public static class BibleChangeConsistency
{
    /// <summary>Bản đang gắn của mục cho từng chương, chụp TRƯỚC khi đổi để biết chương nào thực sự đổi bản.</summary>
    public static Task<Dictionary<Guid, Guid?>> SnapshotBindingsAsync(IPanelForgeDbContext db, Guid entryId, CancellationToken ct) =>
        db.ChapterBibleBindings is null // DbContext giả trong một số test không có bảng binding (như BibleNotifications)
            ? Task.FromResult(new Dictionary<Guid, Guid?>())
            : db.ChapterBibleBindings.AsNoTracking()
                .Where(b => b.BibleEntryId == entryId)
                .ToDictionaryAsync(b => b.ChapterId, b => b.BoundRevisionId, ct);

    /// <returns>Số chương được báo (0 = không có gì để báo).</returns>
    public static async Task<int> ReconcileAsync(
        IPanelForgeDbContext db, Guid seriesId, Guid entryId, string entryName, string change,
        IReadOnlyDictionary<Guid, Guid?> before, Guid actorUserId, CancellationToken ct)
    {
        var after = await SnapshotBindingsAsync(db, entryId, ct);
        var changedIds = after
            .Where(kv => !before.TryGetValue(kv.Key, out var old) || old != kv.Value)
            .Select(kv => kv.Key)
            .ToList();
        if (changedIds.Count == 0) return 0;

        var chapters = await db.Chapters.AsNoTracking()
            .Where(c => c.SeriesId == seriesId && changedIds.Contains(c.Id)
                        && c.Status != ChapterStatus.ChapterApproved && c.Status != ChapterStatus.HandedOffAndPublished)
            .OrderBy(c => c.ChapterNumber)
            .Select(c => new { c.Id, c.ChapterNumber })
            .ToListAsync(ct);

        var at = DateTime.UtcNow;
        var lines = new List<string>();
        var reportedChapterIds = new List<Guid>();
        foreach (var ch in chapters)
        {
            var check = await RunConsistencyCheckCommandHandler.RunAsync(db, new RunConsistencyCheckCommand(ch.Id, actorUserId), ct);
            var newScriptFindings = check.IsSuccess ? check.Value!.NewCount : 0;

            var imageFindings = await db.ConsistencyFindings
                .Where(f => f.ChapterId == ch.Id && f.BibleEntryId == entryId && f.RuleCode == ConsistencyChecker.ImageInconsistency)
                .Where(ConsistencyFinding.OpenFilter)
                .ToListAsync(ct);
            foreach (var f in imageFindings)
                f.SourceChanged($"Thiết kế '{entryName}' đã đổi ({change}): cần kiểm ảnh lại.", at);
            if (imageFindings.Count > 0) await db.SaveChangesAsync(ct);

            var parts = new List<string>();
            if (newScriptFindings > 0) parts.Add($"{newScriptFindings} lỗi kịch bản mới");
            if (imageFindings.Count > 0) parts.Add($"{imageFindings.Count} lỗi ảnh cần kiểm lại");
            if (parts.Count == 0) continue;
            lines.Add($"Chương {ch.ChapterNumber:0.##}: {string.Join(", ", parts)}");
            reportedChapterIds.Add(ch.Id);
        }
        if (lines.Count == 0) return 0;

        var workspaceId = await db.Series.AsNoTracking().Where(s => s.Id == seriesId)
            .Select(s => s.WorkspaceId).FirstOrDefaultAsync(ct);
        var recipients = (await SeriesCapabilities.UserIdsWithRoleAsync(db, workspaceId, seriesId, WorkspaceRole.Writer, ct))
            .Concat(await SeriesCapabilities.UserIdsWithRoleAsync(db, workspaceId, seriesId, WorkspaceRole.Editor, ct))
            .Where(id => id != actorUserId && id != Guid.Empty)
            .Distinct()
            .ToList();
        var message = $"'{entryName}' {change}. {string.Join("; ", lines)}.";
        foreach (var userId in recipients)
            db.Notifications.Add(Notification.Create(userId, NotificationType.BibleChangeAffectsChapters,
                $"Bible đổi: {entryName}", message,
                chapterId: reportedChapterIds.Count == 1 ? reportedChapterIds[0] : null,
                seriesId: seriesId, bibleEntryId: entryId));
        await db.SaveChangesAsync(ct);
        return reportedChapterIds.Count;
    }
}
