using PanelForge.Application.Features.Payments.Commands.AdminRefundWallet;
using PanelForge.Application.Features.Payments.Queries.GetPaymentExceptions;
using PanelForge.Application.Features.Payments.Queries.GetWorkspacePayments;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using PanelForge.Application.Features.Payments.Commands.CreateTopup;
using PanelForge.Application.Features.Payments.Commands.ProcessSePayWebhook;
using PanelForge.Application.Features.Payments.Models;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Payments;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.UnitTests.Common;
using Xunit;
using DomainSeries = PanelForge.Domain.Entities.Content.Series;

namespace PanelForge.UnitTests.Application.Payments;

/// <summary>Webhook SePay tự duyệt đơn VietQR khi tiền vào đúng tài khoản, đủ số tiền, đúng mã đơn.</summary>
public class SePayWebhookTests
{
    private readonly string _dbName = Guid.NewGuid().ToString();
    private readonly PanelForgeDbContext _db;
    private readonly Guid _readerId = Guid.NewGuid();
    private readonly StudioWorkspace _studio;
    private readonly Chapter _paidChapter;

    public SePayWebhookTests()
    {
        _db = InMemoryDb.Create(databaseName: _dbName);
        _studio = StudioWorkspace.Create("Studio Moon", Guid.NewGuid());
        _db.StudioWorkspaces.Add(_studio);
        var series = DomainSeries.Create(_studio.Id, "Moon Blade", ReadingDirection.RightToLeft, "Synopsis", "Fantasy");
        _db.Series.Add(series);
        _paidChapter = Chapter.Create(series.Id, 1, "Trả phí");
        typeof(Chapter).GetProperty(nameof(Chapter.Status))!.SetValue(_paidChapter, ChapterStatus.HandedOffAndPublished);
        typeof(Chapter).GetProperty(nameof(Chapter.PublishedAt))!.SetValue(_paidChapter, DateTime.UtcNow.AddDays(-1));
        _db.Chapters.Add(_paidChapter);
        TestEditions.Monetize(_db, _paidChapter.Id, isPaid: true, priceVnd: 15000m);
        _db.SaveChanges();
    }

    private async Task<TopupResponse> CreateOrder(TopupRequest request) =>
        (await new CreateTopupCommandHandler(_db, new DefaultBankSettings()).Handle(new CreateTopupCommand(_readerId, request), default)).Value!;

    private static SePayWebhookPayload Payload(TopupResponse order, long amount, string? content = null,
        string transferType = "in", string? account = null, string? subAccount = null, long id = 92704) =>
        new(Id: id, Gateway: "MBBank", TransactionDate: "2026-11-23 10:00:00",
            AccountNumber: account ?? order.AccountNumber, Code: null,
            Content: content ?? $"MBVCB.123 {order.OrderId.ToLowerInvariant()} chuyen tien",
            TransferType: transferType, TransferAmount: amount, Accumulated: 0,
            SubAccount: subAccount, ReferenceCode: "MBVCB.3278907687", Description: "");

    private static async Task<SePayWebhookOutcome> Handle(PanelForgeDbContext db, SePayWebhookPayload payload) =>
        (await new ProcessSePayWebhookCommandHandler(db, NullLogger<ProcessSePayWebhookCommandHandler>.Instance)
            .Handle(new ProcessSePayWebhookCommand(payload), default)).Value;

    private Task<SePayWebhookOutcome> Webhook(TopupResponse order, long amount, string? content = null,
        string transferType = "in", string? account = null, string? subAccount = null) =>
        Handle(_db, Payload(order, amount, content, transferType, account, subAccount));

    [Fact]
    public async Task Topup_IsApproved_WhenSePayCodeFieldTruncatesOrderCode()
    {
        var order = await CreateOrder(new TopupRequest(AmountVnd: 50000));
        // Thật trên SePay: code = 8 ký tự đầu, nội dung chuyển khoản giữ mã đủ 12 ký tự.
        var payload = Payload(order, 50000, content: $"MB {order.AccountNumber} {order.OrderId} chuyen tien")
            with { Code = order.OrderId[..8] };

        (await Handle(_db, payload)).Should().Be(SePayWebhookOutcome.Approved);
    }

