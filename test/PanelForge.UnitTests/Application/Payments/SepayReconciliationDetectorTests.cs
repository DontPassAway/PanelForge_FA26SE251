using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using PanelForge.Application.Common;
using PanelForge.Application.Features.Attention;
using PanelForge.Application.Features.Payments.Commands.AdminRefundWallet;
using PanelForge.Application.Features.Payments.Commands.ProcessSePayWebhook;
using PanelForge.Application.Features.Payments.Queries.GetSepayReconciliation;
using PanelForge.Domain.Entities.Identity;
using PanelForge.Domain.Entities.Payments;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.UnitTests.Common;
using Xunit;

namespace PanelForge.UnitTests.Application.Payments;

public class SepayReconciliationDetectorTests : IDisposable
{
    private readonly DateTime _now = DateTime.UtcNow;
    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    private readonly User _admin = User.Create("admin@test.local", "Admin", role: SystemRole.Admin);
    private readonly User _reader = User.Create("reader@test.local", "Reader");
    private readonly FakeSepayClient _client = new();

    public SepayReconciliationDetectorTests()
    {
        _db.Users.AddRange(_admin, _reader);
        _db.SaveChanges();
    }

    public void Dispose() => _db.Dispose();

    private Task<int> Scan(double hoursLater = 0, Guid? producer = null) => new ScanAttentionItemsCommandHandler(_db,
            [new SepayReconciliationDetector(_db, _client, NullLogger<SepayReconciliationDetector>.Instance)],
            Options.Create(new AttentionOptions()))
        .Handle(new(_now.AddHours(hoursLater), producer), default);

    private async Task<PaymentTransaction> Order(string code, decimal amount)
    {
        var order = PaymentTransaction.Create(_reader.Id, code, PaymentTransactionType.Topup, amount, "https://qr", "970422", "0123", "STUDIO");
        _db.PaymentTransactions.Add(order);
        await _db.SaveChangesAsync();
        return order;
    }

    private async Task<SePayWebhookOutcome> Webhook(long id, string code, long amount, string account = "0123") =>
        (await new ProcessSePayWebhookCommandHandler(_db, NullLogger<ProcessSePayWebhookCommandHandler>.Instance).Handle(
            new(new SePayWebhookPayload(id, "MB", null, account, code, code, "in", amount, 0, null, "FT1", null)), default)).Value;

    private async Task<decimal> Balance() =>
        await _db.ReaderWallets.Where(w => w.UserId == _reader.Id).Select(w => w.BalanceVnd).SingleOrDefaultAsync();

    [Fact]
    public async Task MissingTransaction_IsRecordedOnce_AndStaysOpenAfterItLeavesTheStatementWindow()
    {
        _client.Transactions = [new(9001, "FT9001", "PF900100", 50_000m)];

        (await Scan()).Should().Be(1);
        _client.Days.Should().Equal(DateOnly.FromDateTime(_now).AddDays(-2), DateOnly.FromDateTime(_now).AddDays(-1));
        (await Scan(2)).Should().Be(0);
        _client.Days.Should().HaveCount(2);

        _client.Transactions = [];
        await Scan(25);
        _client.Days.Should().HaveCount(4);
        var exception = _db.PaymentExceptions.Should().ContainSingle().Subject;
        exception.ProviderReference.Should().Be("sepay:9001");
        exception.AmountVnd.Should().Be(50_000m);
        _db.AttentionItems.Should().ContainSingle(i => i.SubjectId == exception.Id && i.ResolvedAt == null);

        exception.Resolve(_admin.Id, "đã kiểm tra");
        await _db.SaveChangesAsync();
        await Scan(26);
        _db.AttentionItems.Should().ContainSingle(i => i.Resolution == "auto");
    }

    [Fact]
    public async Task RecordedOrManuallyApprovedTransactions_AreNotMissing_ButASecondTransferIs()
    {
        (await Order("PF100001", 30_000m)).Approve(null, _now, "sepay:1");
        (await Order("PF100002", 20_000m)).Approve(_admin.Id, _now);
        await _db.SaveChangesAsync();
        _client.Transactions = [new(1, null, "PF100001", 30_000m), new(2, null, "PF100002", 20_000m), new(3, null, "PF100002", 20_000m)];

        await Scan();

        _db.PaymentExceptions.Should().ContainSingle(e => e.ProviderReference == "sepay:3");
    }

