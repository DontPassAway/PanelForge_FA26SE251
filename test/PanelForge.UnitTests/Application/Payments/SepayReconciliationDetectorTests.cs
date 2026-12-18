using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PanelForge.Application.Common;
using PanelForge.Application.Features.Attention;
using PanelForge.Application.Features.Payments.Common;
using PanelForge.Application.Features.Payments.Queries.GetSepayReconciliation;
using PanelForge.Domain.Entities.Identity;
using PanelForge.Domain.Entities.Payments;
using PanelForge.Domain.Enums;
using PanelForge.UnitTests.Common;
using Xunit;

namespace PanelForge.UnitTests.Application.Payments;

public class SepayReconciliationDetectorTests
{
    private static readonly DateTime T0 = new(2026, 12, 18, 10, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task MissingTransaction_CreatesAttentionItemAndExceptionOnce_AndSkipsSameDayRescan()
    {
        using var db = InMemoryDb.Create();
        var admin = User.Create("admin@test.local", "Admin", role: SystemRole.Admin);
        db.Users.Add(admin);
        await db.SaveChangesAsync();

        var tx = new SepayExternalTx(9001, "FT9001", "PF900100", 50_000m);
        var client = new FakeSepayClient(Result<IReadOnlyList<SepayExternalTx>>.Success([tx]));
        var logger = new RecordingLogger();
        var handler = new ScanAttentionItemsCommandHandler(
            db,
            [new SepayReconciliationDetector(db, client, logger)],
            Options.Create(new AttentionOptions()));

        var sent1 = await handler.Handle(new(T0), default);
        sent1.Should().Be(1);
        client.CallCount.Should().Be(2); // yesterday + today

        db.AttentionItems.Should().ContainSingle(i =>
            i.Kind == AttentionKind.PaymentUnmatched
            && i.WorkspaceId == Guid.Empty
            && i.SubjectId == SepayReference.SubjectGuid(9001)
            && i.ResolvedAt == null);
        db.PaymentExceptions.Should().ContainSingle(e =>
            e.Reason == PaymentExceptionReason.SePayMissingInSystem
            && e.ProviderReference == "sepay:9001"
            && e.AmountVnd == 50_000m);
        db.Notifications.Should().ContainSingle(n => n.UserId == admin.Id);

        // Second scan same day does not call the client again and does not auto-close the open item.
        var sent2 = await handler.Handle(new(T0.AddHours(2)), default);
        sent2.Should().Be(0);
        client.CallCount.Should().Be(2);
        db.AttentionItems.Should().ContainSingle(i => i.ResolvedAt == null);
        db.PaymentExceptions.Should().ContainSingle();
    }

    [Fact]
    public async Task ClientUnconfigured_ReturnsNoItemAndLogsOnceAtInformation()
    {
        using var db = InMemoryDb.Create();
        var client = new FakeSepayClient(Result<IReadOnlyList<SepayExternalTx>>.Failure(
            "Chưa cấu hình kết nối API SePay để lấy sao kê."));
        var logger = new RecordingLogger();
        var handler = new ScanAttentionItemsCommandHandler(
            db,
            [new SepayReconciliationDetector(db, client, logger)],
            Options.Create(new AttentionOptions()));

        var sent = await handler.Handle(new(T0), default);
        sent.Should().Be(0);
        db.AttentionItems.Should().BeEmpty();
        db.PaymentExceptions.Should().BeEmpty();
        logger.InfoCount.Should().Be(1);

        // Second scan same day does not log or call client again.
        await handler.Handle(new(T0.AddHours(1)), default);
        client.CallCount.Should().Be(1);
        logger.InfoCount.Should().Be(1);
    }

    private sealed class FakeSepayClient(Result<IReadOnlyList<SepayExternalTx>> response) : ISepayTransactionsClient
    {
        public int CallCount { get; private set; }

        public Task<Result<IReadOnlyList<SepayExternalTx>>> FetchIncomingAsync(DateOnly date, CancellationToken ct)
        {
            CallCount++;
            return Task.FromResult(response);
        }
    }

    private sealed class RecordingLogger : ILogger<SepayReconciliationDetector>
    {
        public int InfoCount { get; private set; }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Information) InfoCount++;
        }
    }
}
