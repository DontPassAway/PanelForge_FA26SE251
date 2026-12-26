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

    public static readonly Guid ShowcaseWorkspaceId = Guid.Parse("b4000000-0000-0000-0000-000000000001");
    private static readonly Guid ProducerUser = Guid.Parse("33333333-3333-3333-3333-333333333333");

    private static readonly DemoSeries[] ShowcaseList =
    [
        new(Guid.Parse("b4000000-0000-0000-0000-000000000002"), "Kỵ Sĩ Mây Trắng",
            "Cậu bé chăn cừu nhặt được thanh kiếm rơi từ trời và trở thành kỵ sĩ cuối cùng của vương quốc trên mây.",
            "Fantasy / Adventure", "MANGA", ReadingDirection.RightToLeft,
            new SKColor(0x1E, 0x3A, 0x8A), new SKColor(0xF8, 0xFA, 0xFC),
            ["Thanh Kiếm Rơi", "Lên Mây", "Hội Kỵ Sĩ", "Rồng Bão", "Lời Thề", "Bầu Trời Mới"]),
        new(Guid.Parse("b4000000-0000-0000-0000-000000000003"), "Vệt Sáng Cuối Phố",
            "Hai người lạ cùng thuê một căn gác nhỏ ở Hà Nội, mỗi người giữ một bí mật về con phố cũ.",
            "Romance / Slice of Life", "WEBTOON", ReadingDirection.LeftToRight,
            new SKColor(0xFD, 0xE6, 0x8A), new SKColor(0x7C, 0x2D, 0x12),
            ["Căn Gác Hai Người", "Ly Cà Phê Muối", "Mưa Phùn", "Bức Thư Cũ", "Cuối Phố"]),
        new(Guid.Parse("b4000000-0000-0000-0000-000000000004"), "Hồ Sơ Mèo Đen",
            "Một chú mèo đen biết đọc chữ giúp cô thám tử tập sự phá những vụ án không ai tin là có thật.",
            "Mystery / Comedy", "MANGA", ReadingDirection.RightToLeft,
            new SKColor(0x11, 0x18, 0x27), new SKColor(0xA7, 0xF3, 0xD0),
            ["Vị Khách Bốn Chân", "Chiếc Chìa Khoá Mất", "Đêm Trăng Tròn", "Hồ Sơ Khép Lại"]),
        new(Guid.Parse("b4000000-0000-0000-0000-000000000005"), "Bếp Đêm Sài Gòn",
            "Quán ăn chỉ mở từ nửa đêm, mỗi món ăn kể lại một ký ức của người khách ghé qua.",
            "Food / Drama", "WEBTOON", ReadingDirection.LeftToRight,
            new SKColor(0xC2, 0x41, 0x0C), new SKColor(0xFF, 0xF7, 0xED),
            ["Bát Hủ Tiếu Đầu Tiên", "Cơm Tấm Ba Giờ Sáng", "Chè Của Mẹ", "Khách Quen"]),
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

        return await SeedSeriesAsync(db, pages, storage, workspaceId, SeriesList, ct);
    }

    /// <summary>
    /// Studio demo thứ hai cho trang chủ Reader: 4 bộ truyện hoàn thành, có bìa, tóm tắt và chương đã phát hành.
    /// Không phụ thuộc KomaForge (DB dev có thể đã xoá mềm KomaForge). Idempotent theo Id studio, kể cả khi studio
    /// đã bị xoá mềm: người dùng xoá studio thì không seed lại.
    /// </summary>
    /// <returns>Số bộ truyện vừa seed (0 nếu đã có hoặc thiếu tài khoản Producer seed).</returns>
    public static async Task<int> SeedShowcaseAsync(
        PanelForgeDbContext db, IPageRepository pages, IAssetStorage storage, CancellationToken ct = default)
    {
        if (await db.StudioWorkspaces.IgnoreQueryFilters().AnyAsync(w => w.Id == ShowcaseWorkspaceId, ct)) return 0;
        if (!await db.Users.AnyAsync(u => u.Id == ProducerUser, ct)) return 0;

        var workspace = StudioWorkspace.Create("Studio Bình Minh", ProducerUser);
        SetId(workspace, ShowcaseWorkspaceId);
        db.StudioWorkspaces.Add(workspace);
        db.WorkspaceMembers.Add(WorkspaceMember.Create(ShowcaseWorkspaceId, ProducerUser, WorkspaceRole.Producer));
        await db.SaveChangesAsync(ct);
        await EnsureMembersAsync(db, ShowcaseWorkspaceId, ct);

        return await SeedSeriesAsync(db, pages, storage, ShowcaseWorkspaceId, ShowcaseList, ct);
    }

    private static async Task<int> SeedSeriesAsync(
        PanelForgeDbContext db, IPageRepository pages, IAssetStorage storage, Guid workspaceId, DemoSeries[] seriesList,
        CancellationToken ct)
    {
        var crewIds = Members.Select(m => m.UserId).ToList();
        var crew = (await db.Users.Where(u => crewIds.Contains(u.Id)).Select(u => u.Id).ToListAsync(ct)).ToHashSet();
        foreach (var d in seriesList)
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
            foreach (var (userId, role) in Members.Where(m => crew.Contains(m.UserId)))
                if (WorkTypes.FromRole(role) is { } work)
                    db.SeriesWorkSlots.Add(SeriesWorkSlot.Create(d.Id, userId, work, isDefault: true, Guid.Empty));
        }
        await db.SaveChangesAsync(ct);

        // Ảnh trang phải gắn vào stage cuối pipeline của bộ truyện thì Reader mới thấy (FinalArtwork).
        var ids = seriesList.Select(s => s.Id).ToList();
        await DemoPipelineSeeder.EnsureAsync(db, ct, ids);
        var finalStage = await db.Series.Where(s => ids.Contains(s.Id))
            .Select(s => new
            {
                s.Id,
                StageId = db.PipelineStages.Where(p => p.PipelineDefinitionId == s.PipelineDefinitionId)
                    .OrderByDescending(p => p.StageOrder).Select(p => p.Id).First()
            })
            .ToDictionaryAsync(x => x.Id, x => x.StageId, ct);

        foreach (var d in seriesList)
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
        return seriesList.Length;
    }

    private static async Task EnsureMembersAsync(PanelForgeDbContext db, Guid workspaceId, CancellationToken ct)
    {
        var userIds = Members.Select(m => m.UserId).ToList();
        var existingUsers = await db.Users.Where(u => userIds.Contains(u.Id)).Select(u => u.Id).ToListAsync(ct);
        var existingMembers = await db.WorkspaceMembers.IgnoreQueryFilters()
            .Where(m => m.WorkspaceId == workspaceId).Select(m => m.UserId).ToListAsync(ct);
        foreach (var (userId, role) in Members.Where(m => existingUsers.Contains(m.UserId) && !existingMembers.Contains(m.UserId)))
            // Plan 41 SWS-D1: Studio chỉ có Producer, Publisher, Member; việc trong Series nằm ở khe.
            db.WorkspaceMembers.Add(WorkspaceMember.Create(workspaceId, userId,
                WorkTypes.FromRole(role) is null ? role : WorkspaceRole.Member));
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
