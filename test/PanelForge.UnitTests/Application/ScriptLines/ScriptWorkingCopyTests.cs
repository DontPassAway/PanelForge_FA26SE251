using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Chapters.Commands.FreezeScript;
using PanelForge.Application.Features.Chapters.Queries.GetChapterCast;
using PanelForge.Application.Features.Chapters.Services;
using PanelForge.Application.Features.ScriptLines.Commands.SaveChapterScript;
using PanelForge.Application.Features.ScriptLines.Commands.ScriptWorkingCopy;
using PanelForge.Application.Features.ScriptLines.Models;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.Infrastructure.Services;
using PanelForge.UnitTests.Common;
using Xunit;
using DomainSeries = PanelForge.Domain.Entities.Content.Series;

namespace PanelForge.UnitTests.Application.ScriptLines;

/// <summary>SCR-42 (D9c): tự động lưu ghi bản nháp, không tạo ScriptVersion; Lưu tạo phiên bản và xoá nháp.</summary>
public class ScriptWorkingCopyTests
{
    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    private readonly Mock<IWorkspaceAuthorizationService> _auth = new();
    private readonly Mock<IPageRepository> _pages = new();
    private readonly Mock<IChapterCastGate> _castGate = new();
    private readonly ChapterCastService _castService;
    private readonly Chapter _chapter;
    private readonly Guid _writerId = Guid.NewGuid();
    private readonly Guid _otherWriterId = Guid.NewGuid();
    private readonly Guid _producerId = Guid.NewGuid();

    public ScriptWorkingCopyTests()
    {
        var studio = StudioWorkspace.Create("Studio D9c", _producerId);
        var series = DomainSeries.Create(studio.Id, "Manga", ReadingDirection.RightToLeft);
        _chapter = Chapter.Create(series.Id, 1, "Chương 1");
        _db.AddRange(studio, series, _chapter, Scene.Create(_chapter.Id, 1, "Cảnh"));
        _castService = new ChapterCastService(_db, new ChapterCastInheritanceResolver(_db));
        _db.SaveChanges();

        foreach (var (user, role) in new[] { (_writerId, WorkspaceRole.Writer), (_otherWriterId, WorkspaceRole.Writer), (_producerId, WorkspaceRole.Producer) })
        {
            _auth.Setup(a => a.GetMemberRoleAsync(user, studio.Id, It.IsAny<CancellationToken>())).ReturnsAsync(role);
            _auth.Setup(a => a.GetSeriesMemberRoleAsync(user, It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync(role);
        }
        _castGate.Setup(g => g.EvaluateSubmitAsync(_chapter.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ChapterCastSubmitGateDto(true, []));
    }

    private ScriptWorkingCopyHandlers Handlers => new(_db, _auth.Object);

    private static IReadOnlyList<ScriptTreePage> Tree(string text) =>
        [new ScriptTreePage(null, 1, [new ScriptTreePanel(null, 1, "Toàn cảnh", null, [new ScriptTreeLine(null, ScriptLineKind.Action, null, text)])])];

    private Task<Result<ScriptWorkingCopySummaryDto>> Autosave(string text, Guid? baseVersionId = null, Guid? userId = null) =>
        Handlers.Handle(new SaveScriptWorkingCopyCommand(_chapter.Id, userId ?? _writerId,
            new ScriptWorkingCopyBody(baseVersionId, Tree(text))), default);

    private Task<Result<SaveChapterScriptResult>> Save(string text, Guid? expectedRevisionId = null) =>
        new SaveChapterScriptCommandHandler(_db, _auth.Object, _pages.Object, _castService, new PassThroughUnitOfWork())
            .Handle(new SaveChapterScriptCommand(_chapter.Id, _writerId, new ChapterScriptBody(expectedRevisionId, Tree(text))), default);

    [Fact]
    public async Task Autosave_WritesDraft_WithoutCreatingVersion_AndOverwritesSameRow()
    {
        (await Autosave("Bản nháp 1")).IsSuccess.Should().BeTrue();
        var second = await Autosave("Bản nháp 2");

        second.IsSuccess.Should().BeTrue(second.ErrorMessage);
        second.Value!.BaseVersionId.Should().BeNull();
        second.Value.LineCount.Should().Be(1);
        (await _db.ScriptVersions.CountAsync()).Should().Be(0); // D9c: tự lưu không tạo phiên bản
        (await _db.ChapterScriptWorkingCopies.CountAsync()).Should().Be(1);

        var draft = await Handlers.Handle(new GetScriptWorkingCopyDraftQuery(_chapter.Id, _writerId), default);
        draft.Value!.IsBaseOutdated.Should().BeFalse();
        draft.Value.Pages.Single().Panels!.Single().Lines!.Single().Text.Should().Be("Bản nháp 2");
    }

    [Fact]
    public async Task Save_CreatesVersion_AndRemovesDraft_ThenStaleAutosaveIs409()
    {
        (await Autosave("Nháp trước khi lưu")).IsSuccess.Should().BeTrue();

        var saved = await Save("Đã lưu");

        saved.IsSuccess.Should().BeTrue(saved.ErrorMessage);
        (await _db.ChapterScriptWorkingCopies.AnyAsync()).Should().BeFalse();
        (await Handlers.Handle(new GetScriptWorkingCopyDraftQuery(_chapter.Id, _writerId), default)).Value.Should().BeNull();

        // Trình soạn thảo còn mở bản trước khi lưu (base = null) → không được ghi đè lên phiên bản mới
        (await Autosave("Nháp cũ", baseVersionId: null)).ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        (await Autosave("Nháp mới", baseVersionId: saved.Value!.RevisionId)).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task SubmitScript_WithUnsavedDraft_Is409_AndSubmitsNothing()
    {
        var saved = await Save("Đã lưu");
        (await Autosave("Sửa tiếp chưa lưu", saved.Value!.RevisionId)).IsSuccess.Should().BeTrue();

        var submit = await new ScriptLifecycleCommandHandler(_db, _auth.Object, _castGate.Object, _castService)
            .Handle(new SubmitScriptCommand(_chapter.Id, _writerId), default);

        submit.ErrorCode.Should().Be(ResultErrorCodes.UnsavedScriptDraft);
        (await _db.Chapters.AsNoTracking().SingleAsync(c => c.Id == _chapter.Id)).ScriptStatus.Should().Be(ScriptStatus.Draft);
    }

    [Fact]
    public async Task Autosave_ByProducer_IsForbidden()
    {
        (await Autosave("x", userId: _producerId)).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        (await _db.ChapterScriptWorkingCopies.AnyAsync()).Should().BeFalse();
    }

    [Fact]
    public async Task Autosave_DoesNotOverwriteAnotherWritersCurrentDraft_AndDiscardIsOwnerOnly()
    {
        (await Autosave("Nháp của Writer A")).IsSuccess.Should().BeTrue();

        (await Autosave("Nháp của Writer B", userId: _otherWriterId)).ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        (await Handlers.Handle(new DiscardScriptWorkingCopyCommand(_chapter.Id, _otherWriterId), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Forbidden);

        var discarded = await Handlers.Handle(new DiscardScriptWorkingCopyCommand(_chapter.Id, _writerId), default);
        discarded.Value.Should().BeTrue();
        (await _db.ChapterScriptWorkingCopies.AnyAsync()).Should().BeFalse();
    }
}
