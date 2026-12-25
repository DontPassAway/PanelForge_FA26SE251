using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Features.Readership;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;

namespace PanelForge.DemoSeed;

public sealed record PublishedEdition(
    Guid ChapterId, Guid SeriesId, Guid WorkspaceId, string SeriesTitle, int SeriesRank, int ChapterIndex,
    string Language, DateTime PublishedAt, bool IsPaid, decimal PriceVnd, int Pages);

/// <summary>Ấn bản đang hiển thị cho độc giả, theo ngày phát hành sau khi <see cref="Releases"/> lùi ngày.</summary>
public static class Catalog
{
    public static async Task<List<PublishedEdition>> LoadAsync(SeedContext ctx)
    {
        var rows = await ctx.Db.ChapterEditions.AsNoTracking()
            .Where(e => e.Status == EditionStatus.Published && !e.IsDeleted && e.Chapter.PublishedAt != null
                        && e.Chapter.Status == ChapterStatus.HandedOffAndPublished && !e.Chapter.IsDeleted && !e.Chapter.Series.IsDeleted)
            .Select(e => new
            {
                e.ChapterId, e.Chapter.SeriesId, e.Chapter.Series.WorkspaceId, e.Chapter.Series.Title,
                e.Chapter.ChapterNumber, e.LanguageCode, e.PublishedAt, ChapterPublishedAt = e.Chapter.PublishedAt, e.IsPaid, e.PriceVnd,
                Pages = ctx.Db.Pages.Count(p => p.ChapterId == e.ChapterId && !p.IsDeleted)
            })
            .ToListAsync();

        var editions = rows.Select(r =>
            {
                // Ấn bản không có ngày riêng thì hiển thị theo ngày của chương (ChapterReadAccess).
                var at = r.PublishedAt is null
                    ? ctx.PlannedPublish.GetValueOrDefault(r.ChapterId, r.ChapterPublishedAt!.Value)
                    : ctx.PlannedEditionPublish.GetValueOrDefault((r.ChapterId, r.LanguageCode), r.PublishedAt.Value);
                var index = rows.Where(x => x.SeriesId == r.SeriesId).Select(x => x.ChapterNumber).Distinct().Count(n => n < r.ChapterNumber);
                return new PublishedEdition(r.ChapterId, r.SeriesId, r.WorkspaceId, r.Title, 0, index,
                    r.LanguageCode, at, r.IsPaid, r.PriceVnd, Math.Max(r.Pages, 1));
            })
            .Where(e => e.PublishedAt <= ctx.Now)
            .ToList();
        // Bộ ra mắt sớm hơn xếp trước; ổn định trước và sau khi lùi ngày phát hành.
        var seriesOrder = editions.GroupBy(e => e.SeriesId).OrderBy(g => g.Min(e => e.PublishedAt)).Select(g => g.Key).ToList();
        return editions.Select(e => e with { SeriesRank = seriesOrder.IndexOf(e.SeriesId) })
            .OrderBy(e => e.SeriesRank).ThenBy(e => e.ChapterIndex).ThenBy(e => e.Language)
            .ToList();
    }
}

