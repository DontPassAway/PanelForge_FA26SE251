using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Bible.Commands.CreateBibleEntry;
using PanelForge.Application.Features.Chapters.Commands.ApproveChapter;
using PanelForge.Application.Features.Chapters.Commands.CreateChapter;
using PanelForge.Application.Features.Chapters.Commands.HandOffChapter;
using PanelForge.Application.Features.ScriptVersions;
using PanelForge.Application.Features.Series.Commands.CreateSeries;
using PanelForge.Application.Features.SeriesMembers.Commands.AddSeriesMember;
using PanelForge.Application.Features.Workspaces.Commands.AcceptInvitation;
using PanelForge.Application.Features.Workspaces.Commands.AddMember;
using PanelForge.Application.Features.Workspaces.Commands.CreateWorkspace;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;

namespace PanelForge.DemoSeed;

/// <summary>
/// Studio demo riêng đang sản xuất một bộ truyện, để màn Producer, Editor, người đóng góp và Publisher có việc thật
/// mà không đưa việc giả vào Studio của nhóm (Kiên chốt 2026-12-12). Studio, thành viên, bộ truyện và chương tạo
/// bằng đúng lệnh của web; kịch bản, Gate 1 và lưới ô theo mẫu DemoProductionSeeder (phương thức Domain).
/// Chương 1 đã duyệt và bàn giao chờ Publisher, chương 2 giữa chừng (có ô chờ duyệt, ô bị trả sửa), chương 3 mới giao
/// và đã trễ hạn, chương 4 chờ Producer chốt kịch bản, chương 5 kịch bản nháp.
/// Chương nào đã có trang thì bỏ qua; chương không có ảnh nên không phát hành ra danh mục công khai.
/// </summary>
public static class DemoStudio
{
    private const string StudioName = "Gió Ngược Studio";
    private const string SeriesTitle = "Gió Ngược Đèo Hải Vân";

    /// <summary>Vai trong Studio chỉ là Member/Publisher; vai sản xuất gán khi thêm vào bộ truyện. Publisher không vào bộ (Q44).</summary>
    private static readonly (string Email, WorkspaceRole StudioRole, WorkspaceRole? SeriesRole)[] Members =
    [
        ("writer@panelforge.com", WorkspaceRole.Member, WorkspaceRole.Writer),
        ("artist@panelforge.com", WorkspaceRole.Member, WorkspaceRole.Artist),
        ("letterer@panelforge.com", WorkspaceRole.Member, WorkspaceRole.Letterer),
        ("editor@panelforge.com", WorkspaceRole.Member, WorkspaceRole.Editor),
        ("publisher@panelforge.com", WorkspaceRole.Publisher, null),
    ];

    private static readonly (string Title, string Outline)[] Chapters =
    [
        ("Chuyến Xe Cuối Ngày", "Minh lỡ chuyến xe khách cuối cùng qua đèo và nhận lời đi nhờ xe tải của chú Sáu."),
        ("Sương Trên Đỉnh Đèo", "Sương mù dày đặc, xe tải chết máy ngay Hải Vân Quan; hai người gặp nhóm phượt bị lạc."),
        ("Trạm Gác Bỏ Hoang", "Cả nhóm trú trong trạm gác cũ và tìm thấy cuốn nhật ký của người lính gác năm xưa."),
        ("Lá Thư Không Gửi", "Nhật ký dẫn tới một lá thư chưa từng gửi; Minh quyết tìm người nhận ở Lăng Cô."),
        ("Bình Minh Lăng Cô", "Xuống đèo lúc rạng sáng, Minh gõ cửa căn nhà ghi trên phong bì."),
    ];

    private static readonly (string Name, string Description)[] Characters =
    [
        ("Minh", "Sinh viên năm cuối ở Đà Nẵng, hay lỡ xe, tò mò và cứng đầu. Áo khoác gió xanh, ba lô cũ."),
        ("Chú Sáu", "Tài xế xe tải chạy tuyến Huế – Đà Nẵng hơn hai mươi năm, ít nói, thuộc từng khúc cua trên đèo."),
    ];

