using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Attention;

/// <summary>UHC-S1: Editor mở duyệt rồi bỏ đó. Chỉ báo; gỡ khoá vẫn do người bấm (V3-D2).</summary>
public sealed class ReviewLockDetector(IPanelForgeDbContext db) : IAttentionDetector
{
    public IReadOnlyList<AttentionKind> Kinds => [AttentionKind.ReviewLockHeld];

    public async Task<IReadOnlyList<AttentionCandidate>> DetectAsync(AttentionScanContext ctx, CancellationToken ct)
    {
        var minCutoff = ctx.Now.AddHours(-ctx.MinReviewLockHours);
        // Ô mở duyệt trước khi có cột ReviewClaimedAt thì lấy lần sửa cuối.
        var rows = await (from task in db.StageTasks.AsNoTracking()
            join chapter in ctx.ProductionChapters on task.ChapterId equals chapter.Id
            join stage in db.PipelineStages on task.PipelineStageId equals stage.Id
            where task.Status == StageTaskStatus.UnderReview && task.ReviewerUserId != null
                && (task.ReviewClaimedAt ?? task.UpdatedAt ?? task.CreatedAt) <= minCutoff
            select new
            {
                task.Id,
                Reviewer = task.ReviewerUserId!.Value,
                ClaimedAt = task.ReviewClaimedAt ?? task.UpdatedAt ?? task.CreatedAt,
                chapter,
                Stage = stage.Name,
                Page = db.Pages.Where(p => p.Id == task.PageId).Select(p => (int?)p.PageNumber).FirstOrDefault()
            }).ToListAsync(ct);
        var result = new List<AttentionCandidate>();
        foreach (var row in rows)
        {
            var hours = ctx.Thresholds(row.chapter.SlaPreset).ReviewLockHours;
            if (!await ctx.WaitedHoursAsync(row.chapter.WorkspaceId, row.ClaimedAt, hours, ct)) continue;
            var recipients = new List<Guid> { row.Reviewer };
            var escalated = await ctx.WaitedHoursAsync(row.chapter.WorkspaceId, row.ClaimedAt, 2 * hours, ct);
            if (escalated) recipients.AddRange(await ctx.ProducersAsync(row.chapter.WorkspaceId, ct));
            var cell = row.Page is { } page ? $"{row.Stage} trang {page}" : row.Stage;
            result.Add(new(new(AttentionKind.ReviewLockHeld, "StageTask", row.Id), row.chapter.WorkspaceId, row.chapter.SeriesId,
                row.chapter.Id, escalated ? AttentionSeverity.Critical : AttentionSeverity.Warning,
                recipients.Distinct().Select(id => Notification.Create(id, NotificationType.ReviewLockHeld,
                    $"Chương {row.chapter.Number:0.##}: ô {cell} bị giữ duyệt quá lâu",
                    id == row.Reviewer
                        ? $"Bạn đang giữ ô này từ {row.ClaimedAt:yyyy-MM-dd HH:mm} UTC. Duyệt, trả sửa, hoặc trả ô về hàng đợi."
                        : $"Một người duyệt giữ ô này từ {row.ClaimedAt:yyyy-MM-dd HH:mm} UTC. Nhắc người đó hoặc gỡ khoá duyệt.",
                    chapterId: row.chapter.Id, seriesId: row.chapter.SeriesId)).ToList()));
        }
        return result;
    }
}
