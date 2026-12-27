using FluentAssertions;
using PanelForge.Application.Common;
using PanelForge.Application.Features.SeriesWork.Commands.SetWorkSlot;
using PanelForge.Application.Features.SeriesWork.Common;
using PanelForge.Application.Features.SeriesWork.Queries.GetAssignableMembers;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Identity;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Domain.Rules;
using PanelForge.Infrastructure.Persistence;
using PanelForge.Infrastructure.Services;
using PanelForge.UnitTests.Common;
using Microsoft.EntityFrameworkCore;
using Xunit;
using DomainSeries = PanelForge.Domain.Entities.Content.Series;

namespace PanelForge.UnitTests.Application.SeriesWork;

/// <summary>Plan 41 (SWS-D5..D8): luật xung đột làm và duyệt, khe việc và danh sách người nhận việc.</summary>
public class SeriesWorkSlotTests
{
    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    private readonly User _producer = User.Create("p@x.test", "Producer");
    private readonly User _artist = User.Create("a@x.test", "Artist");
    private readonly User _editor = User.Create("e@x.test", "Editor");
    private readonly User _writer = User.Create("w@x.test", "Writer");
    private readonly User _publisher = User.Create("pub@x.test", "Publisher");
    private readonly DomainSeries _series;

    public SeriesWorkSlotTests()
    {
        var studio = StudioWorkspace.Create("Studio", _producer.Id);
        _db.StudioWorkspaces.Add(studio);
        _series = DomainSeries.Create(studio.Id, "S", ReadingDirection.RightToLeft);
        _db.Series.Add(_series);
        _db.Users.AddRange(_producer, _artist, _editor, _writer, _publisher);
        _db.WorkspaceMembers.AddRange(
            WorkspaceMember.Create(studio.Id, _producer.Id, WorkspaceRole.Producer),
            WorkspaceMember.Create(studio.Id, _artist.Id, WorkspaceRole.Member),
            WorkspaceMember.Create(studio.Id, _editor.Id, WorkspaceRole.Member),
            WorkspaceMember.Create(studio.Id, _writer.Id, WorkspaceRole.Member),
            WorkspaceMember.Create(studio.Id, _publisher.Id, WorkspaceRole.Publisher));
        _db.SeriesWorkSlots.AddRange(
            TestSlot.Of(_series.Id, _artist.Id, WorkspaceRole.Artist),
            TestSlot.Of(_series.Id, _editor.Id, WorkspaceRole.Editor),
            TestSlot.Of(_series.Id, _writer.Id, WorkspaceRole.Writer));
        _db.SaveChanges();
    }

    private WorkspaceAuthorizationService Auth => new(_db);

    private Task<Result<IReadOnlyList<PanelForge.Application.Features.SeriesWork.Models.WorkSlotDto>>> SetSlot(WorkType type, params Guid[] users) =>
        new SetWorkSlotCommandHandler(_db, Auth).Handle(new SetWorkSlotCommand(_producer.Id, _series.Id, type, users), default);

    [Theory]
    [InlineData(new[] { WorkType.Artwork }, false, WorkType.Review, WorkConflictRules.HoldsProductionWork)]
    [InlineData(new[] { WorkType.Lettering }, false, WorkType.Review, WorkConflictRules.HoldsProductionWork)]
    [InlineData(new[] { WorkType.Translation }, false, WorkType.Review, WorkConflictRules.HoldsProductionWork)]
    [InlineData(new WorkType[0], true, WorkType.Artwork, WorkConflictRules.ReviewerLocked)]
    [InlineData(new[] { WorkType.Review }, true, WorkType.Translation, WorkConflictRules.ReviewerLocked)]
    [InlineData(new[] { WorkType.Review }, true, WorkType.Script, null)]
    [InlineData(new[] { WorkType.Artwork }, false, WorkType.Script, null)]
    [InlineData(new[] { WorkType.Script }, false, WorkType.Review, null)]
    [InlineData(new WorkType[0], false, WorkType.Review, null)]
    [InlineData(new[] { WorkType.Artwork }, false, WorkType.Lettering, null)]
    public void WorkConflictRules_Check(WorkType[] held, bool everReviewed, WorkType requested, string? expected) =>
        WorkConflictRules.Check(held.ToHashSet(), everReviewed, requested).Should().Be(expected);

    [Fact]
    public async Task Validator_ArtistTakingReview_IsBlocked()
    {
        var conflict = await WorkConflictValidator.EnsureCanTakeAsync(_db, _series.Id, _artist.Id, WorkType.Review, _producer.Id, default);

        conflict!.BlockedReason.Should().Be(WorkConflictRules.HoldsProductionWork);
        _db.ChangeTracker.Entries<SeriesWorkSlot>().Should().NotContain(e => e.State == EntityState.Added);
    }

