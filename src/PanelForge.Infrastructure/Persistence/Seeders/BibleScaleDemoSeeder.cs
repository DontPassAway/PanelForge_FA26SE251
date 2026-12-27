using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common.Interfaces.Authentication;
using PanelForge.Application.Features.Assignments.Commands.StartChapterProduction;
using PanelForge.Application.Features.Bible.Commands.AssignBibleDesign;
using PanelForge.Application.Features.Bible.Commands.ConfirmBibleEntryRevision;
using PanelForge.Application.Features.Bible.Commands.CreateBibleEntry;
using PanelForge.Application.Features.Bible.Commands.SubmitBibleConcept;
using PanelForge.Application.Features.Bible.Commands.UploadBibleReferenceImage;
using PanelForge.Application.Features.Bible.Models;
using PanelForge.Application.Features.ScriptLines.Commands.SaveChapterScript;
using PanelForge.Application.Features.ScriptLines.Models;
using PanelForge.Application.Features.SeriesWork.Commands.SetWorkSlot;
using PanelForge.Domain.Common;
using PanelForge.Domain.Entities.Bible;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Identity;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using SkiaSharp;

namespace PanelForge.Infrastructure.Persistence.Seeders;

/// <summary>
/// Demo "Bible lớn không chặn sản xuất" (plan 42, D1b; nội dung ở 42A_BIBLE_SCALE_DEMO_CONTENT.md).
/// Series "Cổng Muối" ở Studio riêng, 4 tài khoản bsc-*, 14 mục Bible, 3 chương:
/// Ch.01 đã qua Gate 1 với 4 mục khoá Canon; Ch.02 và Ch.03 gửi duyệt, chờ Bible; Kuro đã giao Artist, chờ Model Sheet.
/// Chỉ phần nền (tài khoản, Studio, Series, chương rỗng) tạo bằng Domain; mọi bước nghiệp vụ gửi đúng command của API
/// nên binding, kế thừa bản khoá, manifest và lưới việc đi qua luật thật. Mỗi bước tự bỏ qua khi đã xong, chạy lại an toàn.
/// </summary>
public static class BibleScaleDemoSeeder
{
    public static readonly Guid WorkspaceId = Guid.Parse("c4200000-0000-0000-0000-000000000100");
    public static readonly Guid SeriesId = Guid.Parse("c4200000-0000-0000-0000-000000001000");
    private static readonly Guid[] ChapterIds =
    [
        Guid.Parse("c4200000-0000-0000-0000-000000002001"),
        Guid.Parse("c4200000-0000-0000-0000-000000002002"),
        Guid.Parse("c4200000-0000-0000-0000-000000002003"),
    ];

    private static readonly Guid Producer = Guid.Parse("c4200000-0000-0000-0000-000000000001");
    private static readonly Guid Writer = Guid.Parse("c4200000-0000-0000-0000-000000000002");
    private static readonly Guid Artist = Guid.Parse("c4200000-0000-0000-0000-000000000003");
    private static readonly Guid Editor = Guid.Parse("c4200000-0000-0000-0000-000000000004");

    private static readonly (Guid Id, string Email, string Name)[] Accounts =
    [
        (Producer, "bsc-producer@panelforge.com", "Phan Producer"),
        (Writer, "bsc-writer@panelforge.com", "Lê Writer"),
        (Artist, "bsc-artist@panelforge.com", "Đỗ Artist"),
        (Editor, "bsc-editor@panelforge.com", "Vũ Editor"),
    ];

    private sealed record EntryDef(BibleEntryCategory Category, string Name, string Description, string? Age = null, string? Notes = null);

