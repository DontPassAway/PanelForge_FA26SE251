using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Chapters.Queries.GetChapterCast;
using PanelForge.Application.Features.Chapters.Services;
using PanelForge.Application.Features.ScriptLines.Commands.RestoreScriptVersion;
using PanelForge.Application.Features.ScriptLines.Commands.SaveChapterScript;
using PanelForge.Application.Features.ScriptLines.Models;
using PanelForge.Application.Features.ScriptVersions;
using PanelForge.Domain.Entities.Assets;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.Infrastructure.Services;
using PanelForge.UnitTests.Common;
using Xunit;
using DomainSeries = PanelForge.Domain.Entities.Content.Series;

namespace PanelForge.UnitTests.Application.ScriptLines;

public class SaveChapterScriptTests
{
    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    private readonly Mock<IWorkspaceAuthorizationService> _auth = new();
    private readonly Mock<IPageRepository> _pages = new();
    private readonly Mock<IChapterCastGate> _castGate = new();
    private readonly ChapterCastService _castService;
    private readonly StudioWorkspace _studio;
    private readonly DomainSeries _series;
    private readonly Chapter _chapter;

    private readonly Guid _writerId = Guid.NewGuid();
    private readonly Guid _producerId = Guid.NewGuid();

    public SaveChapterScriptTests()
    {
        _studio = StudioWorkspace.Create("Studio SCR-14", _producerId);
        _db.StudioWorkspaces.Add(_studio);

        _series = DomainSeries.Create(_studio.Id, "Manga Test", ReadingDirection.RightToLeft);
        _db.Series.Add(_series);

        _chapter = Chapter.Create(_series.Id, 1, "Chương 1");
        _db.Chapters.Add(_chapter);


        var resolver = new ChapterCastInheritanceResolver(_db);
        _castService = new ChapterCastService(_db, resolver);

        _db.SaveChanges();

        _auth.Setup(a => a.GetMemberRoleAsync(_writerId, _studio.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(WorkspaceRole.Writer);
        _auth.Setup(a => a.GetSeriesMemberRoleAsync(_writerId, It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(WorkspaceRole.Writer);
        _auth.Setup(a => a.GetMemberRoleAsync(_producerId, _studio.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(WorkspaceRole.Producer);
        _auth.Setup(a => a.GetSeriesMemberRoleAsync(_producerId, It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(WorkspaceRole.Producer);

        _castGate.Setup(g => g.EvaluateSubmitAsync(_chapter.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ChapterCastSubmitGateDto(true, []));
    }

    private SaveChapterScriptCommandHandler CreateSaveHandler(IUnitOfWork? uow = null) =>
        new(_db, _auth.Object, _pages.Object, _castService, uow ?? new PassThroughUnitOfWork());

    private SubmitChapterScriptCommandHandler CreateSubmitHandler(IChapterCastGate? gate = null, IUnitOfWork? uow = null) =>
        new(_db, _auth.Object, _pages.Object, _castService, gate ?? _castGate.Object, uow ?? new PassThroughUnitOfWork());

    [Fact]
    public async Task SaveChapterScript_FullSave_CreatesVersion()
    {
        var body = new ChapterScriptBody(
            ExpectedRevisionId: null,
            Pages:
            [
                new ScriptTreePage(
                    Id: null,
                    Number: 1,
                    Panels:
                    [
                        new ScriptTreePanel(
                            Id: null,
                            Number: 1,
                            Direction: "Toàn cảnh góc rộng.",
                            CastRevisions: null,
                            Lines:
                            [
                                new ScriptTreeLine(null, ScriptLineKind.Action, null, "Minh bước vào quán trọ.")
                            ])
                    ])
            ]);

        var handler = CreateSaveHandler();
        var result = await handler.Handle(new SaveChapterScriptCommand(_chapter.Id, _writerId, body), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Created.Should().BeTrue();
        result.Value.VersionNumber.Should().Be(1);
        result.Value.RevisionId.Should().NotBeEmpty();
        result.Value.Warnings.Should().BeEmpty();

        var pagesInDb = await _db.Pages.Where(p => p.ChapterId == _chapter.Id).ToListAsync();
        pagesInDb.Should().HaveCount(1);
        var panelsInDb = await _db.Panels.Where(p => p.PageId == pagesInDb[0].Id).ToListAsync();
        panelsInDb.Should().HaveCount(1);
        panelsInDb[0].Direction.Should().Be("Toàn cảnh góc rộng.");

        var linesInDb = await _db.ScriptLines.Where(l => l.PanelId == panelsInDb[0].Id).ToListAsync();
        linesInDb.Should().HaveCount(1);
        linesInDb[0].Text.Should().Be("Minh bước vào quán trọ.");
        linesInDb[0].Kind.Should().Be(ScriptLineKind.Action);

        var versionInDb = await _db.ScriptVersions.FirstOrDefaultAsync(v => v.Id == result.Value.RevisionId);
        versionInDb.Should().NotBeNull();
        versionInDb!.VersionNumber.Should().Be(1);
    }

    [Fact]
    public async Task SaveChapterScript_OnGridChapter_GeneratesCellsForNewPages()
    {
        // Chương đã dùng lưới (có ô cấp chương) nhưng chưa có trang
        var pipeline = PipelineDefinition.Create(_studio.Id, "Pipeline", seriesId: _series.Id);
        var pencil = pipeline.InsertStage("Pencil", null, null, null, WorkspaceRole.Artist, false, null);
        var review = pipeline.InsertStage("Review", null, null, null, WorkspaceRole.Editor, true, null);
        _series.SetPipelineDefinition(pipeline.Id);
        _db.PipelineDefinitions.Add(pipeline);
        _db.StageTasks.Add(StageTask.Create(_series.Id, _chapter.Id, review.Id, null));
        await _db.SaveChangesAsync();

        var body = new ChapterScriptBody(null,
        [
            new ScriptTreePage(null, 1, [new ScriptTreePanel(null, 1, "Toàn cảnh.", null, [new ScriptTreeLine(null, ScriptLineKind.Action, null, "Mở đầu.")])]),
            new ScriptTreePage(null, 2, [new ScriptTreePanel(null, 1, "Cận cảnh.", null, [new ScriptTreeLine(null, ScriptLineKind.Action, null, "Tiếp.")])]),
        ]);

        var result = await CreateSaveHandler().Handle(new SaveChapterScriptCommand(_chapter.Id, _writerId, body), default);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        (await _db.StageTasks.CountAsync(t => t.PipelineStageId == pencil.Id && t.PageId != null))
            .Should().Be(2, "mỗi trang kịch bản vừa tạo có ngay ô Pencil, Producer khỏi bấm Sinh / Đồng bộ");
    }

    [Fact]
    public async Task SaveChapterScript_LineNarrationMode_SavedAndVersioned()
    {
        // TASK-442: chế độ kể từng dòng (Flashback) phải được lưu, tạo phiên bản mới, và null = giữ nguyên
        var lineId = Guid.NewGuid();
        ChapterScriptBody Body(Guid? expected, NarrationMode? mode) => new(expected,
            [new ScriptTreePage(null, 1, [new ScriptTreePanel(null, 1, "Sân nhà.", null,
                [new ScriptTreeLine(lineId, ScriptLineKind.Action, null, "Ông lão tưới cây.", NarrationMode: mode)])])]);
        var handler = CreateSaveHandler();

        var v1 = await handler.Handle(new SaveChapterScriptCommand(_chapter.Id, _writerId, Body(null, null)), default);
        v1.IsSuccess.Should().BeTrue(v1.ErrorMessage);
        (await _db.ScriptLines.SingleAsync(l => l.Id == lineId)).NarrationMode.Should().Be(NarrationMode.Present);

        var v2 = await handler.Handle(new SaveChapterScriptCommand(_chapter.Id, _writerId, Body(v1.Value.RevisionId, NarrationMode.Flashback)), default);
        v2.IsSuccess.Should().BeTrue(v2.ErrorMessage);
        v2.Value.Created.Should().BeTrue("chỉ đổi chế độ kể cũng là nội dung mới");
        (await _db.ScriptLines.SingleAsync(l => l.Id == lineId)).NarrationMode.Should().Be(NarrationMode.Flashback);

        var v3 = await handler.Handle(new SaveChapterScriptCommand(_chapter.Id, _writerId, Body(v2.Value.RevisionId, null)), default);
        v3.IsSuccess.Should().BeTrue(v3.ErrorMessage);
        v3.Value.Created.Should().BeFalse();
        (await _db.ScriptLines.SingleAsync(l => l.Id == lineId)).NarrationMode.Should().Be(NarrationMode.Flashback);
    }

    [Fact]
    public async Task SaveChapterScript_SameContent_NoNewVersion()
    {
        var body = new ChapterScriptBody(
            ExpectedRevisionId: null,
            Pages:
            [
                new ScriptTreePage(
                    Id: null,
                    Number: 1,
                    Panels:
                    [
                        new ScriptTreePanel(
                            Id: null,
                            Number: 1,
                            Direction: "Toàn cảnh.",
                            Lines:
                            [
                                new ScriptTreeLine(null, ScriptLineKind.Action, null, "Trời bắt đầu đổ mưa.")
                            ])
                    ])
            ]);

        var handler = CreateSaveHandler();
        var firstResult = await handler.Handle(new SaveChapterScriptCommand(_chapter.Id, _writerId, body), default);
        firstResult.IsSuccess.Should().BeTrue();
        firstResult.Value.Created.Should().BeTrue();

        var secondBody = new ChapterScriptBody(
            ExpectedRevisionId: firstResult.Value.RevisionId,
            Pages: body.Pages);

        var secondResult = await handler.Handle(new SaveChapterScriptCommand(_chapter.Id, _writerId, secondBody), default);
        secondResult.IsSuccess.Should().BeTrue();
        secondResult.Value.Created.Should().BeFalse();
        secondResult.Value.RevisionId.Should().Be(firstResult.Value.RevisionId);
        secondResult.Value.VersionNumber.Should().Be(firstResult.Value.VersionNumber);

        var allVersions = await _db.ScriptVersions.Where(v => v.ChapterId == _chapter.Id).ToListAsync();
        allVersions.Should().HaveCount(1);
    }

    [Fact]
    public async Task SaveChapterScript_With101Pages_IsPageLimitConflict()
    {
        var body = new ChapterScriptBody(
            ExpectedRevisionId: null,
            Pages: Enumerable.Range(1, 101).Select(n => new ScriptTreePage(null, n)).ToList());

        var result = await CreateSaveHandler().Handle(new SaveChapterScriptCommand(_chapter.Id, _writerId, body), default);

        result.ErrorCode.Should().Be(ResultErrorCodes.ChapterPageLimit);
        _db.Pages.Should().BeEmpty();
    }

    [Fact]
    public async Task SaveChapterScript_StaleExpectedRevisionId_Returns409Conflict()
    {
        var body = new ChapterScriptBody(
            ExpectedRevisionId: Guid.NewGuid(),
            Pages:
            [
                new ScriptTreePage(null, 1, [new ScriptTreePanel(null, 1, "Góc cận.", Lines: [new ScriptTreeLine(null, ScriptLineKind.Action, null, "Hành động.")])])
            ]);

        var handler = CreateSaveHandler();
        var result = await handler.Handle(new SaveChapterScriptCommand(_chapter.Id, _writerId, body), default);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(ResultErrorCodes.StaleData);
        result.ErrorMessage.Should().Contain("phiên bản khác");
    }

    [Fact]
    public async Task SaveChapterScript_ProducerUser_Returns403Forbidden()
    {
        var body = new ChapterScriptBody(
            ExpectedRevisionId: null,
            Pages:
            [
                new ScriptTreePage(null, 1, [new ScriptTreePanel(null, 1, "Góc xa.", Lines: [new ScriptTreeLine(null, ScriptLineKind.Action, null, "Hành động.")])])
            ]);

        var handler = CreateSaveHandler();
        var result = await handler.Handle(new SaveChapterScriptCommand(_chapter.Id, _producerId, body), default);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
    }

    [Fact]
    public async Task SaveChapterScript_RefsOnDialogue_Returns400BadRequest_AndRollsBack()
    {
        var body = new ChapterScriptBody(
            ExpectedRevisionId: null,
            Pages:
            [
                new ScriptTreePage(
                    null, 1,
                    [
                        new ScriptTreePanel(
                            null, 1, "Trung cảnh.", null,
                            [
                                new ScriptTreeLine(
                                    null,
                                    ScriptLineKind.Dialogue,
                                    "Minh",
                                    "Chào bạn!",
                                    [new ScriptLineRefInput("Minh")])
                            ])
                    ])
            ]);

        var handler = CreateSaveHandler();
        var result = await handler.Handle(new SaveChapterScriptCommand(_chapter.Id, _writerId, body), default);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(ResultErrorCodes.Validation);
        result.ErrorMessage.Should().Contain("Chỉ cho phép gắn tham chiếu Series Bible trên dòng Action, Narration hoặc Sfx");

        var pagesInDb = await _db.Pages.Where(p => p.ChapterId == _chapter.Id).ToListAsync();
        pagesInDb.Should().BeEmpty();
        var linesInDb = await _db.ScriptLines.Where(l => l.ChapterId == _chapter.Id).ToListAsync();
        linesInDb.Should().BeEmpty();
    }

    [Fact]
    public async Task SaveChapterScript_PanelWithArtwork_KeptWithWarning()
    {
        var page = Page.CreateNew(_chapter.Id, 1, LayoutFormat.StandardPage, 1200, 1800, 300);
        var panel1 = Panel.Create(page.Id, 1, 1, "0,0,600,900");
        var panel2 = Panel.Create(page.Id, 2, 2, "600,0,600,900");
        _db.Pages.Add(page);
        _db.Panels.AddRange(panel1, panel2);

        var artwork = AssetReference.Create(
            Guid.NewGuid(), _studio.Id, _chapter.Id, page.Id, Guid.NewGuid(), 1, "artwork", "panel2_lineart.png", _writerId, panel2.Id);
        _db.AssetReferences.Add(artwork);
        await _db.SaveChangesAsync();

        var body = new ChapterScriptBody(
            ExpectedRevisionId: null,
            Pages:
            [
                new ScriptTreePage(
                    page.Id, 1,
                    [
                        new ScriptTreePanel(panel1.Id, 1, "Cận cảnh.", null, [new ScriptTreeLine(null, ScriptLineKind.Action, null, "Minh nhìn quanh.")])
                    ])
            ]);

        var handler = CreateSaveHandler();
        var result = await handler.Handle(new SaveChapterScriptCommand(_chapter.Id, _writerId, body), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Warnings.Should().Contain(w => w.Contains("Panel 2") && w.Contains("artwork") && w.Contains("giữ lại"));

        var panelsInDb = await _db.Panels.Where(p => p.PageId == page.Id).ToListAsync();
        panelsInDb.Should().Contain(p => p.Id == panel2.Id);
    }

    [Fact]
    public async Task SaveChapterScript_RemovingFirstPanel_PreservesRemainingPanelIdentity()
    {
        var page = Page.CreateNew(_chapter.Id, 1, LayoutFormat.StandardPage, 1200, 1800, 300);
        var removedPanel = Panel.Create(page.Id, 1, 1, "0,0,600,900");
        var remainingPanel = Panel.Create(page.Id, 2, 2, "600,0,600,900", direction: "Khung cần giữ");
        var remainingLine = ScriptLine.Create(
            _chapter.Id,
            1,
            null,
            null,
            Guid.NewGuid(),
            NarrationMode.Present,
            ScriptLineKind.Action,
            null,
            "Nội dung của panel thứ hai");
        remainingLine.AssignToPanel(remainingPanel.Id);
        _db.Pages.Add(page);
        _db.Panels.AddRange(removedPanel, remainingPanel);
        _db.ScriptLines.Add(remainingLine);
        await _db.SaveChangesAsync();

        var body = new ChapterScriptBody(
            ExpectedRevisionId: null,
            Pages:
            [
                new ScriptTreePage(
                    page.Id,
                    1,
                    [
                        new ScriptTreePanel(
                            remainingPanel.Id,
                            1,
                            "Khung cần giữ",
                            null,
                            [new ScriptTreeLine(remainingLine.Id, ScriptLineKind.Action, null, "Nội dung của panel thứ hai")])
                    ])
            ]);

        var result = await CreateSaveHandler().Handle(
            new SaveChapterScriptCommand(_chapter.Id, _writerId, body),
            default);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var panelsInDb = await _db.Panels.Where(p => p.PageId == page.Id).ToListAsync();
        panelsInDb.Should().ContainSingle();
        panelsInDb[0].Id.Should().Be(remainingPanel.Id);
        panelsInDb[0].PanelNumber.Should().Be(1);
        (await _db.ScriptLines.SingleAsync(l => l.Id == remainingLine.Id)).PanelId
            .Should().Be(remainingPanel.Id);
    }

    [Fact]
    public async Task SubmitChapterScript_WithBlocker_SucceedsWithWarning_AllowsSubmitBeforeBibleCompleted()
    {
        var mockGate = new Mock<IChapterCastGate>();
        mockGate.Setup(g => g.EvaluateSubmitAsync(_chapter.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ChapterCastSubmitGateDto(
                false,
                [new ChapterCastBlockerDto(Guid.NewGuid(), "Kiếm Thần", null, "Chưa duyệt thiết kế.")]));

        var trackingUow = new TrackingTestUnitOfWork();
        var handler = CreateSubmitHandler(gate: mockGate.Object, uow: trackingUow);

        var body = new ChapterScriptBody(
            ExpectedRevisionId: null,
            Pages:
            [
                new ScriptTreePage(null, 1, [new ScriptTreePanel(null, 1, "Toàn cảnh.", null, [new ScriptTreeLine(null, ScriptLineKind.Action, null, "Xuất hiện.")])])
            ]);

        var result = await handler.Handle(new SubmitChapterScriptCommand(_chapter.Id, _writerId, body), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Warnings.Should().Contain(w => w.Contains("Kiếm Thần: Chưa duyệt thiết kế."));
        result.Value.Chapter.ScriptStatus.Should().Be(ScriptStatus.InReview);

        var refreshedChapter = await _db.Chapters.FirstAsync(c => c.Id == _chapter.Id);
        refreshedChapter.ScriptStatus.Should().Be(ScriptStatus.InReview);
        refreshedChapter.LastSubmittedVersionId.Should().Be(result.Value.RevisionId);
    }

    [Fact]
    public async Task SubmitChapterScript_Ok_ChangesStatus()
    {
        var body = new ChapterScriptBody(
            ExpectedRevisionId: null,
            Pages:
            [
                new ScriptTreePage(null, 1, [new ScriptTreePanel(null, 1, "Toàn cảnh.", null, [new ScriptTreeLine(null, ScriptLineKind.Action, null, "Một ngày mới bắt đầu.")])])
            ]);

        var handler = CreateSubmitHandler();
        var result = await handler.Handle(new SubmitChapterScriptCommand(_chapter.Id, _writerId, body), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Chapter.ScriptStatus.Should().Be(ScriptStatus.InReview);
        result.Value.Chapter.LastSubmittedVersionId.Should().Be(result.Value.RevisionId);

        var refreshedChapter = await _db.Chapters.FirstAsync(c => c.Id == _chapter.Id);
        refreshedChapter.ScriptStatus.Should().Be(ScriptStatus.InReview);
        refreshedChapter.LastSubmittedVersionId.Should().Be(result.Value.RevisionId);
        refreshedChapter.ScriptSubmittedAt.Should().NotBeNull();
    }

    private async Task<List<Notification>> SubmitTwiceAsync(TimeSpan ageOfFirstNotification)
    {
        _db.WorkspaceMembers.Add(WorkspaceMember.Create(_studio.Id, _producerId, WorkspaceRole.Producer));
        await _db.SaveChangesAsync();
        var first = await CreateSubmitHandler().Handle(new SubmitChapterScriptCommand(_chapter.Id, _writerId, OnePanel(null, "Bản một")), default);
        first.IsSuccess.Should().BeTrue();
        foreach (var n in _db.Notifications) n.CreatedAt -= ageOfFirstNotification;
        await _db.SaveChangesAsync();

        var second = await CreateSubmitHandler().Handle(
            new SubmitChapterScriptCommand(_chapter.Id, _writerId, OnePanel(first.Value!.RevisionId, "Bản hai")), default);
        second.IsSuccess.Should().BeTrue();
        return await _db.Notifications.Where(n => n.UserId == _producerId).OrderBy(n => n.CreatedAt).ToListAsync();
    }

    [Fact]
    public async Task SubmitTwice_WithinFiveMinutes_RefreshesOneNotification_WithResubmitText()
    {
        var notes = await SubmitTwiceAsync(TimeSpan.FromMinutes(1));

        notes.Should().ContainSingle();
        notes[0].Title.Should().Be("Writer đã cập nhật bản gửi duyệt Chương 1");
        notes[0].ReadAt.Should().BeNull();
        notes[0].CreatedAt.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromSeconds(30));
    }

    [Fact]
    public async Task SubmitTwice_OutsideFiveMinutes_CreatesTwoNotifications()
    {
        var notes = await SubmitTwiceAsync(TimeSpan.FromMinutes(6));

        notes.Select(n => n.Title).Should().Equal(
            "Kịch bản Chương 1 chờ duyệt", "Writer đã cập nhật bản gửi duyệt Chương 1");
    }

    private static ChapterScriptBody OnePanel(Guid? expected, string text) => new(expected,
        [new ScriptTreePage(null, 1, [new ScriptTreePanel(null, 1, null, null,
            [new ScriptTreeLine(null, ScriptLineKind.Action, null, text)])])]);

    [Fact]
    public async Task Restore_CreatesRestoreVersion_AndKeepsCommentsOnTheirVersions()
    {
        var v1 = (await CreateSaveHandler().Handle(new SaveChapterScriptCommand(_chapter.Id, _writerId, OnePanel(null, "Bản một")), default)).Value!;
        var editorId = Guid.NewGuid();
        var fixedComment = ScriptComment.Create(_chapter.Id, null, null, "Sửa câu này", editorId, v1.RevisionId);
        var openComment = ScriptComment.Create(_chapter.Id, null, null, "Xem lại cảnh", editorId, v1.RevisionId);
        fixedComment.Close(_writerId, ScriptCommentResolution.Fixed, null, v1.RevisionId);
        _db.ScriptComments.AddRange(fixedComment, openComment);
        await _db.SaveChangesAsync();
        var v2 = (await CreateSaveHandler().Handle(new SaveChapterScriptCommand(_chapter.Id, _writerId, OnePanel(v1.RevisionId, "Bản hai")), default)).Value!;

        var restored = await new RestoreScriptVersionCommandHandler(_db, _auth.Object, _pages.Object, _castService, new PassThroughUnitOfWork())
            .Handle(new RestoreScriptVersionCommand(_chapter.Id, v1.RevisionId, _writerId, v2.RevisionId), default);

        restored.IsSuccess.Should().BeTrue(restored.ErrorMessage);
        var v3 = await _db.ScriptVersions.AsNoTracking().FirstAsync(v => v.Id == restored.Value!.RevisionId);
        v3.VersionNumber.Should().Be(3);
        v3.Source.Should().Be(ScriptVersionSource.Restore);
        v3.RestoredFromVersionId.Should().Be(v1.RevisionId);

        var comments = await _db.ScriptComments.AsNoTracking().ToListAsync();
        comments.Should().OnlyContain(c => c.ScriptVersionId == v1.RevisionId);
        comments.Single(c => c.Id == fixedComment.Id).Status.Should().Be(ScriptCommentStatus.Resolved);
        comments.Single(c => c.Id == openComment.Id).Status.Should().Be(ScriptCommentStatus.Open);

        var history = (await new ScriptVersionQueryHandlers(_db, _auth.Object)
            .Handle(new GetScriptVersionsQuery(_chapter.Id, _writerId), default)).Value!;
        history.Select(v => v.Source).Should().Equal(ScriptVersionSource.Restore, ScriptVersionSource.Save, ScriptVersionSource.Save);
        history[0].RestoredFromVersionNumber.Should().Be(1);
        history[2].OpenCommentCount.Should().Be(1);
        history[2].ResolvedCommentCount.Should().Be(1);
        history[0].OpenCommentCount.Should().Be(0);
    }

    private sealed class TrackingTestUnitOfWork : IUnitOfWork
    {
        public bool RolledBack { get; private set; }

        public async Task<TResult> ExecuteInTransactionAsync<TResult>(
            Func<CancellationToken, Task<TResult>> operation,
            CancellationToken cancellationToken = default)
        {
            try
            {
                return await operation(cancellationToken);
            }
            catch
            {
                RolledBack = true;
                throw;
            }
        }
    }
}
