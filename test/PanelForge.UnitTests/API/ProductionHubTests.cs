using System.Security.Claims;
using FluentAssertions;
using MediatR;
using Microsoft.AspNetCore.SignalR;
using Moq;
using PanelForge.API.Hubs;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Chapters.Queries.CanJoinChapterStream;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;
using PanelForge.UnitTests.Common;
using Xunit;

namespace PanelForge.UnitTests.API;

/// <summary>ASG-05: chỉ thành viên Series của chương được nghe sự kiện sản xuất realtime (BR-07, BR-23).</summary>
public class ProductionHubTests
{
    [Fact]
    public async Task JoinChapter_Member_JoinsGroup_NonMember_Throws()
    {
        var userId = Guid.NewGuid();
        var chapterId = Guid.NewGuid();

        var (hub, groups) = NewHub(userId, allowed: true);
        await hub.JoinChapter(chapterId.ToString());
        groups.Verify(g => g.AddToGroupAsync("conn-1", ProductionHub.ChapterGroup(chapterId), It.IsAny<CancellationToken>()), Times.Once);

        var (denied, deniedGroups) = NewHub(userId, allowed: false);
        await denied.Invoking(h => h.JoinChapter(chapterId.ToString())).Should().ThrowAsync<HubException>();
        deniedGroups.Verify(g => g.AddToGroupAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task CanJoin_OnlySeriesMembers()
    {
        var db = InMemoryDb.Create();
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

    private static (ProductionHub Hub, Mock<IGroupManager> Groups) NewHub(Guid userId, bool allowed)
    {
        var sender = new Mock<ISender>();
        sender.Setup(s => s.Send(It.Is<CanJoinChapterStreamQuery>(q => q.UserId == userId), It.IsAny<CancellationToken>()))
            .ReturnsAsync(allowed);
        var context = new Mock<HubCallerContext>();
        context.SetupGet(c => c.ConnectionId).Returns("conn-1");
        context.SetupGet(c => c.ConnectionAborted).Returns(CancellationToken.None);
        context.SetupGet(c => c.User).Returns(new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, userId.ToString())], "test")));
        var groups = new Mock<IGroupManager>();
        return (new ProductionHub(sender.Object) { Context = context.Object, Groups = groups.Object }, groups);
    }
}
