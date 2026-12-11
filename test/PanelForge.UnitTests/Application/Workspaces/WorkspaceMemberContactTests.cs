using FluentAssertions;
using Moq;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Workspaces.Queries.GetWorkspaceMembers;
using PanelForge.Domain.Entities.Identity;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.UnitTests.Common;
using Xunit;

namespace PanelForge.UnitTests.Application.Workspaces;

/// <summary>TASK-63: người mới được mời chưa đồng ý chia sẻ liên hệ, chỉ Producer thấy email/số điện thoại của họ.</summary>
public class WorkspaceMemberContactTests
{
    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    private readonly Guid _workspaceId = Guid.NewGuid();
    private readonly Guid _ownerId = Guid.NewGuid();
    private readonly Guid _artistId = Guid.NewGuid();
    private readonly Guid _inviteeId = Guid.NewGuid();

    public WorkspaceMemberContactTests()
    {
        var ws = StudioWorkspace.Create("Studio", _ownerId);
        typeof(StudioWorkspace).GetProperty(nameof(StudioWorkspace.Id))!.SetValue(ws, _workspaceId);
        _db.StudioWorkspaces.Add(ws);

        AddMember(_ownerId, "owner@example.com", WorkspaceRole.Producer, WorkspaceMemberStatus.Active);
        AddMember(_artistId, "artist@example.com", WorkspaceRole.Artist, WorkspaceMemberStatus.Active);
        AddMember(_inviteeId, "invitee@example.com", WorkspaceRole.Writer, WorkspaceMemberStatus.Pending);
        _db.SaveChanges();
    }

    private void AddMember(Guid userId, string email, WorkspaceRole role, WorkspaceMemberStatus status)
    {
        var user = User.Create(email, email.Split('@')[0], "hash", role: SystemRole.User);
        typeof(User).GetProperty(nameof(User.Id))!.SetValue(user, userId);
        typeof(User).GetProperty(nameof(User.PhoneNumber))!.SetValue(user, "0900000000");
        _db.Users.Add(user);
        _db.WorkspaceMembers.Add(WorkspaceMember.Create(_workspaceId, userId, role, status));
    }

    private GetWorkspaceMembersQueryHandler Handler()
    {
        var auth = new Mock<IWorkspaceAuthorizationService>();
        auth.Setup(a => a.IsMemberAsync(It.IsAny<Guid>(), _workspaceId, It.IsAny<CancellationToken>())).ReturnsAsync(true);
        return new GetWorkspaceMembersQueryHandler(_db, auth.Object);
    }

    [Fact]
    public async Task NonProducer_DoesNotSeeContactOfPendingInvitee()
    {
        var result = await Handler().Handle(new GetWorkspaceMembersQuery(_artistId, _workspaceId), default);

        result.IsSuccess.Should().BeTrue();
        var invitee = result.Value!.Single(m => m.UserId == _inviteeId);
        invitee.Email.Should().BeEmpty();
        invitee.PhoneNumber.Should().BeNull();
        result.Value!.Single(m => m.UserId == _ownerId).Email.Should().Be("owner@example.com");
    }

    [Fact]
    public async Task Producer_SeesContactOfPendingInvitee()
    {
        var result = await Handler().Handle(new GetWorkspaceMembersQuery(_ownerId, _workspaceId), default);

        result.IsSuccess.Should().BeTrue();
        var invitee = result.Value!.Single(m => m.UserId == _inviteeId);
        invitee.Email.Should().Be("invitee@example.com");
        invitee.PhoneNumber.Should().Be("0900000000");
    }
}
