using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Application.Features.SeriesWork.Common;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Attention;

public sealed class ThreadOverdueDetector(IPanelForgeDbContext db) : IAttentionDetector
{
    public IReadOnlyList<AttentionKind> Kinds => [AttentionKind.ThreadOverdue];

    public async Task<IReadOnlyList<AttentionCandidate>> DetectAsync(AttentionScanContext ctx, CancellationToken ct)
    {
        var rows = await (from thread in db.PlotThreads.AsNoTracking()
            join series in ctx.Series on thread.SeriesId equals series.Id
            where thread.Status == PlotThreadStatus.Open && thread.PlannedPayoffChapter != null &&
                db.Chapters.Any(c => c.SeriesId == series.Id && c.FrozenScriptVersionId != null && c.ChapterNumber > thread.PlannedPayoffChapter)
            select new { thread, series.WorkspaceId }).ToListAsync(ct);
        var result = new List<AttentionCandidate>();
        foreach (var row in rows)
        {
            var thread = row.thread;
            var writers = await SeriesCapabilities.UserIdsWithRoleAsync(db, row.WorkspaceId, thread.SeriesId, WorkspaceRole.Writer, ct);
            var producers = await SeriesCapabilities.GetSeriesAndStudioProducerIdsAsync(db, thread.SeriesId, ct);
            var active = await ctx.ActiveUsersAsync(row.WorkspaceId, thread.SeriesId, ct);
            var recipients = writers.Union(producers).Where(active.Contains);
            result.Add(new(new(AttentionKind.ThreadOverdue, "PlotThread", thread.Id), row.WorkspaceId, thread.SeriesId, null,
                AttentionSeverity.Warning, recipients.Select(id => NotifyThreadOverdue(id, thread)).ToList()));
        }
        return result;
    }

    private static Notification NotifyThreadOverdue(Guid userId, Domain.Entities.Story.PlotThread thread) =>
        Notification.Create(userId, NotificationType.ThreadOverdue,
            $"Tuyến \"{thread.Title}\" đã quá chương dự kiến trả {thread.PlannedPayoffChapter:0.##}",
            "Kiểm tra tuyến truyện và cập nhật chương trả dự kiến.", seriesId: thread.SeriesId);
}