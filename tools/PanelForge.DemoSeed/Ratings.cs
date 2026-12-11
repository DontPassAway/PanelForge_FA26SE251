using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Features.Publisher.Monetization;
using PanelForge.Application.Features.Readership;
using PanelForge.Application.Features.Users.Library;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;

namespace PanelForge.DemoSeed;

/// <summary>
/// Đánh giá bộ, đánh giá chương và danh sách theo dõi của độc giả demo, qua đúng lệnh của web (RateSeries,
/// RateChapter, SetLibraryItem) rồi lùi ngày ghi về thời điểm hợp lý. Người đã đánh giá thì bỏ qua.
/// </summary>
public static class Ratings
{
    public static async Task RunAsync(SeedContext ctx)
    {
        var editions = (await Catalog.LoadAsync(ctx)).Where(e => e.Language == ContentLanguages.Original).ToList();
        var readers = Enumerable.Range(1, DemoIds.ReaderCount).Select(n => (N: n, Id: DemoIds.Reader(n))).ToList();
        var readerIds = readers.Select(r => r.Id).ToList();
        var ratedSeries = (await ctx.Db.SeriesRatings.AsNoTracking().Where(r => readerIds.Contains(r.UserId))
            .Select(r => new { r.UserId, r.SeriesId }).ToListAsync()).Select(r => (r.UserId, r.SeriesId)).ToHashSet();
        var ratedChapters = (await ctx.Db.ChapterRatings.AsNoTracking().Where(r => readerIds.Contains(r.UserId))
            .Select(r => new { r.UserId, r.ChapterId }).ToListAsync()).Select(r => (r.UserId, r.ChapterId)).ToHashSet();
        var following = (await ctx.Db.ReaderLibraryItems.AsNoTracking()
            .Where(i => readerIds.Contains(i.UserId) && i.List == ReaderLibraryList.Following)
            .Select(i => new { i.UserId, i.SeriesId }).ToListAsync()).Select(i => (i.UserId, i.SeriesId)).ToHashSet();

        var seriesPlan = new List<(Guid UserId, Guid SeriesId, int Stars, DateTime At, bool Follow)>();
        var chapterPlan = new List<(Guid UserId, Guid ChapterId, Guid SeriesId, int Stars, DateTime At)>();
        foreach (var series in editions.GroupBy(e => e.SeriesId))
        {
            var first = series.Min(e => e.PublishedAt);
            foreach (var (n, id) in readers)
            {
                var rng = SeedContext.Rng($"rate-{series.Key}-{n}");
                var since = Max(first, Accounts.ReaderCreatedAt(ctx, n));
                if (since >= ctx.Now.AddHours(-2) || rng.NextDouble() > Math.Max(0.25, 0.6 - 0.1 * series.First().SeriesRank)) continue;

                var at = Between(since, ctx.Now, rng);
                var follow = rng.NextDouble() < 0.7;
                if (!ratedSeries.Contains((id, series.Key)))
                    seriesPlan.Add((id, series.Key, Stars(rng), at, follow && !following.Contains((id, series.Key))));

                foreach (var e in series)
                {
                    var crng = SeedContext.Rng($"rate-{e.ChapterId}-{n}");
                    var cSince = Max(e.PublishedAt, since);
                    if (crng.NextDouble() > 0.45 || cSince >= ctx.Now.AddHours(-1) || ratedChapters.Contains((id, e.ChapterId))) continue;
                    chapterPlan.Add((id, e.ChapterId, e.SeriesId, Stars(crng), Between(cSince, ctx.Now, crng)));
                }
            }
        }

        ctx.Log($"[Đánh giá] thêm {seriesPlan.Count} đánh giá bộ, {chapterPlan.Count} đánh giá chương, " +
                $"{seriesPlan.Count(p => p.Follow)} lượt theo dõi");
        if (!ctx.Options.Apply) return;

        foreach (var p in seriesPlan)
        {
            await ctx.SendAs(p.UserId, new RateSeriesCommand(p.SeriesId, p.UserId, p.Stars, ContentLanguages.Original));
            var ratingId = await ctx.Db.SeriesRatings.AsNoTracking()
                .Where(r => r.UserId == p.UserId && r.SeriesId == p.SeriesId).Select(r => r.Id).FirstAsync();
            await ctx.SetTimesAsync<SeriesRating>(ratingId, p.At);
            if (!p.Follow) continue;

            await ctx.SendAs(p.UserId, new SetLibraryItemCommand(p.UserId, ReaderLibraryList.Following, p.SeriesId, true, p.At));
            var itemId = await ctx.Db.ReaderLibraryItems.AsNoTracking()
                .Where(i => i.UserId == p.UserId && i.SeriesId == p.SeriesId && i.List == ReaderLibraryList.Following)
                .Select(i => i.Id).FirstAsync();
            await ctx.SetTimesAsync<ReaderLibraryItem>(itemId, p.At);
        }

        foreach (var p in chapterPlan)
        {
            await ctx.SendAs(p.UserId, new RateChapterCommand(p.ChapterId, p.UserId, p.Stars, ContentLanguages.Original));
            var ratingId = await ctx.Db.ChapterRatings.AsNoTracking()
                .Where(r => r.UserId == p.UserId && r.ChapterId == p.ChapterId).Select(r => r.Id).FirstAsync();
            await ctx.SetTimesAsync<ChapterRating>(ratingId, p.At);
        }
    }

    /// <summary>Phần lớn 4–5 sao, ít 3 sao, hiếm 1–2 sao.</summary>
    private static int Stars(Random rng) => rng.NextDouble() switch
    {
        < 0.48 => 5,
        < 0.82 => 4,
        < 0.94 => 3,
        < 0.98 => 2,
        _ => 1,
    };

    public static DateTime Max(DateTime a, DateTime b) => a > b ? a : b;

    public static DateTime Between(DateTime from, DateTime to, Random rng) =>
        from.AddSeconds(rng.NextDouble() * Math.Max(0, (to - from).TotalSeconds - 60));
}
