using Microsoft.EntityFrameworkCore;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;

namespace PanelForge.DemoSeed;

/// <summary>
/// Lùi ngày phát hành của bộ truyện vừa nhập (mọi chương phát hành trong 14 ngày gần nhất) thành lịch ra chương
/// cách nhau 14 ngày, chương cuối 1–13 ngày trước (Kiên chốt 2026-12-12). Không có lịch sử thì xếp hạng tháng,
/// "Thịnh hành" và doanh thu nhiều tháng trống. Chỉ đổi cột thời điểm; snapshot và audit (append-only) giữ ngày thật.
/// Bộ đã lùi (chương sớm nhất cũ hơn 14 ngày) không bị đụng lại.
/// </summary>
public static class Releases
{
    private const int IntervalDays = 14;

    public static async Task RunAsync(SeedContext ctx)
    {
        var db = ctx.Db;
        var recent = ctx.Now.AddDays(-14);
        var series = await db.Series.AsNoTracking()
            .Where(s => !s.IsDeleted && !s.WorkspaceId.ToString().StartsWith("d5d"))
            .Select(s => new
            {
                s.Id, s.Title, s.CreatedAt, s.WorkspaceId,
                Chapters = s.Chapters.Where(c => !c.IsDeleted && c.Status == ChapterStatus.HandedOffAndPublished)
                    .OrderBy(c => c.ChapterNumber).Select(c => new { c.Id, c.ChapterNumber, c.PublishedAt }).ToList()
            })
            .ToListAsync();
        var targets = series
            .Where(s => s.Chapters.Count > 0 && s.Chapters.All(c => c.PublishedAt > recent))
            .OrderBy(s => s.CreatedAt).ToList();
        ctx.Log($"[Phát hành] bộ cần lùi ngày: {targets.Count}");

        for (var i = 0; i < targets.Count; i++)
        {
            var s = targets[i];
            // Bộ nhập ở các lần chạy khác nhau đều là i = 0: lệch thêm theo Id bộ để các bộ không ra chương cùng ngày.
            var offset = (i + SeedContext.Rng($"release-{s.Id}").Next(0, 5)) % 5;
            var last = ctx.Now.Date.AddDays(-(1 + 3 * offset)).AddHours(12);
            var first = last.AddDays(-IntervalDays * (s.Chapters.Count - 1));
            ctx.Log($"  {s.Title}: {s.Chapters.Count} chương, {first:yyyy-MM-dd} → {last:yyyy-MM-dd}");

            var chapterIds = s.Chapters.Select(c => c.Id).ToList();
            var editions = await db.ChapterEditions.AsNoTracking()
                .Where(e => chapterIds.Contains(e.ChapterId) && e.Status == EditionStatus.Published && e.PublishedAt != null)
                .Select(e => new { e.Id, e.ChapterId, e.LanguageCode, e.PublishedAt }).ToListAsync();

            for (var k = 0; k < s.Chapters.Count; k++)
            {
                var c = s.Chapters[k];
                var at = first.AddDays(IntervalDays * k);
                ctx.PlannedPublish[c.Id] = at;
                foreach (var e in editions.Where(e => e.ChapterId == c.Id))
                {
                    // Ấn bản dịch phát hành sau chương gốc thì giữ khoảng cách đó.
                    var lag = c.PublishedAt is { } old && e.PublishedAt > old ? e.PublishedAt.Value - old : TimeSpan.Zero;
                    var edAt = at + lag < ctx.Now.AddHours(-1) ? at + lag : at;
                    ctx.PlannedEditionPublish[(c.Id, e.LanguageCode)] = edAt;
                    if (ctx.Options.Apply) await ctx.SetTimesAsync<ChapterEdition>(e.Id, edAt, "PublishedAt");
                }
                if (ctx.Options.Apply)
                {
                    await ctx.SetTimesAsync<Chapter>(c.Id, at, "PublishedAt");
                    await ctx.SetTimesAsync<Chapter>(c.Id, at.AddDays(-21), "CreatedAt");
                }
            }

            if (!ctx.Options.Apply) continue;
            var seriesCreated = first.AddDays(-28);
            await ctx.SetTimesAsync<Series>(s.Id, seriesCreated, "CreatedAt");
            var wsCreated = await db.StudioWorkspaces.AsNoTracking().Where(w => w.Id == s.WorkspaceId).Select(w => w.CreatedAt).FirstAsync();
            if (wsCreated > seriesCreated.AddDays(-3))
                await ctx.SetTimesAsync<StudioWorkspace>(s.WorkspaceId, seriesCreated.AddDays(-3), "CreatedAt");
        }
    }
}
