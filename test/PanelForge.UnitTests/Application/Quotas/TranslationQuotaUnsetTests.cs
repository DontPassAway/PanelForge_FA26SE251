using FluentAssertions;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Quotas.Common;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.UnitTests.Common;
using Xunit;
using DomainSeries = PanelForge.Domain.Entities.Content.Series;

namespace PanelForge.UnitTests.Application.Quotas;

/// <summary>Plan 11 (user chốt 2026-12-04): Studio chưa được cấp quota dịch thì dịch không giới hạn.</summary>
public sealed class TranslationQuotaUnsetTests
{
    [Fact]
    public async Task Reserve_WithoutTranslationQuota_IsAcquired()
    {
        var db = InMemoryDb.Create();
        var studio = StudioWorkspace.Create("Studio", Guid.NewGuid());
        var series = DomainSeries.Create(studio.Id, "Moon", ReadingDirection.RightToLeft);
        var chapter = Chapter.Create(series.Id, 1);
        db.AddRange(studio, series, chapter);
        await db.SaveChangesAsync();
        var ledger = new TranslationUsageLedger(db, new PassThroughUnitOfWork(), TimeProvider.System);

        var result = await ledger.ReserveAsync(new TranslationReservation(studio.Id, series.Id, chapter.Id,
            Guid.NewGuid(), 1, TranslationProvider.OpenAI, QuotaResourceType.TranslationTokens, 5_000,
            TimeSpan.FromMinutes(1)));

        result.Should().Be(TranslationReservationResult.Acquired);
    }

    [Fact]
    public void Meter_WithoutQuota_IsUnlimitedNotExhausted()
    {
        var meter = TranslationUsageLedger.Meter(null, (Used: 120, Reserved: 30));

        meter.Quota.Should().BeNull();
        meter.Remaining.Should().BeNull();
        meter.Exhausted.Should().BeFalse();
    }

    private sealed class PassThroughUnitOfWork : IUnitOfWork
    {
        public Task<TResult> ExecuteInTransactionAsync<TResult>(Func<CancellationToken, Task<TResult>> operation,
            CancellationToken cancellationToken = default) => operation(cancellationToken);
    }
}
