using FluentAssertions;
using PanelForge.Application.Common;
using PanelForge.Application.Features.Catalog;
using PanelForge.Application.Features.Chapters.Common;
using PanelForge.Application.Features.Publisher.Queries.GetPublisherChapters;
using PanelForge.Application.Features.Publisher.Queries.GetPublisherSeries;
using PanelForge.Application.Features.Publisher.Queries.GetPublisherWorkspaces;
using PanelForge.Application.Features.SeriesMembers.Commands.AddSeriesMember;
using PanelForge.Application.Features.Workspaces.Commands.AddMember;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Identity;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.Infrastructure.Services;
using PanelForge.UnitTests.Common;
using Xunit;
using DomainSeries = PanelForge.Domain.Entities.Content.Series;

namespace PanelForge.UnitTests.Application.Publisher;

/// <summary>
/// Spec Q44: Publisher là thành viên Studio vai Publisher; quyền phủ mọi Series của Studio, gỡ thành viên thì mất quyền,
/// mất hàng đợi và không còn nhận thông báo bàn giao của Studio đó.
/// </summary>
public class StudioPublisherMembershipTests
{
    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    private readonly User _producer = User.Create("producer@grant.test", "Producer");
    private readonly User _publisher = User.Create("pub@grant.test", "Publisher A");
    private readonly User _otherPublisher = User.Create("pub2@grant.test", "Publisher B");
    private readonly StudioWorkspace _studioA;
    private readonly StudioWorkspace _studioB;
    private readonly DomainSeries _seriesA;
    private readonly DomainSeries _seriesB;

    public StudioPublisherMembershipTests()
    {
        _db.Users.AddRange(_producer, _publisher, _otherPublisher);
        _studioA = StudioWorkspace.Create("Studio A", _producer.Id);
        _studioB = StudioWorkspace.Create("Studio B", _producer.Id);
        _db.StudioWorkspaces.AddRange(_studioA, _studioB);
        _seriesA = DomainSeries.Create(_studioA.Id, "Series A", ReadingDirection.RightToLeft, genre: "Fantasy");
        _seriesB = DomainSeries.Create(_studioB.Id, "Series B", ReadingDirection.RightToLeft, genre: "Fantasy");
        _db.Series.AddRange(_seriesA, _seriesB);
        foreach (var series in new[] { _seriesA, _seriesB })
        {
            var chapter = Chapter.Create(series.Id, 1, "Ch 1").InProduction();
            chapter.Approve();
            chapter.HandOff(_producer.Id);
            _db.Chapters.Add(chapter);
        }
        _db.SaveChanges();
    }

    private async Task JoinAsPublisherAsync(Guid workspaceId, Guid publisherId)
    {
        _db.WorkspaceMembers.Add(WorkspaceMember.Create(workspaceId, publisherId, WorkspaceRole.Publisher));
        await _db.SaveChangesAsync();
    }

    [Fact]
    public async Task StudioPublisher_CoversEveryStudioSeries_AndRemovalRevokesIt()
    {
        var auth = new WorkspaceAuthorizationService(_db);
        (await auth.IsStudioPublisherAsync(_publisher.Id, _studioA.Id)).Should().BeFalse();

        await JoinAsPublisherAsync(_studioA.Id, _publisher.Id);

        (await auth.IsStudioPublisherAsync(_publisher.Id, _studioA.Id)).Should().BeTrue();
        (await auth.IsStudioPublisherAsync(_publisher.Id, _studioB.Id)).Should().BeFalse();
        (await auth.GetPublisherWorkspaceIdsAsync(_publisher.Id)).Should().Equal(_studioA.Id);

        var member = _db.WorkspaceMembers.Single(m => m.UserId == _publisher.Id);
        member.IsDeleted = true;
        await _db.SaveChangesAsync();

        (await auth.IsStudioPublisherAsync(_publisher.Id, _studioA.Id)).Should().BeFalse();
    }

