using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Features.Bible.Common;
using PanelForge.Application.Features.Series.Common;
using PanelForge.Application.Features.ScriptVersions;
using PanelForge.Domain.Common;
using PanelForge.Domain.Entities.Bible;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Story;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;

namespace PanelForge.Infrastructure.Persistence.Seeders;

/// <summary>
/// Seed một bộ truyện gốc trong không gian viết riêng của mỗi Writer seed (writer@, writer2@), để demo luồng Writer:
/// arc, tuyến truyện có dấu mốc S/H/E/P/R, một chương hồi tưởng, kịch bản có phiên bản đã Lưu và Series Bible có revision.
/// Không gian riêng không có Gate 1 nên mọi chương ở Draft (không gửi duyệt, không khoá). Ghi một dòng series_members vai Writer cho chủ không gian; plan 41 M1 chép dòng này sang khe Script.
/// Idempotent theo Id bộ truyện; dùng lại không gian riêng sẵn có của Writer nếu đã có.
/// </summary>
public static class DemoWriterStorySeeder
{
    public static readonly Guid Writer1Id = Guid.Parse("44444444-4444-4444-4444-444444444444");
    public static readonly Guid Writer2Id = DevUserSeeder.Writer2Id;

    private static readonly Dictionary<Guid, string> WriterEmails = new()
    {
        [Writer1Id] = "writer@panelforge.com",
        [Writer2Id] = "writer2@panelforge.com",
    };

    private sealed record Line(ScriptLineKind Kind, string? Speaker, string Text);
    private sealed record Save(int UpTo, string Message);
    private sealed record ChapterDef(int No, string Title, string Outline, int InStoryOrder, string TimeLabel, Line[] Lines, Save[] Saves);
    private sealed record ArcDef(string Title, string Goal, int[] Chapters, bool Active);
    private sealed record BeatDef(PlotBeatKind Kind, int Chapter, int Line);
    private sealed record ThreadDef(string Title, PlotThreadKind Kind, decimal? PlannedPayoff, BeatDef[] Beats);
    private sealed record BibleDef(BibleEntryCategory Category, string Name, string Description, string? Age = null,
        string? Notes = null, string? VariantStage = null, string? VariantDescription = null);
    private sealed record StoryDef(Guid SeriesId, Guid WriterId, string Title, string Genre, string Synopsis,
        ArcDef[] Arcs, ChapterDef[] Chapters, ThreadDef[] Threads, BibleDef[] Bible);

    private static Line A(string text) => new(ScriptLineKind.Action, null, text);
    private static Line D(string speaker, string text) => new(ScriptLineKind.Dialogue, speaker, text);
    private static Line N(string text) => new(ScriptLineKind.Narration, null, text);
    private static Line T(string speaker, string text) => new(ScriptLineKind.Thought, speaker, text);

    /// <returns>Số bộ truyện vừa seed.</returns>
    public static async Task<int> SeedAsync(PanelForgeDbContext db, CancellationToken ct = default)
    {
        var seeded = 0;
        foreach (var story in Stories)
            if (await SeedStoryAsync(db, story, ct)) seeded++;
        return seeded;
    }

