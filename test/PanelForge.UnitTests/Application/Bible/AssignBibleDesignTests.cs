using FluentAssertions;
using MediatR;
using Moq;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Bible.Commands.AssignBibleDesign;
using PanelForge.Application.Features.Bible.Commands.StartBibleDesign;
using PanelForge.Application.Features.Bible.Commands.SubmitBibleConcept;
using PanelForge.Application.Features.Bible.Models;
using PanelForge.Application.Features.Bible.Queries.GetBibleDesignQueue;
using PanelForge.Application.Features.Bible.Queries.GetBibleWorkCells;
using PanelForge.Application.Features.Chapters.Services;
using PanelForge.Domain.Entities.Bible;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Identity;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.Infrastructure.Services;
using PanelForge.UnitTests.Common;
using Xunit;
using DomainSeries = PanelForge.Domain.Entities.Content.Series;

namespace PanelForge.UnitTests.Application.Bible;

/// <summary>Chốt 2026-12-05: Editor giao người vẽ theo cả mục hoặc từng thời kỳ; chỉ người được giao được nộp concept.</summary>
public class AssignBibleDesignTests
{
    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    private readonly User _artistA = User.Create("a@example.com", "Artist A");
    private readonly User _artistB = User.Create("b@example.com", "Artist B");
    private readonly Guid _editorId = Guid.NewGuid();
    private readonly Guid _writerId = Guid.NewGuid();
    private readonly DomainSeries _series;
    private readonly BibleEntry _goku;
    private readonly BibleEntryRevision _gokuKid;
    private readonly BibleEntryRevision _gokuAdult;
    private readonly BibleEntry _term;

    public AssignBibleDesignTests()
    {
        var studio = StudioWorkspace.Create("Studio A", Guid.NewGuid());
        _db.StudioWorkspaces.Add(studio);
        _series = DomainSeries.Create(studio.Id, "Dragon", ReadingDirection.RightToLeft);
        _db.Series.Add(_series);
        _db.Users.AddRange(_artistA, _artistB);
        foreach (var (user, role) in new[]
                 {
                     (_artistA.Id, WorkspaceRole.Artist), (_artistB.Id, WorkspaceRole.Artist),
                     (_editorId, WorkspaceRole.Editor), (_writerId, WorkspaceRole.Writer)
                 })
        {
            _db.WorkspaceMembers.Add(WorkspaceMember.Create(studio.Id, user, role));
            if (WorkTypes.FromRole(role) is not null) _db.SeriesWorkSlots.Add(TestSlot.Of(_series.Id, user, role));
        }

        var bible = SeriesBible.Create(_series.Id, studio.Id, "Bible");
        _goku = bible.AddEntry(BibleEntryCategory.Character, "CHR-01", "Goku", "Hero");
        _gokuKid = _goku.AddRevision("kid", "{}", "h-kid", authorId: _writerId, isInitialVersion: true, stageName: "Nhí");
        _gokuAdult = _goku.AddRevision("adult", "{}", "h-adult", authorId: _writerId, stageName: "Trưởng thành");
        _term = bible.AddEntry(BibleEntryCategory.Terminology, "TRM-01", "Ki", "Năng lượng");
        _db.SeriesBibles.Add(bible);
        _db.SaveChanges();
    }

    /// <summary>SWS-D14: người đã duyệt thật (khe Duyệt đã kết thúc) không nhận vẽ thiết kế Bible.</summary>
    [Fact]
    public async Task AssignBibleDesign_ToFormerReviewer_Returns409()
    {
        var former = User.Create("former.com", "Former Editor");
        _db.Users.Add(former);
        _db.WorkspaceMembers.Add(WorkspaceMember.Create(_series.WorkspaceId, former.Id, WorkspaceRole.Member));
        var review = TestSlot.Of(_series.Id, former.Id, WorkspaceRole.Editor);
        review.End();
        _db.SeriesWorkSlots.Add(review);
        var chapter = Chapter.Create(_series.Id, 1);
        var decided = PanelForge.Domain.Entities.Workflow.StageTaskSubmission.Create(Guid.NewGuid(), chapter.Id, _artistA.Id, 1, null, autoApproved: false);
        decided.Approve(former.Id);
        _db.AddRange(chapter, decided);
        await _db.SaveChangesAsync();

        var result = await Assign(new BibleDesignAssignmentItem(_goku.Id, _gokuKid.Id, former.Id, null));

        result.ErrorCode.Should().Be(ResultErrorCodes.WorkConflict);
        _gokuKid.AssignedArtistUserId.Should().BeNull();
    }

    private Task<Result<IReadOnlyList<BibleDesignAssignmentDto>>> Assign(params BibleDesignAssignmentItem[] items) =>
        new AssignBibleDesignCommandHandler(_db).Handle(new AssignBibleDesignCommand(_series.Id, _editorId, items), default);

