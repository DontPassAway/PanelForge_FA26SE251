using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Bible.Commands.AddBibleEntryRevision;
using PanelForge.Application.Features.Bible.Commands.ConfirmBibleEntryRevision;
using PanelForge.Application.Features.Bible.Commands.CreateBibleEntry;
using PanelForge.Application.Features.Bible.Commands.SetBibleEntryCrowd;
using PanelForge.Domain.Entities.Bible;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.Infrastructure.Services;
using PanelForge.UnitTests.Common;
using Xunit;

namespace PanelForge.UnitTests.Application.Bible;

/// <summary>
/// IMP-0.1: handler Bible tự kiểm lại vai trò Series (WorkspaceAuthorizationService thật).
/// IMP-0.2 / SEC-02: supersede chỉ gắn bản vào chương thuộc đúng Series và chưa Frozen.
/// </summary>
public class BibleHandlerRoleAndChapterGuardTests
{
    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    private readonly Guid _producerId = Guid.NewGuid();
    private readonly Guid _writerId = Guid.NewGuid();
    private readonly Guid _editorId = Guid.NewGuid();
    private readonly Series _series;
    private readonly BibleEntry _entry;
    private readonly BibleEntryRevision _v1;

    public BibleHandlerRoleAndChapterGuardTests()
    {
        var workspace = StudioWorkspace.Create("Studio", Guid.NewGuid());
        _series = Series.Create(workspace.Id, "S", ReadingDirection.RightToLeft);
        _db.StudioWorkspaces.Add(workspace);
        _db.Series.Add(_series);
        _db.WorkspaceMembers.AddRange(
            WorkspaceMember.Create(workspace.Id, _producerId, WorkspaceRole.Producer),
            WorkspaceMember.Create(workspace.Id, _writerId, WorkspaceRole.Member),
            WorkspaceMember.Create(workspace.Id, _editorId, WorkspaceRole.Member));
        _db.SeriesMembers.AddRange(
            SeriesMember.Create(_series.Id, _writerId, WorkspaceRole.Writer),
            SeriesMember.Create(_series.Id, _editorId, WorkspaceRole.Editor));

        var bible = SeriesBible.Create(_series.Id, workspace.Id, "Series Bible");
        _entry = bible.AddEntry(BibleEntryCategory.Character, "CHR-01", "Naruto", "Ninja làng Lá");
        _v1 = _entry.AddRevision("v1", "{}", "hash-v1", authorId: _writerId, stageName: "Mặc định", isInitialVersion: true);
        _v1.SubmitConcept(Guid.NewGuid(), "https://r2.example/v1.png", null);
        _v1.Lock(_editorId);
        _db.SeriesBibles.Add(bible);
        _db.BibleEntries.Add(_entry);
        _db.BibleEntryRevisions.Add(_v1);
        _db.SaveChanges();
    }

    private WorkspaceAuthorizationService Auth => new(_db);

    private AddBibleEntryRevisionCommandHandler AddRevisionHandler() =>
        new(_db, Mock.Of<IAssetStorage>(), Auth);

    private AddBibleEntryRevisionCommand Supersede(Guid userId, Guid chapterId) => new(
        SeriesId: _series.Id,
        BibleEntryId: _entry.Id,
        UserId: userId,
        Summary: "Đổi áo",
        Name: _entry.Name,
        Description: _entry.Description,
        SupersedesRevisionId: _v1.Id,
        SupersedeReason: "Đổi áo",
        StageName: "Mặc định",
        ChapterId: chapterId);

    [Fact]
    public async Task SetCrowd_ByProducerOrEditor_IsForbidden_AndEntryUnchanged()
    {
        var handler = new SetBibleEntryCrowdCommandHandler(_db, Auth);

        foreach (var userId in new[] { _producerId, _editorId })
        {
            var result = await handler.Handle(new SetBibleEntryCrowdCommand(_series.Id, _entry.Id, true, userId), default);
            result.ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        }

        (await _db.BibleEntries.AsNoTracking().SingleAsync(e => e.Id == _entry.Id)).IsCrowd.Should().BeFalse();
    }

