using FluentAssertions;
using PanelForge.Application.Features.Auth.Queries.GetLandingContext;
using PanelForge.Application.Features.Chapters.Common;
using PanelForge.Domain.Entities.Identity;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.UnitTests.Common;
using Xunit;

namespace PanelForge.UnitTests.Application.Workspaces;

/// <summary>
/// TASK-63: lời mời tạo hàng WorkspaceMember Pending mà người được mời chưa đồng ý. Hàng này không được tính như thành viên:
/// không nhận thông báo nội bộ của studio, không được định tuyến vào studio như đã tham gia.
/// </summary>
public class PendingInviteeScopeTests
{
    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    private readonly StudioWorkspace _studio = StudioWorkspace.Create("Studio", Guid.NewGuid());

    public PendingInviteeScopeTests()
    {
        _db.StudioWorkspaces.Add(_studio);
        _db.SaveChanges();
    }

    private Guid AddMember(WorkspaceRole role, WorkspaceMemberStatus status)
    {
        var userId = Guid.NewGuid();
        _db.WorkspaceMembers.Add(WorkspaceMember.Create(_studio.Id, userId, role, status));
        _db.SaveChanges();
        return userId;
    }

    [Fact]
    public async Task ChapterNotificationRecipients_ExcludePendingAndRejectedInvitees()
    {
        var active = AddMember(WorkspaceRole.Producer, WorkspaceMemberStatus.Active);
        AddMember(WorkspaceRole.Producer, WorkspaceMemberStatus.Pending);
        AddMember(WorkspaceRole.Producer, WorkspaceMemberStatus.Rejected);

        var ids = await ChapterReviewRules.MemberIdsAsync(_db, _studio.Id, WorkspaceRole.Producer, Guid.NewGuid(), default);

        ids.Should().Equal(active);
    }

    [Fact]
    public async Task LandingContext_ListsOnlyJoinedStudios()
    {
        var user = User.Create("invitee@example.com", "Invitee", "hash");
        _db.Users.Add(user);
        _db.WorkspaceMembers.Add(WorkspaceMember.Create(_studio.Id, user.Id, WorkspaceRole.Writer, WorkspaceMemberStatus.Pending));
        var joined = StudioWorkspace.Create("Joined", Guid.NewGuid());
        _db.StudioWorkspaces.Add(joined);
        _db.WorkspaceMembers.Add(WorkspaceMember.Create(joined.Id, user.Id, WorkspaceRole.Artist));
        await _db.SaveChangesAsync();

        var result = await new GetLandingContextQueryHandler(_db).Handle(new GetLandingContextQuery(user.Id), default);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value!.Workspaces.Select(w => w.WorkspaceId).Should().Equal(joined.Id);
    }
}