    private static readonly EntryDef[] Entries =
    [
        new(BibleEntryCategory.Character, "Hạ Vân", "Cô đưa thư của thành. Tóc buộc thấp, áo khoác vải bạt màu cát, túi thư da đeo chéo. Đi nhanh, nói thẳng.", "17", "Nhân vật chính"),
        new(BibleEntryCategory.Character, "Ông Tư Bến", "Ông lão giữ bến. Lưng còng, râu bạc, đội nón lá rách vành, luôn cầm sổ ghi thuyền ra vào.", "68", "Biết nhiều chuyện cũ của thành"),
        new(BibleEntryCategory.Character, "Lục Trầm", "Đội trưởng tuần thành. Cao, áo giáp da sẫm, sẹo ngang cằm. Giữ luật nghiêm nhưng không tàn nhẫn.", "34"),
        new(BibleEntryCategory.Location, "Bến Muối", "Cảng phía nam. Cầu tàu gỗ, đống muối trắng chất cao, đèn lồng treo trên cột buồm. Chạng vạng có sương mặn."),
        new(BibleEntryCategory.Character, "Lính gác A", "Lính canh cổng thành, áo giáp da, giáo dài, mũ che nửa mặt. Không có tên riêng."),
        new(BibleEntryCategory.Character, "Kuro", "Cậu bé tóc đen rối, áo choàng kết lông quạ, chân trần. Hay ngồi trên mái nhà. Nói ít, nhìn lâu.", "15"),
        new(BibleEntryCategory.Character, "Bà Lam Khói", "Bà buôn tin ở chợ ngầm. Khăn quấn đầu màu chàm, tẩu thuốc dài, móng tay nhuộm đen.", "60"),
        new(BibleEntryCategory.Location, "Chợ Ngầm", "Chợ đêm dưới chân cây cầu đá cũ. Sạp hàng sát nhau, đèn dầu treo thấp, nước nhỏ giọt từ vòm cầu."),
        new(BibleEntryCategory.Character, "Mạc Tề", "Quan thu muối. Áo gấm xám, ngón tay đeo nhẫn ấn, giọng nhỏ và chậm.", "50"),
        new(BibleEntryCategory.Location, "Tháp Đèn Cũ", "Ngọn tháp đèn bỏ hoang ở mũi đá phía đông. Cửa sắt gỉ, cầu thang xoắn sập một nửa."),
        new(BibleEntryCategory.Prop, "Chiếc Chìa Đồng", "Chìa khoá đồng dài một gang tay, đầu chìa đúc hình con sóng."),
        new(BibleEntryCategory.Terminology, "Ấn muối", "Dấu đóng trên bao muối đã nộp thuế. Bao không có ấn bị coi là muối lậu."),
        new(BibleEntryCategory.StyleRule, "Luật giới nghiêm", "Sau tiếng chuông thứ ba, không ai được ra bến hay qua cổng thành nếu không có lệnh của đội tuần."),
        new(BibleEntryCategory.PlotFact, "Đêm sóng mặn", "Mười năm trước, một đợt sóng mặn tràn qua bến phía nam. Sổ hộ tịch của cả khu bị cuốn mất.", Notes: "Gốc của chuyện \"người không tên\""),
    ];

    /// <summary>Bốn mục Ch.01 phải khoá Canon trước Gate 1.</summary>
    private static readonly string[] Ch1Locked = ["Hạ Vân", "Ông Tư Bến", "Lục Trầm", "Bến Muối"];

    /// <summary>Một dòng kịch bản; <c>Link</c> là tên mục gắn qua highlight (bối cảnh không làm người nói).</summary>
    private sealed record LineDef(ScriptLineKind Kind, string? Speaker, string Text, string? Link = null);

    private sealed record ChapterDef(decimal Number, string Title, string Outline, LineDef[][][] Pages);

    private static LineDef A(string text, string? link = null) => new(ScriptLineKind.Action, null, text, link);
    private static LineDef D(string speaker, string text) => new(ScriptLineKind.Dialogue, speaker, text);
    private static LineDef T(string speaker, string text) => new(ScriptLineKind.Thought, speaker, text);

