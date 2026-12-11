using FluentAssertions;
using PanelForge.Application.Common;
using PanelForge.Application.Features.Account.Queries.GetAccountRoles;
using PanelForge.Application.Features.Account.Queries.GetAccountStatistics;
using PanelForge.Application.Features.Account.Queries.GetRecentProjects;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Identity;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.UnitTests.Common;
using Xunit;
using DomainSeries = PanelForge.Domain.Entities.Content.Series;

namespace PanelForge.UnitTests.Application.Account;

/// <summary>Vai trò, dự án gần đây và thống kê chỉ gồm Studio / Series tài khoản được xem.</summary>
public class AccountWorkspaceQueriesTests
{
    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    private readonly User _producer = User.Create("producer@example.com", "Producer", "hash");
    private readonly User _artist = User.Create("artist@example.com", "Artist", "hash");
    private readonly User _outsider = User.Create("outsider@example.com", "Outsider", "hash");
    private readonly StudioWorkspace _studio;
    private readonly DomainSeries _assigned;
    private readonly DomainSeries _hidden;

    public AccountWorkspaceQueriesTests()
    {
        _studio = StudioWorkspace.Create("Studio", _producer.Id);
        _assigned = DomainSeries.Create(_studio.Id, "Assigned", ReadingDirection.RightToLeft);
        _hidden = DomainSeries.Create(_studio.Id, "Hidden", ReadingDirection.RightToLeft);
        _db.Users.AddRange(_producer, _artist, _outsider);
        _db.StudioWorkspaces.Add(_studio);
        _db.Series.AddRange(_assigned, _hidden);
        _db.WorkspaceMembers.Add(WorkspaceMember.Create(_studio.Id, _artist.Id, WorkspaceRole.Member));
        _db.SeriesMembers.Add(SeriesMember.Create(_assigned.Id, _artist.Id, WorkspaceRole.Artist));
        AddTask(_assigned);
        AddTask(_hidden);
        _db.SaveChanges();
    }

    private void AddTask(DomainSeries series)
    {
        var chapter = Chapter.Create(series.Id, 1);
        var stageId = Guid.NewGuid();
        var lot = StageTaskLot.Create(series.Id, chapter.Id, stageId, _artist.Id, WorkspaceRole.Artist, _producer.Id, null, null);
        var task = StageTask.Create(series.Id, chapter.Id, stageId, Guid.NewGuid());
        task.AssignTo(lot.Id, prerequisitesApproved: true);
        task.Start(prerequisitesApproved: true);
        task.Submit(null, isApprovalGate: false);
        _db.AddRange(chapter, lot, task);
    }

    private async Task<AccountRolesDto> Roles(User user)
        => (await new GetAccountRolesQueryHandler(_db).Handle(new GetAccountRolesQuery(user.Id), default)).Value!;

    private async Task<IReadOnlyList<RecentProjectDto>> Projects(User user)
        => (await new GetRecentProjectsQueryHandler(_db).Handle(new GetRecentProjectsQuery(user.Id), default)).Value!;

    private Task<Result<AccountStatisticsDto>> Statistics(User user, Guid? workspaceId = null)
        => new GetAccountStatisticsQueryHandler(_db).Handle(new GetAccountStatisticsQuery(user.Id, workspaceId), default);

    [Fact]
    public async Task Producer_SeesEverySeriesOfTheStudio()
    {
        (await Roles(_producer)).Workspaces.Should().ContainSingle().Which.Should().BeEquivalentTo(
            new { IsOwner = true, Role = WorkspaceRole.Producer });
        (await Projects(_producer)).Select(p => p.Title).Should().BeEquivalentTo("Assigned", "Hidden");
        (await Statistics(_producer)).Value!.Producer.ManagedSeries.Should().Be(2);
    }

    [Fact]
    public async Task Artist_SeesOnlyAssignedSeries()
    {
        (await Roles(_artist)).Workspaces.Single().SeriesRoles.Should().ContainSingle()
            .Which.Should().Be(new AccountSeriesRoleDto(_assigned.Id, "Assigned", WorkspaceRole.Artist));
        (await Projects(_artist)).Should().ContainSingle().Which.MyRole.Should().Be(WorkspaceRole.Artist);

        var statistics = (await Statistics(_artist, _studio.Id)).Value!;
        statistics.Producer.ManagedSeries.Should().Be(0);
        statistics.Tasks.Should().ContainSingle()
            .Which.Should().Be(new TaskStatisticsDto(WorkspaceRole.Artist, 1, 0, 1, 1, 1));
    }

    [Fact]
    public async Task Outsider_SeesNothing_AndCannotFilterByTheStudio()
    {
        (await Roles(_outsider)).Workspaces.Should().BeEmpty();
        (await Projects(_outsider)).Should().BeEmpty();
        (await Statistics(_outsider, _studio.Id)).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
    }

    [Fact]
    public async Task Admin_HasNoStudioScope_EvenWithOldMembership()
    {
        _artist.AssignSystemRole(SystemRole.Admin);
        await _db.SaveChangesAsync();

        (await Roles(_artist)).Workspaces.Should().BeEmpty();
        (await Projects(_artist)).Should().BeEmpty();
        (await Statistics(_artist)).Value!.Tasks.Should().BeEmpty();
    }
}
