using FluentAssertions;
using Microsoft.Extensions.Options;
using PanelForge.Application.Features.Attention;
using PanelForge.Domain.Entities.Identity;
using PanelForge.Domain.Entities.Payments;
using PanelForge.Domain.Enums;
using PanelForge.UnitTests.Common;
using Xunit;

namespace PanelForge.UnitTests.Application.Payments;

public class WalletDriftDetectorTests
{
    private static readonly DateTime T0 = new(2026, 12, 18, 10, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task BalancedWallet_CreatesNoAttentionItem()
    {
        using var db = InMemoryDb.Create();
        var user = User.Create("reader@test.local", "Reader");
        var wallet = ReaderWallet.Create(user.Id, 30_000m);
        var topup = PaymentTransaction.Create(user.Id, "PF100001", PaymentTransactionType.Topup, 50_000m,
            "https://qr", "970422", "0123", "STUDIO");
        topup.Approve(null, T0.AddMinutes(-30));
        var unlock = PaymentTransaction.Create(user.Id, "PF100002", PaymentTransactionType.ChapterUnlock, 20_000m,
            "", "970422", "0123", "STUDIO");
        unlock.Approve(user.Id, T0.AddMinutes(-10));
        db.AddRange(user, wallet, topup, unlock);
        await db.SaveChangesAsync();

        var handler = new ScanAttentionItemsCommandHandler(
            db, [new WalletDriftDetector(db)], Options.Create(new AttentionOptions()));

        var sent = await handler.Handle(new(T0), default);
        sent.Should().Be(0);
        db.AttentionItems.Should().BeEmpty();
    }

    [Fact]
    public async Task DriftedWallet_CreatesItemAndAutoClosesWhenFixed()
    {
        using var db = InMemoryDb.Create();
        var admin = User.Create("admin@test.local", "Admin", role: SystemRole.Admin);
        var user = User.Create("reader@test.local", "Reader");
        var wallet = ReaderWallet.Create(user.Id, 50_000m);
        var topup = PaymentTransaction.Create(user.Id, "PF100001", PaymentTransactionType.Topup, 30_000m,
            "https://qr", "970422", "0123", "STUDIO");
        topup.Approve(null, T0.AddMinutes(-30));
        db.AddRange(admin, user, wallet, topup);
        await db.SaveChangesAsync();

        var handler = new ScanAttentionItemsCommandHandler(
            db, [new WalletDriftDetector(db)], Options.Create(new AttentionOptions()));

        var sent = await handler.Handle(new(T0), default);
        sent.Should().Be(1);
        db.AttentionItems.Should().ContainSingle(i =>
            i.Kind == AttentionKind.WalletDrift
            && i.WorkspaceId == Guid.Empty
            && i.SubjectId == wallet.Id
            && i.ResolvedAt == null);
        db.Notifications.Should().ContainSingle(n => n.UserId == admin.Id);

        // Ghi bổ sung đơn nạp còn thiếu: lượt quét sau tự đóng.
        var missingTopup = PaymentTransaction.Create(user.Id, "PF100002", PaymentTransactionType.Topup, 20_000m,
            "https://qr", "970422", "0123", "STUDIO");
        missingTopup.Approve(null, T0.AddHours(1));
        db.PaymentTransactions.Add(missingTopup);
        await db.SaveChangesAsync();

        var sent2 = await handler.Handle(new(T0.AddHours(2)), default);
        sent2.Should().Be(0);
        db.AttentionItems.Should().ContainSingle(i =>
            i.SubjectId == wallet.Id && i.Resolution == "auto" && i.ResolvedAt != null);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(40_000)]
    public async Task QrPaidOrders_DoNotCountAsWalletDebits_AndLegacyVipIsNotDrift(int balance)
    {
        using var db = InMemoryDb.Create();
        var user = User.Create("reader@test.local", "Reader");
        var vip = PaymentTransaction.Create(user.Id, "PF100003", PaymentTransactionType.VipSubscription, 40_000m,
            "https://qr", "970422", "0123", "STUDIO");
        vip.Approve(null, T0);
        var unlock = PaymentTransaction.Create(user.Id, "PF100004", PaymentTransactionType.ChapterUnlock, 20_000m,
            "https://qr", "970422", "0123", "STUDIO");
        unlock.Approve(null, T0);
        db.AddRange(user, ReaderWallet.Create(user.Id, balance), vip, unlock);
        await db.SaveChangesAsync();

        await new ScanAttentionItemsCommandHandler(db, [new WalletDriftDetector(db)], Options.Create(new AttentionOptions()))
            .Handle(new(T0), default);

        db.AttentionItems.Should().BeEmpty();
    }
}