    private static readonly ChapterDef[] Chapters =
    [
        new(1, "Thư gửi lúc nước ròng", "Hạ Vân giao thư muộn ở Bến Muối và giữ lại một lá thư nhoè tên người nhận.",
        [
            [[A("Bến Muối lúc chạng vạng. Thuyền muối cập bến, người khuân vác xếp hàng dọc cầu tàu.", "Bến Muối")],
             [D("Ông Tư Bến", "Con bé đưa thư lại tới trễ.")],
             [D("Hạ Vân", "Nước ròng sớm, cháu phải chạy vòng qua bãi đá.")]],
            [[A("Đội tuần đi dọc cầu tàu, đèn lồng lắc theo bước chân."), D("Lục Trầm", "Sau tiếng chuông thứ ba, không ai được ra bến.")],
             [D("Hạ Vân", "Còn một lá thư chưa có người nhận.")],
             [T("Hạ Vân", "Tên người nhận bị nước muối làm nhoè mất rồi.")]],
        ]),
        new(2, "Người nhận không tên", "Hạ Vân qua cổng thành lúc giới nghiêm và gặp Kuro, người nhận lá thư.",
        [
            [[A("Cổng thành về đêm. Hai lính gác bắt chéo giáo chặn lối."), D("Lính gác A", "Giới nghiêm rồi. Quay về.")],
             [D("Hạ Vân", "Tôi có thư cho một người ở trong thành.")],
             [D("Lục Trầm", "Để con bé qua. Có chuyện gì tôi chịu.")]],
            [[A("Trên mái nhà gần cổng, một cậu bé khoác áo lông quạ ngồi nhìn xuống.")],
             [D("Kuro", "Lá thư đó là của tôi.")],
             [D("Hạ Vân", "Trên phong bì không có tên cậu."), D("Kuro", "Vì ở thành này, tôi chưa từng có tên.")]],
        ]),
        new(3, "Chợ dưới chân cầu", "Ông Tư Bến dẫn Hạ Vân tới Chợ Ngầm tìm Bà Lam Khói.",
        [
            [[A("Chợ Ngầm dưới chân cây cầu đá cũ. Đèn dầu treo thấp, nước nhỏ giọt từ vòm cầu.", "Chợ Ngầm")],
             [D("Ông Tư Bến", "Hỏi Bà Lam Khói. Bà ấy nhớ mọi cái tên đã mất.")],
             [D("Bà Lam Khói", "Tên thì có giá. Cô trả bằng gì?")]],
        ]),
    ];

    /// <returns>true nếu lần chạy này có thêm dữ liệu.</returns>
    public static async Task<bool> SeedAsync(
        PanelForgeDbContext db, ISender sender, IPasswordHasher passwordHasher, CancellationToken ct = default)
    {
        var changed = await EnsureFoundationAsync(db, passwordHasher, ct);

        foreach (var (work, user) in new[] { (WorkType.Script, Writer), (WorkType.Artwork, Artist), (WorkType.Review, Editor) })
            if (!await db.SeriesWorkSlots.AnyAsync(s => s.SeriesId == SeriesId && s.UserId == user && s.WorkType == work && s.EndedAt == null, ct))
            {
                Ok(await sender.Send(new SetWorkSlotCommand(Producer, SeriesId, work, [user]), ct), "SetWorkSlot");
                changed = true;
            }

        var bibleId = await db.SeriesBibles.Where(b => b.SeriesId == SeriesId).Select(b => b.Id).SingleAsync(ct);
        var existing = await db.BibleEntries.Where(e => e.SeriesBibleId == bibleId).Select(e => e.Name).ToListAsync(ct);
        foreach (var e in Entries.Where(e => !existing.Contains(e.Name)))
        {
            Ok(await sender.Send(new CreateBibleEntryCommand(SeriesId, Writer, e.Category, e.Name, e.Description,
                Age: e.Age, ArtistNotes: e.Notes), ct), $"CreateBibleEntry {e.Name}");
            changed = true;
        }
        var entryIds = await db.BibleEntries.Where(e => e.SeriesBibleId == bibleId).ToDictionaryAsync(e => e.Name, e => e.Id, ct);

        changed |= await SubmitScriptAsync(db, sender, 0, entryIds, ct);

        foreach (var name in Ch1Locked)
            changed |= await LockCanonAsync(db, sender, entryIds[name], name, ct);

        var ch1 = await db.Chapters.AsNoTracking().SingleAsync(c => c.Id == ChapterIds[0], ct);
        if (ch1.ScriptStatus != ScriptStatus.Frozen)
        {
            Ok(await sender.Send(new StartChapterProductionCommand(ChapterIds[0], Producer, ch1.LastSubmittedVersionId), ct), "StartChapterProduction Ch.01");
            changed = true;
        }

        // Gửi sau khi Ch.01 khoá để Ch.02, Ch.03 kế thừa bản đã khoá.
        changed |= await SubmitScriptAsync(db, sender, 1, entryIds, ct);
        changed |= await SubmitScriptAsync(db, sender, 2, entryIds, ct);

        var kuro = entryIds["Kuro"];
        if (!await db.BibleEntries.AnyAsync(e => e.Id == kuro && e.AssignedArtistUserId != null, ct))
        {
            Ok(await sender.Send(new AssignBibleDesignCommand(SeriesId, Editor,
                [new BibleDesignAssignmentItem(kuro, null, Artist, DateOnly.FromDateTime(DateTime.UtcNow.AddDays(3)))]), ct),
                "AssignBibleDesign Kuro");
            changed = true;
        }

        return changed;
    }

