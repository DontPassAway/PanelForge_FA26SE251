using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;
using PanelForge.Application.Features.Assignments.Common;

namespace PanelForge.Application.Features.Attention;

public sealed class ChangeRequestDetector(IPanelForgeDbContext db) : IAttentionDetector
{
    public IReadOnlyList<AttentionKind> Kinds => [AttentionKind.ChangeRequestDue, AttentionKind.ChangeRequestOverdue];

    public async Task<IReadOnlyList<AttentionCandidate>> DetectAsync(AttentionScanContext ctx, CancellationToken ct)
    {
        var rows = await (from cr in db.ChangeRequests.AsNoTracking()
            join chapter in ctx.ProductionChapters on cr.ChapterId equals chapter.Id
            where cr.Status == ChangeRequestStatus.Open && cr.DueDate <= ctx.DueThrough
            select new { cr, chapter }).ToListAsync(ct);
        var result = new List<AttentionCandidate>();
        foreach (var row in rows)
        {
            var active = await ctx.ActiveUsersAsync(row.chapter.WorkspaceId, row.chapter.SeriesId, ct);
            var overdue = row.cr.DueDate < ctx.Now;
            result.Add(new(new(overdue ? AttentionKind.ChangeRequestOverdue : AttentionKind.ChangeRequestDue,
                "ChangeRequest", row.cr.Id), row.chapter.WorkspaceId, row.chapter.SeriesId, row.chapter.Id,
                overdue ? AttentionSeverity.Warning : AttentionSeverity.Info,
                !active.Contains(row.cr.ResponsibleUserId) ? []
                : [overdue ? AssignmentNotifications.ChangeRequestOverdue(row.cr) : AssignmentNotifications.ChangeRequestDueSoon(row.cr)]));
        }
        return result;
    }
}