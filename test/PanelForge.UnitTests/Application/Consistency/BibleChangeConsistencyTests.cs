using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Features.Consistency.Common;
using PanelForge.Domain.Entities.Bible;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.UnitTests.Common;
using Xunit;

namespace PanelForge.UnitTests.Application.Consistency;

/// <summary>Bible đổi bản mà chương đang dùng: kiểm lại kịch bản, lỗi ảnh cũ thành Stale, báo Writer + Editor.</summary>
public sealed class BibleChangeConsistencyTests
{
    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    private readonly Guid _editor = Guid.NewGuid();
    private readonly Guid _writer = Guid.NewGuid();
    private readonly Guid _artist = Guid.NewGuid();
    private readonly Series _series;
    private readonly Chapter _chapter;
    private readonly BibleEntry _mai;
    private readonly ConsistencyFinding _imageFinding;

    public BibleChangeConsistencyTests()
    {
        var workspace = StudioWorkspace.Create("Studio", Guid.NewGuid(), 10_000_000);
        _db.StudioWorkspaces.Add(workspace);
        _series = Series.Create(workspace.Id, "Manga", ReadingDirection.RightToLeft);
        _db.Series.Add(_series);
        foreach (var (user, role) in new[] { (_editor, WorkspaceRole.Editor), (_writer, WorkspaceRole.Writer), (_artist, WorkspaceRole.Artist) })
        {
            _db.WorkspaceMembers.Add(WorkspaceMember.Create(workspace.Id, user, role));
            _db.SeriesMembers.Add(SeriesMember.Create(_series.Id, user, role));
        }

        var bible = SeriesBible.Create(_series.Id, workspace.Id, "Bible");
        _mai = bible.AddEntry(BibleEntryCategory.Character, "MAI", "Mai", "Nữ sinh");
        _db.SeriesBibles.Add(bible);

        _chapter = Chapter.Create(_series.Id, 2m, "Chương 2");
        _db.Chapters.Add(_chapter);
        var scene = Scene.CreateDefault(_chapter.Id);
        _db.Scenes.Add(scene);
        _db.ScriptLines.Add(ScriptLine.Create(scene.Id, 1, dialogueText: "Ai đó?")); // chưa có người nói → SPEAKER_MISSING
        _db.ChapterBibleBindings.Add(ChapterBibleBinding.Create(_chapter.Id, _mai.Id, Guid.NewGuid(), ChapterBibleBindingSource.Speaker));

        _imageFinding = ConsistencyFinding.Create(_chapter.Id, ConsistencyChecker.ImageInconsistency, ConsistencyFindingSeverity.Warning,
            "Mai lệch tóc", "fp-image", bibleEntryId: _mai.Id);
        _db.ConsistencyFindings.Add(_imageFinding);
        _db.SaveChanges();
    }

    [Fact]
    public async Task ChangedBinding_RechecksScript_StalesImageFinding_NotifiesWriterAndEditor()
    {
        var before = new Dictionary<Guid, Guid?> { [_chapter.Id] = Guid.NewGuid() }; // bản cũ khác bản đang gắn

        var reported = await BibleChangeConsistency.ReconcileAsync(_db, _series.Id, _mai.Id, "Mai", "khoá canon v2",
            before, _editor, default);

        reported.Should().Be(1);
        var image = await _db.ConsistencyFindings.Include(f => f.Events).SingleAsync(f => f.Id == _imageFinding.Id);
        image.Status.Should().Be(ConsistencyFindingStatus.Stale);
        image.Events.Should().ContainSingle(e => e.ToStatus == ConsistencyFindingStatus.Stale && e.Note!.Contains("cần kiểm ảnh lại"));
        (await _db.ConsistencyFindings.CountAsync(f => f.RuleCode == ConsistencyChecker.SpeakerMissing)).Should().Be(1);

        var notes = await _db.Notifications.ToListAsync();
        notes.Select(n => n.UserId).Should().BeEquivalentTo([_writer], "Editor tự khoá canon thì không tự báo mình; Artist không nhận");
        notes.Single().Type.Should().Be(NotificationType.BibleChangeAffectsChapters);
        notes.Single().Message.Should().Contain("Chương 2").And.Contain("1 lỗi kịch bản mới").And.Contain("1 lỗi ảnh cần kiểm lại");
        notes.Single().ChapterId.Should().Be(_chapter.Id);
        notes.Single().BibleEntryId.Should().Be(_mai.Id);
    }

    [Fact]
    public async Task UnchangedBinding_DoesNothing()
    {
        var before = await BibleChangeConsistency.SnapshotBindingsAsync(_db, _mai.Id, default);

        var reported = await BibleChangeConsistency.ReconcileAsync(_db, _series.Id, _mai.Id, "Mai", "khoá canon v2",
            before, _editor, default);

        reported.Should().Be(0);
        (await _db.ConsistencyFindings.SingleAsync(f => f.Id == _imageFinding.Id)).Status.Should().Be(ConsistencyFindingStatus.Open);
        (await _db.Notifications.AnyAsync()).Should().BeFalse();
        (await _db.ConsistencyFindings.AnyAsync(f => f.RuleCode == ConsistencyChecker.SpeakerMissing)).Should().BeFalse("không kiểm lại khi không đổi bản");
    }

    [Fact]
    public async Task StaleImageFinding_ReopensWhenVisionFindsItAgain()
    {
        _imageFinding.SourceChanged("Thiết kế đổi", DateTime.UtcNow);

        _imageFinding.Redetected(DateTime.UtcNow);

        _imageFinding.Status.Should().Be(ConsistencyFindingStatus.Open);
        await Task.CompletedTask;
    }
}
