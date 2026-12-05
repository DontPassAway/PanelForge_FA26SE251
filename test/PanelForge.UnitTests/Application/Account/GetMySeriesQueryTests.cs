using FluentAssertions;
using PanelForge.Application.Common;
using PanelForge.Application.Features.Account.Queries.GetMySeries;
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

/// <summary>CTR-01: GET /api/me/series — Series của tôi xuyên Studio, vai theo Series (D10) và đếm ô của tôi.</summary>
public class GetMySeriesQueryTests
{
    private static readonly DateTime Soon = new(2026, 12, 10, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Later = new(2026, 12, 20, 0, 0, 0, DateTimeKind.Utc);

    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    private readonly User _producer = User.Create("producer@example.com", "Producer", "hash");
    private readonly User _member = User.Create("member@example.com", "Member", "hash");
    private readonly StudioWorkspace _studio;
    private readonly StudioWorkspace _leftStudio;
    private readonly DomainSeries _drawn;
    private readonly DomainSeries _lettered;
    private readonly DomainSeries _left;
    private readonly DomainSeries _notMine;

    public GetMySeriesQueryTests()
    {
        _studio = StudioWorkspace.Create("Alpha", _producer.Id);
        _leftStudio = StudioWorkspace.Create("Beta", _producer.Id);
        _drawn = DomainSeries.Create(_studio.Id, "Drawn", ReadingDirection.RightToLeft);
        _lettered = DomainSeries.Create(_studio.Id, "Lettered", ReadingDirection.RightToLeft);
        _left = DomainSeries.Create(_studio.Id, "Left", ReadingDirection.RightToLeft);
        _notMine = DomainSeries.Create(_studio.Id, "NotMine", ReadingDirection.RightToLeft);
        var otherStudioSeries = DomainSeries.Create(_leftStudio.Id, "OtherStudio", ReadingDirection.RightToLeft);

        _db.Users.AddRange(_producer, _member);
        _db.StudioWorkspaces.AddRange(_studio, _leftStudio);
        _db.Series.AddRange(_drawn, _lettered, _left, _notMine, otherStudioSeries);
        _db.WorkspaceMembers.AddRange(
            WorkspaceMember.Create(_studio.Id, _member.Id, WorkspaceRole.Member),
            WorkspaceMember.Create(_leftStudio.Id, _member.Id, WorkspaceRole.Member, WorkspaceMemberStatus.Rejected));

        var leftMembership = SeriesMember.Create(_left.Id, _member.Id, WorkspaceRole.Artist);
        leftMembership.IsDeleted = true;
        _db.SeriesMembers.AddRange(
            SeriesMember.Create(_drawn.Id, _member.Id, WorkspaceRole.Artist),
            SeriesMember.Create(_lettered.Id, _member.Id, WorkspaceRole.Letterer),
            leftMembership,
            SeriesMember.Create(otherStudioSeries.Id, _member.Id, WorkspaceRole.Writer));

        // Drawn: chương 1 đang sản xuất có đủ 5 trạng thái + 1 ô huỷ; chương 2 chưa sản xuất có lô hạn xa hơn
        var ch1 = Chapter.Create(_drawn.Id, 1).InProduction();
        var ch2 = Chapter.Create(_drawn.Id, 2);
        _db.Chapters.AddRange(ch1, ch2);
        AddLot(_drawn, ch1, WorkspaceRole.Artist, Soon, StageTaskStatus.Approved, StageTaskStatus.Submitted,
            StageTaskStatus.UnderReview, StageTaskStatus.InProgress, StageTaskStatus.ReworkRequired,
            StageTaskStatus.Assigned, StageTaskStatus.Cancelled);
        AddLot(_drawn, ch2, WorkspaceRole.Artist, Later, StageTaskStatus.Assigned);

        // Lettered: mọi ô đã duyệt nên không có hạn gần nhất
        var ch3 = Chapter.Create(_lettered.Id, 1).InProduction();
        _db.Chapters.Add(ch3);
        AddLot(_lettered, ch3, WorkspaceRole.Letterer, Soon, StageTaskStatus.Approved);

        _db.SaveChanges();
    }

    private void AddLot(DomainSeries series, Chapter chapter, WorkspaceRole role, DateTime due, params StageTaskStatus[] statuses)
    {
        var stageId = Guid.NewGuid();
        var lot = StageTaskLot.Create(series.Id, chapter.Id, stageId, _member.Id, role, _producer.Id, null, due);
        _db.StageTaskLots.Add(lot);
        foreach (var status in statuses)
        {
            var task = StageTask.Create(series.Id, chapter.Id, stageId, Guid.NewGuid());
            task.AssignTo(lot.Id);
            // Đi qua đủ luồng nộp/duyệt chỉ để đặt trạng thái là thừa với test đếm này
            typeof(StageTask).GetProperty(nameof(StageTask.Status))!.SetValue(task, status);
            _db.StageTasks.Add(task);
        }
    }

    private Task<Result<IReadOnlyList<MySeriesDto>>> Run(User user, Guid? workspaceId = null)
        => new GetMySeriesQueryHandler(_db).Handle(new GetMySeriesQuery(user.Id, workspaceId), default);

    [Fact]
    public async Task Member_WithTwoRolesInOneStudio_GetsEachSeriesWithItsOwnRoleAndProgress()
    {
        var rows = (await Run(_member)).Value!;

        rows.Select(r => r.Title).Should().Equal("Drawn", "Lettered");
        var drawn = rows[0];
        drawn.Should().BeEquivalentTo(new
        {
            WorkspaceId = _studio.Id, WorkspaceName = "Alpha", SeriesId = _drawn.Id,
            MyRole = WorkspaceRole.Artist, ChaptersInProduction = 1, NextDueDate = (DateTime?)Soon
        });
        drawn.MyCells.Should().Be(new MyCellCountsDto(Done: 1, PendingReview: 2, InProgress: 1, Rework: 1, NotStarted: 2));

        var lettered = rows[1];
        lettered.MyRole.Should().Be(WorkspaceRole.Letterer);
        lettered.MyCells.Should().Be(new MyCellCountsDto(1, 0, 0, 0, 0));
        lettered.NextDueDate.Should().BeNull();
    }

    [Fact]
    public async Task LeftSeriesAndStudiosNoLongerActive_AreExcluded()
    {
        var rows = (await Run(_member)).Value!;

        rows.Select(r => r.SeriesId).Should().NotContain(_left.Id).And.NotContain(_notMine.Id);
        rows.Should().OnlyContain(r => r.WorkspaceId == _studio.Id);
    }

    [Fact]
    public async Task WorkspaceFilter_NarrowsToThatStudio_AndRejectsStudioOutsideScope()
    {
        (await Run(_member, _studio.Id)).Value!.Should().HaveCount(2);
        (await Run(_member, _leftStudio.Id)).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
    }

    [Fact]
    public async Task Producer_SeesEverySeriesOfOwnedStudios_AsProducerWithoutCells()
    {
        var rows = (await Run(_producer, _studio.Id)).Value!;

        rows.Should().HaveCount(4).And.OnlyContain(r => r.MyRole == WorkspaceRole.Producer && r.MyCells.Total == 0);
    }
}