    private static async Task<bool> SeedStoryAsync(PanelForgeDbContext db, StoryDef def, CancellationToken ct)
    {
        // DB dev cũ có thể đã có writer2@ do đăng ký tay với Id khác, nên DevUserSeeder bỏ qua: tìm thêm theo email.
        var email = WriterEmails[def.WriterId];
        var writer = await db.Users.FirstOrDefaultAsync(u => u.Id == def.WriterId, ct)
            ?? await db.Users.FirstOrDefaultAsync(u => u.Email == email, ct);
        if (writer is null) return false;

        if (await db.Series.IgnoreQueryFilters().AnyAsync(s => s.Id == def.SeriesId, ct))
        {
            // Bộ đã seed trước khi có khe việc: bù khe Script để chủ không gian sửa được (plan 41).
            if (!await db.SeriesWorkSlots.AnyAsync(s => s.SeriesId == def.SeriesId && s.UserId == writer.Id
                    && s.WorkType == WorkType.Script && s.EndedAt == null, ct))
            {
                db.SeriesWorkSlots.Add(SeriesWorkSlot.Create(def.SeriesId, writer.Id, WorkType.Script, isDefault: true, writer.Id));
                await db.SaveChangesAsync(ct);
            }
            return false;
        }

        var workspace = await db.StudioWorkspaces
            .FirstOrDefaultAsync(w => w.OwnerId == writer.Id && w.Kind == WorkspaceKind.Personal, ct);
        if (workspace is null)
        {
            workspace = StudioWorkspace.CreatePersonal(writer.FullName, writer.Id);
            db.StudioWorkspaces.Add(workspace);
            db.WorkspaceMembers.Add(WorkspaceMember.Create(workspace.Id, writer.Id, WorkspaceRole.Member));
        }

        var series = Series.Create(workspace.Id, def.Title, ReadingDirection.RightToLeft, def.Synopsis, def.Genre, "MANGA");
        SetId(series, def.SeriesId);
        series.SetColorMode(SeriesColorMode.Monochrome);
        series.CreatedBy = writer.Id.ToString();
        var template = await db.PipelineTemplates.Include(t => t.Stages)
            .FirstOrDefaultAsync(t => t.Code == SystemFlowPolicy.PipelineTemplateCode && t.IsActive, ct);
        var pipeline = SeriesPipelineFactory.Create(workspace.Id, series.Id, series.Title, "MANGA", template, colorEnabled: false);
        series.SetPipelineDefinition(pipeline.Id);
        db.PipelineDefinitions.Add(pipeline);
        var bible = SeriesBible.Create(series.Id, workspace.Id, $"{series.Title} - Bible", "Thiết lập nhân vật, bối cảnh và luật thế giới");
        series.AttachBible(bible);
        db.Series.Add(series);
        db.SeriesWorkSlots.Add(SeriesWorkSlot.Create(series.Id, writer.Id, WorkType.Script, isDefault: true, writer.Id));
        db.SeriesBibles.Add(bible);
        AddBible(db, bible, def.Bible, writer.Id);
        await db.SaveChangesAsync(ct);

        var chapters = new Dictionary<int, Chapter>();
        var lines = new Dictionary<int, List<ScriptLine>>();
        foreach (var c in def.Chapters)
        {
            var chapter = Chapter.Create(series.Id, c.No, c.Title);
            chapter.SetOutline(c.Outline);
            chapter.SetStoryTime(c.InStoryOrder, c.TimeLabel);
            db.Chapters.Add(chapter);
            chapters[c.No] = chapter;
            lines[c.No] = c.Lines.Select((l, i) =>
                ScriptLine.Create(chapter.Id, i + 1, kind: l.Kind, speakerLabel: l.Speaker, text: l.Text)).ToList();
        }
        await db.SaveChangesAsync(ct);

        // Mỗi lần Lưu là một phiên bản chụp các dòng đang có; dòng sau lần Lưu cuối là phần đang viết dở.
        foreach (var c in def.Chapters)
        {
            var added = 0;
            for (var v = 0; v < c.Saves.Length; v++)
            {
                var save = c.Saves[v];
                db.ScriptLines.AddRange(lines[c.No].Skip(added).Take(save.UpTo - added));
                added = save.UpTo;
                await db.SaveChangesAsync(ct);
                var snapshot = await ScriptSnapshotBuilder.BuildWithChoicesAsync(db, chapters[c.No].Id, ct);
                db.ScriptVersions.Add(ScriptVersion.Create(chapters[c.No].Id, v + 1, save.Message, writer.Id, snapshot.Hash,
                    ScriptSnapshotBuilder.Serialize(snapshot.Rows, snapshot.CastChoices), snapshot.LineCount));
            }
            db.ScriptLines.AddRange(lines[c.No].Skip(added));
        }
        await db.SaveChangesAsync(ct);

        for (var i = 0; i < def.Arcs.Length; i++)
        {
            var a = def.Arcs[i];
            var arc = StoryArc.Create(series.Id, a.Title, a.Goal, i + 1);
            if (a.Active) arc.Activate();
            db.StoryArcs.Add(arc);
            db.StoryArcChapters.AddRange(a.Chapters.Select(no => arc.Link(chapters[no])));
        }

        ReadingPosition PositionOf(PlotThreadBeat b)
        {
            var no = def.Chapters.Single(c => chapters[c.No].Id == b.ChapterId).No;
            return new(no, lines[no].FirstOrDefault(l => l.Id == b.ScriptLineId)?.LineOrder);
        }
        BeatAnchor Anchor(BeatDef b) => new(chapters[b.Chapter], lines[b.Chapter][b.Line]);

        foreach (var t in def.Threads)
        {
            var thread = PlotThread.Create(series.Id, t.Title, t.Kind, writer.Id, Anchor(t.Beats[0]), t.PlannedPayoff);
            foreach (var b in t.Beats.Skip(1))
                thread.AddBeat(b.Kind, Anchor(b), writer.Id, PositionOf);
            db.PlotThreads.Add(thread);
        }
        await db.SaveChangesAsync(ct);
        return true;
    }

