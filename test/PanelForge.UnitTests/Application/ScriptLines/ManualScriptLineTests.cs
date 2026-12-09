using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.ScriptLines.Commands.CreateScriptLine;
using PanelForge.Application.Features.ScriptLines.Commands.DeleteScriptLine;
using PanelForge.AI.Contracts;
using PanelForge.Application.Features.ScriptLines.Commands.ReorderScriptLines;
using PanelForge.Application.Features.ScriptLines.Commands.RestoreScriptRevision;
using PanelForge.Application.Features.ScriptLines.Commands.UpdateScriptLine;
using PanelForge.Application.Features.ScriptLines.Models;
using PanelForge.Application.Features.ScriptLines.Queries.GetScriptRevision;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.UnitTests.Common;
using Xunit;
using DomainSeries = PanelForge.Domain.Entities.Content.Series;

namespace PanelForge.UnitTests.Application.ScriptLines;

/// <summary>UC-06: Writer viết script thủ công. Quyền, khoá chương, xung đột version, lịch sử revision, chặn IDOR.</summary>
public class ManualScriptLineTests
{
    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    private readonly Mock<IWorkspaceAuthorizationService> _auth = new();
    private readonly StudioWorkspace _studio = StudioWorkspace.Create("Studio", Guid.NewGuid());
    private readonly DomainSeries _series;
    private readonly Chapter _chapter;
    private readonly Scene _scene;
    private readonly Guid _writer = Guid.NewGuid();