    [Fact]
    public async Task Topup_IsApprovedAndCreditsWallet_WhenCodeAmountAndAccountMatch()
    {
        var order = await CreateOrder(new TopupRequest(AmountVnd: 50000));

        (await Webhook(order, 50000)).Should().Be(SePayWebhookOutcome.Approved);

        var tx = await _db.PaymentTransactions.SingleAsync();
        tx.Status.Should().Be(PaymentTransactionStatus.Approved);
        tx.ConfirmedByUserId.Should().BeNull();
        (await _db.ReaderWallets.SingleAsync(w => w.UserId == _readerId)).BalanceVnd.Should().Be(50000m);
    }

    [Fact]
    public async Task ChapterUnlock_ViaCreateTopup_IsRejected_Q58()
    {
        var result = await new CreateTopupCommandHandler(_db, new DefaultBankSettings())
            .Handle(new CreateTopupCommand(_readerId, new TopupRequest(ChapterId: _paidChapter.Id, Purpose: "ChapterUnlock")), default);
        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(PanelForge.Application.Common.ResultErrorCodes.Validation);
    }

    [Fact]
    public async Task DuplicateDelivery_DoesNotCreditTwice()
    {
        var order = await CreateOrder(new TopupRequest(AmountVnd: 20000));

        await Webhook(order, 20000);
        (await Webhook(order, 20000)).Should().Be(SePayWebhookOutcome.IgnoredAlreadyProcessed);

        (await _db.ReaderWallets.SingleAsync()).BalanceVnd.Should().Be(20000m);
    }

    [Fact]
    public async Task SecondTransferForApprovedOrder_IsFlaggedNotCredited_OPS12()
    {
        var order = await CreateOrder(new TopupRequest(AmountVnd: 20000));
        await Webhook(order, 20000);

        (await Handle(_db, Payload(order, 20000, id: 92705))).Should().Be(SePayWebhookOutcome.IgnoredPaidTwice);

        (await _db.ReaderWallets.SingleAsync()).BalanceVnd.Should().Be(20000m);
        (await _db.PaymentTransactions.SingleAsync()).ProviderReference.Should().Be("sepay:92704");
    }

    [Fact]
    public async Task TransferForManuallyApprovedOrder_IsAlreadyProcessed_OPS12()
    {
        var order = await CreateOrder(new TopupRequest(AmountVnd: 20000));
        (await _db.PaymentTransactions.SingleAsync()).Approve(confirmedByUserId: Guid.NewGuid(), DateTime.UtcNow);
        await _db.SaveChangesAsync();

        (await Webhook(order, 20000)).Should().Be(SePayWebhookOutcome.IgnoredAlreadyProcessed);

        (await _db.PaymentTransactions.SingleAsync()).ProviderReference.Should().Be("sepay:92704");
        (await _db.ReaderWallets.AnyAsync()).Should().BeFalse();
    }

    [Fact]
    public async Task Underpayment_StaysPendingForManualReview()
    {
        var order = await CreateOrder(new TopupRequest(AmountVnd: 20000));

        (await Webhook(order, 19999)).Should().Be(SePayWebhookOutcome.IgnoredAmountTooLow);

        (await _db.PaymentTransactions.SingleAsync()).Status.Should().Be(PaymentTransactionStatus.Pending);
        (await _db.ReaderWallets.AnyAsync()).Should().BeFalse();
    }

    [Fact]
    public async Task TransferToAnotherAccount_IsIgnored()
    {
        var order = await CreateOrder(new TopupRequest(AmountVnd: 20000));

        (await Webhook(order, 20000, account: "999999999")).Should().Be(SePayWebhookOutcome.IgnoredAccountMismatch);
        (await _db.PaymentTransactions.SingleAsync()).Status.Should().Be(PaymentTransactionStatus.Pending);
    }

