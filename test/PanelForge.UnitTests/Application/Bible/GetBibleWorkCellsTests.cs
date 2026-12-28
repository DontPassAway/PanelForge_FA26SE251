using FluentAssertions;
using PanelForge.Application.Features.Bible.Models;
using PanelForge.Application.Features.Bible.Queries.GetBibleDesignQueue;
using PanelForge.Application.Features.Bible.Queries.GetBibleWorkCells;
using PanelForge.Application.Features.Chapters.Services;
using PanelForge.Application.Features.TaskGrid.Queries.GetMyWork;
using PanelForge.Domain.Entities.Bible;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.Infrastructure.Services;
using PanelForge.UnitTests.Common;
using Xunit;
using DomainSeries = PanelForge.Domain.Entities.Content.Series;

namespace PanelForge.UnitTests.Application.Bible;

/// <summary>Plan 18 BWC-BE / BWC-BE-MW: ô việc Bible suy ra từ trạng thái, lọc theo vai Series.</summary>
public class GetBibleWorkCellsTests
{
    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    private readonly Guid _producerId = Guid.NewGuid();
    private readonly Guid _artistId = Guid.NewGuid();
    private readonly Guid _editorId = Guid.NewGuid();
    private readonly Guid _editorWhoDrewId = Guid.NewGuid();
    private readonly Guid _writerId = Guid.NewGuid();
    private readonly StudioWorkspace _studio;
    private readonly DomainSeries _series;
    private readonly BibleEntry _goku;      // Draft -> ArtistDesign
    private readonly BibleEntry _village;   // ReworkRequired -> ArtistDesign
    private readonly BibleEntry _staff;     // ConceptSubmitted bởi Editor kiêm vẽ -> EditorLock
    private readonly BibleEntry _bulma;     // Stub -> WriterComplete
    private readonly BibleEntry _crowd;
    private readonly BibleEntry _term;
    private readonly Chapter _ch1;
    private readonly Chapter _ch2Frozen;

    public GetBibleWorkCellsTests()
    {
        _studio = StudioWorkspace.Create("Studio A", _producerId);
        _db.StudioWorkspaces.Add(_studio);
        _series = DomainSeries.Create(_studio.Id, "Dragon", ReadingDirection.RightToLeft);
        _db.Series.Add(_series);
        foreach (var (user, role) in new[]
                 {
                     (_artistId, WorkspaceRole.Artist), (_editorId, WorkspaceRole.Editor),
                     (_editorWhoDrewId, WorkspaceRole.Editor), (_writerId, WorkspaceRole.Writer)
                 })
        {
            _db.WorkspaceMembers.Add(WorkspaceMember.Create(_studio.Id, user, role));
            if (WorkTypes.FromRole(role) is not null) _db.SeriesWorkSlots.Add(TestSlot.Of(_series.Id, user, role));
        }

        var bible = SeriesBible.Create(_series.Id, _studio.Id, "Bible");
        _goku = bible.AddEntry(BibleEntryCategory.Character, "CHR-01", "Goku", "Hero");
        _goku.AddRevision("v1", "{}", "h-goku", authorId: _writerId, isInitialVersion: true);

        _village = bible.AddEntry(BibleEntryCategory.Location, "LOC-01", "Village", "Làng");
        var villageRev = _village.AddRevision("v1", "{}", "h-village", authorId: _writerId, isInitialVersion: true);
        villageRev.SubmitConcept(_artistId, "https://r2/village.png", null);
        villageRev.RequestRework(_editorId, "Thêm cổng làng");

        _staff = bible.AddEntry(BibleEntryCategory.Prop, "PRP-01", "Staff", "Gậy");
        var staffRev = _staff.AddRevision("v1", "{}", "h-staff", authorId: _writerId, isInitialVersion: true);
        staffRev.SubmitConcept(_editorWhoDrewId, "https://r2/staff.png", null);

        _bulma = BibleEntry.CreateStub(bible.Id, BibleEntryCategory.Character, "Bulma");
        _crowd = bible.AddEntry(BibleEntryCategory.Character, "CHR-CROWD", "Dân làng", "Quần chúng");
        _crowd.SetCrowd(true);
        _crowd.AddRevision("v1", "{}", "h-crowd", authorId: _writerId, isInitialVersion: true);
        _term = bible.AddEntry(BibleEntryCategory.Terminology, "TRM-01", "Ki", "Năng lượng");
        _term.AddRevision("v1", "{}", "h-term", authorId: _writerId, isInitialVersion: true);

        _db.SeriesBibles.Add(bible);
        _db.BibleEntries.AddRange(_goku, _village, _staff, _bulma, _crowd, _term);

        _ch1 = Chapter.Create(_series.Id, 1, "Ch1");
        _ch2Frozen = Chapter.Create(_series.Id, 2, "Ch2");
        _ch2Frozen.SubmitScript(_writerId);
        _ch2Frozen.StartProduction(_writerId, "hash-frozen");
        _db.Chapters.AddRange(_ch1, _ch2Frozen);

        _db.ScriptLines.AddRange(
            ScriptLine.Create(_ch1.Id, 1, text: "Kamehameha!", kind: ScriptLineKind.Dialogue, speakerLabel: "Goku"),
            ScriptLine.Create(_ch1.Id, 2, text: "Ngọc rồng đây.", kind: ScriptLineKind.Dialogue, speakerLabel: "Bulma"));
        _db.ChapterBibleBindings.Add(ChapterBibleBinding.Create(_ch1.Id, _goku.Id, null, ChapterBibleBindingSource.Speaker));
        _db.ChapterBibleBindings.Add(ChapterBibleBinding.Create(_ch1.Id, _bulma.Id, null, ChapterBibleBindingSource.Speaker));
        _db.ChapterBibleBindings.Add(ChapterBibleBinding.Create(_ch2Frozen.Id, _goku.Id, null, ChapterBibleBindingSource.Speaker));

        _db.SaveChanges();
    }

