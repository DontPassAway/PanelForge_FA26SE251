using FluentAssertions;
using Moq;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Workspaces.Commands.UpdateMemberRole;
using PanelForge.Application.Common;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Identity;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Services;
using PanelForge.UnitTests.Common;
using Xunit;

namespace PanelForge.UnitTests.Application.SeriesWork;

/// <summary>Plan 41: Studio chỉ có Producer / Publisher / Member; quyền theo vai nghề trong Series lấy từ khe việc.</summary>
public class SeriesCapabilityAuthTests
{
    private readonly Guid _ownerId = Guid.NewGuid();
    private readonly User _artist = User.Create("artist@test.com", "Artist");
    private readonly StudioWorkspace _workspace;
    private readonly Series _series;
    private readonly List<WorkspaceMember> _wsMembers = [];
    private readonly List<SeriesWorkSlot> _seriesMembers = [];
    private readonly Mock<IPanelForgeDbContext> _db = new();

    public SeriesCapabilityAuthTests()
    {
        _workspace = StudioWorkspace.Create("Studio", _ownerId);
        _series = Series.Create(_workspace.Id, "S", ReadingDirection.RightToLeft);
        _db.Setup(d => d.Users).Returns(DbSetMockHelper.CreateDbSetMock(new List<User> { _artist }));
        _db.Setup(d => d.StudioWorkspaces).Returns(DbSetMockHelper.CreateDbSetMock(new List<StudioWorkspace> { _workspace }));
        _db.Setup(d => d.Series).Returns(DbSetMockHelper.CreateDbSetMock(new List<Series> { _series }));
        _db.Setup(d => d.WorkspaceMembers).Returns(DbSetMockHelper.CreateDbSetMock(_wsMembers));
        _db.Setup(d => d.SeriesWorkSlots).Returns(DbSetMockHelper.CreateDbSetMock(_seriesMembers));
        _db.Setup(d => d.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);
        _db.EnsureWorkSets();
    }

    private WorkspaceAuthorizationService Auth => new(_db.Object);

    private Mock<IWorkspaceAuthorizationService> ProducerActor()
    {
        var auth = new Mock<IWorkspaceAuthorizationService>();
        auth.Setup(a => a.IsOwnerOrProducerAsync(_ownerId, _workspace.Id, It.IsAny<CancellationToken>())).ReturnsAsync(true);
        return auth;
    }

    [Fact]
    public async Task SeriesAccess_ActiveStudioMemberCanRead_ButHasNoRoleUntilAddedToSeries()
    {
        _wsMembers.Add(WorkspaceMember.Create(_workspace.Id, _artist.Id, WorkspaceRole.Member));

        (await Auth.IsSeriesMemberAsync(_artist.Id, _series.Id)).Should().BeTrue();
        (await Auth.HasSeriesRoleAsync(_artist.Id, _series.Id, [WorkspaceRole.Artist])).Should().BeFalse();
    }

    [Theory]
    [InlineData(WorkspaceMemberStatus.Pending)]
    [InlineData(WorkspaceMemberStatus.Rejected)]
    public async Task StaleSeriesMembership_WithoutActiveWorkspaceMembership_IsDenied(WorkspaceMemberStatus status)
    {
        _wsMembers.Add(WorkspaceMember.Create(_workspace.Id, _artist.Id, WorkspaceRole.Artist, status));
        _seriesMembers.Add(TestSlot.Of(_series.Id, _artist.Id, WorkspaceRole.Artist));

        (await Auth.IsSeriesMemberAsync(_artist.Id, _series.Id)).Should().BeFalse();
        (await Auth.HasSeriesRoleAsync(_artist.Id, _series.Id, [WorkspaceRole.Artist])).Should().BeFalse();
    }

    [Fact]
    public async Task RemovedFromWorkspace_LosesSeriesAccess()
    {
        _seriesMembers.Add(TestSlot.Of(_series.Id, _artist.Id, WorkspaceRole.Artist)); // không còn dòng Workspace

        (await Auth.IsSeriesMemberAsync(_artist.Id, _series.Id)).Should().BeFalse();
    }

