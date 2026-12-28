using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.SeriesWork.Common;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Attention;

/// <summary>UHC-S8: hạn vẽ thiết kế Bible, và concept đã nộp chờ Editor khoá Canon quá lâu. Xét bản mới nhất của từng thời kỳ.</summary>
public sealed class BibleDesignDueDetector(IPanelForgeDbContext db) : IAttentionDetector
{
    public IReadOnlyList<AttentionKind> Kinds => [AttentionKind.BibleDesignDue, AttentionKind.ReviewQueueStale];

    public async Task<IReadOnlyList<AttentionCandidate>> DetectAsync(AttentionScanContext ctx, CancellationToken ct)
    {
        var dueDay = DateOnly.FromDateTime(ctx.DueThrough);
        var rows = await (from entry in db.BibleEntries.AsNoTracking().Include(e => e.Revisions)
            join bible in db.SeriesBibles on entry.SeriesBibleId equals bible.Id
            join series in ctx.Series on bible.SeriesId equals series.Id
            where !entry.IsStub && !entry.IsCrowd && (entry.AssignmentDueDate <= dueDay || entry.Revisions.Any(r =>
                r.AssignmentDueDate <= dueDay || r.ReviewStatus == BibleRevisionStatus.ConceptSubmitted))
            select new { entry, SeriesId = series.Id, series.WorkspaceId, series.SlaPreset }).ToListAsync(ct);
        var conceptIds = rows.SelectMany(r => r.entry.Revisions).Where(r => r.ReviewStatus == BibleRevisionStatus.ConceptSubmitted)
            .Select(r => r.CurrentConceptEventId).OfType<Guid>().ToList();
        var submittedAt = await db.BibleRevisionEvents.AsNoTracking().Where(e => conceptIds.Contains(e.Id))
            .ToDictionaryAsync(e => e.Id, e => e.CreatedAt, ct);

        var result = new List<AttentionCandidate>();
        foreach (var row in rows)
        {
            var queueHours = ctx.Thresholds(row.SlaPreset).ReviewQueueHours;
            var calendar = await ctx.CalendarAsync(row.WorkspaceId, ct);
            foreach (var revision in row.entry.LatestRevisionPerStage())
            {
                var name = $"{row.entry.Name} ({revision.StageName})";
                if (revision.ReviewStatus is BibleRevisionStatus.Draft or BibleRevisionStatus.ReworkRequired)
                {
                    if (row.entry.AssignedArtistFor(revision) is not { } artist ||
                        row.entry.AssignmentDueDateFor(revision) is not { } due || due > dueDay) continue;
                    var overdue = due < DateOnly.FromDateTime(ctx.Now);
                    var recipients = new List<Guid> { artist };
                    if (overdue) recipients.AddRange(await SeriesCapabilities.UserIdsWithRoleAsync(db, row.WorkspaceId, row.SeriesId, WorkspaceRole.Editor, ct));
                    Add(AttentionKind.BibleDesignDue, NotificationType.BibleDesignDue, overdue, recipients.Distinct(),
                        overdue ? $"Thiết kế {name} đã quá hạn" : $"Thiết kế {name} sắp đến hạn", $"Hạn nộp concept {due:yyyy-MM-dd}.");
                }
                else if (revision.ReviewStatus == BibleRevisionStatus.ConceptSubmitted && revision.CurrentConceptEventId is { } eventId
                    && submittedAt.TryGetValue(eventId, out var since) && calendar.WorkingHoursBetween(since, ctx.Now) >= queueHours)
                {
                    Add(AttentionKind.ReviewQueueStale, NotificationType.ReviewQueueStale, true,
                        await ctx.ReviewQueueRecipientsAsync(row.WorkspaceId, row.SeriesId, revision.ArtistUserId, since, ct, queueHours),
                        $"Concept {name} chờ khoá Canon quá {queueHours} giờ",
                        $"Đã nộp từ {since:yyyy-MM-dd HH:mm} UTC. Khoá Canon hoặc yêu cầu vẽ lại.");
                }

                void Add(AttentionKind kind, NotificationType type, bool warning, IEnumerable<Guid> users, string title, string message) =>
                    result.Add(new(new(kind, "BibleEntryRevision", revision.Id), row.WorkspaceId, row.SeriesId, null,
                        warning ? AttentionSeverity.Warning : AttentionSeverity.Info, users.Select(id => Notification.Create(
                            id, type, title, message, seriesId: row.SeriesId, bibleEntryId: row.entry.Id)).ToList()));
            }
        }
        return result;
    }
}
