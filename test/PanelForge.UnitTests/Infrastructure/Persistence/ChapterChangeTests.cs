using Marten;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Moq;
using PanelForge.AI.Contracts;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiAgents.Commands.MarkStaleRuns;
using PanelForge.Application.Features.AiAgents.Commands.RecordAgentStep;
using PanelForge.Application.Features.AiAgents.Models;
using PanelForge.Application.Features.CanvasElements.Commands.UpdateElementText;
using PanelForge.Application.Features.Pages.Commands.DeletePage;
using PanelForge.Application.Features.Panels.Commands.UpdatePanelCoordinates;
using PanelForge.Domain.Entities.Ai;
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
        var series = PanelForge.Domain.Entities.Content.Series.Create(Guid.NewGuid(), "S", ReadingDirection.RightToLeft);
        var chapter = Chapter.Create(series.Id, 1);
        var page = Page.CreateNew(chapter.Id, 1, LayoutFormat.StandardPage, 1200, 1800, 300);
        var panel = Panel.Create(page.Id, 1, 1);
        db.Series.Add(series);
        db.Chapters.Add(chapter);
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
        Mock.Get(session.Object.Events).DefaultValue = DefaultValue.Empty;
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
        Mock.Get(session.Object.Events).DefaultValue = DefaultValue.Empty;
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

    [Fact]
    public async Task UnitOfWorkDiscardsChangesOnRollbackAndReleasesOnlyAfterCommit()
    {
        var publisher = new SpyPublisher();
        var batch = new ChapterChangeBatch(publisher);
        await using var db = CreateDb(batch, withTransactions: true);
        var unitOfWork = new UnitOfWork(db);
        var chapterId = Guid.NewGuid();

        await Assert.ThrowsAsync<InvalidOperationException>(() => unitOfWork.ExecuteInTransactionAsync(async _ =>
        {
            await db.RecordChapterChangesAsync([Guid.NewGuid()]);
            Assert.Empty(publisher.Calls);
            return await Task.FromException<bool>(new InvalidOperationException("roll back"));
        }));
        Assert.Empty(publisher.Calls);

        await unitOfWork.ExecuteInTransactionAsync(async _ =>
        {
            await db.RecordChapterChangesAsync([chapterId, chapterId]);
            Assert.Empty(publisher.Calls);
            return true;
        });

        Assert.Equal(chapterId, Assert.Single(Assert.Single(publisher.Calls)));
        Assert.True(((TestTransactionManager)db.GetService<IDbContextTransactionManager>()).Committed);
        Assert.Null(db.Database.CurrentTransaction);
    }

    [Fact]
    public async Task RequestCancelledAfterCommitStillSignalsChapter()
    {
        var publisher = new SpyPublisher();
        var batch = new ChapterChangeBatch(publisher);
        var chapterId = Guid.NewGuid();

        await Assert.ThrowsAsync<OperationCanceledException>(() => batch.RunAsync(async () =>
        {
            await batch.RecordAsync([chapterId]);
            return await Task.FromException<bool>(new OperationCanceledException());
        }));

        Assert.Equal(chapterId, Assert.Single(Assert.Single(publisher.Calls)));
    }

    [Fact]
    public async Task InternalAiCallbackSignalsTheRunsChapterOnce()
    {
        var publisher = new SpyPublisher();
        var batch = new ChapterChangeBatch(publisher);
        await using var db = CreateDb(batch);
        var run = NewRun();
        db.AiWorkflowRuns.Add(run);
        await db.SaveChangesAsync();
        publisher.Calls.Clear();

        var now = DateTime.UtcNow;
        var report = new AgentStepReport(1, "Supervisor", 0, null, false, run.Provider, run.Model,
            "supervisor@1", "supervisor.md", "{}", "{}", null, now.AddSeconds(-1), now,
            null, null, 0, "PROVIDER_TIMEOUT", "Provider did not reply");
        var handler = new RecordAgentStepCommandHandler(db, Mock.Of<IAiUsageService>());
        var command = new RecordAgentStepCommand(run.Id, report);
        var result = await batch.RunAsync(() => handler.Handle(command, CancellationToken.None));
        var duplicate = await batch.RunAsync(() => handler.Handle(command, CancellationToken.None));

        Assert.True(result.IsSuccess);
        Assert.True(duplicate.Value!.Duplicate);
        Assert.Equal(AiRunStatus.Failed, run.Status);
        Assert.Equal(run.ChapterId, Assert.Single(Assert.Single(publisher.Calls)));
    }

    [Fact]
    public async Task BackgroundRunSweeperSignalsOnlyTheStaleRunsChapter()
    {
        var publisher = new SpyPublisher();
        var batch = new ChapterChangeBatch(publisher);
        await using var db = CreateDb(batch);
        var stale = NewRun();
        var fresh = NewRun();
        db.AiWorkflowRuns.AddRange(stale, fresh);
        db.Entry(stale).Property(r => r.LastActivityAtUtc).CurrentValue = DateTime.UtcNow.AddHours(-1);
        await db.SaveChangesAsync();
        publisher.Calls.Clear();

        var handler = new MarkStaleRunsCommandHandler(db, new AiAgentSettings { RunStaleAfterSeconds = 300 });
        var interrupted = await batch.RunAsync(() => handler.Handle(new MarkStaleRunsCommand(), CancellationToken.None));

        Assert.Equal(1, interrupted);
        Assert.Equal(AiRunStatus.Interrupted, stale.Status);
        Assert.Equal(AiRunStatus.Queued, fresh.Status);
        Assert.Equal(stale.ChapterId, Assert.Single(Assert.Single(publisher.Calls)));
    }

    private static AiWorkflowRun NewRun() => AiWorkflowRun.Create(
        Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
        "test-provider", "test-model", "test brief", ReadingDirection.RightToLeft, 2, 0, null, "{}", "[]");

    private static Page NewPage() => Page.CreateNew(Guid.NewGuid(), 1, LayoutFormat.StandardPage, 1200, 1800, 300);

    private static PanelForgeDbContext CreateDb(ChapterChangeBatch batch, bool withTransactions = false)
    {
        var options = new DbContextOptionsBuilder<PanelForgeDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString());
        if (withTransactions) options.ReplaceService<IDbContextTransactionManager, TestTransactionManager>();
        return new PanelForgeDbContext(options.Options, chapterChanges: batch);
    }

    public sealed class TestTransactionManager : IDbContextTransactionManager
    {
        public IDbContextTransaction? CurrentTransaction { get; private set; }
        public bool Committed { get; private set; }

        public IDbContextTransaction BeginTransaction()
        {
            Committed = false;
            var transaction = new Mock<IDbContextTransaction>();
            transaction.Setup(t => t.CommitAsync(It.IsAny<CancellationToken>()))
                .Callback(CommitTransaction).Returns(Task.CompletedTask);
            transaction.Setup(t => t.DisposeAsync())
                .Callback(RollbackTransaction).Returns(ValueTask.CompletedTask);
            CurrentTransaction = transaction.Object;
            return CurrentTransaction;
        }

        public Task<IDbContextTransaction> BeginTransactionAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(BeginTransaction());

        public void CommitTransaction() => Committed = true;

        public Task CommitTransactionAsync(CancellationToken cancellationToken = default)
        {
            CommitTransaction();
            return Task.CompletedTask;
        }

        public void RollbackTransaction() => CurrentTransaction = null;

        public Task RollbackTransactionAsync(CancellationToken cancellationToken = default)
        {
            RollbackTransaction();
            return Task.CompletedTask;
        }

        public void ResetState() => RollbackTransaction();

        public Task ResetStateAsync(CancellationToken cancellationToken = default) => RollbackTransactionAsync(cancellationToken);
    }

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
