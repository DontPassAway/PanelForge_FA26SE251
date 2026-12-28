using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Features.SeriesWork.Common;
using PanelForge.Application.Features.SeriesWork.Queries.GetAssignableMembers;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Identity;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Domain.Rules;
using PanelForge.Infrastructure.Persistence;
using PanelForge.Infrastructure.Services;
using PanelForge.UnitTests.Common;
using Xunit;
using DomainSeries = PanelForge.Domain.Entities.Content.Series;

namespace PanelForge.UnitTests.SeriesWork;

/// <summary>SWS-D15: khoá Duyệt theo Series hoặc theo chương.</summary>
public class ReviewerLockPolicyTests
{
    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    private readonly User _producer = User.Create("p@x.test", "Producer");
    private readonly User _artist = User.Create("a@x.test", "Artist");
    private readonly User _reviewer = User.Create("r@x.test", "Reviewer");
    private readonly DomainSeries _series;
    private readonly Chapter _ch1;
    private readonly Chapter _ch2;

    public ReviewerLockPolicyTests()
    {
        var studio = StudioWorkspace.Create("Studio", _producer.Id);
        _db.StudioWorkspaces.Add(studio);
        _series = DomainSeries.Create(studio.Id, "S", ReadingDirection.RightToLeft);
        _db.Series.Add(_series);
        _db.Users.AddRange(_producer, _artist, _reviewer);
        _db.WorkspaceMembers.AddRange(
            WorkspaceMember.Create(studio.Id, _producer.Id, WorkspaceRole.Producer),
            WorkspaceMember.Create(studio.Id, _reviewer.Id, WorkspaceRole.Member));
        _ch1 = Chapter.Create(_series.Id, 1);
        _ch2 = Chapter.Create(_series.Id, 2);
        var decided = StageTaskSubmission.Create(Guid.NewGuid(), _ch1.Id, _artist.Id, 1, null, autoApproved: false);
        decided.Approve(_reviewer.Id);
        _db.AddRange(_ch1, _ch2, decided);
        _db.SaveChanges();
    }

    private Task<WorkConflict?> TakeArtwork(Guid? chapterId) =>
        WorkConflictValidator.EnsureCanTakeAsync(_db, _series.Id, _reviewer.Id, WorkType.Artwork, _producer.Id, default, chapterId);

    private void Chapterwise()
    {
        _series.SetSchedulePolicy(ReviewerLockPolicy.ChapterScoped, _series.SlaPreset);
        _db.SaveChanges();
    }

    [Fact]
    public async Task ChapterScoped_ReviewedCh1_CanTakeArtworkOnCh2()
    {
        Chapterwise();
        (await TakeArtwork(_ch2.Id)).Should().BeNull();
    }

    [Fact]
    public async Task ChapterScoped_ReviewedCh1_CannotTakeArtworkOnCh1()
    {
        Chapterwise();

        var conflict = await TakeArtwork(_ch1.Id);

        conflict!.BlockedReason.Should().Be(WorkConflictRules.ReviewerLockedChapter);
        conflict.ChapterId.Should().Be(_ch1.Id);
        conflict.ToFailure<int>().ErrorCode.Should().Be(PanelForge.Application.Common.ResultErrorCodes.WorkConflict);
    }

    [Fact]
    public async Task ChapterScoped_ReviewedAny_CannotTakeDefaultArtworkSlot()
    {
        Chapterwise();
        (await TakeArtwork(null))!.BlockedReason.Should().Be(WorkConflictRules.ReviewerLocked);
    }

    [Fact]
    public async Task SeriesScoped_BehavesAsBefore()
    {
        (await TakeArtwork(_ch2.Id))!.BlockedReason.Should().Be(WorkConflictRules.ReviewerLocked);
        (await SeriesCapabilities.ReviewedChapterIdsAsync(_db, _series.Id, _reviewer.Id, default)).Should().BeEquivalentTo([_ch1.Id]);
    }

    [Fact]
    public async Task ChapterScoped_ActiveReviewSlot_StillBlocksArtworkOnOtherChapter()
    {
        Chapterwise();
        _db.SeriesWorkSlots.Add(SeriesWorkSlot.Create(_series.Id, _reviewer.Id, WorkType.Review, isDefault: true, _producer.Id));
        await _db.SaveChangesAsync();

        var conflict = await TakeArtwork(_ch2.Id);

        conflict!.BlockedReason.Should().Be(WorkConflictRules.ReviewerLocked);
    }

    [Fact]
    public async Task ChapterScoped_GetAssignableMembers_PassesChapterId()
    {
        Chapterwise();
        var auth = new WorkspaceAuthorizationService(_db);
        var handler = new GetAssignableMembersQueryHandler(_db, auth);

        var ch1Members = (await handler.Handle(new GetAssignableMembersQuery(_producer.Id, _series.Id, WorkType.Artwork, _ch1.Id), default)).Value!
            .ToDictionary(m => m.UserId);
        var ch2Members = (await handler.Handle(new GetAssignableMembersQuery(_producer.Id, _series.Id, WorkType.Artwork, _ch2.Id), default)).Value!
            .ToDictionary(m => m.UserId);

        ch1Members[_reviewer.Id].IsEligible.Should().BeFalse();
        ch1Members[_reviewer.Id].BlockedReason.Should().Be(WorkConflictRules.ReviewerLockedChapter);
        ch2Members[_reviewer.Id].IsEligible.Should().BeTrue();
        ch2Members[_reviewer.Id].BlockedReason.Should().BeNull();
    }
}