    private static void AddBible(PanelForgeDbContext db, SeriesBible bible, BibleDef[] entries, Guid writerId)
    {
        foreach (var e in entries)
        {
            var details = BibleDetailsParser.Serialize(e.Age, e.Notes);
            var entry = bible.AddEntry(e.Category, string.Empty, e.Name, e.Description, details);
            entry.CreatedBy = writerId.ToString();
            db.BibleEntries.Add(entry);
            db.BibleEntryRevisions.Add(AddRevision(entry, $"Khởi tạo mục {entry.Name} (Version 1)", e.Description, null, writerId, true));
            if (e.VariantStage is not null)
                db.BibleEntryRevisions.Add(AddRevision(entry, $"Thêm thời kỳ {e.VariantStage}", e.VariantDescription!, e.VariantStage, writerId, false));
        }
    }

    // Cùng dạng snapshot với CreateBibleEntryCommand / AddBibleEntryRevisionCommand.
    private static BibleEntryRevision AddRevision(BibleEntry entry, string summary, string description, string? stage, Guid authorId, bool initial)
    {
        var snapshotJson = JsonSerializer.Serialize(new
        {
            entry.Id, entry.Name, Description = description, entry.DetailsJson, entry.ReferenceImageUrl, StageName = stage
        });
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(snapshotJson)));
        return entry.AddRevision(summary, snapshotJson, hash, authorId, isInitialVersion: initial, stageName: stage);
    }

    private static void SetId(BaseEntity entity, Guid id) =>
        typeof(BaseEntity).GetProperty(nameof(BaseEntity.Id))!.SetValue(entity, id);

    private static readonly StoryDef[] Stories =
    [
        new(Guid.Parse("b5000000-0000-0000-0000-000000000001"), Writer1Id,
            "Mạch Nước Phố Vạn Thủy", "Mystery",
            "Ở phố Vạn Thủy, nước giếng giữ lại ký ức của người soi xuống. Lạc Vân, cô học việc lặn giếng mười bảy tuổi, " +
            "nghe thấy tiếng gọi dưới Giếng Chín Tầng, cái giếng đã bị lấp từ đêm lũ mười năm trước.",
            [
                new("Tiếng Gọi Dưới Giếng", "Vân nhận ra Giếng Chín Tầng chưa chết và quyết tìm người đã lấp nó.", [1, 2, 3, 4], true),
                new("Chợ Đêm Và Khế Ước", "Lần theo khế ước nước của bà Hạnh Liên, Vân biết sự thật về đêm lũ.", [5, 6, 7, 8], false),
                new("Tầng Thứ Chín", "Vân lặn xuống tầng cuối để trả lại ký ức cho cả phố.", [9, 10], false),
            ],
            [
                new(1, "Tiếng Gọi", "Vân lặn giếng thuê ở chợ sáng và nghe tiếng gọi tên mình từ Giếng Chín Tầng đã bị lấp.", 2, "Mùa khô, ngày 1",
                [
                    A("Toàn cảnh phố Vạn Thủy lúc rạng sáng, mái ngói rêu xanh, giếng đá nằm rải khắp các ngõ."),
                    N("Ở phố này, ai cũng có một cái giếng nhớ hộ mình điều gì đó."),
                    A("Vân buộc dây thừng quanh eo, ngồi trên miệng giếng nhà bà Tư bán xôi."),
                    D("Bà Tư", "Xuống tìm giúp bà cái nhẫn cưới. Bà quên mất mình đánh rơi hôm nào rồi."),
                    A("Dưới nước, ký ức hiện lên như đèn lồng trôi: một đám cưới, một chiếc nhẫn rơi khỏi tay."),
                    D("Minh", "Lên đi Vân! Quá ba hơi thở là ông Khiêm mắng cả hai đứa đấy."),
                    A("Vân trồi lên, tay cầm nhẫn, nhưng mắt nhìn về phía cuối ngõ, nơi Giếng Chín Tầng bị lấp bằng đá tảng."),
                    T("Vân", "Có ai vừa gọi tên mình... từ dưới đống đá đó."),
                ],
                [new(5, "Bản nháp đầu"), new(8, "Thêm cảnh tiếng gọi cuối chương")]),
                new(2, "Chiếc Vòng Thủy Ấn", "Ông Khiêm cấm Vân lại gần giếng lấp. Vân tìm thấy chiếc vòng thủy ấn của mẹ trong rương cũ.", 3, "Mùa khô, ngày 2",
                [
                    A("Nhà ông Khiêm, tối. Ông lau bộ dây lặn, không ngẩng lên."),
                    D("Ông Khiêm", "Giếng đó lấp rồi thì để nó ngủ. Đừng đánh thức thứ gì dưới ấy."),
                    D("Vân", "Ông biết ai lấp nó, phải không?"),
                    A("Vân lục rương gỗ dưới gầm giường, thấy chiếc vòng đồng khắc hình sóng nước."),
                    N("Thủy ấn: dấu của người được giếng nhận mặt."),
                    T("Vân", "Vòng của mẹ... sao ông giấu nó?"),
                ],
                [new(6, "Lưu chương 2")]),
                new(3, "Cô Gái Tên Sương", "Ở bến nước, Vân gặp Sương, cô gái không nhớ mình từ đâu đến. Vân hứa giúp Sương tìm lại ký ức.", 4, "Mùa khô, ngày 4",
                [
                    A("Bến nước cuối phố, sương sớm dày đặc. Một cô gái ngồi bó gối trên bậc đá, tóc ướt sũng."),
                    D("Sương", "Tôi không nhớ tên mình. Người ta gọi tôi là Sương vì gặp tôi lúc trời mù."),
                    D("Vân", "Tôi lặn giếng tìm đồ mất. Ký ức chắc cũng tìm được."),
                    D("Vân", "Tôi hứa sẽ tìm lại ký ức cho cô."),
                    A("Sương chạm tay vào chiếc vòng trên cổ tay Vân. Mặt nước bến rung lên thành vòng tròn."),
                    D("Thầy Lý", "Hai đứa đứng đó làm gì? Bến này mùa khô không ai được lại gần."),
                    T("Vân", "Thầy Lý... sao thầy biết bến này đang có chuyện?"),
                ],
                [new(7, "Bản đầu chương 3")]),
                new(4, "Học Trò Của Thầy Lý", "Vân nghi thầy đồ Lý lấp giếng vì thấy thầy giữ bản đồ giếng cũ. Minh không tin.", 5, "Mùa khô, ngày 6",
                [
                    A("Lớp học của thầy Lý, buổi trưa vắng người. Vân lẻn vào, Minh canh cửa."),
                    A("Trên bàn thầy, một bản đồ cũ đánh dấu chín tầng của Giếng Chín Tầng bằng mực đỏ."),
                    D("Vân", "Đây rồi. Thầy biết từng tầng của cái giếng đó."),
                    D("Minh", "Thầy dạy địa lý cả phố, có bản đồ thì có gì lạ đâu."),
                    D("Thầy Lý", "Hai trò tìm gì trong lớp của ta?"),
                    A("Vân giấu bản đồ sau lưng, tim đập thình thịch."),
                ],
                [new(6, "Lưu chương 4")]),
                new(5, "Chợ Đêm Bến Nổi", "Vân và Minh xuống chợ đêm, thấy bà Hạnh Liên mua bán nước giếng đóng chai. Minh giận Vân vì giấu chuyện.", 6, "Mùa khô, ngày 9",
                [
                    A("Chợ Đêm Bến Nổi: hàng trăm chiếc thuyền kết lại, đèn lồng treo dọc mạn."),
                    A("Quầy của bà Hạnh Liên bày hàng dãy chai thủy tinh, mỗi chai một luồng sáng xanh."),
                    D("Bà Hạnh Liên", "Ký ức đẹp nhất của người khác, chỉ ba đồng một chai. Uống vào là thấy như của mình."),
                    D("Minh", "Cậu lặn Giếng Chín Tầng mà không nói với tớ. Tớ là bạn cậu cơ mà."),
                    D("Vân", "Tớ sợ cậu cản."),
                    A("Trên kệ quầy, một chai nhãn ghi: Vạn Thủy, đêm lũ."),
                    T("Vân", "Ký ức đêm lũ... bà ta bán cả nó."),
                ],
                [new(5, "Bản nháp chợ đêm")]),
                new(6, "Đêm Lũ Năm Ấy", "Hồi tưởng: mười năm trước, mẹ Vân đưa cả phố lên cao; ông Khiêm lấp giếng theo khế ước với nhà họ Hạnh.", 1, "Mười năm trước, đêm lũ",
                [
                    N("Mười năm trước."),
                    A("Mưa trắng trời. Nước dâng ngập ngõ, Giếng Chín Tầng phun lên như suối."),
                    D("Mẹ Vân", "Đưa mọi người lên dốc chùa! Giếng đang nhả hết ký ức ra ngoài!"),
                    A("Vân bảy tuổi ôm cổ ông Khiêm, nhìn mẹ quay lại phía giếng."),
                    D("Ông Hạnh", "Lấp nó đi, ông Khiêm. Nhà tôi trả đủ gạo cho cả phố qua mùa lũ."),
                    A("Ông Khiêm đặt tay lên tảng đá đầu tiên, mắt đỏ hoe."),
                    D("Ông Khiêm", "Con bé sẽ không bao giờ tha thứ cho tôi."),
                ],
                [new(7, "Lưu chương hồi tưởng")]),
                new(7, "Khế Ước Nước", "Vân đọc khế ước trong kho nhà họ Hạnh: giếng bị lấp để nhà họ độc quyền nước ký ức.", 7, "Mùa khô, ngày 12",
                [
                    A("Kho nhà họ Hạnh, nửa đêm. Vân và Sương trèo qua cửa sổ."),
                    A("Trong hòm sắt, một tờ khế ước đóng dấu son: quyền giữ nước của Giếng Chín Tầng thuộc nhà họ Hạnh."),
                    D("Sương", "Chữ ký này... tôi từng thấy trong mơ."),
                    A("Chiếc vòng thủy ấn trên tay Vân nóng ran khi chạm vào tờ khế ước."),
                    T("Vân", "Mẹ ơi, mẹ đã ở đây đêm đó sao?"),
                ],
                [new(5, "Bản đầu chương 7")]),
                new(8, "Ký Ức Trả Lại", "Vân trả cho Sương ký ức đầu tiên: Sương là người giữ giếng cuối cùng. Minh làm lành với Vân.", 8, "Mùa khô, ngày 15",
                [
                    A("Bến nước lúc bình minh. Vân mở chai ký ức lấy từ quầy bà Hạnh Liên."),
                    D("Vân", "Tôi đã hứa. Đây là ký ức của cô."),
                    A("Luồng sáng xanh chảy vào lòng bàn tay Sương. Cô run lên."),
                    D("Sương", "Tôi là người giữ Giếng Chín Tầng. Tôi ngủ dưới đó mười năm."),
                    D("Minh", "Lần sau lặn đâu thì gọi tớ. Dây thừng hai người buộc chắc hơn."),
                    A("Vân và Minh đập tay, Sương mỉm cười lần đầu tiên."),
                ],
                [new(4, "Lưu nửa đầu chương 8")]),
                new(9, "Người Lấp Giếng", "Ông Khiêm thú nhận chính ông lấp giếng. Vân quyết lặn xuống tầng thứ chín.", 9, "Mùa khô, ngày 20",
                [
                    A("Nhà ông Khiêm. Vân đặt tờ khế ước lên bàn."),
                    D("Ông Khiêm", "Là ông. Ông lấp giếng để đổi gạo cho cả phố, và để mẹ con không phải xuống đó nữa."),
                    D("Vân", "Mẹ đã xuống, phải không ông?"),
                    A("Ông Khiêm gật đầu, đưa cho Vân bộ dây lặn cũ của mẹ."),
                    D("Ông Khiêm", "Tầng thứ chín chỉ mở cho người mang thủy ấn."),
                ],
                [new(3, "Bản nháp chương 9")]),
                new(10, "Tầng Thứ Chín", "Vân lặn xuống tầng cuối. Dàn ý còn đang viết.", 10, "Mùa khô, ngày 21",
                [
                    A("Đá tảng được dời đi. Miệng Giếng Chín Tầng đen ngòm dưới trăng khuyết."),
                    D("Sương", "Quá tầng bảy, đừng nhìn vào ký ức của người khác. Nhìn lâu là quên đường lên."),
                    A("Vân lao xuống, chiếc vòng thủy ấn sáng dần theo từng tầng."),
                    T("Vân", "Mẹ, con đến đây."),
                ],
                [new(2, "Mở đầu chương 10")]),
            ],
            [
                new("Ai đã lấp Giếng Chín Tầng?", PlotThreadKind.Mystery, 9,
                [new(PlotBeatKind.Setup, 1, 6), new(PlotBeatKind.Hint, 3, 5), new(PlotBeatKind.RedHerring, 4, 1),
                 new(PlotBeatKind.Escalate, 6, 4), new(PlotBeatKind.Payoff, 9, 1)]),
                new("Chiếc vòng thủy ấn của mẹ Vân", PlotThreadKind.Foreshadowing, 10,
                [new(PlotBeatKind.Setup, 2, 3), new(PlotBeatKind.Hint, 3, 4), new(PlotBeatKind.Hint, 7, 3)]),
                new("Vân và Minh", PlotThreadKind.Relationship, null,
                [new(PlotBeatKind.Setup, 1, 5), new(PlotBeatKind.Escalate, 5, 3), new(PlotBeatKind.Escalate, 8, 4)]),
                new("Lời hứa tìm ký ức cho Sương", PlotThreadKind.Promise, 8,
                [new(PlotBeatKind.Setup, 3, 3), new(PlotBeatKind.Payoff, 8, 1)]),
            ],
            [
                new(BibleEntryCategory.Character, "Lạc Vân", "Học việc lặn giếng, gan lì, nín thở lâu nhất phố. Mang chiếc vòng thủy ấn của mẹ.",
                    "17", "Tóc buộc cao, dây thừng quấn eo, vòng đồng ở cổ tay trái.", "Mười năm trước", "Bé gái bảy tuổi, tóc ngắn, ôm cổ ông nội trong đêm lũ."),
                new(BibleEntryCategory.Character, "Ông Khiêm", "Ông nội Vân, thợ lặn giếng già nhất phố. Người đã lấp Giếng Chín Tầng.",
                    "68", "Lưng còng, tay nhiều sẹo dây thừng, luôn mặc áo nâu.", "Mười năm trước", "Ngoài năm mươi, tóc còn đen, vai rộng."),
                new(BibleEntryCategory.Character, "Tống Minh", "Bạn thân của Vân, giữ dây cho Vân mỗi lần lặn. Thật thà, hay lo.", "17",
                    "Cao gầy, đội nón lá rách vành."),
                new(BibleEntryCategory.Character, "Sương", "Cô gái mất trí nhớ ở bến nước, thật ra là người giữ Giếng Chín Tầng.", "Không rõ",
                    "Tóc lúc nào cũng ướt, áo trắng không bao giờ khô."),
                new(BibleEntryCategory.Character, "Bà Hạnh Liên", "Chủ quầy nước ký ức ở chợ đêm, con gái nhà họ Hạnh. Buôn ký ức đóng chai.", "45",
                    "Áo dài tím than, vòng ngọc, cười mà mắt không cười."),
                new(BibleEntryCategory.Character, "Thầy Lý", "Thầy đồ dạy học trong phố, giữ bản đồ giếng cũ. Bị Vân nghi oan.", "52",
                    "Kính tròn, râu thưa, tay áo dính mực."),
                new(BibleEntryCategory.Location, "Phố Vạn Thủy", "Phố cổ bên sông, mỗi ngõ có một giếng đá. Mùa khô cấm lại gần bến cuối phố."),
                new(BibleEntryCategory.Location, "Giếng Chín Tầng", "Giếng cổ nhất phố, sâu chín tầng, bị lấp bằng đá tảng sau đêm lũ."),
                new(BibleEntryCategory.Location, "Chợ Đêm Bến Nổi", "Chợ họp trên thuyền kết lại giữa sông, chỉ mở sau giờ Tuất."),
                new(BibleEntryCategory.Terminology, "Thủy ấn", "Dấu của người được giếng nhận mặt. Người mang thủy ấn lặn được qua tầng thứ bảy."),
                new(BibleEntryCategory.StyleRule, "Luật lặn giếng", "Không ở dưới nước quá ba hơi thở. Không lặn quá tầng bảy khi trăng khuyết. Ký ức dưới nước hiện như đèn lồng trôi."),
                new(BibleEntryCategory.PlotFact, "Đêm lũ mười năm trước", "Giếng Chín Tầng nhả ký ức ra ngoài, mẹ Vân mất tích, ông Khiêm lấp giếng theo khế ước với nhà họ Hạnh."),
            ]),
        new(Guid.Parse("b5000000-0000-0000-0000-000000000002"), Writer2Id,
            "Tiệm May Gió Bắc", "Fantasy",
            "Trên thị trấn đèo Mây Trắng, tiệm may của cô Nguyệt khâu áo bằng chỉ gió: mặc vào là nhớ lại trọn một mùa đã qua. " +
            "Đào Lam, cô học việc mười sáu tuổi, phát hiện có người đang cắt trộm chỉ gió.",
            [
                new("Đơn Hàng Mùa Đông", "Lam nhận đơn áo đầu tiên và phát hiện kho chỉ gió bị cắt trộm.", [1, 2, 3, 4], true),
                new("Người Thu Gió", "Lam lên đèo gặp Lãnh Sứ và hiểu cái giá của mỗi sợi chỉ.", [5, 6, 7, 8], false),
            ],
            [
                new(1, "Học Việc", "Lam ngày đầu học việc ở tiệm may Gió Bắc. Cô Nguyệt chỉ cho Lam cuộn chỉ gió đầu tiên.", 2, "Đầu đông, ngày 1",
                [
                    A("Thị trấn đèo Mây Trắng chìm trong sương. Tấm biển gỗ 'Tiệm May Gió Bắc' kêu cót két."),
                    D("Cô Nguyệt", "Kim phải theo gió, đừng bắt gió theo kim."),
                    A("Cô Nguyệt mở hộp gỗ, cuộn chỉ trong suốt lay động như có hơi thở."),
                    N("Chỉ gió: mỗi sợi giữ một mùa của ngọn đèo."),
                    D("Lam", "Con khâu thử được không cô?"),
                    A("Lam nhìn xuống hộp, một cuộn chỉ bị cắt nham nhở ở đầu."),
                    T("Lam", "Ai lại cắt chỉ kiểu này?"),
                ],
                [new(4, "Bản nháp đầu"), new(7, "Thêm cảnh cuộn chỉ bị cắt")]),
                new(2, "Chiếc Áo Không Tên", "Có đơn đặt áo không ghi tên khách. Lam nghi Khải lấy trộm chỉ vì cậu hay ra vào kho.", 3, "Đầu đông, ngày 3",
                [
                    A("Sổ đơn hàng mở trên quầy. Một dòng ghi: áo choàng mùa đông, không tên, trả trước."),
                    D("Cô Nguyệt", "Đơn này may bằng chỉ gió mùa đông năm ấy. Đừng hỏi khách là ai."),
                    A("Khải đặt bọc hàng xuống, tay dính bụi chỉ óng ánh."),
                    D("Lam", "Sao tay anh có bụi chỉ gió?"),
                    D("Khải", "Anh chuyển hàng từ kho ra, bụi bám thôi mà."),
                ],
                [new(5, "Lưu chương 2")]),
                new(3, "Vy Muốn Học Nghề", "Vy, em gái Lam, đòi học may. Lam thấy dấu kéo lạ trên khung cửa kho.", 4, "Đầu đông, ngày 5",
                [
                    A("Nhà Lam, tối. Vy ngồi khâu vụng một chiếc khăn tay."),
                    D("Vy", "Chị cho em theo học với cô Nguyệt đi. Em khâu được mà."),
                    D("Lam", "Chỉ gió không phải chỉ thường. Khâu sai là mất một mùa nhớ."),
                    A("Đêm, Lam quay lại tiệm, thấy vết kéo mảnh như lưỡi gió trên khung cửa kho."),
                    T("Lam", "Kéo này không phải của tiệm."),
                ],
                [new(5, "Bản đầu chương 3")]),
                new(4, "Ông Phùng Muốn Quên", "Ông Phùng xin may áo để quên một mùa đông. Cô Nguyệt từ chối, Lam thấy cô giấu một chiếc áo cũ.", 5, "Đầu đông, ngày 8",
                [
                    A("Ông Phùng đứng giữa tiệm, mũ cầm tay."),
                    D("Ông Phùng", "Tôi không muốn nhớ mùa đông năm ấy nữa. Cô may cho tôi áo để quên."),
                    D("Cô Nguyệt", "Tiệm tôi may để nhớ, không may để quên."),
                    A("Sau tấm rèm, cô Nguyệt cất một chiếc áo choàng cũ vào rương, đường may giống hệt đơn không tên."),
                    T("Lam", "Chiếc áo đó... giống đơn hàng không tên."),
                ],
                [new(5, "Lưu chương 4")]),
                new(5, "Mùa Đông Cô Nguyệt Mười Bảy Tuổi", "Hồi tưởng: cô Nguyệt năm mười bảy tuổi lên đèo thu gió cùng Lãnh Sứ và đánh mất một người.", 1, "Ba mươi năm trước, mùa đông",
                [
                    N("Ba mươi năm trước."),
                    A("Đèo Mây Trắng, bão tuyết. Nguyệt mười bảy tuổi cầm khung cửi gió, đi sau một người đàn ông áo xám."),
                    D("Lãnh Sứ", "Mỗi sợi gió ta thu là một mùa có người phải quên. Cô chịu được không?"),
                    D("Nguyệt", "Tôi chịu được."),
                    A("Phía sau họ, một chàng trai trẻ đứng gọi tên Nguyệt rồi khuất trong tuyết."),
                ],
                [new(5, "Lưu chương hồi tưởng")]),
                new(6, "Lên Đèo", "Lam và Vy lên đèo tìm người cắt trộm. Vy khâu được mũi chỉ gió đầu tiên.", 6, "Giữa đông, ngày 12",
                [
                    A("Hai chị em leo đèo, gió quất rát mặt."),
                    D("Vy", "Chị nhìn kìa, gió ở đây có màu!"),
                    A("Vy rút kim, khâu một mũi vào khăn tay. Sợi gió bám vào vải, sáng lên."),
                    D("Lam", "Em... làm được thật."),
                ],
                [new(4, "Lưu chương 6")]),
                new(7, "Lãnh Sứ", "Kẻ cắt trộm chỉ là Lãnh Sứ, lấy lại gió cho những người muốn quên như ông Phùng.", 7, "Giữa đông, ngày 13",
                [
                    A("Đỉnh đèo. Một người áo xám đứng giữa những sợi gió đang bị cắt."),
                    D("Lãnh Sứ", "Ta cắt những mùa mà người ta xin quên. Tiệm của Nguyệt giữ chúng quá lâu rồi."),
                    D("Lam", "Vậy ông là người cắt chỉ trong kho."),
                    D("Lãnh Sứ", "Hỏi cô Nguyệt xem, chiếc áo không tên ấy may cho ai."),
                ],
                [new(2, "Bản nháp chương 7")]),
                new(8, "Áo Cho Người Đã Quên", "Dàn ý: chiếc áo không tên may cho ông Phùng, chàng trai năm ấy. Đang viết.", 8, "Cuối đông",
                [
                    A("Tiệm may, tuyết rơi ngoài cửa. Cô Nguyệt đặt chiếc áo choàng lên quầy."),
                    D("Cô Nguyệt", "Ba mươi năm, tôi may chiếc áo này cho một người đã quên tôi."),
                    A("Cửa mở. Ông Phùng bước vào, rũ tuyết khỏi vai."),
                ],
                [new(1, "Mở đầu chương 8")]),
            ],
            [
                new("Ai cắt trộm chỉ gió?", PlotThreadKind.Mystery, 7,
                [new(PlotBeatKind.Setup, 1, 5), new(PlotBeatKind.RedHerring, 2, 3), new(PlotBeatKind.Hint, 3, 3),
                 new(PlotBeatKind.Escalate, 5, 2), new(PlotBeatKind.Payoff, 7, 2)]),
                new("Chiếc áo không tên khách", PlotThreadKind.Foreshadowing, 8,
                [new(PlotBeatKind.Setup, 2, 0), new(PlotBeatKind.Hint, 4, 3), new(PlotBeatKind.Hint, 7, 3)]),
                new("Vy muốn học nghề", PlotThreadKind.Subplot, null,
                [new(PlotBeatKind.Setup, 3, 1), new(PlotBeatKind.Escalate, 6, 2)]),
            ],
            [
                new(BibleEntryCategory.Character, "Đào Lam", "Học việc ở tiệm may Gió Bắc, tỉ mỉ, hay để ý chi tiết.", "16",
                    "Tạp dề vải thô, kim cài ở cổ áo."),
                new(BibleEntryCategory.Character, "Cô Nguyệt", "Chủ tiệm may Gió Bắc, người duy nhất còn khâu được chỉ gió. Giữ một bí mật ba mươi năm.",
                    "47", "Tóc búi, kính treo dây, áo len xám.", "Mười bảy tuổi", "Thiếu nữ tóc tết dài, khăn len đỏ, mang khung cửi gió."),
                new(BibleEntryCategory.Character, "Khải", "Cậu giao hàng của tiệm, nhanh nhảu, bị Lam nghi oan.", "18",
                    "Túi đeo chéo, giày cỏ, má nẻ đỏ."),
                new(BibleEntryCategory.Character, "Đào Vy", "Em gái Lam, muốn học nghề may, có năng khiếu với chỉ gió.", "12",
                    "Tóc mái ngố, khăn tay khâu dở luôn cầm trên tay."),
                new(BibleEntryCategory.Character, "Ông Phùng", "Khách quen của tiệm, muốn quên một mùa đông. Chàng trai năm xưa của cô Nguyệt.", "50",
                    "Mũ phớt cũ, áo bành tô sờn vai."),
                new(BibleEntryCategory.Character, "Lãnh Sứ", "Người thu gió trên đèo, cắt lại những mùa người ta xin quên.", "Không rõ",
                    "Áo choàng xám dài chấm đất, kéo bạc đeo ở thắt lưng."),
                new(BibleEntryCategory.Location, "Tiệm May Gió Bắc", "Tiệm may gỗ hai tầng ở đầu thị trấn, kho chỉ gió ở gác xép."),
                new(BibleEntryCategory.Location, "Đèo Mây Trắng", "Ngọn đèo quanh năm mây phủ, gió ở đây có màu theo mùa."),
                new(BibleEntryCategory.Terminology, "Chỉ gió", "Sợi chỉ thu từ gió đèo, mỗi sợi giữ trọn ký ức một mùa."),
                new(BibleEntryCategory.StyleRule, "Luật khâu chỉ gió", "Chỉ khâu vào đêm không trăng. Khâu sai một mũi là người mặc mất một mùa nhớ."),
            ]),
    ];
}
