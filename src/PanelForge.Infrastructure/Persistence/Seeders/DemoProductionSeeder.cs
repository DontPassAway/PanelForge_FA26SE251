using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.ScriptVersions;
using PanelForge.Domain.Common;
using PanelForge.Domain.Entities.Assets;
using PanelForge.Domain.Entities.Bible;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;
using SkiaSharp;

namespace PanelForge.Infrastructure.Persistence.Seeders;

/// <summary>
/// Seed một bộ truyện đang sản xuất trong KomaForge Studio để kiểm màn người đóng góp (TASK-77.10):
/// Ch.1 đi đúng Gate 1 (kịch bản có dòng, nộp phiên bản rồi chốt Frozen) và có lưới ô theo trang; Ch.2 còn ở tiền sản xuất,
/// kịch bản nháp cho Writer. Artist có ô Pencil trang 2 và Letterer có ô Letter trang 1 ở trạng thái Cần sửa, mỗi ô một yêu cầu sửa theo khung.
/// Ô Pencil nào đã nộp đều có ảnh phác thảo cả trang (khung theo bố cục seed), để màn duyệt hiện ảnh và khoanh vùng được.
/// Mọi chuyển trạng thái đi qua phương thức Domain, không gán thẳng. Idempotent theo Id bộ truyện.
/// </summary>
public static class DemoProductionSeeder
{
    public static readonly Guid SeriesId = Guid.Parse("b3000000-0000-0000-0000-000000000001");

    private static readonly Guid Producer = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid Writer = Guid.Parse("44444444-4444-4444-4444-444444444444");
    private static readonly Guid Artist = Guid.Parse("55555555-5555-5555-5555-555555555555");
    private static readonly Guid Letterer = Guid.Parse("66666666-6666-6666-6666-666666666666");
    private static readonly Guid Editor = Guid.Parse("77777777-7777-7777-7777-777777777777");

    private const int PageWidth = 800, PageHeight = 1200;

    private static readonly string[] PanelBoxes =
    [
        """{"x":40,"y":40,"width":720,"height":540,"unit":"px","pageWidthPx":800,"pageHeightPx":1200}""",
        """{"x":40,"y":620,"width":720,"height":540,"unit":"px","pageWidthPx":800,"pageHeightPx":1200}""",
    ];

    /// <summary>Mỗi trang hai khung; mỗi khung một dòng kịch bản (Kind, người nói, nội dung).</summary>
    private static readonly (ScriptLineKind Kind, string? Speaker, string Text)[][] Script =
    [
        [
            (ScriptLineKind.Action, null, "Toàn cảnh bãi biển lúc chạng vạng, ngọn hải đăng trên mỏm đá bỗng tắt."),
            (ScriptLineKind.Dialogue, "Ông Tư", "Ba mươi năm rồi, đèn chưa tắt lần nào."),
        ],
        [
            (ScriptLineKind.Action, null, "Cận cảnh cửa hải đăng khép hờ, dấu chân còn ướt trên bậc đá."),
            (ScriptLineKind.Dialogue, "Lan", "Có người vừa lên đó trước chúng ta."),
        ],
    ];

