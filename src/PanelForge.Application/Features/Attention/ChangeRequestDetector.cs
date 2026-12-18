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
        return rows.Select(row =>
        {
            var overdue = row.cr.DueDate < ctx.Now;
            return new AttentionCandidate(new(overdue ? AttentionKind.ChangeRequestOverdue : AttentionKind.ChangeRequestDue,
                "ChangeRequest", row.cr.Id), row.chapter.WorkspaceId, row.chapter.SeriesId, row.chapter.Id,
                overdue ? AttentionSeverity.Warning : AttentionSeverity.Info,
                [overdue ? AssignmentNotifications.ChangeRequestOverdue(row.cr) : AssignmentNotifications.ChangeRequestDueSoon(row.cr)]);
        }).ToList();
    }
}