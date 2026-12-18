using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.TaskGrid.Common;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Attention;

/// <summary>
/// UHC-S2/S3: ô đã nộp mà chưa ai mở duyệt. Gộp theo chương để một lô 20 trang không thành 20 thông báo.
/// Ô còn chờ nhánh song song nộp thì chưa duyệt được nên không tính.
/// </summary>
public sealed class ReviewQueueDetector(IPanelForgeDbContext db) : IAttentionDetector
{
    public IReadOnlyList<AttentionKind> Kinds => [AttentionKind.ReviewQueueStale];

    public async Task<IReadOnlyList<AttentionCandidate>> DetectAsync(AttentionScanContext ctx, CancellationToken ct)
    {
        var cutoff = ctx.ReviewQueueCutoff;
        var rows = await (from task in db.StageTasks.AsNoTracking()
            join chapter in ctx.ProductionChapters on task.ChapterId equals chapter.Id
            join stage in db.PipelineStages on task.PipelineStageId equals stage.Id
            join submission in db.StageTaskSubmissions on task.CurrentSubmissionId equals (Guid?)submission.Id
            where task.Status == StageTaskStatus.Submitted && stage.IsEnabled && submission.SubmittedAt <= cutoff
            select new { task, chapter, submission.SubmittedAt, submission.SubmittedByUserId }).ToListAsync(ct);

        var result = new List<AttentionCandidate>();
        foreach (var group in rows.GroupBy(r => r.chapter.Id))
        {
            var chapter = group.First().chapter;
            var stages = await TaskGridRules.LoadStagesAsync(db, chapter.SeriesId, ct);
            var chapterTasks = await db.StageTasks.AsNoTracking().Where(t => t.ChapterId == chapter.Id).ToListAsync(ct);
            var waiting = group.Where(r => TaskGridRules.AwaitingSiblingBranch(r.task, stages, chapterTasks) is null).ToList();
            if (waiting.Count == 0) continue;

            var counts = new Dictionary<Guid, int>();
            foreach (var row in waiting)
            {
                var recipients = await ctx.ReviewQueueRecipientsAsync(
                    chapter.WorkspaceId, chapter.SeriesId, row.SubmittedByUserId, row.SubmittedAt, ct);
                // Có người được gợi ý thì chỉ nhắc người đó, cộng Producer khi đã quá 2N.
                if (row.task.ReviewerUserId is { } suggested)
                {
                    var producers = await ctx.ProducersAsync(chapter.WorkspaceId, ct);
                    recipients = row.SubmittedAt <= ctx.Now.AddHours(-2 * ctx.Options.ReviewQueueHours)
                        ? producers.Append(suggested).Distinct().ToList() : [suggested];
                }
                foreach (var id in recipients) counts[id] = counts.GetValueOrDefault(id) + 1;
            }
            var oldest = waiting.Min(r => r.SubmittedAt);
            result.Add(new(new(AttentionKind.ReviewQueueStale, "Chapter", chapter.Id), chapter.WorkspaceId, chapter.SeriesId,
                chapter.Id, AttentionSeverity.Warning, counts.Select(c => Notification.Create(c.Key, NotificationType.ReviewQueueStale,
                    $"Chương {chapter.Number:0.##}: {c.Value} ô chờ duyệt quá {ctx.Options.ReviewQueueHours} giờ",
                    $"Bài nộp sớm nhất từ {oldest:yyyy-MM-dd HH:mm} UTC. Mở hàng đợi duyệt để xử lý.",
                    chapterId: chapter.Id, seriesId: chapter.SeriesId)).ToList()));
        }
        return result;
    }
}