    private Task<Result<BibleEntryRevisionDto>> Submit(Guid artistId, Guid revisionId) =>
        new SubmitBibleConceptCommandHandler(_db, Mock.Of<ISender>(), Mock.Of<IAssetStorage>()).Handle(
            new SubmitBibleConceptCommand(_series.Id, _goku.Id, artistId,
                new SubmitConceptArtRequest(ReferenceImageUrl: "/assets/goku.png", RevisionId: revisionId)),
            default);

    private async Task<IReadOnlyList<BibleWorkCellDto>> MyCells(Guid userId)
    {
        var resolver = new ChapterCastInheritanceResolver(_db);
        var gate = new ChapterCastGate(_db, new ChapterCastService(_db, resolver), resolver);
        return (await new GetBibleWorkCellsQueryHandler(_db, gate)
            .Handle(new GetBibleWorkCellsQuery(_series.Id, userId, Mine: true), default)).Value!;
    }

    [Fact]
    public async Task EntryAssignment_AppliesToAllEras_EraAssignmentOverrides()
    {
        var due = new DateOnly(2026, 12, 20);
        var result = await Assign(
            new BibleDesignAssignmentItem(_goku.Id, null, _artistA.Id, due),
            new BibleDesignAssignmentItem(_goku.Id, _gokuAdult.Id, _artistB.Id, null));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value![0].AssignedArtistName.Should().Be("Artist A");
        _goku.AssignedArtistFor(_gokuKid).Should().Be(_artistA.Id);
        _goku.AssignmentDueDateFor(_gokuKid).Should().Be(due);
        _goku.AssignedArtistFor(_gokuAdult).Should().Be(_artistB.Id);
        _goku.AssignmentDueDateFor(_gokuAdult).Should().BeNull("hạn đi cùng người được giao của thời kỳ");

        _db.Notifications.Where(n => n.Type == NotificationType.BibleDesignAssigned).Select(n => n.UserId)
            .Should().BeEquivalentTo(new[] { _artistA.Id, _artistB.Id });
        _db.AuditLogs.Count(a => a.Action == "BIBLE_DESIGN_ASSIGNED").Should().Be(2);
    }

    [Fact]
    public async Task OnlyAssignee_CanSubmitConcept_UnassignedStaysOpenToAnyArtist()
    {
        await Assign(new BibleDesignAssignmentItem(_goku.Id, _gokuKid.Id, _artistA.Id, null));

        (await Submit(_artistB.Id, _gokuKid.Id)).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        _gokuKid.ReviewStatus.Should().Be(BibleRevisionStatus.Draft);

        (await Submit(_artistA.Id, _gokuKid.Id)).IsSuccess.Should().BeTrue();
        (await Submit(_artistB.Id, _gokuAdult.Id)).IsSuccess.Should().BeTrue("thời kỳ chưa giao thì Artist nào cũng được nộp");
    }

    [Fact]
    public async Task WorkCells_AssignedEraIsMineOnlyForAssignee()
    {
        await Assign(new BibleDesignAssignmentItem(_goku.Id, _gokuKid.Id, _artistA.Id, null));

        var a = await MyCells(_artistA.Id);
        a.Select(c => c.RevisionId).Should().BeEquivalentTo(new Guid?[] { _gokuKid.Id, _gokuAdult.Id });
        a.Single(c => c.RevisionId == _gokuKid.Id).AssignedArtistName.Should().Be("Artist A");

        (await MyCells(_artistB.Id)).Select(c => c.RevisionId).Should().Equal(_gokuAdult.Id);

        var queue = (await new GetBibleDesignQueueQueryHandler(_db)
            .Handle(new GetBibleDesignQueueQuery(_series.Id), default)).Value!;
        queue.Single(q => q.RevisionId == _gokuKid.Id).AssignedArtistUserId.Should().Be(_artistA.Id);
        queue.Single(q => q.RevisionId == _gokuAdult.Id).AssignedArtistUserId.Should().BeNull();
    }

    [Fact]
    public async Task NewVersionOfEra_KeepsEraAssignee()
    {
        await Assign(new BibleDesignAssignmentItem(_goku.Id, _gokuKid.Id, _artistA.Id, null));

        var v2 = _goku.AddRevision("kid v2", "{}", "h-kid-2", authorId: _writerId, stageName: "Nhí");

        v2.AssignedArtistUserId.Should().Be(_artistA.Id);
    }

