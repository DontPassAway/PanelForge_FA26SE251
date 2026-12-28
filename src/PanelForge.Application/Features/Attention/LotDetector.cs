using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;
using PanelForge.Application.Features.TaskGrid.Common;

namespace PanelForge.Application.Features.Attention;

public sealed class LotDetector(IPanelForgeDbContext db) : IAttentionDetector
{
    public IReadOnlyList<AttentionKind> Kinds => [AttentionKind.LotDue, AttentionKind.LotOverdue];

    public async Task<IReadOnlyList<AttentionCandidate>> DetectAsync(AttentionScanContext ctx, CancellationToken ct)
    {
        var rows = await (from lot in db.StageTaskLots.AsNoTracking()
            join chapter in ctx.ProductionChapters on lot.ChapterId equals chapter.Id
            where lot.Status == StageTaskLotStatus.Active && lot.DueDate <= ctx.DueThrough
            // Ô Assigned chưa có ReadyAt là đang chờ khâu trước, chưa làm được nên không tính vào nhắc hạn.
            // Ô InProgress luôn có ReadyAt null (Start xoá mốc) nên vẫn tính.
            let count = db.StageTasks.Count(t => t.LotId == lot.Id && (t.Status == StageTaskStatus.InProgress ||
                t.Status == StageTaskStatus.ReworkRequired || (t.Status == StageTaskStatus.Assigned && t.ReadyAt != null)))
            where count > 0
            select new { lot, chapter, count }).ToListAsync(ct);
        var result = new List<AttentionCandidate>();
        var chapterData = new Dictionary<Guid, (List<PipelineStage> Stages, List<StageTask> Tasks, Dictionary<Guid, StageTaskLot> Lots, Dictionary<Guid, int> Pages)>();
        foreach (var row in rows)
        {
            var lot = row.lot;
            var overdue = lot.DueDate < ctx.Now;
            var active = await ctx.ActiveUsersAsync(row.chapter.WorkspaceId, row.chapter.SeriesId, ct);
            Guid[] recipients = overdue ? [.. new[] { lot.AssigneeUserId, lot.AssignedByUserId }.Distinct()] : [lot.AssigneeUserId];
            var notes = recipients.Where(active.Contains).Select(id => TaskGridNotifications.LotDue(id, lot, row.count, overdue)).ToList();
            if (overdue)
            {
                if (lot.DueDate <= ctx.Now.AddHours(-ctx.Options.EscalationHours))
                {
                    var producers = await ctx.ProducersAsync(row.chapter.WorkspaceId, ct);
                    notes.AddRange(producers.Except(recipients).Select(id => TaskGridNotifications.LotEscalated(id, lot, ctx.Options.EscalationHours)));
                }
                notes.AddRange(await DownstreamDelayNotificationsAsync(row.chapter, lot, active, chapterData, ct));
            }
            result.Add(new(new(overdue ? AttentionKind.LotOverdue : AttentionKind.LotDue, "StageTaskLot", lot.Id),
                row.chapter.WorkspaceId, row.chapter.SeriesId, lot.ChapterId, overdue ? AttentionSeverity.Warning : AttentionSeverity.Info, notes));
        }
        return result;
    }

    /// <summary>Plan 43 C2 (C-25): báo người giữ lô phía sau khi lô khâu trước quá hạn.</summary>
    private async Task<List<Notification>> DownstreamDelayNotificationsAsync(
        AttentionChapter chapter,
        StageTaskLot upstreamLot,
        HashSet<Guid> activeUsers,
        Dictionary<Guid, (List<PipelineStage> Stages, List<StageTask> Tasks, Dictionary<Guid, StageTaskLot> Lots, Dictionary<Guid, int> Pages)> cache,
        CancellationToken ct)
    {
        if (!cache.TryGetValue(chapter.Id, out var data))
        {
            data = (
                await TaskGridRules.LoadStagesAsync(db, chapter.SeriesId, ct),
                await db.StageTasks.AsNoTracking().Where(t => t.ChapterId == chapter.Id).ToListAsync(ct),
                await db.StageTaskLots.AsNoTracking().Where(l => l.ChapterId == chapter.Id && l.Status == StageTaskLotStatus.Active)
                    .ToDictionaryAsync(l => l.Id, ct),
                await db.Pages.AsNoTracking().Where(p => p.ChapterId == chapter.Id).ToDictionaryAsync(p => p.Id, p => p.PageNumber, ct));
            cache[chapter.Id] = data;
        }

        var upstreamStage = data.Stages.FirstOrDefault(s => s.Id == upstreamLot.PipelineStageId);
        if (upstreamStage is null) return [];

        var unfinished = data.Tasks
            .Where(t => t.LotId == upstreamLot.Id && t.Status != StageTaskStatus.Approved && t.Status != StageTaskStatus.Cancelled)
            .ToList();
        if (unfinished.Count == 0) return [];

        var stageById = data.Stages.ToDictionary(s => s.Id);
        var blocked = new List<(Guid HolderId, Guid? PageId)>();
        foreach (var d in data.Tasks)
        {
            if (d.LotId is not { } dLotId || dLotId == upstreamLot.Id) continue;
            if (d.Status != StageTaskStatus.Assigned || d.ReadyAt != null) continue;
            if (!data.Lots.TryGetValue(dLotId, out var dLot) || !activeUsers.Contains(dLot.AssigneeUserId)) continue;
            if (!stageById.TryGetValue(d.PipelineStageId, out var dStage)) continue;
            var prereqs = StageDependencies.DirectPrerequisites(dStage, TaskGridRules.StagesForPage(d.PageId, data.Stages, data.Tasks));
            if (prereqs.All(p => p.Id != upstreamStage.Id)) continue;
            if (!unfinished.Any(u => u.PageId is null || d.PageId is null || u.PageId == d.PageId)) continue;
            blocked.Add((dLot.AssigneeUserId, d.PageId));
        }

        return blocked.GroupBy(b => b.HolderId).Select(g =>
        {
            var pagesText = TaskGridRules.FormatPages(g.Select(x => x.PageId)
                .Where(id => id is not null && data.Pages.ContainsKey(id.Value))
                .Select(id => data.Pages[id!.Value]));
            var title = pagesText.Length > 0
                ? $"{upstreamStage.Name} trang {pagesText} đang trễ."
                : $"{upstreamStage.Name} đang trễ.";
            return Notification.Create(g.Key, NotificationType.AssignmentUpdated, title,
                $"Chương {chapter.Number:0.##}: hạn {upstreamLot.DueDate:yyyy-MM-dd HH:mm} UTC · lô {upstreamLot.Id}.",
                chapterId: chapter.Id, seriesId: chapter.SeriesId);
        }).ToList();
    }
}