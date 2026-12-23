using FluentAssertions;
using PanelForge.Application.Features.Payments.Queries.GetMyPurchases;
using PanelForge.Application.Features.Payments.Queries.GetMyWalletOrders;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Payments;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.UnitTests.Common;
using Xunit;
using DomainSeries = PanelForge.Domain.Entities.Content.Series;

namespace PanelForge.UnitTests.Application.Payments;

/// <summary>Mobile M10 (Lịch sử nạp) và M11 (Truyện đã mua).</summary>
public class WalletOrdersAndPurchasesTests
{
    private const string Qr = "https://img.vietqr.io/image/970422-0123456789-compact2.png";
    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    private readonly Guid _readerId = Guid.NewGuid();
    private readonly DateTime _t0 = new(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);

    private PaymentTransaction Tx(
        string code,
        PaymentTransactionType type,
        decimal amount,
        string qr = Qr,
        string bankBin = "970422",
        Guid? userId = null)
    {
        var tx = PaymentTransaction.Create(userId ?? _readerId, code, type, amount, qr, bankBin, "0123456789", "PANELFORGE");
        _db.PaymentTransactions.Add(tx);
        return tx;
    }

    [Fact]
    public async Task Orders_ListEveryStatusAndChannel_OnlyForTheReader()
    {
        Tx("PF000001", PaymentTransactionType.Topup, 100_000);
        Tx("PF000002", PaymentTransactionType.Topup, 50_000).Approve(Guid.NewGuid(), _t0.AddHours(1));
        Tx("PF000003", PaymentTransactionType.Topup, 30_000).Reject(Guid.NewGuid(), "Sai nội dung");
        Tx("PF000004", PaymentTransactionType.Topup, 40_000).Expire();
        Tx("PF000005", PaymentTransactionType.Topup, 20_000, qr: "", bankBin: "GOOGLE_PLAY").Approve(_readerId, _t0);
        Tx("PF000006", PaymentTransactionType.Refund, 5_000, qr: "").Approve(Guid.NewGuid(), _t0);
        Tx("PF000007", PaymentTransactionType.ChapterUnlock, 5_000, qr: "").Approve(_readerId, _t0); // không phải đơn nạp
        Tx("PF000008", PaymentTransactionType.Topup, 70_000, userId: Guid.NewGuid());                 // người khác
        await _db.SaveChangesAsync();

        var result = await new GetMyWalletOrdersQueryHandler(_db).Handle(new GetMyWalletOrdersQuery(_readerId), default);

        result.IsSuccess.Should().BeTrue();
        var orders = result.Value!.ToDictionary(o => o.OrderCode);
        orders.Keys.Should().BeEquivalentTo(["PF000001", "PF000002", "PF000003", "PF000004", "PF000005", "PF000006"]);
        orders["PF000001"].Status.Should().Be("Pending");
        orders["PF000001"].Channel.Should().Be("VietQR");
        orders["PF000001"].ExpiresAt.Should().Be(orders["PF000001"].CreatedAt.AddMinutes(15));
        orders["PF000001"].QrCodeUrl.Should().Be(Qr);
        orders["PF000001"].TransferContent.Should().Be("PF000001");
        orders["PF000002"].Status.Should().Be("Approved");
        orders["PF000002"].QrCodeUrl.Should().BeNull("chỉ đơn đang chờ cần thông tin chuyển khoản");
        orders["PF000003"].Status.Should().Be("Rejected");
        orders["PF000003"].RejectionReason.Should().Be("Sai nội dung");
        orders["PF000004"].Status.Should().Be("Expired");
        orders["PF000005"].Channel.Should().Be("GooglePlay");
        orders["PF000006"].Channel.Should().Be("Admin");
        orders["PF000006"].Type.Should().Be("Refund");
    }

    [Fact]
    public async Task Purchases_ListEditionsWithSeriesAndPrice_NewestFirst()
    {
        var studio = StudioWorkspace.Create("Studio Moon", Guid.NewGuid());
        var series = DomainSeries.Create(studio.Id, "Tiệm Sửa Ký Ức", ReadingDirection.LeftToRight, "Synopsis", "Drama");
        var ep35 = Chapter.Create(series.Id, 35, "Ngọn đèn");
        var ep36 = Chapter.Create(series.Id, 36, "Chiếc chìa khóa");
        _db.StudioWorkspaces.Add(studio);
        _db.Series.Add(series);
        _db.Chapters.AddRange(ep35, ep36);
        _db.ChapterEntitlements.Add(ChapterEntitlement.Create(_readerId, ep35.Id, series.Id, studio.Id, 5000m, unlockedAt: _t0, language: "vi"));
        _db.ChapterEntitlements.Add(ChapterEntitlement.Create(_readerId, ep36.Id, series.Id, studio.Id, 6000m, unlockedAt: _t0.AddDays(1), language: "en"));
        _db.ChapterEntitlements.Add(ChapterEntitlement.Create(Guid.NewGuid(), ep36.Id, series.Id, studio.Id, 6000m));
        await _db.SaveChangesAsync();

        var result = await new GetMyPurchasesQueryHandler(_db).Handle(new GetMyPurchasesQuery(_readerId), default);

        result.IsSuccess.Should().BeTrue();
        result.Value!.Select(p => (p.ChapterNumber, p.Language, p.PricePaidVnd)).Should().Equal((36m, "en", 6000), (35m, "vi", 5000));
        result.Value![0].SeriesTitle.Should().Be("Tiệm Sửa Ký Ức");
        result.Value![0].ChapterTitle.Should().Be("Chiếc chìa khóa");
        result.Value![0].SeriesId.Should().Be(series.Id);
        result.Value![0].UnlockedAt.Should().Be(_t0.AddDays(1));
    }
}
