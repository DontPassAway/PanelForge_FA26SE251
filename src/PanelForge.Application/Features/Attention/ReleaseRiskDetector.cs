using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Attention;

/// <summary>
/// UHC-S6: rủi ro trễ phát hành = tỉ lệ ô chưa duyệt lớn hơn tỉ lệ thời gian còn lại quá <see cref="Margin"/>, tính từ lúc
/// bắt đầu sản xuất tới hết ngày phát hành; hoặc đã qua ngày đó mà chương vẫn đang sản xuất.
/// </summary>
public sealed class ReleaseRiskDetector(IPanelForgeDbContext db) : IAttentionDetector
{
    private const double Margin = 0.25;

    public IReadOnlyList<AttentionKind> Kinds => [AttentionKind.ReleaseAtRisk];

    public async Task<IReadOnlyList<AttentionCandidate>> DetectAsync(AttentionScanContext ctx, CancellationToken ct)
    {
        var rows = await (from chapter in ctx.ProductionChapters
            join entity in db.Chapters on chapter.Id equals entity.Id
            where entity.TargetReleaseDate != null
            select new
            {
                chapter,
                Target = entity.TargetReleaseDate!.Value,
                Start = entity.ScriptFrozenAt ?? entity.CreatedAt,
                Total = db.StageTasks.Count(t => t.ChapterId == entity.Id && t.Status != StageTaskStatus.Cancelled),
                Open = db.StageTasks.Count(t => t.ChapterId == entity.Id && t.Status != StageTaskStatus.Cancelled
                    && t.Status != StageTaskStatus.Approved)
            }).ToListAsync(ct);
        var result = new List<AttentionCandidate>();
        foreach (var row in rows)
        {
            var end = row.Target.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddDays(1);
            var late = end <= ctx.Now;
            var timeLeft = end > row.Start ? (end - ctx.Now) / (end - row.Start) : 0;
            if (!late && (row.Total == 0 || (double)row.Open / row.Total <= timeLeft + Margin)) continue;

            var publishers = await db.WorkspaceMembers.Where(m => m.WorkspaceId == row.chapter.WorkspaceId
                && m.Role == WorkspaceRole.Publisher && m.Status == WorkspaceMemberStatus.Active).Select(m => m.UserId).ToListAsync(ct);
            var recipients = publishers.Union(await ctx.ProducersAsync(row.chapter.WorkspaceId, ct));
            result.Add(new(new(AttentionKind.ReleaseAtRisk, "Chapter", row.chapter.Id), row.chapter.WorkspaceId, row.chapter.SeriesId,
                row.chapter.Id, late ? AttentionSeverity.Critical : AttentionSeverity.Warning,
                recipients.Select(id => Notification.Create(id, NotificationType.ReleaseAtRisk,
                    late ? $"Chương {row.chapter.Number:0.##} đã qua ngày phát hành dự kiến"
                        : $"Chương {row.chapter.Number:0.##} có nguy cơ trễ ngày phát hành",
                    $"Còn {row.Open}/{row.Total} ô chưa duyệt, ngày phát hành dự kiến {row.Target:yyyy-MM-dd}.",
                    chapterId: row.chapter.Id, seriesId: row.chapter.SeriesId)).ToList()));
        }
        return result;
    }
}
