using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Domain.Entities.Content;

namespace PanelForge.Application.Features.Readership;

/// <summary>Tính lại bảng tổng hợp <c>chapter_readership_metrics</c> cho các cặp (chương, ngôn ngữ) từ dữ liệu gốc.</summary>
public static class ReadershipMetrics
{
    public static async Task RefreshAsync(
        IPanelForgeDbContext db, IReadOnlyCollection<(Guid ChapterId, string Language)> targets, CancellationToken ct)
    {
        if (targets.Count == 0) return;
        var now = DateTime.UtcNow;
        var chapterIds = targets.Select(t => t.ChapterId).Distinct().ToList();

        var seriesByChapter = await db.Chapters.AsNoTracking()
            .Where(c => chapterIds.Contains(c.Id))
            .Select(c => new { c.Id, c.SeriesId })
            .ToDictionaryAsync(c => c.Id, c => c.SeriesId, ct);
        var views = await db.ChapterViews.AsNoTracking()
            .Where(v => chapterIds.Contains(v.ChapterId))
            .GroupBy(v => new { v.ChapterId, v.Language })
            .Select(g => new { g.Key.ChapterId, g.Key.Language, Views = g.LongCount(), Unique = g.Select(v => v.ViewerKey).Distinct().LongCount() })
            .ToListAsync(ct);
        var sessions = await db.ChapterReadSessions.AsNoTracking()
            .Where(s => chapterIds.Contains(s.ChapterId))
            .GroupBy(s => new { s.ChapterId, s.Language })
            .Select(g => new
            {
                g.Key.ChapterId, g.Key.Language,
                Count = g.LongCount(),
                Completed = g.LongCount(s => s.Completed),
                Dwell = g.Sum(s => (long)s.DwellSeconds),
                Mobile = g.LongCount(s => s.Platform == ReaderPlatforms.Mobile)
            })
            .ToListAsync(ct);
        var ratings = await db.ChapterRatings.AsNoTracking()
            .Where(r => chapterIds.Contains(r.ChapterId) && !r.IsDeleted)
            .GroupBy(r => new { r.ChapterId, r.Language })
            .Select(g => new { g.Key.ChapterId, g.Key.Language, Count = g.Count(), Sum = g.Sum(r => r.Stars) })
            .ToListAsync(ct);
        var metrics = await db.ChapterReadershipMetrics
            .Where(m => chapterIds.Contains(m.ChapterId))
            .ToListAsync(ct);

        foreach (var (chapterId, language) in targets.Distinct())
        {
            if (!seriesByChapter.TryGetValue(chapterId, out var seriesId)) continue;
            var metric = metrics.FirstOrDefault(m => m.ChapterId == chapterId && m.LanguageCode == language);
            if (metric is null)
            {
                metric = ChapterReadershipMetric.Create(chapterId, seriesId, language);
                db.ChapterReadershipMetrics.Add(metric);
            }

            var v = views.FirstOrDefault(x => x.ChapterId == chapterId && x.Language == language);
            var s = sessions.FirstOrDefault(x => x.ChapterId == chapterId && x.Language == language);
            var r = ratings.FirstOrDefault(x => x.ChapterId == chapterId && x.Language == language);
            metric.Refresh(
                v?.Views ?? 0, v?.Unique ?? 0,
                s?.Count ?? 0, s?.Completed ?? 0, s?.Dwell ?? 0,
                (s?.Count ?? 0) - (s?.Mobile ?? 0), s?.Mobile ?? 0,
                r?.Count ?? 0, r?.Sum ?? 0, now);
        }

        await db.SaveChangesAsync(ct);
    }
}