    /// <returns>true nếu vừa seed; false nếu đã có hoặc thiếu dữ liệu nền (studio, tài khoản).</returns>
    public static async Task<bool> SeedAsync(
        PanelForgeDbContext db, IPageRepository pages, IAssetStorage storage, CancellationToken ct = default)
    {
        var workspaceId = PaymentDemoSeeder.KomaWorkspaceId;
        if (!await db.StudioWorkspaces.AnyAsync(w => w.Id == workspaceId, ct)) return false;
        if (await db.Series.IgnoreQueryFilters().AnyAsync(s => s.Id == SeriesId, ct)) return false;
        var crew = new[] { Writer, Artist, Letterer, Editor };
        if (await db.Users.CountAsync(u => crew.Contains(u.Id), ct) != crew.Length) return false;

        var series = Series.Create(workspaceId, "Hải Đăng Cuối Bãi", ReadingDirection.RightToLeft,
            "Đêm ngọn hải đăng làng chài tắt lần đầu sau ba mươi năm, cô cháu gái ông gác đèn đi tìm người đã leo lên đó.",
            "Mystery", "MANGA");
        SetId(series, SeriesId);
        db.Series.Add(series);
        db.SeriesBibles.Add(SeriesBible.Create(SeriesId, workspaceId, "Series Bible", "Series Bible mặc định"));
        // Plan 41: mỗi người một loại việc; Editor chỉ Duyệt, không ai vừa làm vừa duyệt.
        db.SeriesWorkSlots.AddRange(
            SeriesWorkSlot.Create(SeriesId, Writer, WorkType.Script, isDefault: true, Guid.Empty),
            SeriesWorkSlot.Create(SeriesId, Artist, WorkType.Artwork, isDefault: true, Guid.Empty),
            SeriesWorkSlot.Create(SeriesId, Letterer, WorkType.Lettering, isDefault: true, Guid.Empty),
            SeriesWorkSlot.Create(SeriesId, Editor, WorkType.Review, isDefault: true, Guid.Empty));
        await db.SaveChangesAsync(ct);
        await DemoPipelineSeeder.EnsureAsync(db, ct, [SeriesId]);

        var chapter = Chapter.Create(SeriesId, 1, "Ngọn Đèn Tắt");
        chapter.SetOutline("Ông Tư và Lan phát hiện hải đăng tắt, cửa tháp bị mở từ bên trong.");
        db.Chapters.Add(chapter);
        var draftChapter = Chapter.Create(SeriesId, 2, "Người Gác Đèn");
        draftChapter.SetOutline("Lan lên tháp một mình và gặp người lạ đang sửa đèn.");
        db.Chapters.Add(draftChapter);

        var pagePanels = new List<(Page Page, Panel[] Panels)>();
        var lineOrder = 0;
        for (var p = 0; p < Script.Length; p++)
        {
            var page = Page.CreateNew(chapter.Id, p + 1, LayoutFormat.StandardPage, PageWidth, PageHeight, 300);
            await pages.SaveAsync(page, ct);
            db.Pages.Add(page);
            var panels = new Panel[Script[p].Length];
            for (var i = 0; i < panels.Length; i++)
            {
                panels[i] = Panel.Create(page.Id, i + 1, i + 1, PanelBoxes[i]);
                db.Panels.Add(panels[i]);
                var (kind, speaker, text) = Script[p][i];
                var line = ScriptLine.Create(chapter.Id, ++lineOrder, kind: kind, speakerLabel: speaker, text: text);
                line.AssignToPanel(panels[i].Id);
                db.ScriptLines.Add(line);
            }
            pagePanels.Add((page, panels));
        }
        await db.SaveChangesAsync(ct);

        // Gate 1 như luồng thật: Writer nộp phiên bản, Producer chốt đúng bản đó (Frozen) rồi mới có lưới ô.
        var snapshot = await ScriptSnapshotBuilder.BuildWithChoicesAsync(db, chapter.Id, ct);
        var version = ScriptVersion.Create(chapter.Id, 1, "Bản gửi duyệt", Writer, snapshot.Hash,
            ScriptSnapshotBuilder.Serialize(snapshot.Rows, snapshot.CastChoices), snapshot.LineCount);
        version.MarkSubmitted(Writer);
        db.ScriptVersions.Add(version);
        chapter.SubmitScript(Writer, version.Id);
        chapter.StartProduction(Producer, snapshot.Hash, version.Id);
        await db.SaveChangesAsync(ct);

        await SeedGridAsync(db, storage, workspaceId, chapter, pagePanels, ct);
        return true;
    }

