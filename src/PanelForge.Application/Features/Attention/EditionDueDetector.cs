using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Attention;

/// <summary>
/// UHC-S7: hạn ấn bản dịch (nhắc người còn trang chưa nộp) và trang dịch chờ duyệt quá lâu (nhắc phía duyệt).
/// Quét cả chương đã duyệt hoặc đã phát hành, vì ấn bản dịch mở sau khi có bản gốc.
/// </summary>
public sealed class EditionDueDetector(IPanelForgeDbContext db) : IAttentionDetector
{
    public IReadOnlyList<AttentionKind> Kinds =>
        [AttentionKind.EditionDue, AttentionKind.EditionOverdue, AttentionKind.ReviewQueueStale];

    public async Task<IReadOnlyList<AttentionCandidate>> DetectAsync(AttentionScanContext ctx, CancellationToken ct)
    {
        var minQueueCutoff = ctx.Now.AddHours(-ctx.MinReviewQueueHours);
        var editions = await (from edition in db.ChapterEditions.AsNoTracking()
            join chapter in db.Chapters on edition.ChapterId equals chapter.Id
            join series in ctx.Series on chapter.SeriesId equals series.Id
            where edition.OpenedAt != null && chapter.Status != ChapterStatus.Archived
                && (edition.Status == EditionStatus.Draft || edition.Status == EditionStatus.InReview)
                && (edition.DueDate <= ctx.DueThrough || db.PageTranslationReviews.Any(r => r.EditionId == edition.Id
                    && r.Status == PageTranslationStatus.Submitted && r.SubmittedAt <= minQueueCutoff))
            select new { edition, Number = chapter.ChapterNumber, SeriesId = series.Id, series.WorkspaceId, series.SlaPreset }).ToListAsync(ct);

        var result = new List<AttentionCandidate>();
        foreach (var row in editions)
        {
            var edition = row.edition;
            var reviews = await db.PageTranslationReviews.AsNoTracking().Where(r => r.EditionId == edition.Id).ToListAsync(ct);
            var name = $"Chương {row.Number:0.##}, bản dịch {edition.LanguageCode}";

            if (edition.DueDate <= ctx.DueThrough)
            {
                // Trang chưa có dòng theo dõi là trang chưa dịch, thuộc người phụ trách chính.
                var byPage = reviews.ToDictionary(r => r.PageId);
                var open = (await db.Pages.Where(p => p.ChapterId == edition.ChapterId).Select(p => p.Id).ToListAsync(ct))
                    .Select(id => byPage.GetValueOrDefault(id))
                    .Where(r => r?.Status is not (PageTranslationStatus.Submitted or PageTranslationStatus.Approved)).ToList();
                var recipients = open.Select(r => r?.AssigneeUserId ?? edition.AssigneeUserId).OfType<Guid>().ToList();
                var overdue = edition.DueDate < ctx.Now;
                if (overdue && edition.OpenedById is { } opener) recipients.Add(opener);
                if (edition.DueDate <= ctx.Now.AddHours(-ctx.Options.EscalationHours))
                    recipients.AddRange(await ctx.ProducersAsync(row.WorkspaceId, ct));
                if (open.Count > 0)
                    result.Add(new(new(overdue ? AttentionKind.EditionOverdue : AttentionKind.EditionDue, "ChapterEdition", edition.Id),
                        row.WorkspaceId, row.SeriesId, edition.ChapterId, overdue ? AttentionSeverity.Warning : AttentionSeverity.Info,
                        recipients.Distinct().Select(id => Notification.Create(id,
                            overdue ? NotificationType.EditionOverdue : NotificationType.EditionDue,
                            overdue ? $"{name} đã quá hạn" : $"{name} sắp đến hạn",
                            $"Còn {open.Count} trang chưa nộp, hạn {edition.DueDate:yyyy-MM-dd HH:mm} UTC.",
                            chapterId: edition.ChapterId, seriesId: row.SeriesId)).ToList()));
            }

            var queueHours = ctx.Thresholds(row.SlaPreset).ReviewQueueHours;
            var calendar = await ctx.CalendarAsync(row.WorkspaceId, ct);
            var waiting = reviews.Where(r => r.Status == PageTranslationStatus.Submitted && r.SubmittedAt is { } at
                && calendar.WorkingHoursBetween(at, ctx.Now) >= queueHours).ToList();
            if (waiting.Count == 0) continue;
            var reviewers = new HashSet<Guid>();
            foreach (var page in waiting)
                reviewers.UnionWith(await ctx.ReviewQueueRecipientsAsync(row.WorkspaceId, row.SeriesId, page.SubmittedByUserId,
                    page.SubmittedAt!.Value, ct, queueHours));
            result.Add(new(new(AttentionKind.ReviewQueueStale, "ChapterEdition", edition.Id), row.WorkspaceId, row.SeriesId,
                edition.ChapterId, AttentionSeverity.Warning, reviewers.Select(id => Notification.Create(id, NotificationType.ReviewQueueStale,
                    $"{name}: {waiting.Count} trang chờ duyệt quá {queueHours} giờ",
                    $"Trang nộp sớm nhất từ {waiting.Min(r => r.SubmittedAt):yyyy-MM-dd HH:mm} UTC.",
                    chapterId: edition.ChapterId, seriesId: row.SeriesId)).ToList()));
        }
        return result;
    }
}
