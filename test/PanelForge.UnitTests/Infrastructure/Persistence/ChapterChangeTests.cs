using Marten;
using Microsoft.EntityFrameworkCore;
using Moq;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.CanvasElements.Commands.UpdateElementText;
using PanelForge.Application.Features.Pages.Commands.DeletePage;
using PanelForge.Application.Features.Panels.Commands.UpdatePanelCoordinates;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.Infrastructure.Persistence.EventStore;
using PanelForge.UnitTests.Common;

namespace PanelForge.UnitTests.Infrastructure.Persistence;

public sealed class ChapterChangeTests
{
    [Fact]
    public async Task DeletePageSignalsItsChapterAfterSoftDelete()
    {
        var publisher = new SpyPublisher();
        var batch = new ChapterChangeBatch(publisher);
        await using var db = CreateDb(batch);
        var removed = NewPage();
        var unrelated = NewPage();
        db.Pages.AddRange(removed, unrelated);
        await db.SaveChangesAsync();
        publisher.Calls.Clear();

        var handler = new DeletePageCommandHandler(db, Mock.Of<IPageRepository>(),
            new PassThroughUnitOfWork(), new FakeCurrentUser(Guid.NewGuid()));
        var result = await batch.RunAsync(() => handler.Handle(new DeletePageCommand(removed.Id), CancellationToken.None));

        Assert.True(result.IsSuccess);
        Assert.True(removed.IsDeleted);
        Assert.Equal(removed.ChapterId, Assert.Single(Assert.Single(publisher.Calls)));
    }

    [Fact]
    public async Task UpdatePanelUsesUntrackedPageToResolveChapterAndDoesNotSignalForConflict()
    {
        var publisher = new SpyPublisher();
        var batch = new ChapterChangeBatch(publisher);
        await using var db = CreateDb(batch);
        var page = NewPage();
        var panel = Panel.Create(page.Id, 1, 1);
        db.Pages.AddRange(page, NewPage());
        db.Panels.Add(panel);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        publisher.Calls.Clear();

        var handler = new UpdatePanelCoordinatesCommandHandler(db);
        var command = new UpdatePanelCoordinatesCommand(panel.Id, Guid.NewGuid(), "{\"x\":1}",
            ExpectedVersion: panel.Version);
        var result = await batch.RunAsync(() => handler.Handle(command, CancellationToken.None));

        Assert.True(result.IsSuccess);
        Assert.Equal(page.ChapterId, Assert.Single(Assert.Single(publisher.Calls)));
        publisher.Calls.Clear();

        var rejected = await batch.RunAsync(() => handler.Handle(command, CancellationToken.None));
        Assert.False(rejected.IsSuccess);
        Assert.Empty(publisher.Calls);
    }

    [Fact]
    public async Task UpdateElementSignalsItsChapterOnlyAfterMartenSave()
    {
        var publisher = new SpyPublisher();
        var batch = new ChapterChangeBatch(publisher);
        await using var db = CreateDb(batch);
        var page = NewPage();
        var elementId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        page.AddElement("SPEECH", 0, 0, 100, 80, 0, userId, content: "Before", elementId: elementId);
        var session = new Mock<IDocumentSession> { DefaultValue = DefaultValue.Mock };
        using var request = new CancellationTokenSource();
        session.Setup(s => s.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                Assert.Empty(publisher.Calls);
                request.Cancel();
                return Task.CompletedTask;
            });
        var repo = new MartenPageRepository(session.Object, Mock.Of<IDocumentStore>(), db);
        var pageAccess = new Mock<IPageRepository>();
        pageAccess.Setup(x => x.GetAsync(page.Id, request.Token)).ReturnsAsync(page);
        pageAccess.Setup(x => x.SaveAsync(page, request.Token)).Returns(() => repo.SaveAsync(page, request.Token));

        var handler = new UpdateElementTextCommandHandler(pageAccess.Object, db);
        var result = await batch.RunAsync(() => handler.Handle(
            new UpdateElementTextCommand(page.Id, elementId, "After", null, userId), request.Token));

        Assert.True(result.IsSuccess);
        Assert.Equal("After", result.Value!.Content);
        Assert.Equal(page.ChapterId, Assert.Single(Assert.Single(publisher.Calls)));
        session.Verify(s => s.SaveChangesAsync(request.Token), Times.Once);
    }

    [Fact]
    public async Task FailedMartenSaveDoesNotSignalChapter()
    {
        var publisher = new SpyPublisher();
        var batch = new ChapterChangeBatch(publisher);
        await using var db = CreateDb(batch);
        var session = new Mock<IDocumentSession> { DefaultValue = DefaultValue.Mock };
        session.Setup(s => s.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("write rejected"));
        var repo = new MartenPageRepository(session.Object, Mock.Of<IDocumentStore>(), db);

        await Assert.ThrowsAsync<InvalidOperationException>(() => repo.SaveAsync(NewPage()));

        Assert.Empty(publisher.Calls);
    }

    [Fact]
    public async Task FailedOperationDiscardsItsBatchAndSuccessfulSavesCoalesce()
    {
        var publisher = new SpyPublisher();
        var batch = new ChapterChangeBatch(publisher);
        var chapter = Guid.NewGuid();
        var unrelated = Guid.NewGuid();

        await batch.RunAsync(async () =>
        {
            await batch.RecordAsync([unrelated]);
            return Result<bool>.Failure("rejected");
        });
        await Assert.ThrowsAsync<InvalidOperationException>(() => batch.RunAsync(async () =>
        {
            await batch.RecordAsync([unrelated]);
            return await Task.FromException<bool>(new InvalidOperationException("rolled back"));
        }));
        await batch.RunAsync(async () =>
        {
            await batch.RecordAsync([chapter]);
            await batch.RecordAsync([chapter]);
            Assert.Empty(publisher.Calls);
            return Result<bool>.Success(true);
        });

        Assert.Equal(chapter, Assert.Single(Assert.Single(publisher.Calls)));
    }

    private static Page NewPage() => Page.CreateNew(Guid.NewGuid(), 1, LayoutFormat.StandardPage, 1200, 1800, 300);

    private static PanelForgeDbContext CreateDb(ChapterChangeBatch batch) => new(
        new DbContextOptionsBuilder<PanelForgeDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options,
        chapterChanges: batch);

    private sealed class SpyPublisher : IChapterChangePublisher
    {
        public List<Guid[]> Calls { get; } = [];

        public Task PublishAsync(IReadOnlyCollection<Guid> chapterIds)
        {
            Calls.Add(chapterIds.ToArray());
            return Task.CompletedTask;
        }
    }
}