    [Fact]
    public async Task SetCrowd_BySeriesWriter_Succeeds()
    {
        var result = await new SetBibleEntryCrowdCommandHandler(_db, Auth)
            .Handle(new SetBibleEntryCrowdCommand(_series.Id, _entry.Id, true, _writerId), default);

        result.IsSuccess.Should().BeTrue();
        result.Value!.IsCrowd.Should().BeTrue();
    }

    [Fact]
    public async Task CreateEntry_ByProducer_IsForbidden()
    {
        var result = await new CreateBibleEntryCommandHandler(_db, Auth).Handle(
            new CreateBibleEntryCommand(_series.Id, _producerId, BibleEntryCategory.Character, "Sasuke", "Ninja"), default);

        result.ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        (await _db.BibleEntries.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task ConfirmCanon_ByProducer_IsForbidden()
    {
        var result = await new ConfirmBibleEntryRevisionCommandHandler(_db, Mock.Of<IChapterCastInheritanceResolver>(), Auth)
            .Handle(new ConfirmBibleEntryRevisionCommand(_series.Id, _entry.Id, _v1.Id, _producerId, Guid.NewGuid()), default);

        result.ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
    }

    [Fact]
    public async Task Supersede_ByProducer_IsForbidden()
    {
        var chapter = Chapter.Create(_series.Id, 1, "Chương 1");
        _db.Chapters.Add(chapter);
        await _db.SaveChangesAsync();

        var result = await AddRevisionHandler().Handle(Supersede(_producerId, chapter.Id), default);

        result.ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
    }

    [Fact]
    public async Task Supersede_WithChapterOfAnotherSeries_IsNotFound_AndWritesNoBindingOrRevision()
    {
        var foreignChapter = Chapter.Create(Guid.NewGuid(), 1, "Chương Series khác");
        _db.Chapters.Add(foreignChapter);
        await _db.SaveChangesAsync();

        var result = await AddRevisionHandler().Handle(Supersede(_writerId, foreignChapter.Id), default);

        result.ErrorCode.Should().Be(ResultErrorCodes.NotFound);
        (await _db.ChapterBibleBindings.AnyAsync()).Should().BeFalse();
        (await _db.BibleEntryRevisions.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task Supersede_WithUnknownChapter_IsNotFound()
    {
        var result = await AddRevisionHandler().Handle(Supersede(_writerId, Guid.NewGuid()), default);

        result.ErrorCode.Should().Be(ResultErrorCodes.NotFound);
        (await _db.ChapterBibleBindings.AnyAsync()).Should().BeFalse();
    }

    [Fact]
    public async Task Supersede_WithFrozenChapter_IsConflict_AndWritesNoBinding()
    {
        var frozen = Chapter.Create(_series.Id, 1, "Chương 1");
        frozen.SubmitScript(_writerId);
        frozen.StartProduction(_producerId, "hash");
        _db.Chapters.Add(frozen);
        await _db.SaveChangesAsync();

        var result = await AddRevisionHandler().Handle(Supersede(_writerId, frozen.Id), default);

        result.ErrorCode.Should().Be(ResultErrorCodes.ScriptFrozen);
        (await _db.ChapterBibleBindings.AnyAsync()).Should().BeFalse();
        (await _db.BibleEntryRevisions.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task Supersede_WithOwnSeriesDraftChapter_BindsReplacement()
    {
        var chapter = Chapter.Create(_series.Id, 1, "Chương 1");
        _db.Chapters.Add(chapter);
        await _db.SaveChangesAsync();

        var result = await AddRevisionHandler().Handle(Supersede(_writerId, chapter.Id), default);

        result.IsSuccess.Should().BeTrue();
        var binding = await _db.ChapterBibleBindings.SingleAsync();
        binding.ChapterId.Should().Be(chapter.Id);
        binding.BoundRevisionId.Should().Be(result.Value!.Id);
    }
}