    private static async Task SeedGridAsync(
        PanelForgeDbContext db, IAssetStorage storage, Guid workspaceId, Chapter chapter,
        List<(Page Page, Panel[] Panels)> pagePanels, CancellationToken ct)
    {
        var stages = await db.PipelineStages
            .Where(s => s.PipelineDefinition.SeriesId == chapter.SeriesId && s.IsEnabled)
            .ToListAsync(ct);
        var pencil = stages.Single(s => s.Slug == "pencil");
        var ink = stages.Single(s => s.Slug == "ink");
        var letter = stages.Single(s => s.Slug == "letter");

        var cells = new List<StageTask>();
        foreach (var stage in stages.Where(s => !(s.IsTerminal && !s.IsApprovalGate)))
        {
            IEnumerable<Guid?> targets = stage.AssignmentGranularity == WorkflowEntityType.Chapter
                ? [null]
                : pagePanels.Select(pp => (Guid?)pp.Page.Id);
            foreach (var pageId in targets)
            {
                var cell = StageTask.Create(chapter.SeriesId, chapter.Id, stage.Id, pageId);
                cells.Add(cell);
                db.StageTasks.Add(cell);
            }
        }
        StageTask Cell(PipelineStage stage, int pageIndex) =>
            cells.Single(c => c.PipelineStageId == stage.Id && c.PageId == pagePanels[pageIndex].Page.Id);

        var due = DateTime.UtcNow.AddDays(5);
        var pencilLot = Lot(pencil, Artist, WorkspaceRole.Artist, "Phác thảo 2 trang đầu, giữ đường chân trời thấp như bản kịch bản.");
        var inkLot = Lot(ink, Artist, WorkspaceRole.Artist, "Đi nét sau khi Pencil được duyệt.");
        var letterLot = Lot(letter, Letterer, WorkspaceRole.Letterer, "Đặt thoại theo kịch bản đã chốt, bóng thoại không che mặt nhân vật.");
        StageTaskLot Lot(PipelineStage stage, Guid user, WorkspaceRole role, string brief)
        {
            var lot = StageTaskLot.Create(chapter.SeriesId, chapter.Id, stage.Id, user, role, Producer, brief, due);
            db.StageTaskLots.Add(lot);
            return lot;
        }

        // Trang 1: Pencil đã duyệt, Ink sẵn sàng làm, Letter bị trả sửa ở khung 2.
        var pencil1 = Cell(pencil, 0);
        pencil1.AssignTo(pencilLot.Id, prerequisitesApproved: true);
        await PencilSketchAsync(0);
        var pencil1Submission = Submit(pencil1, Artist, isApprovalGate: true);
        pencil1.OpenReview(Editor);
        pencil1.Approve();
        pencil1Submission.Approve(Editor);
        Cell(ink, 0).AssignTo(inkLot.Id, prerequisitesApproved: true);
        var letter1 = Cell(letter, 0);
        letter1.AssignTo(letterLot.Id, prerequisitesApproved: true);
        Rework(letter1, Letterer, pagePanels[0].Panels[1], ChangeRequestLayer.Lettering,
            "Khung 2: bóng thoại che mặt ông Tư, dời bóng sang trái và rút câu còn một dòng.",
            """{"x":0.1,"y":0.55,"w":0.5,"h":0.25}""");

        // Trang 2: Pencil bị trả sửa ở khung 1; Ink và Letter chờ Pencil.
        var pencil2 = Cell(pencil, 1);
        pencil2.AssignTo(pencilLot.Id, prerequisitesApproved: true);
        await PencilSketchAsync(1);
        Rework(pencil2, Artist, pagePanels[1].Panels[0], ChangeRequestLayer.Artwork,
            "Khung 1: cửa tháp lệch phối cảnh so với trang 1, vẽ lại theo đường chân trời thấp.",
            """{"x":0.2,"y":0.1,"w":0.5,"h":0.35}""");
        Cell(ink, 1).AssignTo(inkLot.Id);
        Cell(letter, 1).AssignTo(letterLot.Id);

        foreach (var lot in new[] { pencilLot, inkLot, letterLot })
            lot.RefreshStatus(cells.Where(c => c.LotId == lot.Id).Select(c => c.Status).ToList());
        await db.SaveChangesAsync(ct);

        // Như Artist tải ảnh cả trang lên ô Pencil trước khi nộp (không layerType, không gắn khung).
        async Task PencilSketchAsync(int pageIndex)
        {
            var page = pagePanels[pageIndex].Page;
            var png = RenderPencilSketch(page.PageNumber);
            var asset = Asset.Create(workspaceId, Convert.ToHexStringLower(SHA256.HashData(png)), png.Length, "image/png");
            await storage.SaveAsync(asset.StorageKey, png,
                new AssetObjectInfo("image/png", new Dictionary<string, string> { ["kind"] = "artwork" }), ct);
            db.Assets.Add(asset);
            db.AssetReferences.Add(AssetReference.Create(asset.Id, workspaceId, chapter.Id, page.Id, pencil.Id, 1,
                null, $"ch1-p{page.PageNumber}-pencil.png", Artist));
        }

        StageTaskSubmission Submit(StageTask cell, Guid holder, bool isApprovalGate)
        {
            cell.Start(prerequisitesApproved: true);
            var submission = StageTaskSubmission.Create(cell.Id, chapter.Id, holder, 1, null, autoApproved: !isApprovalGate);
            db.StageTaskSubmissions.Add(submission);
            cell.Submit(submission.Id, isApprovalGate);
            return submission;
        }

        void Rework(StageTask cell, Guid holder, Panel panel, ChangeRequestLayer layer, string comment, string region)
        {
            var submission = Submit(cell, holder, isApprovalGate: true);
            cell.OpenReview(Editor);
            cell.RequestChanges(prerequisitesApproved: true, [panel.Id]);
            submission.Reject(Editor, comment);
            db.ChangeRequests.Add(ChangeRequest.CreateForStageTask(cell.Id, chapter.Id, holder, Editor, comment,
                region, panel.Id, layer: layer, dueDate: DateTime.UtcNow.AddDays(2)));
        }
    }

