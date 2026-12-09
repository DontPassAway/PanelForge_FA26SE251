using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Features.Bible.Commands.DeleteBibleEntryRevision;
using PanelForge.Application.Features.Bible.Commands.SetBibleDefaultStage;
using PanelForge.Domain.Entities.Bible;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.Infrastructure.Services;
using PanelForge.UnitTests.Common;
using Xunit;

namespace PanelForge.UnitTests.Application.Bible;

/// <summary>
/// Q53 (TASK-73): không còn bản thay thế. Writer xoá bản chưa chương/Panel nào dùng (kể cả bản đã khoá)
/// và chọn thời kỳ Mặc định (ban đầu là thời kỳ tạo đầu tiên).
/// </summary>
public class EraDeleteAndDefaultTests
{
    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    private readonly Guid _seriesId = Guid.NewGuid();
    private readonly Guid _writerId = Guid.NewGuid();
    private readonly Guid _editorId = Guid.NewGuid();
    private readonly BibleEntry _hero;
    private readonly BibleEntryRevision _kid;
    private readonly BibleEntryRevision _adult;

    public EraDeleteAndDefaultTests()
    {
        var bible = SeriesBible.Create(_seriesId, Guid.NewGuid(), "Bible");
        _hero = bible.AddEntry(BibleEntryCategory.Character, "CHR-01", "Naruto", "Ninja");
        _kid = Locked(_hero.AddRevision("kid", "{}", "h-kid", authorId: _writerId, isInitialVersion: true, stageName: "Lúc nhỏ"));
        _adult = Locked(_hero.AddRevision("adult", "{}", "h-adult", authorId: _writerId, stageName: "Trưởng thành"));
        _db.SeriesBibles.Add(bible);
        _db.BibleEntries.Add(_hero);
        _db.BibleEntryRevisions.AddRange(_kid, _adult);
        _db.SaveChanges();
    }

    private BibleEntryRevision Locked(BibleEntryRevision rev)
    {
        rev.SubmitConcept(Guid.NewGuid(), $"https://r2/{rev.ContentHash}.png", null);
        rev.Lock(_editorId);
        return rev;
    }

    // Mỗi request có DbContext mới: không để sự kiện đã nạp lúc dựng dữ liệu bị cascade theo bản xoá.
    private Task<Result<bool>> Delete(Guid revisionId)
    {
        _db.ChangeTracker.Clear();
        return new DeleteBibleEntryRevisionCommandHandler(_db)
            .Handle(new DeleteBibleEntryRevisionCommand(_seriesId, _hero.Id, revisionId, _writerId), default);
    }

    private SetBibleDefaultStageCommandHandler DefaultHandler() => new(_db, new ChapterCastInheritanceResolver(_db));

    [Fact]
    public void DefaultEra_IsFirstCreatedEra_WhenWriterHasNotChosen()
    {
        _hero.GetDefaultVariantStageName().Should().Be("Lúc nhỏ");
        _hero.GetDefaultVariantRevision(canonOnly: true)!.Id.Should().Be(_kid.Id);
    }

    [Fact]
    public async Task SetDefaultStage_SavesChoice_AndKeepsFrozenChapter()
    {
        var frozen = Chapter.Create(_seriesId, 1, "Chương 1");
        frozen.SubmitScript(_writerId);
        frozen.StartProduction(_writerId, "hash-ch1");
        _db.Chapters.Add(frozen);
        var frozenBinding = ChapterBibleBinding.Create(frozen.Id, _hero.Id, _kid.Id, ChapterBibleBindingSource.Speaker, chosenByWriter: false);
        _db.ChapterBibleBindings.Add(frozenBinding);
        await _db.SaveChangesAsync();

        var result = await DefaultHandler().Handle(new SetBibleDefaultStageCommand(_seriesId, _hero.Id, "trưởng thành", _writerId), default);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value!.DefaultStageName.Should().Be("Trưởng thành");
        (await _db.BibleEntries.AsNoTracking().SingleAsync(e => e.Id == _hero.Id)).DefaultStageName.Should().Be("Trưởng thành");
        frozenBinding.BoundRevisionId.Should().Be(_kid.Id, "chương đã chốt không đổi bản");
    }