    /// <summary>Mỗi chương ba trang, mỗi trang hai khung, mỗi khung một dòng kịch bản.</summary>
    private static readonly (ScriptLineKind Kind, string? Speaker, string Text)[] Lines =
    [
        (ScriptLineKind.Action, null, "Toàn cảnh con đèo uốn lượn trong nắng chiều, mây bắt đầu tràn qua đỉnh núi."),
        (ScriptLineKind.Dialogue, "Minh", "Chuyến cuối đi rồi sao chú? Con phải qua Lăng Cô tối nay."),
        (ScriptLineKind.Action, null, "Cận cảnh bàn tay chú Sáu gõ nhịp lên vô lăng chiếc xe tải cũ."),
        (ScriptLineKind.Dialogue, "Chú Sáu", "Lên đi. Đường đèo giờ này vắng lắm, có người nói chuyện cho đỡ buồn ngủ."),
        (ScriptLineKind.Action, null, "Xe khuất sau khúc cua, đèn pha xuyên qua lớp sương đang dày lên."),
        (ScriptLineKind.Narration, null, "Không ai trong hai người biết đêm đó sẽ dài đến vậy."),
    ];

    private const int PageWidth = 800, PageHeight = 1200;

    private static readonly string[] PanelBoxes =
    [
        """{"x":40,"y":40,"width":720,"height":540,"pageWidthPx":800,"pageHeightPx":1200}""",
        """{"x":40,"y":620,"width":720,"height":540,"pageWidthPx":800,"pageHeightPx":1200}""",
    ];

    public static async Task RunAsync(SeedContext ctx)
    {
        var db = ctx.Db;
        var emails = Members.Select(c => c.Email).Append("producer@panelforge.com").ToList();
        var users = await db.Users.AsNoTracking().Where(u => emails.Contains(u.Email)).ToDictionaryAsync(u => u.Email, u => u.Id);
        var missing = emails.Where(e => !users.ContainsKey(e)).ToList();
        if (missing.Count > 0)
        {
            ctx.Log($"[Studio demo] bỏ qua: chưa có tài khoản {string.Join(", ", missing)} (chạy kèm --login-accounts)");
            return;
        }
        var producer = users["producer@panelforge.com"];

        var workspaceId = await db.StudioWorkspaces.AsNoTracking()
            .Where(w => w.Name == StudioName && w.OwnerId == producer).Select(w => (Guid?)w.Id).FirstOrDefaultAsync();
        var seriesId = workspaceId is null ? null : await db.Series.AsNoTracking()
            .Where(s => s.WorkspaceId == workspaceId && s.Title == SeriesTitle).Select(s => (Guid?)s.Id).FirstOrDefaultAsync();
        var builtChapters = seriesId is null ? 0 : await db.Chapters.AsNoTracking()
            .CountAsync(c => c.SeriesId == seriesId && db.ScriptLines.Any(l => l.ChapterId == c.Id));
        ctx.Log($"[Studio demo] {StudioName}: {(workspaceId is null ? "tạo mới" : "đã có")}; bộ \"{SeriesTitle}\": " +
                $"{(seriesId is null ? "tạo mới" : "đã có")}; chương đã dựng {builtChapters}/{Chapters.Length}");
        if (!ctx.Options.Apply) return;

        workspaceId ??= (await ctx.SendAs(producer, new CreateWorkspaceCommand(producer, StudioName))).Id;
        var ws = workspaceId.Value;

        var members = await db.WorkspaceMembers.AsNoTracking().Where(m => m.WorkspaceId == ws).Select(m => m.UserId).ToListAsync();
        foreach (var (email, role, _) in Members.Where(c => !members.Contains(users[c.Email])))
        {
            await ctx.SendAs(producer, new AddWorkspaceMemberCommand(producer, ws, email, role));
            await ctx.SendAs(users[email], new AcceptWorkspaceInvitationCommand(users[email], ws));
        }

        seriesId ??= (await ctx.SendAs(producer, new CreateSeriesCommand(ws, producer, SeriesTitle, "MANGA", ReadingDirection.RightToLeft,
            "Một đêm sương mù trên đèo Hải Vân, chàng sinh viên lỡ chuyến xe cuối cùng tìm thấy lá thư bị bỏ quên từ thời chiến.",
            "Drama"))).Id;
        var series = seriesId.Value;

        var seriesMembers = await db.SeriesMembers.AsNoTracking().Where(m => m.SeriesId == series).Select(m => m.UserId).ToListAsync();
        foreach (var (email, _, role) in Members.Where(c => c.SeriesRole is not null && !seriesMembers.Contains(users[c.Email])))
            await ctx.SendAs(producer, new AddSeriesMemberCommand(producer, series, users[email], role!.Value));

        // Người nói trong kịch bản phải có trong Series Bible (luật SPEAKER_UNKNOWN chặn duyệt chương); Writer tạo mục.
        var writer = users["writer@panelforge.com"];
        var known = await db.BibleEntries.AsNoTracking()
            .Where(e => db.SeriesBibles.Any(b => b.Id == e.SeriesBibleId && b.SeriesId == series)).Select(e => e.Name).ToListAsync();
        foreach (var (name, description) in Characters.Where(c => !known.Contains(c.Name)))
            await ctx.SendAs(writer, new CreateBibleEntryCommand(series, writer, BibleEntryCategory.Character, name, description));

        var crew = new Crew(producer, users["writer@panelforge.com"], users["artist@panelforge.com"],
            users["letterer@panelforge.com"], users["editor@panelforge.com"]);
        for (var k = 0; k < Chapters.Length; k++)
        {
            var number = k + 1;
            var chapterId = await db.Chapters.AsNoTracking().Where(c => c.SeriesId == series && c.ChapterNumber == number)
                .Select(c => (Guid?)c.Id).FirstOrDefaultAsync();
            chapterId ??= (await ctx.SendAs(producer, new CreateChapterCommand(series, producer, number, Chapters[k].Title,
                DateOnly.FromDateTime(ctx.Now.AddDays(4 + 7 * k)), Chapters[k].Outline))).Id;
            if (await db.ScriptLines.AnyAsync(l => l.ChapterId == chapterId)) continue;
            await BuildChapterAsync(ctx, crew, chapterId.Value, number);
        }
    }

