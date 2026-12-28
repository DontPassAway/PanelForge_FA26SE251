using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.TaskGrid.Common;
using PanelForge.Application.Features.TaskGrid.Queries.GetAutoAssignPlan;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Attention;

/// <summary>
/// Plan 43 C1: cảnh báo Producer khi khâu trước trễ làm lô khâu sau (đang chờ tiền đề) bị nén thời gian
/// hoặc quá hạn trước khi kịp bắt đầu. Không tự dời hạn (V3-D2).
/// </summary>
public sealed class DownstreamSqueezeDetector(IPanelForgeDbContext db) : IAttentionDetector
{
    public IReadOnlyList<AttentionKind> Kinds => [AttentionKind.DownstreamSqueezed, AttentionKind.DownstreamOverdue];

    public async Task<IReadOnlyList<AttentionCandidate>> DetectAsync(AttentionScanContext ctx, CancellationToken ct)
    {
        var candidateLots = await (from lot in db.StageTaskLots.AsNoTracking()
            join chapter in ctx.ProductionChapters on lot.ChapterId equals chapter.Id
            where lot.Status == StageTaskLotStatus.Active && lot.DueDate != null
            select new { lot, chapter }).ToListAsync(ct);
        if (candidateLots.Count == 0) return [];

        var result = new List<AttentionCandidate>();
        foreach (var chapterGroup in candidateLots.GroupBy(x => x.chapter.Id))
        {
            var chapter = chapterGroup.First().chapter;
            var calendar = await ctx.CalendarAsync(chapter.WorkspaceId, ct);
            var stages = await TaskGridRules.LoadStagesAsync(db, chapter.SeriesId, ct);
            var stageById = stages.ToDictionary(s => s.Id);
            var chapterTasks = await db.StageTasks.AsNoTracking().Where(t => t.ChapterId == chapter.Id).ToListAsync(ct);
            var activeLots = chapterGroup.ToDictionary(x => x.lot.Id, x => x.lot);
            var assigneeIds = activeLots.Values.Select(l => l.AssigneeUserId).Distinct().ToList();
            var names = await db.Users.AsNoTracking().Where(u => assigneeIds.Contains(u.Id))
                .ToDictionaryAsync(u => u.Id, u => u.FullName, ct);

            foreach (var row in chapterGroup)
            {
                var lot = row.lot;
                if (!stageById.TryGetValue(lot.PipelineStageId, out var stage)) continue;

                var waitingCells = chapterTasks
                    .Where(t => t.LotId == lot.Id && t.Status == StageTaskStatus.Assigned && t.ReadyAt == null)
                    .ToList();
                if (waitingCells.Count == 0) continue;

                var bestUpstream = FindMostDelayedUpstream(waitingCells, stage, stages, stageById, chapterTasks, activeLots, ctx.Now);
                if (bestUpstream is null) continue;

                var effectiveStart = bestUpstream.Value.Due > ctx.Now ? bestUpstream.Value.Due : ctx.Now;
                var availableDays = calendar.WorkdaysBetween(effectiveStart, lot.DueDate!.Value);
                var need = stage.EstimatedDurationDays ?? GetAutoAssignPlanQueryHandler.DefaultStageDays;
                if (availableDays > 0 && availableDays >= need) continue;

                var kind = availableDays <= 0 ? AttentionKind.DownstreamOverdue : AttentionKind.DownstreamSqueezed;
                var lateDays = (ctx.Now - bestUpstream.Value.Due).Days;
                var assigneeName = names.GetValueOrDefault(lot.AssigneeUserId) ?? "Thành viên";
                var producers = await ctx.ProducersAsync(chapter.WorkspaceId, ct);
                var (type, title, message) = kind == AttentionKind.DownstreamOverdue
                    ? (NotificationType.AssignmentOverdue,
                        $"{stage.Name} của {assigneeName} quá hạn khi chưa bắt đầu.",
                        $"Chương {chapter.Number:0.##}: {bestUpstream.Value.StageName} trễ {lateDays} ngày; {stage.Name} hạn {lot.DueDate:yyyy-MM-dd HH:mm} UTC.")
                    : (NotificationType.AssignmentUpdated,
                        $"{bestUpstream.Value.StageName} trễ {lateDays} ngày. {stage.Name} của {assigneeName} còn {availableDays}/{need} ngày.",
                        $"Chương {chapter.Number:0.##}: {bestUpstream.Value.StageName} hạn {bestUpstream.Value.Due:yyyy-MM-dd HH:mm} UTC; {stage.Name} hạn {lot.DueDate:yyyy-MM-dd HH:mm} UTC.");

                result.Add(new(
                    new(kind, "StageTaskLot", lot.Id),
                    chapter.WorkspaceId,
                    chapter.SeriesId,
                    chapter.Id,
                    AttentionSeverity.Warning,
                    producers.Select(id => Notification.Create(id, type, title, message,
                        chapterId: chapter.Id, seriesId: chapter.SeriesId)).ToList()));
            }
        }
        return result;
    }

    private static (string StageName, DateTime Due)? FindMostDelayedUpstream(
        List<StageTask> waitingCells,
        PipelineStage stage,
        IReadOnlyList<PipelineStage> stages,
        IReadOnlyDictionary<Guid, PipelineStage> stageById,
        IReadOnlyList<StageTask> chapterTasks,
        IReadOnlyDictionary<Guid, StageTaskLot> activeLots,
        DateTime now)
    {
        (string StageName, DateTime Due)? worst = null;
        foreach (var waiting in waitingCells)
        {
            var pageStages = TaskGridRules.StagesForPage(waiting.PageId, stages, chapterTasks);
            foreach (var prereq in StageDependencies.DirectPrerequisites(stage, pageStages))
            {
                var blockers = chapterTasks.Where(u => u.PipelineStageId == prereq.Id
                    && u.Status != StageTaskStatus.Approved && u.Status != StageTaskStatus.Cancelled
                    && (u.PageId is null || waiting.PageId is null || u.PageId == waiting.PageId));
                foreach (var blocker in blockers)
                {
                    if (blocker.LotId is not { } lotId || !activeLots.TryGetValue(lotId, out var uLot) || uLot.DueDate is not { } uDue)
                        continue;
                    if (uDue >= now) continue;
                    var uStageName = stageById.TryGetValue(uLot.PipelineStageId, out var uStage) ? uStage.Name : prereq.Name;
                    if (worst is null || uDue < worst.Value.Due)
                        worst = (uStageName, uDue);
                }
            }
        }
        return worst;
    }
}