    [Fact]
    public async Task OutgoingOrUnknownCode_IsIgnored()
    {
        var order = await CreateOrder(new TopupRequest(AmountVnd: 20000));

        (await Webhook(order, 20000, transferType: "out")).Should().Be(SePayWebhookOutcome.IgnoredNotIncoming);
        (await Webhook(order, 20000, content: "chuyen tien an trua")).Should().Be(SePayWebhookOutcome.IgnoredNoOrderCode);
        (await Webhook(order, 20000, content: "PF000001")).Should().Be(SePayWebhookOutcome.IgnoredOrderNotFound);
        (await _db.PaymentTransactions.SingleAsync()).Status.Should().Be(PaymentTransactionStatus.Pending);
    }

    [Theory]
    [InlineData("ăn trưa")]
    [InlineData("PF000000")]
    public async Task UnmatchedIncoming_IsRecordedOnce(string content)
    {
        var order = await CreateOrder(new TopupRequest(AmountVnd: 20000));
        await Webhook(order, 21000, content, transferType: "out");
        (await _db.PaymentExceptions.AnyAsync()).Should().BeFalse();
        await Webhook(order, 21000, content);
        await Webhook(order, 21000, content);
        var issue = await _db.PaymentExceptions.SingleAsync();
        issue.Reason.Should().Be(PaymentExceptionReason.Unmatched);
        issue.ProviderReference.Should().Be("sepay:92704");
        issue.AmountVnd.Should().Be(21000);
        issue.UserId.Should().BeNull();
        using var payload = System.Text.Json.JsonDocument.Parse(issue.Details!);
        payload.RootElement.GetProperty("content").GetString().Should().Be(content);
        (await _db.Notifications.AnyAsync()).Should().BeFalse();

        var listed = await new GetPaymentExceptionsQueryHandler(_db).Handle(new("Open"), default);
        listed.Value!.Single().Id.Should().Be(issue.Id);
        var owner = PanelForge.Domain.Entities.Identity.User.Create("owner@test.local", "Owner");
        _db.Users.Add(owner);
        await _db.SaveChangesAsync();
        var refund = await new AdminRefundWalletCommandHandler(_db).Handle(
            new(Guid.NewGuid(), owner.Id, 21000, "Đã xác minh người chuyển", PaymentExceptionId: issue.Id), default);
        refund.Value!.NewBalanceVnd.Should().Be(21000);
        issue.Status.Should().Be(PaymentExceptionStatus.Resolved);
    }

    [Theory]
    [InlineData(20000, 0)]
    [InlineData(23000, 1)]
    public async Task Topup_RecordsOnlyTheExcess(long amount, int expectedExceptions)
    {
        var order = await CreateOrder(new TopupRequest(AmountVnd: 20000));
        await Webhook(order, amount);
        await Webhook(order, amount);
        (await _db.ReaderWallets.SingleAsync()).BalanceVnd.Should().Be(20000);
        (await _db.PaymentExceptions.CountAsync(e => e.Reason == PaymentExceptionReason.Overpaid
            && e.AmountVnd == 3000 && e.UserId == _readerId)).Should().Be(expectedExceptions);
        (await _db.Notifications.CountAsync(n => n.UserId == _readerId && n.Type == NotificationType.WalletTopupCredited)).Should().Be(1);
        (await _db.Notifications.CountAsync(n => n.UserId == _readerId && n.Type == NotificationType.PaymentExceptionRecorded)).Should().Be(expectedExceptions);
    }

    [Fact]
    public async Task ExpiredOrder_IsReopenedAndApproved_WhenMoneyArrives()
    {
        var order = await CreateOrder(new TopupRequest(AmountVnd: 20000));
        (await _db.PaymentTransactions.SingleAsync()).Expire();
        await _db.SaveChangesAsync();

        (await Webhook(order, 20000)).Should().Be(SePayWebhookOutcome.Approved);

        (await _db.PaymentTransactions.SingleAsync()).Status.Should().Be(PaymentTransactionStatus.Approved);
        (await _db.ReaderWallets.SingleAsync()).BalanceVnd.Should().Be(20000m);
    }

    [Fact]
    public async Task VirtualSubAccount_MatchingOrderAccount_IsApproved()
    {
        var order = await CreateOrder(new TopupRequest(AmountVnd: 20000));

        (await Webhook(order, 20000, account: "999999999", subAccount: order.AccountNumber))
            .Should().Be(SePayWebhookOutcome.Approved);
    }

