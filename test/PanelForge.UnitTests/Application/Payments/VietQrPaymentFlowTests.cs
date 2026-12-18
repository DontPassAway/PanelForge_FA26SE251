using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Features.Payments.Commands.ApprovePayment;
using PanelForge.Application.Features.Payments.Commands.CreateTopup;
using PanelForge.Application.Features.Payments.Commands.UnlockChapter;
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

/// <summary>
/// Luồng VietQR Mobile ↔ Producer: đơn Pending mang đúng ngữ cảnh Studio, giá do server quyết định,
/// Producer duyệt thì quyền lợi (ví / chương / VIP) được kích hoạt.
/// </summary>
public class VietQrPaymentFlowTests
{
    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    private readonly Guid _readerId = Guid.NewGuid();
    private readonly Guid _producerId = Guid.NewGuid();
    private readonly StudioWorkspace _studio;
    private readonly DomainSeries _series;
    private readonly Chapter _paidChapter;
    private readonly Chapter _freeChapter;

    public VietQrPaymentFlowTests()
    {
        _studio = StudioWorkspace.Create("Studio Moon", _producerId);
        _db.StudioWorkspaces.Add(_studio);

        _series = DomainSeries.Create(_studio.Id, "Moon Blade", ReadingDirection.RightToLeft, "Synopsis", "Fantasy");
        _db.Series.Add(_series);

        _paidChapter = Chapter.Create(_series.Id, 2, "Trả phí");
        _freeChapter = Chapter.Create(_series.Id, 1, "Miễn phí");
        foreach (var ch in new[] { _paidChapter, _freeChapter })
        {
            typeof(Chapter).GetProperty(nameof(Chapter.Status))!.SetValue(ch, ChapterStatus.HandedOffAndPublished);
            typeof(Chapter).GetProperty(nameof(Chapter.PublishedAt))!.SetValue(ch, DateTime.UtcNow.AddDays(-1));
        }
        _db.Chapters.AddRange(_paidChapter, _freeChapter);
        TestEditions.Monetize(_db, _paidChapter.Id, isPaid: true, priceVnd: 15000m);
        TestEditions.Monetize(_db, _freeChapter.Id, isPaid: false);
        _db.SaveChanges();
    }

    private Task<Result<TopupResponse>> CreateOrder(TopupRequest request) =>
        new CreateTopupCommandHandler(_db, new DefaultBankSettings()).Handle(new CreateTopupCommand(_readerId, request), default);

    [Fact]
    public async Task ChapterUnlockOrder_ViaVietQr_IsRejected_Q58()
    {
        var result = await CreateOrder(new TopupRequest(AmountVnd: 15000, ChapterId: _paidChapter.Id, Purpose: "ChapterUnlock"));
        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(ResultErrorCodes.Validation);
    }

    [Fact]
    public async Task TopupOrder_IsNotAttributedToAnyStudio_Q13()
    {
        var result = await CreateOrder(new TopupRequest(AmountVnd: 50000, SeriesId: _series.Id));

        result.IsSuccess.Should().BeTrue();
        var tx = await _db.PaymentTransactions.SingleAsync();
        tx.WorkspaceId.Should().BeNull("tiền nạp Ví vào tài khoản nền tảng, không thuộc Studio");
        tx.BankAccountNo.Should().Be(DefaultBankSettings.PlaceholderAccountNo);
    }