    private static async Task<bool> EnsureFoundationAsync(PanelForgeDbContext db, IPasswordHasher passwordHasher, CancellationToken ct)
    {
        var changed = false;
        var emails = Accounts.Select(a => a.Email).ToList();
        var existingEmails = await db.Users.Where(u => emails.Contains(u.Email)).Select(u => u.Email).ToListAsync(ct);
        var missing = Accounts.Where(a => !existingEmails.Contains(a.Email)).ToList();
        if (missing.Count > 0)
        {
            var hash = passwordHasher.HashPassword(DevUserSeeder.DefaultPassword);
            foreach (var a in missing)
            {
                var user = User.Create(a.Email, a.Name, hash, null, null, null, SystemRole.User);
                SetId(user, a.Id);
                user.ConfirmEmail();
                db.Users.Add(user);
            }
            changed = true;
        }

        if (!await db.StudioWorkspaces.IgnoreQueryFilters().AnyAsync(w => w.Id == WorkspaceId, ct))
        {
            var workspace = StudioWorkspace.Create("Studio Cổng Muối", Producer);
            SetId(workspace, WorkspaceId);
            db.StudioWorkspaces.Add(workspace);
            changed = true;
        }

        var members = await db.WorkspaceMembers.IgnoreQueryFilters()
            .Where(m => m.WorkspaceId == WorkspaceId).Select(m => m.UserId).ToListAsync(ct);
        foreach (var (id, _, _) in Accounts.Where(a => !members.Contains(a.Id)))
        {
            // Plan 41 SWS-D1: Studio chỉ có Producer, Publisher, Member; việc trong Series nằm ở khe.
            db.WorkspaceMembers.Add(WorkspaceMember.Create(WorkspaceId, id, id == Producer ? WorkspaceRole.Producer : WorkspaceRole.Member));
            changed = true;
        }
        await db.SaveChangesAsync(ct);

        if (!await db.Series.IgnoreQueryFilters().AnyAsync(s => s.Id == SeriesId, ct))
        {
            var series = Series.Create(WorkspaceId, "Cổng Muối", ReadingDirection.LeftToRight,
                "Hạ Vân đưa thư ở một thành cảng làm muối. Cô giữ một lá thư nhoè tên người nhận, và lần theo nó vào những nơi thành phố không muốn ai biết.",
                "Adventure", "MANGA");
            SetId(series, SeriesId);
            db.Series.Add(series);
            db.SeriesBibles.Add(SeriesBible.Create(SeriesId, WorkspaceId, "Series Bible", "Series Bible mặc định"));
            await db.SaveChangesAsync(ct);
            changed = true;
        }
        await DemoPipelineSeeder.EnsureAsync(db, ct, [SeriesId]);

        var chapters = await db.Chapters.IgnoreQueryFilters().Where(c => ChapterIds.Contains(c.Id)).Select(c => c.Id).ToListAsync(ct);
        for (var i = 0; i < Chapters.Length; i++)
        {
            if (chapters.Contains(ChapterIds[i])) continue;
            var chapter = Chapter.Create(SeriesId, Chapters[i].Number, Chapters[i].Title);
            chapter.SetOutline(Chapters[i].Outline);
            SetId(chapter, ChapterIds[i]);
            db.Chapters.Add(chapter);
            changed = true;
        }
        await db.SaveChangesAsync(ct);
        return changed;
    }

