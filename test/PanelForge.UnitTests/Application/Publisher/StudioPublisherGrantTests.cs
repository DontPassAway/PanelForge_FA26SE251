using FluentAssertions;
using PanelForge.Application.Common;
using PanelForge.Application.Features.Catalog;
using PanelForge.Application.Features.Chapters.Common;
using PanelForge.Application.Features.Publisher.Queries.GetPublisherChapters;
using PanelForge.Application.Features.Publisher.Queries.GetPublisherSeries;
using PanelForge.Application.Features.Publisher.Queries.GetPublisherWorkspaces;
using PanelForge.Application.Features.Workspaces.Commands.GrantStudioPublisher;
using PanelForge.Application.Features.Workspaces.Commands.RevokeStudioPublisher;
using PanelForge.Application.Features.Workspaces.Queries.GetStudioPublishers;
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
/// IMP-0.4: Producer/Owner cấp quyền phát hành theo Studio cho tài khoản Publisher; quyền phủ mọi Series của Studio,
/// thu hồi thì Publisher mất quyền thao tác, mất hàng đợi và không còn nhận thông báo bàn giao của Studio đó.
/// </summary>
public class StudioPublisherGrantTests
{
    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    private readonly User _producer = User.Create("producer@grant.test", "Producer");
    private readonly User _publisher = User.Create("pub@grant.test", "Publisher A", role: SystemRole.Publisher);
    private readonly User _otherPublisher = User.Create("pub2@grant.test", "Publisher B", role: SystemRole.Publisher);
    private readonly StudioWorkspace _studioA;
    private readonly StudioWorkspace _studioB;
    private readonly DomainSeries _seriesA;
    private readonly DomainSeries _seriesB;

    public StudioPublisherGrantTests()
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

    private Task<Result<MediatR.Unit>> GrantAsync(Guid workspaceId, Guid publisherId) =>
        new GrantStudioPublisherCommandHandler(_db).Handle(new GrantStudioPublisherCommand(workspaceId, publisherId, _producer.Id), default);

    private Task<Result<MediatR.Unit>> RevokeAsync(Guid workspaceId, Guid publisherId) =>
        new RevokeStudioPublisherCommandHandler(_db).Handle(new RevokeStudioPublisherCommand(workspaceId, publisherId, _producer.Id), default);

    [Fact]
    public async Task Grant_GivesAccessToEverySeriesOfStudio_AndRevokeRemovesIt()
    {
        var auth = new WorkspaceAuthorizationService(_db);
        (await auth.HasPublisherGrantAsync(_publisher.Id, _studioA.Id)).Should().BeFalse();

        (await GrantAsync(_studioA.Id, _publisher.Id)).IsSuccess.Should().BeTrue();

        (await auth.HasPublisherGrantAsync(_publisher.Id, _studioA.Id)).Should().BeTrue();
        (await auth.HasPublisherGrantAsync(_publisher.Id, _studioB.Id)).Should().BeFalse();
        (await auth.GetPublisherWorkspaceIdsAsync(_publisher.Id)).Should().Equal(_studioA.Id);
        (await ChapterReadAccess.IsStaffAsync(_db, _publisher.Id, _studioA.Id, default)).Should().BeTrue();
        (await ChapterReadAccess.IsStaffAsync(_db, _publisher.Id, _studioB.Id, default)).Should().BeFalse();

        (await RevokeAsync(_studioA.Id, _publisher.Id)).IsSuccess.Should().BeTrue();

        (await auth.HasPublisherGrantAsync(_publisher.Id, _studioA.Id)).Should().BeFalse();
        (await ChapterReadAccess.IsStaffAsync(_db, _publisher.Id, _studioA.Id, default)).Should().BeFalse();
        _db.StudioPublisherGrants.Should().ContainSingle(g => g.PublisherUserId == _publisher.Id && g.RevokedAt != null,
            "thu hồi giữ lại dòng cấp quyền để còn lịch sử");
        _db.AuditLogs.Select(a => a.Action).Should().Contain(["GRANT_PUBLISHER", "REVOKE_PUBLISHER"]);
    }

