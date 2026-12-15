using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Series.Commands.SetSeriesCover;
using PanelForge.Domain.Common;
using PanelForge.Domain.Entities.Assets;
using PanelForge.Domain.Entities.Bible;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using SkiaSharp;

namespace PanelForge.Infrastructure.Persistence.Seeders;

/// <summary>
/// Seed 4 bộ truyện đã hoàn thành (mọi chương Published, miễn phí) vào KomaForge Studio, kèm đủ vai trò Workspace cho
/// tài khoản dev. Ảnh trang/bìa là ảnh nền trơn (trắng/đen/tím) có chữ tên truyện–chương–trang, không phải tranh thật.
/// Chạy sau <see cref="DevUserSeeder"/> và <see cref="PaymentDemoSeeder"/>; idempotent theo Id bộ truyện đầu tiên.
/// </summary>
public static class DemoComicSeeder
{
    private const int PagesPerChapter = 4;
    private const int PageWidth = 800, PageHeight = 1200;

    private static readonly Guid ArtistUser = Guid.Parse("55555555-5555-5555-5555-555555555555");

    private static readonly (Guid UserId, WorkspaceRole Role)[] Members =
    [
        (Guid.Parse("44444444-4444-4444-4444-444444444444"), WorkspaceRole.Writer),
        (ArtistUser, WorkspaceRole.Artist),
        (Guid.Parse("66666666-6666-6666-6666-666666666666"), WorkspaceRole.Letterer),
        (Guid.Parse("77777777-7777-7777-7777-777777777777"), WorkspaceRole.Editor),
        (Guid.Parse("99999999-9999-9999-9999-999999999999"), WorkspaceRole.Publisher), // spec Q44
    ];

    private sealed record DemoSeries(
        Guid Id, string Title, string Synopsis, string Genre, string Format, ReadingDirection Direction,
        SKColor Background, SKColor Ink, string[] Chapters);

    private static readonly DemoSeries[] SeriesList =
    [
        new(Guid.Parse("b2000000-0000-0000-0000-000000000001"), "Trang Giấy Trắng",
            "Cô học trò vẽ lên trang giấy trắng và mọi thứ cô vẽ đều trở thành thật.", "Slice of Life", "MANGA",
            ReadingDirection.RightToLeft, SKColors.White, SKColors.Black,
            ["Nét Vẽ Đầu Tiên", "Con Mèo Biết Nói", "Lớp Học Kỳ Lạ", "Bức Tranh Bị Xoá", "Trang Cuối"]),
        new(Guid.Parse("b2000000-0000-0000-0000-000000000002"), "Đêm Đen Vô Tận",
            "Thành phố chìm trong bóng tối, một thám tử đi tìm nguồn sáng cuối cùng.", "Mystery / Horror", "MANGA",
            ReadingDirection.RightToLeft, SKColors.Black, SKColors.White,
            ["Mất Điện", "Tiếng Gõ Cửa", "Kẻ Không Bóng", "Ngọn Nến", "Bình Minh Giả", "Sự Thật"]),
        new(Guid.Parse("b2000000-0000-0000-0000-000000000003"), "Tử Linh Ca",
            "Ca sĩ bị nguyền rủa hát cho linh hồn lạc lối tìm đường về.", "Fantasy", "WEBTOON",
            ReadingDirection.LeftToRight, new SKColor(0x6B, 0x21, 0xA8), SKColors.White,
            ["Khúc Dạo Đầu", "Giọng Hát Tím", "Cánh Cửa Âm Giới", "Bản Song Ca"]),
        new(Guid.Parse("b2000000-0000-0000-0000-000000000004"), "Bàn Cờ Trắng Đen",
            "Hai kỳ thủ, một ván cờ quyết định số phận cả vương quốc.", "Drama / Strategy", "MANGA",
            ReadingDirection.RightToLeft, new SKColor(0xE5, 0xE5, 0xE5), new SKColor(0x2E, 0x10, 0x65),
            ["Nước Đi Mở Màn", "Thí Tốt", "Nhập Thành", "Chiếu Tướng", "Hoà Cờ?", "Ván Cuối", "Tàn Cuộc"]),
    ];