    [Fact]
    public async Task SetDefaultStage_FirstChapterInheritsNewDefault()
    {
        var ch1 = Chapter.Create(_seriesId, 1, "Chương 1");
        _db.Chapters.Add(ch1);
        var binding = ChapterBibleBinding.Create(ch1.Id, _hero.Id, _kid.Id, ChapterBibleBindingSource.Speaker, chosenByWriter: false);
        _db.ChapterBibleBindings.Add(binding);
        await _db.SaveChangesAsync();

        var result = await DefaultHandler().Handle(new SetBibleDefaultStageCommand(_seriesId, _hero.Id, "Trưởng thành", _writerId), default);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        binding.BoundRevisionId.Should().Be(_adult.Id, "chương chưa có chương trước kế thừa theo thời kỳ Mặc định");
    }

    [Fact]
    public async Task SetDefaultStage_UnknownEra_IsNotFound()
    {
        var result = await DefaultHandler().Handle(new SetBibleDefaultStageCommand(_seriesId, _hero.Id, "Giáp chiến đấu", _writerId), default);

        result.ErrorCode.Should().Be(ResultErrorCodes.NotFound);
        _hero.DefaultStageName.Should().BeNull();
    }

    [Fact]
    public async Task Delete_LockedEraNotUsedAnywhere_Succeeds()
    {
        var result = await Delete(_adult.Id);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        (await _db.BibleEntryRevisions.CountAsync(r => r.BibleEntryId == _hero.Id)).Should().Be(1);
        (await _db.BibleEntryRevisions.IgnoreQueryFilters().SingleAsync(r => r.Id == _adult.Id)).IsDeleted.Should().BeTrue("xoá mềm");
        (await _db.BibleRevisionEvents.CountAsync(e => e.BibleEntryRevisionId == _adult.Id)).Should().BeGreaterThan(0,
            "lịch sử duyệt của bản bị xoá vẫn giữ (append-only, BR-01)");
    }

    [Fact]
    public async Task Delete_EraBoundToFrozenChapter_IsConflict_WithChapterNumber()
    {
        var frozen = Chapter.Create(_seriesId, 3, "Chương 3");
        frozen.SubmitScript(_writerId);
        frozen.StartProduction(_writerId, "hash-ch3");
        _db.Chapters.Add(frozen);
        _db.ChapterBibleBindings.Add(ChapterBibleBinding.Create(frozen.Id, _hero.Id, _adult.Id, ChapterBibleBindingSource.Speaker, chosenByWriter: true));
        await _db.SaveChangesAsync();

        var result = await Delete(_adult.Id);

        result.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        result.ErrorMessage.Should().Contain("chương 3");
        (await _db.BibleEntryRevisions.CountAsync(r => r.Id == _adult.Id)).Should().Be(1);
    }

    [Fact]
    public async Task Delete_EraUsedByPanel_IsConflict()
    {
        _db.PanelBibleVariants.Add(PanelBibleVariant.Create(Guid.NewGuid(), _hero.Id, _adult.Id, _writerId));
        await _db.SaveChangesAsync();

        var result = await Delete(_adult.Id);

        result.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        result.ErrorMessage.Should().Contain("1 Panel");
    }

    [Fact]
    public async Task Delete_LastRevisionOfEntry_IsConflict()
    {
        (await Delete(_adult.Id)).IsSuccess.Should().BeTrue();

        var result = await Delete(_kid.Id);

        result.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        result.ErrorMessage.Should().Contain("bản cuối cùng");
    }

    [Fact]
    public async Task Delete_ChosenDefaultEra_FallsBackToFirstRemainingEra()
    {
        (await DefaultHandler().Handle(new SetBibleDefaultStageCommand(_seriesId, _hero.Id, "Trưởng thành", _writerId), default))
            .IsSuccess.Should().BeTrue();

        (await Delete(_adult.Id)).IsSuccess.Should().BeTrue();

        var entry = await _db.BibleEntries.AsNoTracking().Include(e => e.Revisions).SingleAsync(e => e.Id == _hero.Id);
        entry.DefaultStageName.Should().BeNull();
        entry.GetDefaultVariantStageName().Should().Be("Lúc nhỏ");
    }
}
