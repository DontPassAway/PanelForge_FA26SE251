using FluentAssertions;
using Microsoft.AspNetCore.SignalR;
using Moq;
using PanelForge.API.Hubs;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Chapters.Queries.CanJoinChapterStream;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Identity;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Services;
using PanelForge.UnitTests.Common;

namespace PanelForge.UnitTests.API;

public class ProductionHubTests
{
    [Fact]
    public async Task OpenSubscriptionsExcludeRemovedMemberAndKeepAuthorizedMember()
    {
        await using var test = new SignalRTestContext();
        await using var db = test.OpenDatabase();
        var artist = User.Create("artist@example.test", "Artist");
        var editor = User.Create("editor@example.test", "Editor");
        var workspace = StudioWorkspace.Create("Studio", editor.Id);
        var series = Series.Create(workspace.Id, "Series", ReadingDirection.RightToLeft);
        var chapter = Chapter.Create(series.Id, 1m);
        var membership = SeriesMember.Create(series.Id, artist.Id, WorkspaceRole.Artist);
        db.AddRange(artist, editor, workspace, series, chapter, membership,
            WorkspaceMember.Create(workspace.Id, artist.Id, WorkspaceRole.Artist));
        await db.SaveChangesAsync();
        test.Sender.Setup(s => s.Send(It.IsAny<CanJoinChapterStreamQuery>(), It.IsAny<CancellationToken>()))
            .Returns<CanJoinChapterStreamQuery, CancellationToken>(async (query, ct) =>
            {
                await using var read = test.OpenDatabase();
                return await new CanJoinChapterStreamQueryHandler(read, new WorkspaceAuthorizationService(read))
                    .Handle(query, ct);
            });

        var subscriptions = test.Subscriptions<ProductionHub>();
        var artistContext = SignalRTestContext.Connection("artist", artist.Id);
        var editorContext = SignalRTestContext.Connection("editor", editor.Id);
        var artistHub = new ProductionHub(test.Sender.Object, subscriptions) { Context = artistContext.Object };
        var editorHub = new ProductionHub(test.Sender.Object, subscriptions) { Context = editorContext.Object };
        await artistHub.JoinChapter(chapter.Id.ToString());
        await editorHub.JoinChapter(chapter.Id.ToString());

        Task<IReadOnlyList<string>> Recipients() => subscriptions.GetAuthorizedConnectionIdsAsync(
            ProductionHub.ChapterGroup(chapter.Id), id => new CanJoinChapterStreamQuery(chapter.Id, id), default);
        (await Recipients()).Should().BeEquivalentTo("artist", "editor");

        db.SeriesMembers.Remove(membership);
        await db.SaveChangesAsync();

        (await Recipients()).Should().Equal("editor");
        artistContext.Verify(c => c.Abort(), Times.Once);
        editorContext.Verify(c => c.Abort(), Times.Never);
        await editorHub.LeaveChapter(chapter.Id.ToString());
        (await Recipients()).Should().BeEmpty();
        await artistHub.Invoking(h => h.JoinChapter(chapter.Id.ToString())).Should().ThrowAsync<HubException>();
    }

    [Fact]
    public async Task CanJoin_OnlySeriesMembers()
    {
        await using var db = InMemoryDb.Create();
        var chapter = Chapter.Create(Guid.NewGuid(), 1m);
        db.Chapters.Add(chapter);
        await db.SaveChangesAsync();

        var member = Guid.NewGuid();
        var auth = new Mock<IWorkspaceAuthorizationService>();
        auth.Setup(a => a.GetSeriesMemberRoleAsync(member, chapter.SeriesId, It.IsAny<CancellationToken>())).ReturnsAsync(WorkspaceRole.Artist);
        var handler = new CanJoinChapterStreamQueryHandler(db, auth.Object);

        (await handler.Handle(new CanJoinChapterStreamQuery(chapter.Id, member), default)).Should().BeTrue();
        (await handler.Handle(new CanJoinChapterStreamQuery(chapter.Id, Guid.NewGuid()), default)).Should().BeFalse();
        (await handler.Handle(new CanJoinChapterStreamQuery(Guid.NewGuid(), member), default)).Should().BeFalse();
    }
}