    [Fact]
    public async Task ConcurrentDelivery_SecondSaveIsRejected_WalletCreditedOnce()
    {
        var order = await CreateOrder(new TopupRequest(AmountVnd: 20000));
        _db.ReaderWallets.Add(ReaderWallet.Create(_readerId));
        await _db.SaveChangesAsync();

        // Hai request SePay (bản gốc + bản gửi lại) cùng đọc đơn Pending trước khi bên nào kịp lưu.
        await using var first = InMemoryDb.Create(databaseName: _dbName);
        await using var second = InMemoryDb.Create(databaseName: _dbName);
        await second.PaymentTransactions.SingleAsync();
        await second.ReaderWallets.SingleAsync();

        (await Handle(first, Payload(order, 20000))).Should().Be(SePayWebhookOutcome.Approved);
        var late = () => Handle(second, Payload(order, 20000));
        await late.Should().ThrowAsync<DbUpdateConcurrencyException>();

        await using var check = InMemoryDb.Create(databaseName: _dbName);
        (await check.ReaderWallets.SingleAsync()).BalanceVnd.Should().Be(20000m);
        (await check.PaymentTransactions.SingleAsync()).Status.Should().Be(PaymentTransactionStatus.Approved);
    }

    [Fact]
    public async Task WebhookAndManualSpendAtOnce_DoNotLoseWalletUpdate()
    {
        _db.ReaderWallets.Add(ReaderWallet.Create(_readerId, 30000m));
        await _db.SaveChangesAsync();
        var order = await CreateOrder(new TopupRequest(AmountVnd: 20000));

        // Độc giả trừ ví (mở chương) đúng lúc webhook đang cộng tiền: lần lưu sau không được ghi đè số dư.
        await using var spend = InMemoryDb.Create(databaseName: _dbName);
        (await spend.ReaderWallets.SingleAsync()).DeductBalance(10000m);
        (await Handle(_db, Payload(order, 20000))).Should().Be(SePayWebhookOutcome.Approved);

        var save = () => spend.SaveChangesAsync();
        await save.Should().ThrowAsync<DbUpdateConcurrencyException>();
        await using var check = InMemoryDb.Create(databaseName: _dbName);
        (await check.ReaderWallets.SingleAsync()).BalanceVnd.Should().Be(50000m);
    }

    [Fact]
    public async Task StudioWithoutBankSettings_UsesConfiguredDefaultBank_AndWebhookMatchesIt()
    {
        var configured = new DefaultBankSettings
        {
            Bin = "970436", Name = "Vietcombank", AccountNo = "1029384756", AccountName = "PANELFORGE JSC"
        };
        var order = (await new CreateTopupCommandHandler(_db, configured)
            .Handle(new CreateTopupCommand(_readerId, new TopupRequest(AmountVnd: 20000)), default)).Value!;

        order.AccountNumber.Should().Be("1029384756");
        order.BankName.Should().Be("Vietcombank");
        order.AccountName.Should().Be("PANELFORGE JSC");
        order.QrCodeUrl.Should().Contain("/970436-1029384756-");

        (await Webhook(order, 20000, account: "1029384756")).Should().Be(SePayWebhookOutcome.Approved);
        (await Webhook(await CreateOrder(new TopupRequest(AmountVnd: 30000)), 30000, account: "1029384756"))
            .Should().Be(SePayWebhookOutcome.IgnoredAccountMismatch, "đơn tạo bằng tài khoản giả mặc định không khớp tài khoản thật");
    }

    [Fact]
    public async Task PlatformBankAccount_OverridesDefaultBank_ForNewOrders()
    {
        _db.PlatformBankAccounts.Add(PlatformBankAccount.Create("970436", "Vietcombank", "1029384756", "PANELFORGE JSC", Guid.NewGuid()));
        await _db.SaveChangesAsync();

        var order = await CreateOrder(new TopupRequest(AmountVnd: 20000));

        order.AccountNumber.Should().Be("1029384756");
        order.QrCodeUrl.Should().Contain("/970436-1029384756-");
        (await Webhook(order, 20000, account: "1029384756")).Should().Be(SePayWebhookOutcome.Approved);
        new DefaultBankSettings().IsPlaceholder.Should().BeTrue();
    }
}