    private async Task<IReadOnlyList<BibleWorkCellDto>> Cells(Guid userId, bool mine = false)
    {
        var resolver = new ChapterCastInheritanceResolver(_db);
        var gate = new ChapterCastGate(_db, new ChapterCastService(_db, resolver), resolver);
        var result = await new GetBibleWorkCellsQueryHandler(_db, gate)
            .Handle(new GetBibleWorkCellsQuery(_series.Id, userId, mine), default);
        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        return result.Value!;
    }

    [Fact]
    public async Task AllCells_DeriveFourKinds_AndSkipCrowdTermAndFrozenChapters()
    {
        var cells = await Cells(_producerId);

        cells.Where(c => c.Kind == BibleWorkCellKind.ArtistDesign).Select(c => c.EntryId)
            .Should().BeEquivalentTo(new[] { _goku.Id, _village.Id });
        cells.Should().ContainSingle(c => c.Kind == BibleWorkCellKind.EditorLock)
            .Which.Should().Match<BibleWorkCellDto>(c => c.EntryId == _staff.Id
                && c.ConceptArtistUserId == _editorWhoDrewId && c.ConceptEventId != null);
        cells.Should().ContainSingle(c => c.Kind == BibleWorkCellKind.WriterComplete)
            .Which.EntryId.Should().Be(_bulma.Id);
        cells.Select(c => c.EntryId).Should().NotContain(new Guid?[] { _crowd.Id, _term.Id });

        var gateBlock = cells.Should().ContainSingle(c => c.Kind == BibleWorkCellKind.GateBlock,
            "chỉ Ch1 Tiền sản xuất bị chặn; Ch2 đã đóng băng").Subject;
        gateBlock.ChapterId.Should().Be(_ch1.Id);
        gateBlock.BlockerCount.Should().BeGreaterThan(0);
        gateBlock.IsMine.Should().BeFalse("plan 18 Q-d: GateBlock chỉ để xem");

        cells.Single(c => c.EntryId == _goku.Id).WaitingChapterNumbers.Should().Equal(1m);
        cells.Select(c => c.Kind).First().Should().Be(BibleWorkCellKind.ArtistDesign);
        cells.First().EntryId.Should().Be(_village.Id, "bản cần vẽ lại lên đầu");
        cells.Should().OnlyContain(c => !c.IsMine, "Producer không giữ vai chuyên môn trong Series");
    }

    [Fact]
    public async Task MineOnly_FiltersByCallerSeriesRole()
    {
        (await Cells(_artistId, mine: true)).Should().OnlyContain(c => c.Kind == BibleWorkCellKind.ArtistDesign)
            .And.HaveCount(2);
        (await Cells(_editorId, mine: true)).Should().ContainSingle()
            .Which.Kind.Should().Be(BibleWorkCellKind.EditorLock);
        (await Cells(_writerId, mine: true)).Should().ContainSingle()
            .Which.Kind.Should().Be(BibleWorkCellKind.WriterComplete);
        (await Cells(_producerId, mine: true)).Should().BeEmpty();
    }

    [Fact]
    public async Task EditorWhoDrewConcept_DoesNotOwnEditorLock_UnlessSoloReviewAllowed()
    {
        (await Cells(_editorWhoDrewId, mine: true)).Should().BeEmpty("Q20: người vẽ không tự khoá Canon");

        _series.SetAllowSoloCreatorReview(true);
        await _db.SaveChangesAsync();

        (await Cells(_editorWhoDrewId, mine: true)).Should().ContainSingle()
            .Which.Kind.Should().Be(BibleWorkCellKind.EditorLock);
    }