    private sealed record Crew(Guid Producer, Guid Writer, Guid Artist, Guid Letterer, Guid Editor);

    private static async Task BuildChapterAsync(SeedContext ctx, Crew crew, Guid chapterId, int number)
    {
        var db = ctx.Db;
        var pages = ctx.Services.GetRequiredService<IPageRepository>();
        var chapter = await db.Chapters.FirstAsync(c => c.Id == chapterId);

        var pagePanels = new List<(Page Page, Panel[] Panels)>();
        var order = 0;
        for (var p = 0; p < Lines.Length / 2; p++)
        {
            var page = Page.CreateNew(chapter.Id, p + 1, LayoutFormat.StandardPage, PageWidth, PageHeight, 300);
            await pages.SaveAsync(page, default);
            db.Pages.Add(page);
            var panels = new Panel[2];
            for (var i = 0; i < panels.Length; i++)
            {
                panels[i] = Panel.Create(page.Id, i + 1, i + 1, PanelBoxes[i]);
                db.Panels.Add(panels[i]);
                var (kind, speaker, text) = Lines[p * 2 + i];
                var line = ScriptLine.Create(chapter.Id, ++order, kind: kind, speakerLabel: speaker, text: text);
                line.AssignToPanel(panels[i].Id);
                db.ScriptLines.Add(line);
            }
            pagePanels.Add((page, panels));
        }
        ctx.Actor.Set(crew.Writer, null);
        await db.SaveChangesAsync();
        if (number == 5) return;

        // Gate 1: Writer nộp phiên bản; chương 4 dừng ở chờ Producer chốt.
        var snapshot = await ScriptSnapshotBuilder.BuildWithChoicesAsync(db, chapter.Id, default);
        var version = ScriptVersion.Create(chapter.Id, 1, "Bản gửi duyệt", crew.Writer, snapshot.Hash,
            ScriptSnapshotBuilder.Serialize(snapshot.Rows, snapshot.CastChoices), snapshot.LineCount);
        version.MarkSubmitted(crew.Writer);
        db.ScriptVersions.Add(version);
        chapter.SubmitScript(crew.Writer, version.Id);
        await db.SaveChangesAsync();
        if (number == 4) return;

        ctx.Actor.Set(crew.Producer, null);
        chapter.StartProduction(crew.Producer, snapshot.Hash, version.Id);
        await db.SaveChangesAsync();

        var grid = await Grid.CreateAsync(ctx, crew, chapter, pagePanels);
        switch (number)
        {
            case 1:
                grid.ApproveAll();
                await db.SaveChangesAsync();
                ctx.Actor.Set(null, null);
                await ctx.SendAs(crew.Producer, new ApproveChapterCommand(chapter.Id, crew.Producer));
                await ctx.SendAs(crew.Producer, new HandOffChapterCommand(chapter.Id, crew.Producer));
                return;
            case 2:
                grid.Midway();
                break;
            default:
                grid.AssignOnly(overdue: true);
                break;
        }
        await db.SaveChangesAsync();
        ctx.Actor.Set(null, null);
    }