    [Fact]
    public async Task Validator_ReviewerTakingArtwork_IsLocked()
    {
        var conflict = await WorkConflictValidator.EnsureCanTakeAsync(_db, _series.Id, _editor.Id, WorkType.Artwork, _producer.Id, default);

        conflict!.BlockedReason.Should().Be(WorkConflictRules.ReviewerLocked);
        conflict.ToFailure<int>().ErrorCode.Should().Be(ResultErrorCodes.WorkConflict);
    }

    [Fact]
    public async Task Validator_SameBatchArtworkAndReview_IsBlocked()
    {
        var conflict = await WorkConflictValidator.EnsureCanTakeAsync(
            _db, _series.Id, _writer.Id, [WorkType.Artwork, WorkType.Review], _producer.Id, default);

        conflict.Should().NotBeNull();
    }

    [Fact]
    public async Task Validator_ScriptNeverConflicts_AndAddsMarkerSlot()
    {
        (await WorkConflictValidator.EnsureCanTakeAsync(_db, _series.Id, _editor.Id, WorkType.Script, _producer.Id, default))
            .Should().BeNull();
        await _db.SaveChangesAsync();

        _db.SeriesWorkSlots.Should().ContainSingle(s => s.UserId == _editor.Id && s.WorkType == WorkType.Script && !s.IsDefault);
    }

    [Fact]
    public async Task Validator_FormerArtistWithoutOpenWork_CanMoveToReview()
    {
        (await _db.SeriesWorkSlots.SingleAsync(s => s.UserId == _artist.Id)).End();
        await _db.SaveChangesAsync();

        (await WorkConflictValidator.EnsureCanTakeAsync(_db, _series.Id, _artist.Id, WorkType.Review, _producer.Id, default))
            .Should().BeNull();
    }

    [Fact]
    public async Task GetAssignableMembers_MarksBlockedWithReason()
    {
        var result = await new GetAssignableMembersQueryHandler(_db, Auth)
            .Handle(new GetAssignableMembersQuery(_producer.Id, _series.Id, WorkType.Review), default);

        result.IsSuccess.Should().BeTrue();
        var rows = result.Value!.ToDictionary(m => m.UserId);
        rows.Should().NotContainKey(_publisher.Id);
        rows[_artist.Id].IsEligible.Should().BeFalse();
        rows[_artist.Id].BlockedReason.Should().Be(WorkConflictRules.HoldsProductionWork);
        rows[_writer.Id].IsEligible.Should().BeTrue();
        rows[_editor.Id].HeldWorkTypes.Should().Contain(WorkType.Review);
    }

    [Fact]
    public async Task GetAssignableMembers_ByMember_IsForbidden()
    {
        var result = await new GetAssignableMembersQueryHandler(_db, Auth)
            .Handle(new GetAssignableMembersQuery(_artist.Id, _series.Id, WorkType.Artwork), default);

        result.ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
    }

    [Fact]
    public async Task PutWorkSlots_EndsRemovedReviewSlot_KeepsReviewMarker()
    {
        (await SetSlot(WorkType.Review)).IsSuccess.Should().BeTrue();

        var review = await _db.SeriesWorkSlots.SingleAsync(s => s.UserId == _editor.Id && s.WorkType == WorkType.Review);
        review.IsActive.Should().BeFalse();

        // SWS-D6: đã từng Duyệt thì không quay lại Vẽ/Chữ/Dịch, kể cả khi khe Duyệt đã kết thúc
        var result = await SetSlot(WorkType.Artwork, _artist.Id, _editor.Id);
        result.ErrorCode.Should().Be(ResultErrorCodes.WorkConflict);
    }

    [Fact]
    public async Task PutWorkSlots_EndedReviewer_KeepsReadRole()
    {
        await SetSlot(WorkType.Review);

        // SWS-D12: hết việc vẫn đọc và góp ý được, nhưng thao tác ghi đòi việc đang giữ
        (await Auth.HasSeriesReadRoleAsync(_editor.Id, _series.Id, [WorkspaceRole.Editor])).Should().BeTrue();
        (await Auth.HasSeriesRoleAsync(_editor.Id, _series.Id, [WorkspaceRole.Editor])).Should().BeFalse();
        (await SeriesCapabilities.UserIdsWithRoleAsync(_db, _series.WorkspaceId, _series.Id, WorkspaceRole.Editor, default))
            .Should().NotContain(_editor.Id);
    }

    [Fact]
    public async Task PutWorkSlots_Publisher_IsRejected()
    {
        var result = await SetSlot(WorkType.Script, _writer.Id, _publisher.Id);

        result.IsSuccess.Should().BeFalse();
        _db.SeriesWorkSlots.Should().NotContain(s => s.UserId == _publisher.Id);
    }

    [Fact]
    public async Task PutWorkSlots_ByMember_IsForbidden()
    {
        var result = await new SetWorkSlotCommandHandler(_db, Auth)
            .Handle(new SetWorkSlotCommand(_editor.Id, _series.Id, WorkType.Script, [_editor.Id]), default);

        result.ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
    }
}
