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
        foreach (var row in rows)
        {
            var lot = row.lot;
            var overdue = lot.DueDate < ctx.Now;
            var active = await ctx.ActiveUsersAsync(row.chapter.WorkspaceId, row.chapter.SeriesId, ct);
            Guid[] recipients = overdue ? [.. new[] { lot.AssigneeUserId, lot.AssignedByUserId }.Distinct()] : [lot.AssigneeUserId];
            var notes = recipients.Where(active.Contains).Select(id => TaskGridNotifications.LotDue(id, lot, row.count, overdue)).ToList();
            if (lot.DueDate <= ctx.Now.AddHours(-ctx.Options.EscalationHours) && overdue)
            {
                var producers = await ctx.ProducersAsync(row.chapter.WorkspaceId, ct);
                notes.AddRange(producers.Except(recipients).Select(id => TaskGridNotifications.LotEscalated(id, lot, ctx.Options.EscalationHours)));
            }
            result.Add(new(new(overdue ? AttentionKind.LotOverdue : AttentionKind.LotDue, "StageTaskLot", lot.Id),
                row.chapter.WorkspaceId, row.chapter.SeriesId, lot.ChapterId, overdue ? AttentionSeverity.Warning : AttentionSeverity.Info, notes));
        }
        return result;
    }
}