    [Fact]
    public async Task EditorWhoUsedAiModelSheet_DoesNotOwnEditorLock_EvenWhenAiEnabled()
    {
        var staffRev = _staff.Revisions.Single();
        staffRev.SubmitConcept(_editorWhoDrewId, "https://r2/staff-ai.png", null, "sha-ai");
        var draft = PanelForge.Domain.Entities.Ai.AiImageDraft.CreateForBibleEntry(
            _studio.Id, _series.Id, _staff.Id, _editorWhoDrewId, null, "prompt", "tpl", "[]", "[]", null, "p", "m");
        draft.Start(null);
        draft.MarkReady(Guid.NewGuid(), "sha-ai", "p", "m");
        draft.MarkUsedForBible(staffRev.Id, _editorWhoDrewId);
        _db.AiImageDrafts.Add(draft);
        await _db.SaveChangesAsync();

        (await Cells(_editorWhoDrewId, mine: true)).Should().BeEmpty("Series tắt AI thì vẫn theo BR-06");

        _series.SetAiImageLevel(AiImageLevel.DraftPerStep);
        await _db.SaveChangesAsync();

        (await Cells(_editorWhoDrewId, mine: true)).Should().BeEmpty("BR-06 áp dụng cả với Model Sheet AI");
        (await Cells(_editorId, mine: true)).Should().ContainSingle()
            .Which.Kind.Should().Be(BibleWorkCellKind.EditorLock);
    }

    [Fact]
    public async Task DesignQueue_StaysArtistDesignPlusConceptSubmitted()
    {
        var queue = (await new GetBibleDesignQueueQueryHandler(_db)
            .Handle(new GetBibleDesignQueueQuery(_series.Id), default)).Value!;
        var cells = await Cells(_producerId);

        queue.Select(q => q.RevisionId).Should().BeEquivalentTo(cells
            .Where(c => c.Kind is BibleWorkCellKind.ArtistDesign or BibleWorkCellKind.EditorLock)
            .Select(c => c.RevisionId));
        // D4 (BSC-3): mục chặn Ch1 (Draft) lên trước các mục chưa chặn chương nào (ReworkRequired, ConceptSubmitted)
        queue.Select(q => q.Status).Should().Equal(
            BibleRevisionStatus.Draft, BibleRevisionStatus.ReworkRequired, BibleRevisionStatus.ConceptSubmitted);
        queue.Should().NotContain(q => q.IsStub);
    }

    [Fact]
    public async Task DesignQueue_ReturnsWaitingChapterDue_MatchingWorkCell()
    {
        var due = new DateOnly(2027, 1, 15);
        _ch1.UpdateDetails(_ch1.Title, due);
        await _db.SaveChangesAsync();

        var queue = (await new GetBibleDesignQueueQueryHandler(_db)
            .Handle(new GetBibleDesignQueueQuery(_series.Id), default)).Value!;
        var cells = await Cells(_producerId);

        var gokuQueue = queue.Single(q => q.EntryId == _goku.Id);
        gokuQueue.EarliestWaitingDueDate.Should().Be(due, "Q-c: Editor thấy hạn chương đang chờ khi giao người vẽ");
        gokuQueue.EarliestWaitingDueDate.Should()
            .Be(cells.Single(c => c.EntryId == _goku.Id).EarliestWaitingDueDate);
        queue.Single(q => q.EntryId == _staff.Id).EarliestWaitingDueDate.Should()
            .BeNull("chưa chương nào chờ mục này");
    }

    [Fact]
    public async Task MyWork_ReturnsStudioWithOnlyBibleWork_AndMatchesSeriesCells()
    {
        var handler = new GetMyWorkQueryHandler(_db);

        var artist = (await handler.Handle(new GetMyWorkQuery(_artistId), default)).Value!;
        var studio = artist.Should().ContainSingle("Artist chỉ có việc Bible vẫn thấy Studio").Subject;
        studio.Lots.Should().BeEmpty();
        studio.BibleCells!.Select(c => c.RevisionId)
            .Should().BeEquivalentTo((await Cells(_artistId, mine: true)).Select(c => c.RevisionId));

        var editor = (await handler.Handle(new GetMyWorkQuery(_editorId), default)).Value!;
        editor.Single().BibleCells.Should().ContainSingle(c => c.Kind == BibleWorkCellKind.EditorLock);

        (await handler.Handle(new GetMyWorkQuery(_editorWhoDrewId), default)).Value!
            .Should().BeEmpty("Editor đã vẽ concept không có việc khoá, không còn việc nào khác");
        (await handler.Handle(new GetMyWorkQuery(_producerId), default)).Value!
            .Should().BeEmpty("GateBlock không vào Việc của tôi của Producer");
    }

    [Fact]
    public async Task MyWork_WriterScriptChapters_SkipChaptersPastPreProduction()
    {
        // Dữ liệu cũ: chương đã vào sản xuất nhưng cờ khoá kịch bản chưa bật. Kịch bản đó không còn là việc của Writer.
        var legacy = Chapter.Create(_series.Id, 3, "Ch3");
        typeof(Chapter).GetProperty(nameof(Chapter.Status))!.SetValue(legacy, ChapterStatus.InProduction);
        _db.Chapters.Add(legacy);
        await _db.SaveChangesAsync();

        var writer = (await new GetMyWorkQueryHandler(_db).Handle(new GetMyWorkQuery(_writerId), default)).Value!;

        writer.Single().ScriptChapters!.Select(c => c.ChapterId).Should().Equal(_ch1.Id);
    }
}