    [Fact]
    public async Task Grant_Twice_IsConflict_AndRevokeWithoutGrant_IsNotFound()
    {
        (await GrantAsync(_studioA.Id, _publisher.Id)).IsSuccess.Should().BeTrue();

        var again = await GrantAsync(_studioA.Id, _publisher.Id);
        again.ErrorCode.Should().Be(ResultErrorCodes.Conflict);

        var revokeMissing = await RevokeAsync(_studioB.Id, _publisher.Id);
        revokeMissing.ErrorCode.Should().Be(ResultErrorCodes.NotFound);
    }

    [Fact]
    public async Task Grant_ToNonPublisherAccount_IsRejected()
    {
        var result = await GrantAsync(_studioA.Id, _producer.Id);

        result.IsSuccess.Should().BeFalse();
        _db.StudioPublisherGrants.Should().BeEmpty();
    }

    [Fact]
    public async Task GrantAgainAfterRevoke_CreatesNewActiveRow()
    {
        await GrantAsync(_studioA.Id, _publisher.Id);
        await RevokeAsync(_studioA.Id, _publisher.Id);

        (await GrantAsync(_studioA.Id, _publisher.Id)).IsSuccess.Should().BeTrue();

        _db.StudioPublisherGrants.Count(g => g.PublisherUserId == _publisher.Id).Should().Be(2);
        (await new WorkspaceAuthorizationService(_db).HasPublisherGrantAsync(_publisher.Id, _studioA.Id)).Should().BeTrue();
    }

    [Fact]
    public async Task PublisherLists_AreLimitedToGrantedStudios()
    {
        await GrantAsync(_studioA.Id, _publisher.Id);
        var scope = await new WorkspaceAuthorizationService(_db).GetPublisherWorkspaceIdsAsync(_publisher.Id);

        var chapters = await new GetPublisherChaptersQueryHandler(_db).Handle(new GetPublisherChaptersQuery(ScopeWorkspaceIds: scope), default);
        chapters.Value!.Items.Should().OnlyContain(c => c.WorkspaceId == _studioA.Id).And.NotBeEmpty();

        var series = await new GetPublisherSeriesQueryHandler(_db).Handle(new GetPublisherSeriesQuery(ScopeWorkspaceIds: scope), default);
        series.Value!.Select(s => s.Id).Should().Equal(_seriesA.Id);

        var workspaces = await new GetPublisherWorkspacesQueryHandler(_db).Handle(new GetPublisherWorkspacesQuery(scope), default);
        workspaces.Value!.Select(w => w.Id).Should().Equal(_studioA.Id);

        // Admin (không giới hạn) vẫn thấy cả hai Studio
        var all = await new GetPublisherWorkspacesQueryHandler(_db).Handle(new GetPublisherWorkspacesQuery(), default);
        all.Value!.Select(w => w.Id).Should().BeEquivalentTo([_studioA.Id, _studioB.Id]);
    }

    [Fact]
    public async Task HandoverNotice_GoesOnlyToPublishersGrantedOnThatStudio()
    {
        await GrantAsync(_studioA.Id, _publisher.Id);
        await GrantAsync(_studioB.Id, _otherPublisher.Id);
        var chapter = _db.Chapters.First(c => c.SeriesId == _seriesA.Id);

        await PublisherHandoverNotifier.NotifyAsync(_db, chapter, _studioA.Id, _producer.Id, "Ch 1", default);
        await _db.SaveChangesAsync();

        _db.Notifications.Where(n => n.Type == NotificationType.ChapterHandedOff).Select(n => n.UserId)
            .Should().Equal(_publisher.Id);
    }

    [Fact]
    public async Task StudioPublishers_ListsActivePublishersWithGrantState()
    {
        await GrantAsync(_studioA.Id, _otherPublisher.Id);

        var result = await new GetStudioPublishersQueryHandler(_db).Handle(new GetStudioPublishersQuery(_studioA.Id), default);

        result.Value!.Select(p => (p.UserId, p.IsGranted)).Should().Equal(
            (_otherPublisher.Id, true),
            (_publisher.Id, false));
    }
}
