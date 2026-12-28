using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using PanelForge.Application.Features.Attention;
using PanelForge.Domain.Common;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Story;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.Infrastructure.Services;
using PanelForge.UnitTests.Common;
using Xunit;
using DomainSeries = PanelForge.Domain.Entities.Content.Series;

namespace PanelForge.UnitTests.Application.Notifications;

public class AttentionScanTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ThreadRequiresLaterFrozenChapter_ClosesWhenNoLongerOverdue(bool abandon)
    {
        using var db = InMemoryDb.Create();
        var owner = Guid.NewGuid();
        var writer = Guid.NewGuid();
        var producer = Guid.NewGuid();
        var studio = StudioWorkspace.Create("Studio", owner);
        var series = DomainSeries.Create(studio.Id, "Moon", ReadingDirection.RightToLeft);
        var setup = Chapter.Create(series.Id, 1);
        var planned = Chapter.Create(series.Id, 1.5m);
        var later = Chapter.Create(series.Id, 2);
        var thread = PlotThread.Create(series.Id, "Moon", PlotThreadKind.Mystery, writer, new(setup), 1.5m);
        planned.SubmitScript(writer, Guid.NewGuid());
        planned.StartProduction(owner, null);
        db.AddRange(studio, series, setup, planned, later, thread,
            WorkspaceMember.Create(studio.Id, producer, WorkspaceRole.Producer),
            WorkspaceMember.Create(studio.Id, writer, WorkspaceRole.Writer),
            TestSlot.Of(series.Id, writer, WorkspaceRole.Writer));
        await db.SaveChangesAsync();
        var now = DateTime.UtcNow;
        (await AttentionTestScan.Run(db, now)).Should().Be(0);

        later.SubmitScript(writer, Guid.NewGuid());
        later.StartProduction(owner, null);
        await db.SaveChangesAsync();
        (await AttentionTestScan.Run(db, now)).Should().Be(3);
        // SWS-D19: mục Warning vào bản tin đầu ngày thay vì báo ngay.
        db.AttentionDigestEntries.Select(n => n.UserId).Should().BeEquivalentTo([writer, producer, owner]);
        db.AttentionDigestEntries.Should().OnlyContain(n => n.Kind == AttentionKind.ThreadOverdue && n.SeriesId == series.Id);

        if (abandon) thread.Abandon("Story changed");
        else thread.MovePlannedPayoff(2, _ => new(1, null));
        await db.SaveChangesAsync();
        (await AttentionTestScan.Run(db, now.AddMinutes(15))).Should().Be(0);
        db.AttentionItems.Should().ContainSingle(i => i.SubjectId == thread.Id && i.Resolution == "auto");
    }

    [Fact]
    public async Task ResolutionRequiresProducerAndRecordsActorAndReason()
    {
        using var db = InMemoryDb.Create();
        var producer = Guid.NewGuid();
        var studio = StudioWorkspace.Create("Studio", Guid.NewGuid());
        var item = AttentionItem.Open(studio.Id, null, null, AttentionKind.LotOverdue, "StageTaskLot", Guid.NewGuid(),
            AttentionSeverity.Warning, DateTime.UtcNow);
        db.AddRange(studio, item, WorkspaceMember.Create(studio.Id, producer, WorkspaceRole.Producer));
        await db.SaveChangesAsync();
        var handler = new ResolveAttentionItemCommandHandler(db, new WorkspaceAuthorizationService(db));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => handler.Handle(new(item.Id, Guid.NewGuid(), "Handled"), default));
        item.ResolvedAt.Should().BeNull();
        await handler.Handle(new(item.Id, producer, "Handled"), default);
        item.ResolvedByUserId.Should().Be(producer);
        item.Resolution.Should().Be("Handled");
        db.AuditLogs.Should().ContainSingle(a => a.Action == "RESOLVE_ATTENTION_ITEM" && a.UserId == producer && a.EntityId == item.Id.ToString());
        await Assert.ThrowsAsync<DomainException>(() => handler.Handle(new(item.Id, producer, "Again"), default));
    }

    [Fact]
    public async Task CompetingInsert_DiscardsLosingItemNotificationsAndAudit()
    {
        var store = new InMemoryDatabaseRoot();
        var name = Guid.NewGuid().ToString();
        var options = new DbContextOptionsBuilder<PanelForgeDbContext>().UseInMemoryDatabase(name, store);
        using var winner = new PanelForgeDbContext(options.Options);
        var studio = StudioWorkspace.Create("Studio", Guid.NewGuid());
        var series = DomainSeries.Create(studio.Id, "Moon", ReadingDirection.RightToLeft);
        var chapter = Chapter.Create(series.Id, 1).InProduction();
        var now = DateTime.UtcNow;
        winner.AddRange(studio, series, chapter, ChangeRequest.CreateForStageTask(Guid.NewGuid(), chapter.Id,
            studio.OwnerId, Guid.NewGuid(), "Revise", dueDate: now));
        await winner.SaveChangesAsync();

        // InMemory ignores filtered unique indexes. Interleave a second scan at the insert,
        // then inject the exact constraint error PostgreSQL returns to the losing transaction.
        var conflict = new InsertConflict(async () => (await AttentionTestScan.Run(winner, now)).Should().Be(1));
        using var loser = new PanelForgeDbContext(options.AddInterceptors(conflict).Options);
        (await AttentionTestScan.Run(loser, now)).Should().Be(0);
        loser.ChangeTracker.HasChanges().Should().BeFalse();
        winner.AttentionItems.Should().ContainSingle(i => i.ResolvedAt == null && i.NotifyCount == 1);
        winner.AttentionDigestEntries.Should().ContainSingle(); // SWS-D19: mục Warning vào bản tin đầu ngày
    }

    private sealed class InsertConflict(Func<Task> commitWinner) : SaveChangesInterceptor
    {
        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            await commitWinner();
            throw new DbUpdateException("Concurrent insert", new PostgresException("duplicate", "ERROR", "ERROR",
                PostgresErrorCodes.UniqueViolation, constraintName: "ux_attention_items_open_subject"));
        }
    }
}