    /// <summary>Lưới ô của một chương: mỗi bước một lô giao cho người đúng vai, chuyển trạng thái bằng phương thức Domain.</summary>
    private sealed class Grid
    {
        private readonly SeedContext _ctx;
        private readonly Crew _crew;
        private readonly Chapter _chapter;
        private readonly List<(Page Page, Panel[] Panels)> _pages;
        private readonly List<PipelineStage> _stages;
        private readonly List<StageTask> _cells = [];
        private readonly Dictionary<Guid, StageTaskLot> _lots = [];

        private Grid(SeedContext ctx, Crew crew, Chapter chapter, List<(Page, Panel[])> pages, List<PipelineStage> stages) =>
            (_ctx, _crew, _chapter, _pages, _stages) = (ctx, crew, chapter, pages, stages);

        public static async Task<Grid> CreateAsync(SeedContext ctx, Crew crew, Chapter chapter, List<(Page, Panel[])> pages)
        {
            var stages = await ctx.Db.PipelineStages
                .Where(s => s.PipelineDefinition.SeriesId == chapter.SeriesId && s.IsEnabled && !(s.IsTerminal && !s.IsApprovalGate))
                .OrderBy(s => s.StageOrder).ToListAsync();
            var grid = new Grid(ctx, crew, chapter, pages, stages);
            foreach (var stage in stages)
            {
                IEnumerable<Guid?> targets = stage.AssignmentGranularity == WorkflowEntityType.Chapter
                    ? [null]
                    : pages.Select(p => (Guid?)p.Item1.Id);
                foreach (var pageId in targets)
                {
                    var cell = StageTask.Create(chapter.SeriesId, chapter.Id, stage.Id, pageId);
                    grid._cells.Add(cell);
                    ctx.Db.StageTasks.Add(cell);
                }
            }
            return grid;
        }

        private StageTaskLot Lot(PipelineStage stage, bool overdue = false)
        {
            if (_lots.TryGetValue(stage.Id, out var lot)) return lot;
            var (user, role) = stage.AllowedRole switch
            {
                WorkspaceRole.Writer => (_crew.Writer, WorkspaceRole.Writer),
                WorkspaceRole.Letterer => (_crew.Letterer, WorkspaceRole.Letterer),
                WorkspaceRole.Editor => (_crew.Editor, WorkspaceRole.Editor),
                _ => (_crew.Artist, WorkspaceRole.Artist),
            };
            var due = overdue ? _ctx.Now.AddDays(-2) : _ctx.Now.AddDays(5);
            lot = StageTaskLot.Create(_chapter.SeriesId, _chapter.Id, stage.Id, user, role, _crew.Producer,
                $"{stage.Name} chương {_chapter.ChapterNumber:0}: bám kịch bản đã chốt.", due);
            _ctx.Db.StageTaskLots.Add(lot);
            _lots[stage.Id] = lot;
            return lot;
        }

        private Guid Holder(StageTask cell) => _lots[cell.PipelineStageId].AssigneeUserId;

        private IEnumerable<StageTask> CellsOf(PipelineStage stage) => _cells.Where(c => c.PipelineStageId == stage.Id);