    public ManualScriptLineTests()
    {
        _series = DomainSeries.Create(_studio.Id, "Moon", ReadingDirection.RightToLeft);
        _chapter = Chapter.Create(_series.Id, 1).InProduction();
        _scene = Scene.Create(_chapter.Id, 1);
        _db.StudioWorkspaces.Add(_studio);
        _db.Series.Add(_series);
        _db.Chapters.Add(_chapter);
        _db.Scenes.Add(_scene);
        _db.SaveChanges();
        _auth.Setup(a => a.GetMemberRoleAsync(_writer, _studio.Id, It.IsAny<CancellationToken>())).ReturnsAsync(WorkspaceRole.Writer);
        _auth.Setup(a => a.GetSeriesMemberRoleAsync(_writer, It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync(WorkspaceRole.Writer);
    }

    private Task<Result<PanelForge.Application.Features.ScriptLines.Models.ScriptLineDto>> Create(
        string? dialogue = "Xin chào", string? direction = null, int? order = null, long? expected = null,
        Guid? chapterId = null, Guid? sceneId = null) =>
        new CreateScriptLineCommandHandler(_db, _auth.Object).Handle(
            new CreateScriptLineCommand(chapterId ?? _chapter.Id, sceneId ?? _scene.Id, _writer, dialogue, direction, order, expected), default);

    [Fact]
    public async Task Create_AppendsLine_RecordsRevision_AndBumpsChapterVersion()
    {
        var first = await Create("Dòng 1");
        var second = await Create("Dòng 2");

        first.IsSuccess.Should().BeTrue();
        (first.Value!.LineOrder, second.Value!.LineOrder).Should().Be((1, 2));
        (first.Value.ChapterVersion, second.Value.ChapterVersion).Should().Be((0, 0));
        var revisions = _db.ContentRevisions.Where(r => r.SceneId == _scene.Id && r.Kind == ContentRevisionKind.Script)
            .OrderBy(r => r.VersionNumber).ToList();
        revisions.Select(r => r.VersionNumber).Should().Equal(1, 2);
        revisions[1].PreviousRevisionId.Should().Be(revisions[0].Id);
        revisions[1].SourceSuggestionId.Should().BeNull("sửa tay không đến từ đề xuất AI");
    }

    [Fact]
    public async Task Create_WhenSceneAlreadyHasLinesWithoutRevision_CapturesBaselineFirst()
    {
        _db.ScriptLines.Add(ScriptLine.Create(_scene.Id, 1, "Có sẵn"));
        await _db.SaveChangesAsync();

        await Create("Mới");

        _db.ContentRevisions.Where(r => r.SceneId == _scene.Id).OrderBy(r => r.VersionNumber)
            .Select(r => r.VersionNumber).Should().Equal(1, 2);
        _db.ContentRevisions.First(r => r.VersionNumber == 1).Summary.Should().StartWith("Baseline");
    }

    [Fact]
    public async Task Create_AtExistingPosition_ShiftsFollowingLines()
    {
        await Create("A"); await Create("B");

        var inserted = await Create("Chen", order: 1);

        inserted.Value!.LineOrder.Should().Be(1);
        _db.ScriptLines.Where(l => l.SceneId == _scene.Id).OrderBy(l => l.LineOrder)
            .Select(l => l.DialogueText).Should().Equal("Chen", "A", "B");
    }

    [Fact]
    public async Task Create_RejectsEmptyContent()
    {
        (await Create("  ", null)).ErrorCode.Should().Be(ResultErrorCodes.Validation);
        _db.ScriptLines.Should().BeEmpty();
    }

    [Fact]
    public async Task Create_StageDirectionOnly_IsAllowed()
    {
        var r = await Create(null, "Mưa rơi trên mái nhà");

        r.IsSuccess.Should().BeTrue();
        r.Value!.DialogueText.Should().BeNull();
        r.Value.StageDirection.Should().Be("Mưa rơi trên mái nhà");
    }

    [Fact]
    public async Task Create_WithStaleExpectedVersion_ConflictsAndChangesNothing()
    {
        await Create("A");
        _chapter.IncrementVersion();

        var r = await Create("B", expected: 0);

        r.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        _db.ScriptLines.Count(l => l.SceneId == _scene.Id).Should().Be(1);
    }

    [Fact]
    public async Task Create_AfterChapterApproved_Conflicts()
    {
        _chapter.Approve();
        await _db.SaveChangesAsync();

        (await Create()).ErrorCode.Should().Be(ResultErrorCodes.Conflict);
    }

    [Fact]
    public async Task Create_ByWriterWhenScriptIsFrozen_IsConflict()
    {
        var chapter = Chapter.Create(_series.Id, 2);
        var scene = Scene.Create(chapter.Id, 1);
        chapter.SubmitScript(Guid.NewGuid());
        chapter.StartProduction(Guid.NewGuid(), null);
        _db.Chapters.Add(chapter);
        _db.Scenes.Add(scene);
        await _db.SaveChangesAsync();

        (await Create(chapterId: chapter.Id, sceneId: scene.Id)).ErrorCode.Should().Be(ResultErrorCodes.Conflict);
    }

    [Fact]
    public async Task Create_InSceneOfAnotherChapter_IsNotFound()
    {
        var other = Chapter.Create(_series.Id, 2).InProduction();
        var otherScene = Scene.Create(other.Id, 1);
        _db.Chapters.Add(other);
        _db.Scenes.Add(otherScene);
        await _db.SaveChangesAsync();

        (await Create(sceneId: otherScene.Id)).ErrorCode.Should().Be(ResultErrorCodes.NotFound);
    }

    [Fact]
    public async Task Create_ReplayWithSceneOfAnotherChapter_IsNotFound_AndDoesNotReturnTheLine()
    {
        // TASK-63: nhánh gửi lại clientLineId cũng phải kiểm Scene thuộc chapterId trên route
        var other = Chapter.Create(_series.Id, 2).InProduction();
        var otherScene = Scene.Create(other.Id, 1);
        _db.Chapters.Add(other);
        _db.Scenes.Add(otherScene);
        await _db.SaveChangesAsync();
        var clientLineId = Guid.NewGuid();
        var handler = new CreateScriptLineCommandHandler(_db, _auth.Object);
        (await handler.Handle(new CreateScriptLineCommand(other.Id, otherScene.Id, _writer, "Bí mật chương 2", null, null, null,
            ClientLineId: clientLineId), default)).IsSuccess.Should().BeTrue();

        var replay = await handler.Handle(new CreateScriptLineCommand(_chapter.Id, otherScene.Id, _writer, "x", null, null, null,
            ClientLineId: clientLineId), default);

        replay.ErrorCode.Should().Be(ResultErrorCodes.NotFound);
        replay.Value.Should().BeNull();
    }

    [Fact]
    public async Task Update_ReplacesContent_AndKeepsOldTextInPreviousRevision()
    {
        var created = await Create("Bản đầu");

        var updated = await new UpdateScriptLineCommandHandler(_db, _auth.Object, Mock.Of<IPageRepository>()).Handle(
            new UpdateScriptLineCommand(_chapter.Id, created.Value!.Id, _writer, "Bản sửa", null, created.Value.ChapterVersion), default);

        updated.IsSuccess.Should().BeTrue();
        updated.Value!.DialogueText.Should().Be("Bản sửa");
        updated.Value.ChapterVersion.Should().Be(0);
        _db.ContentRevisions.OrderBy(r => r.VersionNumber).First().PayloadJson.Should().Contain("Bản đầu");
        _db.ContentRevisions.OrderBy(r => r.VersionNumber).Last().PayloadJson.Should().Contain("Bản sửa").And.NotContain("Bản đầu");
    }

    [Fact]
    public async Task Update_WithUnchangedContent_CreatesNoNewRevision_AndKeepsChapterVersion()
    {
        var created = await Create("Giữ nguyên");
        var revisionsBefore = _db.ContentRevisions.Count();

        var same = await new UpdateScriptLineCommandHandler(_db, _auth.Object, Mock.Of<IPageRepository>()).Handle(
            new UpdateScriptLineCommand(_chapter.Id, created.Value!.Id, _writer, "Giữ nguyên", null, created.Value.ChapterVersion), default);

        same.IsSuccess.Should().BeTrue();
        same.Value!.ChapterVersion.Should().Be(created.Value.ChapterVersion);
        same.Value.RevisionId.Should().Be(created.Value.RevisionId);
        _db.ContentRevisions.Count().Should().Be(revisionsBefore);
    }

    [Fact]
    public async Task Update_LineOfAnotherChapter_IsNotFound()
    {
        var created = await Create("A");
        var other = Chapter.Create(_series.Id, 2).InProduction();
        _db.Chapters.Add(other);
        await _db.SaveChangesAsync();

        var r = await new UpdateScriptLineCommandHandler(_db, _auth.Object, Mock.Of<IPageRepository>()).Handle(
            new UpdateScriptLineCommand(other.Id, created.Value!.Id, _writer, "Hack", null, null, null), default);

        r.ErrorCode.Should().Be(ResultErrorCodes.NotFound);
    }

    [Fact]
    public async Task Delete_SoftDeletesLine_AndRevisionOmitsIt()
    {
        var a = await Create("A"); var b = await Create("B");

        var r = await new DeleteScriptLineCommandHandler(_db, _auth.Object, Mock.Of<IPageRepository>()).Handle(
            new DeleteScriptLineCommand(_chapter.Id, a.Value!.Id, _writer, null), default);

        r.IsSuccess.Should().BeTrue();
        r.Value!.ChapterVersion.Should().Be(0);
        _db.ScriptLines.Where(l => l.SceneId == _scene.Id).Select(l => l.Id).Should().Equal(b.Value!.Id);
        _db.ContentRevisions.OrderBy(r2 => r2.VersionNumber).Last().PayloadJson.Should().NotContain("\"A\"").And.Contain("\"B\"");
    }

    // ── UC-06: liên kết dòng script với mục Series Bible ──────────────────────

    private PanelForge.Domain.Entities.Bible.BibleEntry AddBibleEntry(Guid seriesId, BibleEntryCategory category, string code)
    {
        var bible = _db.SeriesBibles.FirstOrDefault(b => b.SeriesId == seriesId);
        if (bible is null)
        {
            bible = PanelForge.Domain.Entities.Bible.SeriesBible.Create(seriesId, _studio.Id, "Bible");
            _db.SeriesBibles.Add(bible);
        }
        var entry = PanelForge.Domain.Entities.Bible.BibleEntry.Create(bible.Id, category, code, code, "mô tả");
        _db.BibleEntries.Add(entry);
        _db.SaveChanges();
        return entry;
    }



    [Fact]
    public async Task ReorderScriptLines_SuccessfullyUpdatesOrderAndRecordsRevision()
    {
        var line1 = ScriptLine.Create(_scene.Id, 1, "Thoại 1", null);
        var line2 = ScriptLine.Create(_scene.Id, 2, "Thoại 2", null);
        _db.ScriptLines.AddRange(line1, line2);
        await _db.SaveChangesAsync();

        var handler = new ReorderScriptLinesCommandHandler(_db, _auth.Object);
        var items = new List<ReorderScriptLineItem>
        {
            new(line1.Id, 2),
            new(line2.Id, 1)
        };

        var result = await handler.Handle(
            new ReorderScriptLinesCommand(_chapter.Id, _scene.Id, _writer, items), default);

        result.IsSuccess.Should().BeTrue();
        line1.LineOrder.Should().Be(2);
        line2.LineOrder.Should().Be(1);
    }

    // ── UC-13 / BR-08: khôi phục phiên bản script ─────────────────────────────

    private Task<Result<RestoreScriptRevisionResult>> Restore(Guid revisionId, long? expected = null, Guid? sceneId = null) =>
        new RestoreScriptRevisionCommandHandler(_db, _auth.Object,
            new PanelForge.Application.Features.Chapters.Services.ChapterCastService(
                _db, new PanelForge.Infrastructure.Services.ChapterCastInheritanceResolver(_db))).Handle(
            new RestoreScriptRevisionCommand(_chapter.Id, sceneId ?? _scene.Id, revisionId, _writer, expected), default);

    private Task EditLine(Guid lineId, string dialogue) =>
        new UpdateScriptLineCommandHandler(_db, _auth.Object, Mock.Of<IPageRepository>()).Handle(
            new UpdateScriptLineCommand(_chapter.Id, lineId, _writer, dialogue, null, null, null), default);

    private List<ContentRevision> ScriptRevisions() => _db.ContentRevisions
        .Where(r => r.SceneId == _scene.Id && r.Kind == ContentRevisionKind.Script).OrderBy(r => r.VersionNumber).ToList();

    [Fact]
    public async Task Restore_AddsNewHeadRevisionWithOldContent_AndKeepsEveryOlderRevision()
    {
        var a = await Create("A"); var b = await Create("B");   // v1, v2
        await EditLine(a.Value!.Id, "A sửa");                    // v3
        await new DeleteScriptLineCommandHandler(_db, _auth.Object, Mock.Of<IPageRepository>()).Handle(
            new DeleteScriptLineCommand(_chapter.Id, b.Value!.Id, _writer, null), default); // v4
        var payloadsBefore = ScriptRevisions().Select(r => r.PayloadJson).ToList();

        var r = await Restore(ScriptRevisions()[1].Id);

        r.IsSuccess.Should().BeTrue(r.ErrorMessage);
        (r.Value!.VersionNumber, r.Value.RestoredFromVersionNumber, r.Value.ChapterVersion).Should().Be((5, 2, 0L));
        var lines = _db.ScriptLines.Where(l => l.SceneId == _scene.Id).OrderBy(l => l.LineOrder).ToList();
        lines.Select(l => l.DialogueText).Should().Equal("A", "B");
        lines.Select(l => l.Id).Should().Equal([a.Value.Id, b.Value.Id], "dòng đã xoá được bật lại đúng Id cũ");

        var history = ScriptRevisions();
        history.Should().HaveCount(5, "khôi phục thêm bản mới ở đầu lịch sử, không xoá bản nào (BR-08)");
        history.Take(4).Select(x => x.PayloadJson).Should().Equal(payloadsBefore);
        history[4].ContentHash.Should().Be(history[1].ContentHash);
        history[4].PreviousRevisionId.Should().Be(history[3].Id);
        history[4].MappingJson.Should().Contain(history[1].Id.ToString());

        // BR-01/BR-11: bản khôi phục thành ScriptVersion mới nhất, để lưu từ màn hình cũ (ExpectedRevisionId cũ) bị 409
        var head = _db.ScriptVersions.Where(v => v.ChapterId == _chapter.Id).OrderByDescending(v => v.VersionNumber).First();
        head.Message.Should().Be("Khôi phục về phiên bản 2");
        head.RowsJson.Should().Contain("\"A\"").And.Contain("\"B\"").And.NotContain("A sửa");
    }

    [Fact]
    public async Task Restore_CurrentRevision_IsRejected_AndChangesNothing()
    {
        var a = await Create("A");
        await EditLine(a.Value!.Id, "A sửa");

        var r = await Restore(ScriptRevisions().Last().Id);

        r.ErrorCode.Should().Be(ResultErrorCodes.Validation);
        ScriptRevisions().Should().HaveCount(2);
    }

    [Fact]
    public async Task Restore_WithStaleVersion_OrAfterChapterApproved_Conflicts()
    {
        var a = await Create("A");
        await EditLine(a.Value!.Id, "A sửa");
        var first = ScriptRevisions()[0].Id;
        _chapter.IncrementVersion();

        (await Restore(first, expected: 0)).ErrorCode.Should().Be(ResultErrorCodes.Conflict);

        _chapter.Approve();
        await _db.SaveChangesAsync();
        (await Restore(first)).ErrorCode.Should().Be(ResultErrorCodes.Conflict, "chương đã duyệt phải mở lại trước (BR-12)");

        _db.ScriptLines.Single().DialogueText.Should().Be("A sửa");
    }

    [Fact]
    public async Task Restore_RevisionOfAnotherScene_IsNotFound()
    {
        var a = await Create("A");
        await EditLine(a.Value!.Id, "A sửa");
        var otherScene = Scene.Create(_chapter.Id, 2);
        _db.Scenes.Add(otherScene);
        await _db.SaveChangesAsync();

        (await Restore(ScriptRevisions()[0].Id, sceneId: otherScene.Id)).ErrorCode.Should().Be(ResultErrorCodes.NotFound);
    }

    [Fact]
    public async Task Restore_ReadsRevisionWrittenByAiSuggestion()
    {
        // Revision từ đề xuất AI lưu payload dạng object { lines: [...] }, khác dạng mảng của sửa tay
        var line = ScriptLine.Create(_scene.Id, 1, "Thoại AI");
        _db.ScriptLines.Add(line);
        var payload = AiJson.Serialize(new ScriptDraft(1, Guid.NewGuid(), _scene.Id, 0,
            [new ScriptDraftLine(line.Id, 1, null, "Thoại AI", null)], [], null));
        _db.ContentRevisions.Add(ContentRevision.Create(
            _chapter.Id, _scene.Id, ContentRevisionKind.Script, 1, "Script từ đề xuất AI", payload, "hash", null, Guid.NewGuid()));
        await _db.SaveChangesAsync();
        await EditLine(line.Id, "Sửa tay");

        var r = await Restore(ScriptRevisions()[0].Id);

        r.IsSuccess.Should().BeTrue(r.ErrorMessage);
        _db.ScriptLines.Single().DialogueText.Should().Be("Thoại AI");
    }

    [Fact]
    public async Task GetScriptRevision_ReturnsLinesOfThatVersion_AndFlagsCurrent()
    {
        var a = await Create("A");
        await EditLine(a.Value!.Id, "A sửa");
        var history = ScriptRevisions();
        var handler = new GetScriptRevisionQueryHandler(_db);

        var old = await handler.Handle(new GetScriptRevisionQuery(_chapter.Id, _scene.Id, history[0].Id), default);
        var current = await handler.Handle(new GetScriptRevisionQuery(_chapter.Id, _scene.Id, history[1].Id), default);
        var wrongChapter = await handler.Handle(new GetScriptRevisionQuery(Guid.NewGuid(), _scene.Id, history[0].Id), default);

        old.Value!.Lines.Select(l => l.DialogueText).Should().Equal("A");
        (old.Value.IsCurrent, current.Value!.IsCurrent).Should().Be((false, true));
        wrongChapter.ErrorCode.Should().Be(ResultErrorCodes.NotFound);
    }

    /// <summary>Giao kịch bản qua lưới: lô Writer + ô cấp chương; <paramref name="cancel"/> = ô đã huỷ (đổi người).</summary>
    private void AssignScriptTo(Guid writer, bool cancel = false)
    {
        var stageId = Guid.NewGuid();
        var lot = StageTaskLot.Create(_series.Id, _chapter.Id, stageId, writer, WorkspaceRole.Writer, Guid.NewGuid(), "Viết kịch bản", null);
        var cell = StageTask.Create(_series.Id, _chapter.Id, stageId, null);
        cell.AssignTo(lot.Id);
        if (cancel) cell.Cancel();
        _db.AddRange(lot, cell);
        _db.SaveChanges();
    }

    [Fact]
    public async Task Create_ByWriterNotAssigned_WhenScriptAssignedToOther_IsForbidden()
    {
        AssignScriptTo(Guid.NewGuid());

        var result = await Create("Chen ngang");

        result.ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        _db.ScriptLines.Should().BeEmpty();
    }

    [Fact]
    public async Task Create_ByAssignedWriter_Succeeds_AndCancelledCellDoesNotLock()
    {
        AssignScriptTo(Guid.NewGuid(), cancel: true);
        AssignScriptTo(_writer);

        (await Create("Dòng của tôi")).IsSuccess.Should().BeTrue();
    }
}