    /// <summary>Phác thảo giả: nền giấy, khung đúng <see cref="PanelBoxes"/>, đường chân trời và vài nét dựng hình mỗi khung.</summary>
    private static byte[] RenderPencilSketch(int pageNumber)
    {
        using var surface = SKSurface.Create(new SKImageInfo(PageWidth, PageHeight));
        var canvas = surface.Canvas;
        canvas.Clear(new SKColor(0xFA, 0xF9, 0xF5));
        using var frame = new SKPaint { Color = new SKColor(0x44, 0x40, 0x3C), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 5 };
        using var sketch = new SKPaint { Color = new SKColor(0x78, 0x71, 0x6C), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 2 };
        for (var i = 0; i < 2; i++)
        {
            var top = i == 0 ? 40f : 620f;
            canvas.DrawRect(40, top, 720, 540, frame);
            var horizon = top + 540 * (pageNumber == 1 ? 0.62f : 0.7f);
            canvas.DrawLine(60, horizon, 740, horizon, sketch);
            // Tháp hải đăng ở khung trên, hai bóng người ở khung dưới
            if (i == 0)
            {
                canvas.DrawRect(560, top + 120, 70, horizon - top - 120, sketch);
                canvas.DrawLine(540, top + 120, 650, top + 120, sketch);
            }
            else
            {
                foreach (var x in new[] { 260f, 420f })
                {
                    canvas.DrawCircle(x, top + 200, 34, sketch);
                    canvas.DrawLine(x, top + 234, x, top + 400, sketch);
                }
            }
        }

        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static void SetId(BaseEntity entity, Guid id) =>
        typeof(BaseEntity).GetProperty(nameof(BaseEntity.Id))!.SetValue(entity, id);
}