        private StageTaskSubmission Submit(StageTask cell, PipelineStage stage)
        {
            cell.Start(prerequisitesApproved: true);
            var submission = StageTaskSubmission.Create(cell.Id, _chapter.Id, Holder(cell), 1, null, autoApproved: !stage.IsApprovalGate);
            _ctx.Db.StageTaskSubmissions.Add(submission);
            cell.Submit(submission.Id, stage.IsApprovalGate);
            return submission;
        }

        private void Pass(StageTask cell, PipelineStage stage)
        {
            cell.AssignTo(Lot(stage).Id, prerequisitesApproved: true);
            var submission = Submit(cell, stage);
            if (!stage.IsApprovalGate) return;
            cell.OpenReview(_crew.Editor);
            cell.Approve();
            submission.Approve(_crew.Editor);
        }

        public void ApproveAll()
        {
            foreach (var stage in _stages)
                foreach (var cell in CellsOf(stage)) Pass(cell, stage);
            RefreshLots();
        }

        /// <summary>
        /// Giữa chừng sản xuất, lấy cổng duyệt theo trang thứ hai (Letter) làm bước đang làm: các bước trước đã xong
        /// trừ trang cuối của bước liền trước còn đang làm; ở bước đang làm, trang 1 bị Editor trả sửa, trang 2 chờ
        /// Editor duyệt, trang cuối chờ bước trước. Các bước sau đã giao, chờ.
        /// </summary>
        public void Midway()
        {
            var pageGates = _stages.Where(s => s.IsApprovalGate && s.AssignmentGranularity != WorkflowEntityType.Chapter).ToList();
            var focus = pageGates.Count > 1 ? pageGates[1] : pageGates[0];
            var before = _stages.Where(s => s.StageOrder < focus.StageOrder).ToList();
            foreach (var stage in before)
            {
                var cells = CellsOf(stage).ToList();
                for (var i = 0; i < cells.Count; i++)
                {
                    if (stage == before[^1] && i == cells.Count - 1 && cells.Count > 1)
                    {
                        cells[i].AssignTo(Lot(stage).Id, prerequisitesApproved: true);
                        cells[i].Start(prerequisitesApproved: true);
                    }
                    else Pass(cells[i], stage);
                }
            }

            var focusCells = CellsOf(focus).ToList();
            for (var i = 0; i < focusCells.Count; i++)
            {
                var cell = focusCells[i];
                var ready = i < focusCells.Count - 1;
                cell.AssignTo(Lot(focus).Id, prerequisitesApproved: ready);
                if (!ready) continue;
                var submission = Submit(cell, focus);
                if (i > 0) continue;

                cell.OpenReview(_crew.Editor);
                var panel = _pages[i].Panels[1];
                const string comment = "Khung 2: bóng thoại của chú Sáu che mất vô lăng, dời lên góc trên và rút còn một dòng.";
                cell.RequestChanges(prerequisitesApproved: true, [panel.Id]);
                submission.Reject(_crew.Editor, comment);
                _ctx.Db.ChangeRequests.Add(ChangeRequest.CreateForStageTask(cell.Id, _chapter.Id, Holder(cell), _crew.Editor,
                    comment, """{"x":0.1,"y":0.55,"w":0.5,"h":0.25}""", panel.Id, layer: ChangeRequestLayer.Lettering,
                    dueDate: _ctx.Now.AddDays(2)));
            }

            foreach (var stage in _stages.Where(s => s.StageOrder > focus.StageOrder))
                foreach (var cell in CellsOf(stage)) cell.AssignTo(Lot(stage).Id);
            RefreshLots();
        }

        /// <summary>Đã giao bước đầu (hạn đã qua, để màn Producer có việc trễ hạn), các bước sau chưa giao.</summary>
        public void AssignOnly(bool overdue)
        {
            var first = _stages[0];
            foreach (var cell in CellsOf(first)) cell.AssignTo(Lot(first, overdue).Id, prerequisitesApproved: true);
            RefreshLots();
        }

        private void RefreshLots()
        {
            foreach (var lot in _lots.Values)
                lot.RefreshStatus(_cells.Where(c => c.LotId == lot.Id).Select(c => c.Status).ToList());
        }
    }
}
