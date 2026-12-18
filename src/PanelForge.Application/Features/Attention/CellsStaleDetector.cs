using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;
using PanelForge.Application.Features.TaskGrid.Common;

namespace PanelForge.Application.Features.Attention;

public sealed class CellsStaleDetector(IPanelForgeDbContext db) : IAttentionDetector
{
    public IReadOnlyList<AttentionKind> Kinds => [AttentionKind.CellsStale];

    public async Task<IReadOnlyList<AttentionCandidate>> DetectAsync(AttentionScanContext ctx, CancellationToken ct)
    {
        var cutoff = ctx.Now.AddHours(-ctx.Options.EscalationHours);
        var chapters = await ctx.ProductionChapters.Where(c => db.StageTasks.Any(t => t.ChapterId == c.Id &&
            t.ReadyAt <= cutoff && (t.Status == StageTaskStatus.Assigned || t.Status == StageTaskStatus.ReworkRequired))).ToListAsync(ct);
        var result = new List<AttentionCandidate>();
        foreach (var chapter in chapters)
        {
            var producers = await ctx.ProducersAsync(chapter.WorkspaceId, ct);
            result.Add(new(new(AttentionKind.CellsStale, "Chapter", chapter.Id), chapter.WorkspaceId, chapter.SeriesId,
                chapter.Id, AttentionSeverity.Warning, producers.Select(id => TaskGridNotifications.CellsStale(id,
                    chapter.Id, chapter.Number, ctx.Options.EscalationHours)).ToList()));
        }
        return result;
    }
}