    [Fact]
    public async Task PendingInvitation_GivesNoPublisherRights()
    {
        _db.WorkspaceMembers.Add(WorkspaceMember.Create(_studioA.Id, _publisher.Id, WorkspaceRole.Publisher, WorkspaceMemberStatus.Pending));
        await _db.SaveChangesAsync();

        (await new WorkspaceAuthorizationService(_db).IsStudioPublisherAsync(_publisher.Id, _studioA.Id)).Should().BeFalse();
    }

    [Fact]
    public async Task Producer_InvitesPublisherAsStudioMember()
    {
        var auth = new WorkspaceAuthorizationService(_db);
        var handler = new AddWorkspaceMemberCommandHandler(_db, auth, new Moq.Mock<PanelForge.Application.Common.Interfaces.Services.IEmailService>().Object,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<AddWorkspaceMemberCommandHandler>.Instance);

        var result = await handler.Handle(new AddWorkspaceMemberCommand(_producer.Id, _studioA.Id, _publisher.Email, WorkspaceRole.Publisher), default);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        _db.WorkspaceMembers.Should().ContainSingle(m => m.UserId == _publisher.Id && m.Role == WorkspaceRole.Publisher);
    }

    [Fact]
    public async Task StudioPublisher_CannotBeAddedToSeriesWithProductionRole()
    {
        await JoinAsPublisherAsync(_studioA.Id, _publisher.Id);

        var result = await new AddSeriesMemberCommandHandler(_db, new WorkspaceAuthorizationService(_db))
            .Handle(new AddSeriesMemberCommand(_producer.Id, _seriesA.Id, _publisher.Id, WorkspaceRole.Writer), default);

        result.IsSuccess.Should().BeFalse();
        _db.SeriesMembers.Should().BeEmpty();
    }

    [Fact]
    public async Task PublisherLists_AreLimitedToStudiosWherePublisher()
    {
        await JoinAsPublisherAsync(_studioA.Id, _publisher.Id);
        var scope = await new WorkspaceAuthorizationService(_db).GetPublisherWorkspaceIdsAsync(_publisher.Id);

        var chapters = await new GetPublisherChaptersQueryHandler(_db).Handle(new GetPublisherChaptersQuery(ScopeWorkspaceIds: scope), default);
        chapters.Value!.Items.Should().OnlyContain(c => c.WorkspaceId == _studioA.Id).And.NotBeEmpty();

        var series = await new GetPublisherSeriesQueryHandler(_db).Handle(new GetPublisherSeriesQuery(ScopeWorkspaceIds: scope), default);
        series.Value!.Items.Select(s => s.Id).Should().Equal(_seriesA.Id);

        var workspaces = await new GetPublisherWorkspacesQueryHandler(_db).Handle(new GetPublisherWorkspacesQuery(scope), default);
        workspaces.Value!.Select(w => w.Id).Should().Equal(_studioA.Id);

        // Admin (không giới hạn) vẫn thấy cả hai Studio
        var all = await new GetPublisherWorkspacesQueryHandler(_db).Handle(new GetPublisherWorkspacesQuery(), default);
        all.Value!.Select(w => w.Id).Should().BeEquivalentTo([_studioA.Id, _studioB.Id]);
    }

    [Fact]
    public async Task HandoverNotice_GoesOnlyToPublishersOfThatStudio()
    {
        await JoinAsPublisherAsync(_studioA.Id, _publisher.Id);
        await JoinAsPublisherAsync(_studioB.Id, _otherPublisher.Id);
        var chapter = _db.Chapters.First(c => c.SeriesId == _seriesA.Id);

        await PublisherHandoverNotifier.NotifyAsync(_db, chapter, _studioA.Id, _producer.Id, "Ch 1", default);
        await _db.SaveChangesAsync();

        _db.Notifications.Where(n => n.Type == NotificationType.ChapterHandedOff).Select(n => n.UserId)
            .Should().Equal(_publisher.Id);
    }
}
