using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.AiImages.Commands.CreateBibleAiImageDraft;
using PanelForge.Domain.Entities.Bible;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Identity;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence.Seeders;
using PanelForge.Infrastructure.Services;
using PanelForge.UnitTests.Ai;
using PanelForge.UnitTests.Common;
using Xunit;

namespace PanelForge.UnitTests.Infrastructure.Services;

public class WorkspaceAuthorizationServiceTests
{
    private readonly Mock<IPanelForgeDbContext> _dbContextMock;
    private readonly WorkspaceAuthorizationService _service;

    public WorkspaceAuthorizationServiceTests()
    {
        _dbContextMock = new Mock<IPanelForgeDbContext>();
        _service = new WorkspaceAuthorizationService(_dbContextMock.Object);
    }

    [Fact]
    public async Task IsOwnerAsync_AdminUser_ShouldReturnFalse()
    {
        // BR-07: Administrator không có quyền cấp Workspace, kể cả khi là OwnerId
        var admin = User.Create("admin@test.com", "Admin");
        admin.AssignSystemRole(SystemRole.Admin);
        var workspace = StudioWorkspace.Create("Studio", admin.Id);

        _dbContextMock.Setup(db => db.Users).Returns(DbSetMockHelper.CreateDbSetMock(new List<User> { admin }));
        _dbContextMock.Setup(db => db.StudioWorkspaces).Returns(DbSetMockHelper.CreateDbSetMock(new List<StudioWorkspace> { workspace }));

        var result = await _service.IsOwnerAsync(admin.Id, workspace.Id);
        result.Should().BeFalse();
    }

    [Fact]
    public async Task AdminUser_WithMemberRow_ShouldBeDeniedEverywhere()
    {
        // BR-07: kể cả dữ liệu cũ còn sót dòng workspace_members, Admin vẫn bị từ chối
        var admin = User.Create("admin@test.com", "Admin");
        admin.AssignSystemRole(SystemRole.Admin);
        var workspace = StudioWorkspace.Create("Studio", Guid.NewGuid());
        var member = WorkspaceMember.Create(workspace.Id, admin.Id, WorkspaceRole.Producer);

        _dbContextMock.Setup(db => db.Users).Returns(DbSetMockHelper.CreateDbSetMock(new List<User> { admin }));
        _dbContextMock.Setup(db => db.StudioWorkspaces).Returns(DbSetMockHelper.CreateDbSetMock(new List<StudioWorkspace> { workspace }));
        _dbContextMock.Setup(db => db.WorkspaceMembers).Returns(DbSetMockHelper.CreateDbSetMock(new List<WorkspaceMember> { member }));

        (await _service.IsMemberAsync(admin.Id, workspace.Id)).Should().BeFalse();
        (await _service.IsOwnerOrProducerAsync(admin.Id, workspace.Id)).Should().BeFalse();
        (await _service.HasWorkspaceRoleAsync(admin.Id, workspace.Id, new[] { WorkspaceRole.Producer })).Should().BeFalse();
        (await _service.GetMemberRoleAsync(admin.Id, workspace.Id)).Should().BeNull();
    }

    [Fact]
    public async Task IsOwnerAsync_OwnerUser_ShouldReturnTrue()
    {
        var owner = User.Create("owner@test.com", "Owner");
        var workspace = StudioWorkspace.Create("Studio", owner.Id);

        var users = new List<User> { owner };
        var workspaces = new List<StudioWorkspace> { workspace };

        _dbContextMock.Setup(db => db.Users).Returns(DbSetMockHelper.CreateDbSetMock(users));
        _dbContextMock.Setup(db => db.StudioWorkspaces).Returns(DbSetMockHelper.CreateDbSetMock(workspaces));

        var result = await _service.IsOwnerAsync(owner.Id, workspace.Id);
        result.Should().BeTrue();
    }

    [Fact]
    public async Task IsOwnerAsync_NonOwnerUser_ShouldReturnFalse()
    {
        var user = User.Create("member@test.com", "Member");
        var workspace = StudioWorkspace.Create("Studio", Guid.NewGuid()); // different owner

        var users = new List<User> { user };
        var workspaces = new List<StudioWorkspace> { workspace };

        _dbContextMock.Setup(db => db.Users).Returns(DbSetMockHelper.CreateDbSetMock(users));
        _dbContextMock.Setup(db => db.StudioWorkspaces).Returns(DbSetMockHelper.CreateDbSetMock(workspaces));

        var result = await _service.IsOwnerAsync(user.Id, workspace.Id);
        result.Should().BeFalse();
    }