/// <summary>
/// Lượt đọc và phiên đọc theo ngày từ khi ấn bản phát hành (tối đa <c>--days</c> ngày). Số lượt mỗi ngày tính sẵn
/// theo khoá ổn định; chạy lại chỉ thêm phần còn thiếu của từng ngày, nên chạy hằng ngày sẽ nối tiếp số liệu.
/// Người đọc: độc giả demo đã có tài khoản vào ngày đó, còn lại là khách (khoá a:d5d…).
/// </summary>
public static class Readership
{
    public static async Task RunAsync(SeedContext ctx)
    {
        var editions = await Catalog.LoadAsync(ctx);
        var from = ctx.Now.Date.AddDays(-ctx.Options.Days);
        var chapterIds = editions.Select(e => e.ChapterId).Distinct().ToList();

        var existing = (await ctx.Db.ChapterViews.AsNoTracking()
                .Where(v => chapterIds.Contains(v.ChapterId) && v.ViewedAt >= from
                            && (v.ViewerKey.StartsWith("u:d5d") || v.ViewerKey.StartsWith("a:d5d")))
                .GroupBy(v => new { v.ChapterId, v.Language, Day = v.ViewedAt.Date })
                .Select(g => new { g.Key.ChapterId, g.Key.Language, g.Key.Day, Count = g.Count() })
                .ToListAsync())
            .ToDictionary(x => (x.ChapterId, x.Language, x.Day), x => x.Count);

        var views = new List<ChapterView>();
        var sessions = new List<ChapterReadSession>();
        foreach (var e in editions)
        {
            var start = e.PublishedAt > from ? e.PublishedAt : from;
            for (var day = start.Date; day <= ctx.Now.Date; day = day.AddDays(1))
            {
                var planned = DailyViews(ctx, e, day);
                var have = existing.GetValueOrDefault((e.ChapterId, e.Language, day));
                var rng = SeedContext.Rng($"views-{e.ChapterId}-{e.Language}-{day:yyyyMMdd}");
                var open = Ratings.Max(day.AddHours(6), e.PublishedAt.AddMinutes(5));
                var close = day.AddDays(1).AddMinutes(-1);
                if (open >= close) continue;
                // Sắp theo giờ rồi mới đánh số: lượt đã ghi ở lần chạy trước luôn là đoạn đầu của danh sách,
                // nên chạy lại trong cùng ngày chỉ thêm lượt sau đó, đúng số thứ tự trong khoá phiên đọc.
                var items = Enumerable.Range(0, planned).Select(_ => new
                    {
                        At = open.AddSeconds(rng.NextDouble() * (close - open).TotalSeconds),
                        ViewerRoll = rng.NextDouble(),
                        ReaderPick = rng.Next(1, DemoIds.ReaderCount + 1),
                        AnonPick = rng.Next(1, DemoIds.AnonCount + 1),
                        SessionRoll = rng.NextDouble(),
                        Mobile = rng.NextDouble() < 0.45,
                        PageFrac = rng.NextDouble(),
                        Dwell = rng.Next(40, 420),
                    })
                    .OrderBy(x => x.At).ToList();
                for (var i = have; i < items.Count && items[i].At <= ctx.Now; i++)
                {
                    var x = items[i];
                    var viewerKey = x.ViewerRoll < 0.4 && Accounts.ReaderCreatedAt(ctx, x.ReaderPick) < x.At
                        ? DemoIds.UserKey(DemoIds.Reader(x.ReaderPick))
                        : DemoIds.AnonKey(x.AnonPick);
                    views.Add(ChapterView.Create(e.ChapterId, e.SeriesId, viewerKey, x.At, e.Language));
                    if (x.SessionRoll > 0.7) continue;

                    var completed = x.PageFrac > 0.3;
                    var lastPage = completed ? e.Pages - 1 : (int)(x.PageFrac / 0.3 * (e.Pages - 1));
                    var session = ChapterReadSession.Start(e.ChapterId, e.SeriesId, $"dsd-{e.Language}-{day:yyyyMMdd}-{i}", viewerKey,
                        e.Language, x.Mobile ? ReaderPlatforms.Mobile : ReaderPlatforms.Web, x.At);
                    var seconds = completed ? x.Dwell : x.Dwell / 3;
                    session.Apply(lastPage, seconds, completed, x.At.AddSeconds(seconds));
                    sessions.Add(session);
                }
            }
        }

        ctx.Log($"[Lượt đọc] {editions.Count} ấn bản đang phát hành; thêm {views.Count} lượt đọc, {sessions.Count} phiên đọc " +
                $"(đã có {existing.Values.Sum()} lượt demo)");
        foreach (var g in views.GroupBy(v => editions.First(e => e.ChapterId == v.ChapterId).SeriesTitle))
            ctx.Log($"  {g.Key}: +{g.Count()} lượt");
        if (!ctx.Options.Apply || views.Count == 0) return;

        await ctx.Db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var tx = await ctx.Db.Database.BeginTransactionAsync();
            await ctx.BulkInsertAsync(views);
            await ctx.BulkInsertAsync(sessions);
            await ReadershipMetrics.RefreshAsync(ctx.Db, editions.Select(e => (e.ChapterId, e.Language)).Distinct().ToList(), default);
            await tx.CommitAsync();
        });
    }

    /// <summary>
    /// Lượt đọc một ngày: bộ ra mắt sớm nhiều độc giả hơn, chương sau ít dần, đỉnh 3 ngày đầu rồi giảm về mức nền,
    /// cuối tuần cao hơn. Bản dịch khoảng 1/4 bản gốc.
    /// </summary>
    private static int DailyViews(SeedContext ctx, PublishedEdition e, DateTime day)
    {
        var age = (day - e.PublishedAt.Date).TotalDays;
        var seriesWeight = new[] { 1.0, 0.7, 0.55, 0.45 }[Math.Min(e.SeriesRank, 3)];
        var chapterWeight = Math.Pow(0.85, e.ChapterIndex);
        var language = e.Language == ContentLanguages.Original ? 1.0 : 0.25;
        var decay = 0.3 + 0.7 * Math.Exp(-age / 9) + (age < 3 ? 0.8 : 0);
        var weekend = day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday ? 1.25 : 1.0;
        var noise = 0.75 + 0.5 * SeedContext.Rng($"noise-{e.ChapterId}-{e.Language}-{day:yyyyMMdd}").NextDouble();
        return (int)Math.Round(22 * seriesWeight * chapterWeight * language * decay * weekend * noise);
    }
}