    [Fact]
    public async Task HasWorkspaceRole_AcceptsSpecialistRoleHeldInAnySeriesOfStudio()
    {
        _wsMembers.Add(WorkspaceMember.Create(_workspace.Id, _artist.Id, WorkspaceRole.Member));
        _seriesMembers.Add(TestSlot.Of(_series.Id, _artist.Id, WorkspaceRole.Editor));

        (await Auth.HasWorkspaceRoleAsync(_artist.Id, _workspace.Id, [WorkspaceRole.Editor])).Should().BeTrue();
        (await Auth.HasWorkspaceRoleAsync(_artist.Id, _workspace.Id, [WorkspaceRole.Artist])).Should().BeFalse();

        // Người khác trong Studio không được "mượn" vai trò Editor của _artist
        var other = Guid.NewGuid();
        _wsMembers.Add(WorkspaceMember.Create(_workspace.Id, other, WorkspaceRole.Member));
        (await Auth.HasWorkspaceRoleAsync(other, _workspace.Id, [WorkspaceRole.Editor])).Should().BeFalse();
    }

    [Fact]
    public async Task HasSeriesRole_UsesSeriesRole()
    {
        _wsMembers.Add(WorkspaceMember.Create(_workspace.Id, _artist.Id, WorkspaceRole.Member));
        _seriesMembers.Add(TestSlot.Of(_series.Id, _artist.Id, WorkspaceRole.Writer));

        (await Auth.HasSeriesRoleAsync(_artist.Id, _series.Id, [WorkspaceRole.Writer])).Should().BeTrue();
        (await Auth.HasSeriesRoleAsync(_artist.Id, _series.Id, [WorkspaceRole.Artist])).Should().BeFalse();
    }

    [Fact]
    public async Task StudioRole_SpecialistRole_IsRejected()
    {
        _wsMembers.Add(WorkspaceMember.Create(_workspace.Id, _artist.Id, WorkspaceRole.Member));

        var result = await new UpdateMemberRoleCommandHandler(_db.Object, ProducerActor().Object)
            .Handle(new UpdateMemberRoleCommand(_ownerId, _workspace.Id, _artist.Id, WorkspaceRole.Artist), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(ResultErrorCodes.Validation);
    }

    [Fact]
    public async Task StudioRoleChange_DoesNotTouchSeriesRoles()
    {
        var wsMember = WorkspaceMember.Create(_workspace.Id, _artist.Id, WorkspaceRole.Member);
        typeof(WorkspaceMember).GetProperty(nameof(WorkspaceMember.User))!.SetValue(wsMember, _artist); // mock không chạy Include
        _wsMembers.Add(wsMember);
        _seriesMembers.Add(TestSlot.Of(_series.Id, _artist.Id, WorkspaceRole.Artist));
        var otherSeriesMember = TestSlot.Of(Guid.NewGuid(), _artist.Id, WorkspaceRole.Artist); // Series của Workspace khác
        _seriesMembers.Add(otherSeriesMember);

        var result = await new UpdateMemberRoleCommandHandler(_db.Object, ProducerActor().Object)
            .Handle(new UpdateMemberRoleCommand(_ownerId, _workspace.Id, _artist.Id, WorkspaceRole.Producer), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        _seriesMembers.Single(m => m.SeriesId == _series.Id).IsActive.Should().BeTrue();
        otherSeriesMember.IsActive.Should().BeTrue();
        _db.Verify(d => d.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }
    [Fact]
    public async Task StudioRoleChangeToPublisher_FormerEditorWithActiveReview_ReleasesReviewLocks()
    {
        var wsMember = WorkspaceMember.Create(_workspace.Id, _artist.Id, WorkspaceRole.Member);
        typeof(WorkspaceMember).GetProperty(nameof(WorkspaceMember.User))!.SetValue(wsMember, _artist); // mock không chạy Include
        _wsMembers.Add(wsMember);
        var review = TestSlot.Of(_series.Id, _artist.Id, WorkspaceRole.Editor);
        _seriesMembers.Add(review);
        var cell = StageTask.Create(_series.Id, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        cell.AssignTo(Guid.NewGuid(), true);
        cell.Start(true);
        cell.Submit(null, true);
        cell.OpenReview(_artist.Id);
        _db.Setup(d => d.StageTasks).Returns(DbSetMockHelper.CreateDbSetMock(new List<StageTask> { cell }));

        var result = await new UpdateMemberRoleCommandHandler(_db.Object, ProducerActor().Object)
            .Handle(new UpdateMemberRoleCommand(_ownerId, _workspace.Id, _artist.Id, WorkspaceRole.Publisher), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        review.IsActive.Should().BeFalse();
        cell.Status.Should().Be(StageTaskStatus.Submitted);
        cell.ReviewerUserId.Should().BeNull();
    }
}
