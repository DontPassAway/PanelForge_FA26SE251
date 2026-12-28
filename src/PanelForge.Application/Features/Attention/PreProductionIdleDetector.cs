using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Attention;

/// <summary>
/// UHC-S9: chương đã có nội dung hoặc có ngày phát hành nhưng không ai động vào kịch bản, góp ý hay danh sách Bible của chương
/// trong N ngày. Chương trống chỉ lên kế hoạch thì không tính.
/// </summary>
public sealed class PreProductionIdleDetector(IPanelForgeDbContext db) : IAttentionDetector
{
    public IReadOnlyList<AttentionKind> Kinds => [AttentionKind.PreProductionIdle];

    public async Task<IReadOnlyList<AttentionCandidate>> DetectAsync(AttentionScanContext ctx, CancellationToken ct)
    {
        var weeklyCutoff = ctx.Now.AddDays(-ctx.Thresholds(SlaPreset.Weekly).PreProductionIdleDays);
        var biWeeklyCutoff = ctx.Now.AddDays(-ctx.Thresholds(SlaPreset.BiWeekly).PreProductionIdleDays);
        var monthlyCutoff = ctx.Now.AddDays(-ctx.Thresholds(SlaPreset.Monthly).PreProductionIdleDays);
        var rows = await (from chapter in db.Chapters
            join series in ctx.Series on chapter.SeriesId equals series.Id
            join workspace in db.StudioWorkspaces on series.WorkspaceId equals workspace.Id
            let cutoff = series.SlaPreset == SlaPreset.Weekly ? weeklyCutoff
                : series.SlaPreset == SlaPreset.BiWeekly ? biWeeklyCutoff
                : monthlyCutoff
            where chapter.Status == ChapterStatus.PreProduction && workspace.Kind == WorkspaceKind.Studio
                && (chapter.UpdatedAt ?? chapter.CreatedAt) <= cutoff
                && (chapter.TargetReleaseDate != null || db.ScriptLines.Any(l => l.ChapterId == chapter.Id)
                    || db.ChapterScriptWorkingCopies.Any(w => w.ChapterId == chapter.Id))
                && !db.ScriptLines.Any(l => l.ChapterId == chapter.Id && (l.UpdatedAt ?? l.CreatedAt) > cutoff)
                && !db.ChapterScriptWorkingCopies.Any(w => w.ChapterId == chapter.Id && w.UpdatedAt > cutoff)
                && !db.ScriptVersions.Any(v => v.ChapterId == chapter.Id && v.CreatedAt > cutoff)
                && !db.ScriptComments.Any(c => c.ChapterId == chapter.Id && (c.UpdatedAt ?? c.CreatedAt) > cutoff)
                && !db.ChapterBibleBindings.Any(b => b.ChapterId == chapter.Id && (b.BoundAt > cutoff
                    || db.BibleEntryRevisions.Any(r => r.BibleEntryId == b.BibleEntryId && (r.UpdatedAt ?? r.CreatedAt) > cutoff)))
            select new { chapter.Id, chapter.SeriesId, chapter.ChapterNumber, series.WorkspaceId, series.SlaPreset }).ToListAsync(ct);
        var result = new List<AttentionCandidate>();
        foreach (var row in rows)
        {
            var days = ctx.Thresholds(row.SlaPreset).PreProductionIdleDays;
            var producers = await ctx.ProducersAsync(row.WorkspaceId, ct);
            result.Add(new(new(AttentionKind.PreProductionIdle, "Chapter", row.Id), row.WorkspaceId, row.SeriesId, row.Id,
                AttentionSeverity.Info, producers.Select(id => Notification.Create(id, NotificationType.PreProductionIdle,
                    $"Chương {row.ChapterNumber:0.##} không có hoạt động trong {days} ngày",
                    "Chương chưa bắt đầu sản xuất. Kiểm tra kịch bản và thiết kế Bible còn thiếu.",
                    chapterId: row.Id, seriesId: row.SeriesId)).ToList()));
        }
        return result;
    }
}