    [Fact]
    public async Task HasWorkspaceRoleAsync_MatchingRole_ShouldReturnTrue()
    {
        var user = User.Create("writer@test.com", "Writer");
        var workspace = StudioWorkspace.Create("Studio", Guid.NewGuid());
        var member = WorkspaceMember.Create(workspace.Id, user.Id, WorkspaceRole.Writer);

        var users = new List<User> { user };
        var workspaces = new List<StudioWorkspace> { workspace };
        var members = new List<WorkspaceMember> { member };

        _dbContextMock.Setup(db => db.Users).Returns(DbSetMockHelper.CreateDbSetMock(users));
        _dbContextMock.Setup(db => db.StudioWorkspaces).Returns(DbSetMockHelper.CreateDbSetMock(workspaces));
        _dbContextMock.Setup(db => db.WorkspaceMembers).Returns(DbSetMockHelper.CreateDbSetMock(members));

        var result = await _service.HasWorkspaceRoleAsync(
            user.Id,
            workspace.Id,
            new[] { WorkspaceRole.Producer, WorkspaceRole.Writer });

        result.Should().BeTrue();
    }

    [Fact]
    public async Task HasWorkspaceRoleAsync_NotMatchingRole_ShouldReturnFalse()
    {
        var user = User.Create("editor@test.com", "Editor");
        var workspace = StudioWorkspace.Create("Studio", Guid.NewGuid());
        var member = WorkspaceMember.Create(workspace.Id, user.Id, WorkspaceRole.Editor);

        var users = new List<User> { user };
        var workspaces = new List<StudioWorkspace> { workspace };
        var members = new List<WorkspaceMember> { member };

        _dbContextMock.Setup(db => db.Users).Returns(DbSetMockHelper.CreateDbSetMock(users));
        _dbContextMock.Setup(db => db.StudioWorkspaces).Returns(DbSetMockHelper.CreateDbSetMock(workspaces));
        _dbContextMock.Setup(db => db.WorkspaceMembers).Returns(DbSetMockHelper.CreateDbSetMock(members));
        // Spec D10: không giữ vai trò Writer ở Series nào của Studio
        _dbContextMock.Setup(db => db.SeriesWorkSlots).Returns(DbSetMockHelper.CreateDbSetMock(new List<SeriesWorkSlot>()));
        _dbContextMock.Setup(db => db.Series).Returns(DbSetMockHelper.CreateDbSetMock(new List<Series>()));

        var result = await _service.HasWorkspaceRoleAsync(
            user.Id,
            workspace.Id,
            new[] { WorkspaceRole.Producer, WorkspaceRole.Writer });

        result.Should().BeFalse();
    }

    [Fact]
    public async Task GetMemberRoleAsync_Owner_ShouldReturnProducerRole()
    {
        var ownerId = Guid.NewGuid();
        var workspace = StudioWorkspace.Create("Studio", ownerId);

        _dbContextMock.Setup(db => db.Users)
            .Returns(DbSetMockHelper.CreateDbSetMock(new List<User>()));
        _dbContextMock.Setup(db => db.StudioWorkspaces)
            .Returns(DbSetMockHelper.CreateDbSetMock(new List<StudioWorkspace> { workspace }));

        var role = await _service.GetMemberRoleAsync(ownerId, workspace.Id);
        role.Should().Be(WorkspaceRole.Producer);
    }

    [Fact]
    public async Task GetSeriesMemberRoleAsync_EndedArtworkSlot_ReturnsNull_AndBlocksArtistOnlyAiCommand()
    {
        var h = await AiHarness.CreateAsync();
        var endedArtistId = Guid.NewGuid();
        var endedSlot = TestSlot.Of(AiDemoSeeder.SeriesId, endedArtistId, WorkspaceRole.Artist);
        endedSlot.End();
        h.Db.WorkspaceMembers.Add(WorkspaceMember.Create(AiDemoSeeder.WorkspaceId, endedArtistId, WorkspaceRole.Member));
        h.Db.SeriesWorkSlots.Add(endedSlot);

        var bible = await h.Db.SeriesBibles.SingleAsync(b => b.SeriesId == AiDemoSeeder.SeriesId);
        var entry = BibleEntry.Create(bible.Id, BibleEntryCategory.Character, "MAI", "Mai", "Cô gái tóc ngắn");
        h.Db.BibleEntries.Add(entry);
        h.Db.BibleEntryRevisions.Add(entry.AddRevision("Bản đầu", "{}", "hash-mai", isInitialVersion: true));
        await h.Db.SaveChangesAsync();

        (await h.Auth.GetSeriesMemberRoleAsync(endedArtistId, AiDemoSeeder.SeriesId)).Should().BeNull();
        (await h.Auth.GetSeriesMemberRoleAsync(AiHarness.Artist, AiDemoSeeder.SeriesId)).Should().Be(WorkspaceRole.Artist);

        var handler = new CreateBibleAiImageDraftCommandHandler(h.Db, h.Auth, h.Settings, h.KeyProtector.Object);
        var endedResult = await handler.Handle(
            new CreateBibleAiImageDraftCommand(AiDemoSeeder.SeriesId, entry.Id, endedArtistId, "thêm ô dù"), default);
        var activeResult = await handler.Handle(
            new CreateBibleAiImageDraftCommand(AiDemoSeeder.SeriesId, entry.Id, AiHarness.Artist, "thêm ô dù"), default);

        endedResult.IsSuccess.Should().BeFalse();
        endedResult.ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        activeResult.IsSuccess.Should().BeTrue(activeResult.ErrorMessage);
    }
}
