using FluentAssertions;
using Moq;
using PanelForge.Application.Common;
using PanelForge.Application.Features.Admin.Commands.AssignUserRole;
using PanelForge.Application.Features.Admin.Commands.CreateUserByAdmin;
using PanelForge.Application.Features.Admin.Commands.DeactivateUser;
using PanelForge.Application.Features.Admin.Commands.UpdateUserByAdmin;
using PanelForge.Application.Features.Admin.Commands.ToggleUserStatus;
using PanelForge.Application.Features.Admin.Queries.GetAdminUsers;
using PanelForge.Application.Common.Interfaces.Authentication;
using PanelForge.Domain.Entities.Identity;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.UnitTests.Common;
using Xunit;

namespace PanelForge.UnitTests.Application.Admin;

public class AdminUserCommandTests
{
    [Fact]
    public async Task AssignRole_Producer_ShouldGrantStudioCreationAndKeepUserRole()
    {
        await using var db = InMemoryDb.Create();
        var user = User.Create("a@test.com", "A");
        db.Users.Add(user);
        await db.SaveChangesAsync();

        var result = await new AssignUserRoleCommandHandler(db)
            .Handle(new AssignUserRoleCommand(user.Id, "Producer"), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value!.NewRole.Should().Be("User");
        result.Value.CanCreateStudio.Should().BeTrue();
    }

    [Fact]
    public async Task AssignRole_DemotingAdmin_ShouldRevokeAllSessions()
    {
        await using var db = InMemoryDb.Create();
        var keeper = User.Create("keeper@test.com", "Keeper");
        keeper.AssignSystemRole(SystemRole.Admin);
        var demoted = User.Create("old-admin@test.com", "Old Admin");
        demoted.AssignSystemRole(SystemRole.Admin);
        db.Users.AddRange(keeper, demoted);
        var session = RefreshToken.Create(demoted.Id, "hash-1", DateTime.UtcNow.AddDays(1));
        var otherUserSession = RefreshToken.Create(keeper.Id, "hash-2", DateTime.UtcNow.AddDays(1));
        db.RefreshTokens.AddRange(session, otherUserSession);
        await db.SaveChangesAsync();

        var result = await new AssignUserRoleCommandHandler(db)
            .Handle(new AssignUserRoleCommand(demoted.Id, "User"), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        session.RevokedAt.Should().NotBeNull();
        otherUserSession.RevokedAt.Should().BeNull();
    }

    [Fact]
    public async Task AssignRole_SameRole_ShouldKeepSessions()
    {
        await using var db = InMemoryDb.Create();
        var user = User.Create("u@test.com", "U");
        db.Users.Add(user);
        var session = RefreshToken.Create(user.Id, "hash-1", DateTime.UtcNow.AddDays(1));
        db.RefreshTokens.Add(session);
        await db.SaveChangesAsync();

        await new AssignUserRoleCommandHandler(db)
            .Handle(new AssignUserRoleCommand(user.Id, "User"), CancellationToken.None);

        session.RevokedAt.Should().BeNull();
    }

    [Fact]
    public async Task AssignRole_AdminForWorkspaceMember_ShouldBeBlocked_BR07()
    {
        await using var db = InMemoryDb.Create();
        var user = User.Create("m@test.com", "M");
        db.Users.Add(user);
        db.WorkspaceMembers.Add(WorkspaceMember.Create(Guid.NewGuid(), user.Id, WorkspaceRole.Writer));
        await db.SaveChangesAsync();

        var result = await new AssignUserRoleCommandHandler(db)
            .Handle(new AssignUserRoleCommand(user.Id, "Admin"), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().BeNull();
        user.Role.Should().Be(SystemRole.User);
    }

    [Fact]
    public async Task AssignRole_UnknownUser_ShouldReturnNotFoundCode()
    {
        await using var db = InMemoryDb.Create();

        var result = await new AssignUserRoleCommandHandler(db)
            .Handle(new AssignUserRoleCommand(Guid.NewGuid(), "Admin"), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(ResultErrorCodes.NotFound);
    }

    [Fact]
    public async Task CreateUser_DuplicateEmail_ShouldFail()
    {
        await using var db = InMemoryDb.Create();
        db.Users.Add(User.Create("dup@test.com", "Dup"));
        await db.SaveChangesAsync();
        var hasher = new Mock<IPasswordHasher>();
        hasher.Setup(h => h.HashPassword(It.IsAny<string>())).Returns("hash");

        var result = await new CreateUserByAdminCommandHandler(db, hasher.Object).Handle(
            new CreateUserByAdminCommand(" DUP@test.com ", "Other", "secret1", null, SystemRole.User, true),
            CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task CreateUser_Active_ShouldConfirmEmailAndNormalize()
    {
        await using var db = InMemoryDb.Create();
        var hasher = new Mock<IPasswordHasher>();
        hasher.Setup(h => h.HashPassword("secret1")).Returns("hash");

        var result = await new CreateUserByAdminCommandHandler(db, hasher.Object).Handle(
            new CreateUserByAdminCommand(" New@Test.com ", "New", "secret1", null, SystemRole.User, true),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value!.Email.Should().Be("new@test.com");
        result.Value.IsActive.Should().BeTrue();
        result.Value.IsEmailConfirmed.Should().BeTrue();
    }

    [Fact]
    public async Task ToggleStatus_ShouldFlipIsActive()
    {
        await using var db = InMemoryDb.Create();
        var user = User.Create("t@test.com", "T");
        db.Users.Add(user);
        await db.SaveChangesAsync();
        var wasActive = user.IsActive;

        var result = await new ToggleUserStatusCommandHandler(db)
            .Handle(new ToggleUserStatusCommand(user.Id), CancellationToken.None);

        result.Value!.IsActive.Should().Be(!wasActive);
    }

    [Fact]
    public async Task GetUsers_ShouldClampPageSizeAndReturnTotal()
    {
        await using var db = InMemoryDb.Create();
        db.Users.AddRange(User.Create("1@test.com", "1"), User.Create("2@test.com", "2"));
        await db.SaveChangesAsync();

        var result = await new GetAdminUsersQueryHandler(db)
            .Handle(new GetAdminUsersQuery(Page: 0, PageSize: 500), CancellationToken.None);

        result.Value!.Total.Should().Be(2);
        result.Value.Page.Should().Be(1);
        result.Value.PageSize.Should().Be(20);
        result.Value.Items.Should().HaveCount(2);
    }

    // ─── Spec Q44: Publisher là vai cấp Studio, Admin không gán Publisher như vai hệ thống ─────────

    [Fact]
    public async Task AssignUserRole_Publisher_IsRejectedAsSystemRole()
    {
        await using var db = InMemoryDb.Create();
        var other = User.Create("other@test.com", "Other User", role: SystemRole.User);
        db.Users.Add(other);
        await db.SaveChangesAsync();

        var assignRes = await new AssignUserRoleCommandHandler(db)
            .Handle(new AssignUserRoleCommand(other.Id, "Publisher"), CancellationToken.None);

        assignRes.IsSuccess.Should().BeFalse();
        db.Users.Single(u => u.Id == other.Id).Role.Should().Be(SystemRole.User);
    }

    [Fact]
    public async Task LastActiveAdmin_CannotBeDemotedLockedOrDeactivated()
    {
        await using var db = InMemoryDb.Create();
        var admin = User.Create("root@test.com", "Root", role: SystemRole.Admin);
        admin.Activate();
        db.Users.Add(admin);
        await db.SaveChangesAsync();

        var assign = await new AssignUserRoleCommandHandler(db)
            .Handle(new AssignUserRoleCommand(admin.Id, "User"), CancellationToken.None);
        var update = await new UpdateUserByAdminCommandHandler(db)
            .Handle(new UpdateUserByAdminCommand(admin.Id, "Root", null, SystemRole.Admin, false), CancellationToken.None);
        var toggle = await new ToggleUserStatusCommandHandler(db)
            .Handle(new ToggleUserStatusCommand(admin.Id), CancellationToken.None);
        var deactivate = await new DeactivateUserCommandHandler(db)
            .Handle(new DeactivateUserCommand(admin.Id), CancellationToken.None);

        new[] { assign.ErrorCode, update.ErrorCode, toggle.ErrorCode, deactivate.ErrorCode }
            .Should().AllBe(ResultErrorCodes.Conflict);
        admin.Role.Should().Be(SystemRole.Admin);
        admin.IsActive.Should().BeTrue();
    }

    [Fact]
    public async Task AdminCreatedInApp_AllowsDemotingTheOriginalAdmin()
    {
        await using var db = InMemoryDb.Create();
        var hasher = new Mock<IPasswordHasher>();
        hasher.Setup(h => h.HashPassword(It.IsAny<string>())).Returns("hash");
        var root = User.Create("root@test.com", "Root", role: SystemRole.Admin);
        root.Activate();
        db.Users.Add(root);
        await db.SaveChangesAsync();

        var created = await new CreateUserByAdminCommandHandler(db, hasher.Object).Handle(
            new CreateUserByAdminCommand("second@test.com", "Second", "Secret#123", null, SystemRole.Admin, true),
            CancellationToken.None);
        var demote = await new AssignUserRoleCommandHandler(db)
            .Handle(new AssignUserRoleCommand(root.Id, "User"), CancellationToken.None);

        created.IsSuccess.Should().BeTrue();
        created.Value!.Role.Should().Be("Admin");
        demote.IsSuccess.Should().BeTrue();
        root.Role.Should().Be(SystemRole.User);
    }
}