    [Fact]
    public async Task RepeatedTopupOrder_WithinWindow_ReusesSamePendingOrder()
    {
        var first = await CreateOrder(new TopupRequest(AmountVnd: 50000));
        var second = await CreateOrder(new TopupRequest(AmountVnd: 50000));

        second.Value!.OrderId.Should().Be(first.Value!.OrderId);
        (await _db.PaymentTransactions.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task NewOrder_WithDifferentAmount_ExpiresOlderPendingOfSameType()
    {
        var first = await CreateOrder(new TopupRequest(AmountVnd: 20000, SeriesId: _series.Id));
        var second = await CreateOrder(new TopupRequest(AmountVnd: 50000, SeriesId: _series.Id));

        second.Value!.OrderId.Should().NotBe(first.Value!.OrderId);
        var old = await _db.PaymentTransactions.SingleAsync(t => t.OrderCode == first.Value.OrderId);
        old.Status.Should().Be(PaymentTransactionStatus.Expired);
        (await _db.PaymentTransactions.CountAsync(t => t.Status == PaymentTransactionStatus.Pending)).Should().Be(1);
    }

    [Fact]
    public async Task TopupOrder_BelowMinimum_IsRejected()
    {
        (await CreateOrder(new TopupRequest(AmountVnd: 500))).IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task UnknownPurpose_IsRejected()
    {
        (await CreateOrder(new TopupRequest(AmountVnd: 50000, Purpose: "Refund"))).IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task WorkspacePaymentsSummary_SeparatesTopupsFromUnlockRevenue_NoDoubleCounting()
    {
        var reader = PanelForge.Domain.Entities.Identity.User.Create("reader@test.local", "Reader");
        _db.Users.Add(reader);
        await _db.SaveChangesAsync();

        var topupOrder = await new CreateTopupCommandHandler(_db, new DefaultBankSettings())
            .Handle(new CreateTopupCommand(reader.Id, new TopupRequest(AmountVnd: 100000, SeriesId: _series.Id)), default);
        var topupTx = await _db.PaymentTransactions.SingleAsync(t => t.OrderCode == topupOrder.Value!.OrderId);
        var manual = await new ApprovePaymentCommandHandler(_db)
            .Handle(new ApprovePaymentCommand(null, topupTx.Id, _producerId), default);
        manual.IsSuccess.Should().BeTrue();
        var replay = await new ApprovePaymentCommandHandler(_db)
            .Handle(new ApprovePaymentCommand(null, topupTx.Id, _producerId), default);
        replay.IsSuccess.Should().BeFalse();
        (await _db.ReaderWallets.SingleAsync(w => w.UserId == reader.Id)).BalanceVnd.Should().Be(100000m);
        (await _db.Notifications.CountAsync(n => n.UserId == reader.Id)).Should().Be(1);

        var queryHandler = new PanelForge.Application.Features.Payments.Queries.GetWorkspacePayments.GetWorkspacePaymentsQueryHandler(_db);
        var afterTopup = (await queryHandler.Handle(new(_studio.Id), default)).Value!;
        var platform = (await queryHandler.Handle(new((Guid?)null), default)).Value!;

        afterTopup.Summary.TotalTopupsVnd.Should().Be(0m, "Q13: tiền nạp Ví thuộc nền tảng, không thuộc Studio");
        platform.Summary.TotalTopupsVnd.Should().Be(100000m);
        afterTopup.Summary.TotalUnlockRevenueVnd.Should().Be(0m);
        afterTopup.Summary.TotalRevenueVnd.Should().Be(0m, "nạp ví không phải doanh thu mở khóa (AUD-BE-07)");

        // Độc giả dùng ví mở khóa chương 15.000đ → doanh thu mở khóa tăng 15.000đ, tổng nạp ví giữ nguyên 100.000đ
        var unlock = await new UnlockChapterCommandHandler(_db, new DefaultBankSettings())
            .Handle(new UnlockChapterCommand(reader.Id, new UnlockChapterRequest(_paidChapter.Id, ExpectedPriceVnd: 15000)), default);
        unlock.IsSuccess.Should().BeTrue();

        var afterUnlock = (await queryHandler.Handle(new(_studio.Id), default)).Value!;
        afterUnlock.Summary.TotalTopupsVnd.Should().Be(0m);
        afterUnlock.Summary.TotalUnlockRevenueVnd.Should().Be(15000m);
        afterUnlock.Summary.TotalRevenueVnd.Should().Be(15000m);
        var admin = (await queryHandler.Handle(new(null), default)).Value!;
        admin.Summary.TotalTopupsVnd.Should().Be(100000m);
        admin.Summary.TotalUnlockRevenueVnd.Should().Be(15000m);
        admin.Summary.TotalRevenueVnd.Should().Be(100000m, "chỉ tiền thật vào nền tảng, không đếm hai lần mở khoá bằng Ví");
    }

    // ─── AUD-BE-10: mã đơn, ngôn ngữ, giá kỳ vọng, phạm vi duyệt ────────────

    [Fact]
    public async Task OrderCodeGenerator_GeneratesUniqueTenDigitCodes()
    {
        var codes = new HashSet<string>();
        for (var i = 0; i < 20; i++)
        {
            var code = await PanelForge.Application.Features.Payments.Common.OrderCodeGenerator.GenerateUniqueAsync(_db, default);
            code.Should().MatchRegex(@"^PF\d{10}$");
            codes.Add(code).Should().BeTrue();
        }
    }

    [Fact]
    public async Task FreeEdition_UnlocksWithoutExpectedPrice()
    {
        var unlock = await new UnlockChapterCommandHandler(_db, new DefaultBankSettings())
            .Handle(new(_readerId, new UnlockChapterRequest(_freeChapter.Id)), default);
        unlock.IsSuccess.Should().BeTrue();
        (await _db.ChapterEntitlements.SingleAsync()).PricePaidVnd.Should().Be(0);
    }

    [Theory]
    [InlineData(null, ResultErrorCodes.Validation)]
    [InlineData(10000, ResultErrorCodes.PriceChanged)]
    public async Task PaidUnlock_RequiresCurrentExpectedPrice(int? price, string error)
    {
        _db.ReaderWallets.Add(ReaderWallet.Create(_readerId, 50000m));
        await _db.SaveChangesAsync();

        var result = await new UnlockChapterCommandHandler(_db, new DefaultBankSettings())
            .Handle(new UnlockChapterCommand(_readerId, new UnlockChapterRequest(_paidChapter.Id, ExpectedPriceVnd: price)), default);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(error);
        (await _db.ReaderWallets.SingleAsync(w => w.UserId == _readerId)).BalanceVnd.Should().Be(50000m);
        (await _db.ChapterEntitlements.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task ApproveAndRejectPayment_RejectsTransactionsWithNullOrDifferentWorkspaceId()
    {
        var nullWsTx = PaymentTransaction.Create(
            _readerId, "PF9999990001", PaymentTransactionType.Topup, 20000m, "", "970422", "0123", "TEST",
            workspaceId: null);
        var otherWsTx = PaymentTransaction.Create(
            _readerId, "PF9999990002", PaymentTransactionType.Topup, 20000m, "", "970422", "0123", "TEST",
            workspaceId: Guid.NewGuid());
        _db.PaymentTransactions.AddRange(nullWsTx, otherWsTx);
        await _db.SaveChangesAsync();

        var approveHandler = new ApprovePaymentCommandHandler(_db);
        var rejectHandler = new PanelForge.Application.Features.Payments.Commands.RejectPayment.RejectPaymentCommandHandler(_db);

        (await approveHandler.Handle(new ApprovePaymentCommand(_studio.Id, nullWsTx.Id, _producerId), default))
            .ErrorCode.Should().Be(ResultErrorCodes.NotFound);
        (await approveHandler.Handle(new ApprovePaymentCommand(_studio.Id, otherWsTx.Id, _producerId), default))
            .ErrorCode.Should().Be(ResultErrorCodes.NotFound);
        (await rejectHandler.Handle(new(_studio.Id, nullWsTx.Id, _producerId, "nope"), default))
            .ErrorCode.Should().Be(ResultErrorCodes.NotFound);
        (await rejectHandler.Handle(new(_studio.Id, otherWsTx.Id, _producerId, "nope"), default))
            .ErrorCode.Should().Be(ResultErrorCodes.NotFound);
    }
}