    /// <returns>Số bộ truyện vừa seed (0 nếu đã có hoặc thiếu dữ liệu nền).</returns>
    public static async Task<int> SeedAsync(
        PanelForgeDbContext db, IPageRepository pages, IAssetStorage storage, CancellationToken ct = default)
    {
        var workspaceId = PaymentDemoSeeder.KomaWorkspaceId;
        if (!await db.StudioWorkspaces.AnyAsync(w => w.Id == workspaceId, ct)) return 0;

        await EnsureMembersAsync(db, workspaceId, ct);
        // Gọi ở đây (trước điểm thoát sớm) để DB dev đã có 4 bộ truyện hoàn thành vẫn nhận thêm bộ đang sản xuất.
        await DemoProductionSeeder.SeedAsync(db, pages, storage, ct);

        if (await db.Series.IgnoreQueryFilters().AnyAsync(s => s.Id == SeriesList[0].Id, ct)) return 0;

        foreach (var d in SeriesList)
        {
            var series = Series.Create(workspaceId, d.Title, d.Direction, d.Synopsis, d.Genre, d.Format);
            SetId(series, d.Id);
            series.SetCompleted(true);
            var cover = RenderPng(d, d.Title, "Bìa truyện", $"{d.Chapters.Length} chương · Hoàn thành");
            var coverSha = Sha256(cover);
            await storage.SaveAsync(SetSeriesCoverCommandHandler.StorageKey(d.Id, coverSha), cover,
                new AssetObjectInfo("image/png", new Dictionary<string, string> { ["kind"] = "series-cover" }), ct);
            series.SetCover(coverSha);
            db.Series.Add(series);
            db.SeriesBibles.Add(SeriesBible.Create(d.Id, workspaceId, "Series Bible", "Series Bible mặc định"));
        }
        await db.SaveChangesAsync(ct);

        // Ảnh trang phải gắn vào stage cuối pipeline của bộ truyện thì Reader mới thấy (FinalArtwork).
        var ids = SeriesList.Select(s => s.Id).ToList();
        await DemoPipelineSeeder.EnsureAsync(db, ct, ids);
        var finalStage = await db.Series.Where(s => ids.Contains(s.Id))
            .Select(s => new
            {
                s.Id,
                StageId = db.PipelineStages.Where(p => p.PipelineDefinitionId == s.PipelineDefinitionId)
                    .OrderByDescending(p => p.StageOrder).Select(p => p.Id).First()
            })
            .ToDictionaryAsync(x => x.Id, x => x.StageId, ct);

        foreach (var d in SeriesList)
        {
            for (var n = 1; n <= d.Chapters.Length; n++)
            {
                var chapter = Chapter.Create(d.Id, n, d.Chapters[n - 1]);
                chapter.SubmitScript(Guid.Empty);
                chapter.StartProduction(Guid.Empty, null);
                chapter.Approve();
                chapter.HandOff(Guid.Empty);
                chapter.Publish(DateTime.UtcNow.AddDays(-7 * (d.Chapters.Length - n + 1)));
                db.Chapters.Add(chapter);
                var edition = ChapterEdition.Create(chapter.Id, ContentLanguages.Original, EditionStatus.Published);
                edition.SetMonetization(isPaid: false, priceVnd: 0m, freePreviewPages: 0, configuredById: Guid.Empty);
                db.ChapterEditions.Add(edition);
                await db.SaveChangesAsync(ct);

                for (var p = 1; p <= PagesPerChapter; p++)
                {
                    var page = Page.CreateNew(chapter.Id, p, LayoutFormat.StandardPage, PageWidth, PageHeight, 300);
                    await pages.SaveAsync(page, ct);
                    db.Pages.Add(page);

                    var png = RenderPng(d, d.Title, $"Chương {n}: {d.Chapters[n - 1]}", $"Trang {p}/{PagesPerChapter}");
                    var sha = Sha256(png);
                    var asset = Asset.Create(workspaceId, sha, png.Length, "image/png");
                    await storage.SaveAsync(asset.StorageKey, png,
                        new AssetObjectInfo("image/png", new Dictionary<string, string> { ["kind"] = "artwork" }), ct);
                    db.Assets.Add(asset);
                    db.AssetReferences.Add(AssetReference.Create(asset.Id, workspaceId, chapter.Id, page.Id,
                        finalStage[d.Id], 1, "ARTWORK_LAYER", $"ch{n}-p{p}.png", ArtistUser));
                }
                await db.SaveChangesAsync(ct);
            }
        }
        return SeriesList.Length;
    }

    private static async Task EnsureMembersAsync(PanelForgeDbContext db, Guid workspaceId, CancellationToken ct)
    {
        var userIds = Members.Select(m => m.UserId).ToList();
        var existingUsers = await db.Users.Where(u => userIds.Contains(u.Id)).Select(u => u.Id).ToListAsync(ct);
        var existingMembers = await db.WorkspaceMembers.IgnoreQueryFilters()
            .Where(m => m.WorkspaceId == workspaceId).Select(m => m.UserId).ToListAsync(ct);
        foreach (var (userId, role) in Members.Where(m => existingUsers.Contains(m.UserId) && !existingMembers.Contains(m.UserId)))
            db.WorkspaceMembers.Add(WorkspaceMember.Create(workspaceId, userId, role));
        await db.SaveChangesAsync(ct);
    }

    private static readonly string FontPath =
        Path.Combine(AppContext.BaseDirectory, "Exports", "Fonts", "BeVietnamPro-Bold.ttf");

    /// <summary>Ảnh PNG nền trơn, khung viền và 3 dòng chữ căn giữa.</summary>
    private static byte[] RenderPng(DemoSeries d, string line1, string line2, string line3)
    {
        using var surface = SKSurface.Create(new SKImageInfo(PageWidth, PageHeight));
        var canvas = surface.Canvas;
        canvas.Clear(d.Background);
        using var paint = new SKPaint { Color = d.Ink, IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 8 };
        canvas.DrawRect(40, 40, PageWidth - 80, PageHeight - 80, paint);
        paint.Style = SKPaintStyle.Fill;

        using var typeface = File.Exists(FontPath) ? SKTypeface.FromFile(FontPath) : SKTypeface.Default;
        float y = PageHeight / 2f - 80;
        foreach (var (text, size) in new[] { (line1, 56f), (line2, 36f), (line3, 30f) })
        {
            using var font = new SKFont(typeface, size);
            // Dòng dài quá khung thì thu nhỏ chữ cho vừa
            var width = font.MeasureText(text);
            if (width > PageWidth - 120) font.Size = size * (PageWidth - 120) / width;
            canvas.DrawText(text, PageWidth / 2f, y, SKTextAlign.Center, font, paint);
            y += 90;
        }

        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static string Sha256(byte[] content) => Convert.ToHexStringLower(SHA256.HashData(content));

    private static void SetId(BaseEntity entity, Guid id) =>
        typeof(BaseEntity).GetProperty(nameof(BaseEntity.Id))!.SetValue(entity, id);
}