    [Fact]
    public async Task PersonalQueue_FollowsInheritanceWithoutDuplicatingEntryOrEra()
    {
        var handler = new GetBibleDesignQueueQueryHandler(_db);
        await Assign(
            new BibleDesignAssignmentItem(_goku.Id, null, _artistA.Id, null),
            new BibleDesignAssignmentItem(_goku.Id, _gokuAdult.Id, _artistB.Id, null));
        var newEra = _goku.AddRevision("new era", "{}", "h-new", authorId: _writerId, stageName: "Cao tuổi");
        await _db.SaveChangesAsync();

        var mine = await handler.Handle(new(_series.Id, IncludeCompleted: true, AssignedTo: _artistA.Id), default);
        mine.Value!.Select(row => row.RevisionId).Should().BeEquivalentTo(new Guid?[] { _gokuKid.Id, newEra.Id });
        mine.Value!.Should().OnlyContain(row => row.InheritsAssignment);

        await Assign(new BibleDesignAssignmentItem(_goku.Id, null, _artistB.Id, null));
        (await handler.Handle(new(_series.Id, AssignedTo: _artistA.Id), default)).Value.Should().BeEmpty();
        var reassigned = await handler.Handle(new(_series.Id, AssignedTo: _artistB.Id), default);
        reassigned.Value!.Select(row => row.RevisionId)
            .Should().BeEquivalentTo(new Guid?[] { _gokuKid.Id, _gokuAdult.Id, newEra.Id });
        (await handler.Handle(new(_series.Id, AssignedTo: _editorId), default)).ErrorCode
            .Should().Be(ResultErrorCodes.Forbidden);
    }

    [Fact]
    public async Task StartDesign_IsLimitedToAssigneeAndDoesNotChangeCanonStatus()
    {
        await Assign(new BibleDesignAssignmentItem(_goku.Id, null, _artistA.Id, null));
        var start = new StartBibleDesignCommandHandler(_db);
        var command = new StartBibleDesignCommand(_series.Id, _goku.Id, _gokuKid.Id, _artistA.Id);
        (await start.Handle(command with { EntryId = _term.Id }, default)).ErrorCode.Should().Be(ResultErrorCodes.NotFound);
        (await start.Handle(command with { ArtistId = _editorId }, default)).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        (await start.Handle(command with { ArtistId = _artistB.Id }, default)).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        (await start.Handle(command, default)).IsSuccess.Should().BeTrue();
        (await start.Handle(command, default)).IsSuccess.Should().BeTrue();
        _db.BibleRevisionEvents.Count(e => e.Type == BibleRevisionEventType.DesignStarted && e.BibleEntryRevisionId == _gokuKid.Id)
            .Should().Be(1);

        await Assign(new BibleDesignAssignmentItem(_goku.Id, null, _artistA.Id, new DateOnly(2026, 12, 20)));
        var queue = new GetBibleDesignQueueQueryHandler(_db);
        var query = new GetBibleDesignQueueQuery(_series.Id, IncludeCompleted: true, AssignedTo: _artistA.Id);
        var started = (await queue.Handle(query, default)).Value!.Single(row => row.RevisionId == _gokuKid.Id);
        started.ProductionStarted.Should().BeTrue();
        started.Status.Should().Be(BibleRevisionStatus.Draft);
        _gokuKid.HasReviewHistory.Should().BeFalse();

        await Submit(_artistA.Id, _gokuKid.Id);
        var submitted = (await queue.Handle(query, default)).Value!.Single(row => row.RevisionId == _gokuKid.Id);
        submitted.Status.Should().Be(BibleRevisionStatus.ConceptSubmitted);
        _gokuKid.RequestRework(_editorId, "Cập nhật tạo hình");
        await _db.SaveChangesAsync();
        (await queue.Handle(query, default)).Value!.Single(row => row.RevisionId == _gokuKid.Id)
            .Status.Should().Be(BibleRevisionStatus.ReworkRequired);

        await Submit(_artistA.Id, _gokuKid.Id);
        _gokuKid.ConfirmCanon(_editorId, _gokuKid.CurrentConceptEventId!.Value);
        await _db.SaveChangesAsync();
        var completed = (await queue.Handle(query, default)).Value!.Single(row => row.RevisionId == _gokuKid.Id);
        completed.Status.Should().Be(BibleRevisionStatus.CanonLocked);
        completed.HasLockedCanon.Should().BeTrue();
    }

    [Fact]
    public async Task NonArtistOrNonDesignEntry_IsRejected_AndNothingSaved()
    {
        // Plan 41: người giữ Duyệt không nhận vẽ (SWS-D6); Writer thì nhận được
        (await Assign(new BibleDesignAssignmentItem(_goku.Id, null, _editorId, null)))
            .ErrorCode.Should().Be(ResultErrorCodes.WorkConflict);

        var result = await Assign(
            new BibleDesignAssignmentItem(_goku.Id, null, _artistA.Id, null),
            new BibleDesignAssignmentItem(_term.Id, null, _artistA.Id, null));

        result.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        _db.ChangeTracker.Clear();
        _db.BibleEntries.Single(e => e.Id == _goku.Id).AssignedArtistUserId.Should().BeNull("một dòng lỗi thì cả lô không lưu");
    }

    [Fact]
    public async Task SubmittedEra_CannotBeReassigned_ButCanBeCleared()
    {
        await Submit(_artistA.Id, _gokuKid.Id);

        (await Assign(new BibleDesignAssignmentItem(_goku.Id, _gokuKid.Id, _artistB.Id, null)))
            .ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        (await Assign(new BibleDesignAssignmentItem(_goku.Id, _gokuKid.Id, null, null)))
            .IsSuccess.Should().BeTrue();
    }
}