    private static async Task<bool> SubmitScriptAsync(
        PanelForgeDbContext db, ISender sender, int index, IReadOnlyDictionary<string, Guid> entryIds, CancellationToken ct)
    {
        var chapter = await db.Chapters.AsNoTracking().SingleAsync(c => c.Id == ChapterIds[index], ct);
        if (chapter.ScriptStatus != ScriptStatus.Draft) return false;

        var def = Chapters[index];
        var pages = def.Pages.Select((panels, p) => new ScriptTreePage(null, p + 1,
            panels.Select((lines, i) => new ScriptTreePanel(null, i + 1, null, null,
                lines.Select(l => new ScriptTreeLine(null, l.Kind, l.Speaker, l.Text,
                    l.Link is null ? null : [new ScriptLineRefInput(l.Link, entryIds[l.Link])])).ToList())).ToList())).ToList();
        Ok(await sender.Send(new SubmitChapterScriptCommand(chapter.Id, Writer, new ChapterScriptBody(null, pages), "Bản gửi duyệt"), ct),
            $"SubmitChapterScript Ch.{def.Number:00}");
        return true;
    }

    /// <summary>Artist nộp ảnh giữ chỗ, Editor khoá Canon (BR-06: hai người khác nhau).</summary>
    private static async Task<bool> LockCanonAsync(PanelForgeDbContext db, ISender sender, Guid entryId, string name, CancellationToken ct)
    {
        var revision = await DisplayRevisionAsync(db, entryId, ct);
        if (revision.ReviewStatus == BibleRevisionStatus.CanonLocked) return false;

        if (revision.ReviewStatus != BibleRevisionStatus.ConceptSubmitted)
        {
            var image = Ok(await sender.Send(new UploadBibleReferenceImageCommand(SeriesId, RenderPlaceholder(name)), ct), $"Upload {name}");
            Ok(await sender.Send(new SubmitBibleConceptCommand(SeriesId, entryId, Artist,
                new SubmitConceptArtRequest(ReferenceImageUrl: image.Url, RevisionId: revision.Id)), ct), $"SubmitBibleConcept {name}");
            revision = await DisplayRevisionAsync(db, entryId, ct);
        }
        Ok(await sender.Send(new ConfirmBibleEntryRevisionCommand(SeriesId, entryId, revision.Id, Editor,
            revision.CurrentConceptEventId!.Value), ct), $"ConfirmCanon {name}");
        return true;
    }

    private static async Task<BibleEntryRevision> DisplayRevisionAsync(PanelForgeDbContext db, Guid entryId, CancellationToken ct) =>
        (await db.BibleEntries.AsNoTracking().Include(e => e.Revisions).SingleAsync(e => e.Id == entryId, ct)).GetDisplayRevision()
        ?? throw new InvalidOperationException($"Mục Bible {entryId} chưa có phiên bản.");

    private static T Ok<T>(PanelForge.Application.Common.Result<T> result, string step) =>
        result.IsSuccess ? result.Value! : throw new InvalidOperationException($"BibleScaleDemoSeeder {step}: {result.ErrorMessage}");

    private static readonly string FontPath =
        Path.Combine(AppContext.BaseDirectory, "Exports", "Fonts", "BeVietnamPro-Bold.ttf");

    /// <summary>Ảnh giữ chỗ cho mục Ch.01: khung giấy, tên mục và dòng "Ảnh giữ chỗ".</summary>
    private static byte[] RenderPlaceholder(string name)
    {
        const int width = 1024, height = 724;
        using var surface = SKSurface.Create(new SKImageInfo(width, height));
        var canvas = surface.Canvas;
        canvas.Clear(new SKColor(0xFA, 0xF9, 0xF5));
        using var paint = new SKPaint { Color = new SKColor(0x44, 0x40, 0x3C), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 6 };
        canvas.DrawRect(30, 30, width - 60, height - 60, paint);
        paint.Style = SKPaintStyle.Fill;
        using var typeface = File.Exists(FontPath) ? SKTypeface.FromFile(FontPath) : SKTypeface.Default;
        using var title = new SKFont(typeface, 64);
        canvas.DrawText(name, width / 2f, height / 2f, SKTextAlign.Center, title, paint);
        using var note = new SKFont(typeface, 28);
        canvas.DrawText("Ảnh giữ chỗ · Cổng Muối", width / 2f, height / 2f + 70, SKTextAlign.Center, note, paint);
        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static void SetId(BaseEntity entity, Guid id) =>
        typeof(BaseEntity).GetProperty(nameof(BaseEntity.Id))!.SetValue(entity, id);
}