    [Fact]
    public async Task LateWebhook_StillCreditsTheOrderOnce_AndClosesTheItem()
    {
        await Order("PF200001", 50_000m);
        _client.Transactions = [new(7, null, "PF200001", 50_000m)];
        await Scan();

        (await Webhook(7, "PF200001", 50_000)).Should().Be(SePayWebhookOutcome.Approved);
        (await Webhook(7, "PF200001", 50_000)).Should().Be(SePayWebhookOutcome.IgnoredAlreadyProcessed);

        (await Balance()).Should().Be(50_000m);
        var exception = await _db.PaymentExceptions.SingleAsync();
        exception.Status.Should().Be(PaymentExceptionStatus.Resolved);
        await Scan(1);
        _db.AttentionItems.Should().ContainSingle(i => i.ResolvedAt != null);
        (await Refund(exception, 50_000)).ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        (await Balance()).Should().Be(50_000m);
    }

    [Theory]
    [InlineData(60_000, "0123", PaymentExceptionReason.Overpaid, 10_000, 50_000)]
    [InlineData(40_000, "0123", PaymentExceptionReason.AmountTooLow, 40_000, 0)]
    [InlineData(50_000, "9999", PaymentExceptionReason.AccountMismatch, 50_000, 0)]
    public async Task LateWebhook_ReclassifiesTheRecordedCase(long paid, string account, PaymentExceptionReason reason, int amount, int balance)
    {
        await Order("PF200002", 50_000m);
        _client.Transactions = [new(8, null, "PF200002", paid)];
        await Scan();

        await Webhook(8, "PF200002", paid, account);

        var exception = await _db.PaymentExceptions.SingleAsync();
        (exception.Reason, exception.AmountVnd, exception.UserId, exception.Status)
            .Should().Be((reason, (decimal)amount, (Guid?)_reader.Id, PaymentExceptionStatus.Open));
        (await Balance()).Should().Be(balance);
    }

    [Fact]
    public async Task WebhookAfterAdminRefund_DoesNotCreditAgain()
    {
        await Order("PF200003", 50_000m);
        _client.Transactions = [new(9, null, "PF200003", 50_000m)];
        await Scan();
        (await Refund(await _db.PaymentExceptions.SingleAsync(), 50_000)).IsSuccess.Should().BeTrue();

        (await Webhook(9, "PF200003", 50_000)).Should().Be(SePayWebhookOutcome.IgnoredAlreadyProcessed);

        (await Balance()).Should().Be(50_000m);
    }

    [Fact]
    public async Task Refund_IsRejected_WhenTheTransactionWasCreditedMeanwhile()
    {
        (await Order("PF200004", 50_000m)).Approve(null, _now, "sepay:10");
        var exception = PaymentException.Create("PF200004", null, 50_000m, PaymentExceptionReason.SePayMissingInSystem, "sepay:10");
        _db.PaymentExceptions.Add(exception);
        await _db.SaveChangesAsync();

        (await Refund(exception, 50_000)).ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        (await Scan()).Should().Be(0);
    }

    [Fact]
    public async Task UnconfiguredFailedOrProducerScan_RecordsNothing_AndFailureIsRetried()
    {
        _client.Transactions = [new(11, null, "", 10_000m)];
        _client.IsConfigured = false;
        await Scan();
        _client.IsConfigured = true;
        await Scan(producer: _reader.Id);
        _client.Days.Should().BeEmpty();

        _client.Fail = true;
        await Scan();
        _db.PaymentExceptions.Should().BeEmpty();

        _client.Fail = false;
        await Scan(1);
        _db.PaymentExceptions.Should().ContainSingle();
    }

    private Task<Result<AdminRefundWalletResponse>> Refund(PaymentException exception, int amount) =>
        new AdminRefundWalletCommandHandler(_db).Handle(
            new AdminRefundWalletCommand(_admin.Id, _reader.Id, amount, "Hoàn ca đối soát", PaymentExceptionId: exception.Id), default);

    private sealed class FakeSepayClient : ISepayTransactionsClient
    {
        public bool IsConfigured { get; set; } = true;
        public bool Fail { get; set; }
        public SepayExternalTx[] Transactions { get; set; } = [];
        public List<DateOnly> Days { get; } = [];

        public Task<Result<IReadOnlyList<SepayExternalTx>>> FetchIncomingAsync(DateOnly date, CancellationToken ct)
        {
            Days.Add(date);
            return Task.FromResult(Fail
                ? Result<IReadOnlyList<SepayExternalTx>>.Failure("lỗi mạng")
                : Result<IReadOnlyList<SepayExternalTx>>.Success(Transactions));
        }
    }
}
