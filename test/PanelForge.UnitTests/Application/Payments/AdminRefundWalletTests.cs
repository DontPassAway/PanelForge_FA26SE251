using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Features.Payments.Commands.AdminRefundWallet;
using PanelForge.Domain.Entities.Identity;
using PanelForge.Domain.Entities.Payments;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.UnitTests.Common;
using Xunit;

namespace PanelForge.UnitTests.Application.Payments;

/// <summary>TASK-85: hoàn tiền Admin gắn đơn/ngoại lệ có thật, có trần, chống gửi lặp và trả 409 khi đụng nhau.</summary>
public class AdminRefundWalletTests
{
    private static readonly Guid AdminId = Guid.NewGuid();

    private static async Task<(User Reader, User Other)> SeedAsync(PanelForgeDbContext db)
    {
        var reader = User.Create("reader@test.local", "Reader");
        var other = User.Create("other@test.local", "Other");
        db.Users.AddRange(reader, other);
        db.ReaderWallets.Add(ReaderWallet.Create(reader.Id, 0m));
        await db.SaveChangesAsync();
        return (reader, other);
    }

    private static PaymentTransaction ApprovedOrder(Guid userId, string code, decimal amount)
    {
        var tx = PaymentTransaction.Create(userId, code, PaymentTransactionType.Topup, amount, "", "970422", "0123", "TEST");
        tx.Approve(null, DateTime.UtcNow);
        return tx;
    }

    private static Task<decimal> BalanceAsync(PanelForgeDbContext db, Guid userId)
        => db.ReaderWallets.AsNoTracking().Where(w => w.UserId == userId).Select(w => w.BalanceVnd).SingleAsync();

    [Fact]
    public async Task Refund_RejectsMissingWrongUserAndOverCapOrders()
    {
        await using var db = InMemoryDb.Create();
        var (reader, other) = await SeedAsync(db);
        db.PaymentTransactions.AddRange(ApprovedOrder(reader.Id, "PF100", 50_000m), ApprovedOrder(other.Id, "PF200", 50_000m));
        await db.SaveChangesAsync();
        var handler = new AdminRefundWalletCommandHandler(db);

        (await handler.Handle(new AdminRefundWalletCommand(AdminId, reader.Id, 10_000, "Không gắn đơn"), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Validation);
        (await handler.Handle(new AdminRefundWalletCommand(AdminId, reader.Id, 10_000, "Đơn không có", "PF999"), default))
            .ErrorCode.Should().Be(ResultErrorCodes.NotFound);
        (await handler.Handle(new AdminRefundWalletCommand(AdminId, reader.Id, 10_000, "Đơn người khác", "PF200"), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Validation);
        (await handler.Handle(new AdminRefundWalletCommand(AdminId, reader.Id, 60_000, "Vượt số tiền đơn", "pf100"), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Validation);

        (await handler.Handle(new AdminRefundWalletCommand(AdminId, reader.Id, 30_000, "Hoàn một phần", "PF100"), default))
            .IsSuccess.Should().BeTrue();
        // Còn 20.000 VNĐ: hoàn thêm 30.000 bị chặn, 20.000 thì được.
        (await handler.Handle(new AdminRefundWalletCommand(AdminId, reader.Id, 30_000, "Hoàn lần hai", "PF100"), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Validation);
        (await handler.Handle(new AdminRefundWalletCommand(AdminId, reader.Id, 20_000, "Hoàn phần còn lại", "PF100"), default))
            .IsSuccess.Should().BeTrue();

        (await BalanceAsync(db, reader.Id)).Should().Be(50_000m);
    }

    [Fact]
    public async Task Refund_RejectsExceptionOfAnotherUserOrOverItsAmount()
    {
        await using var db = InMemoryDb.Create();
        var (reader, other) = await SeedAsync(db);
        var foreign = PaymentException.Create("PF300", other.Id, 40_000m, PaymentExceptionReason.PaidTwice, "sepay:1");
        var own = PaymentException.Create("PF301", reader.Id, 40_000m, PaymentExceptionReason.PaidTwice, "sepay:2");
        db.PaymentExceptions.AddRange(foreign, own);
        await db.SaveChangesAsync();
        var handler = new AdminRefundWalletCommandHandler(db);

        (await handler.Handle(new AdminRefundWalletCommand(AdminId, reader.Id, 40_000, "Ngoại lệ người khác", PaymentExceptionId: foreign.Id), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Validation);
        (await handler.Handle(new AdminRefundWalletCommand(AdminId, reader.Id, 40_001, "Vượt số tiền ngoại lệ", PaymentExceptionId: own.Id), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Validation);
        (await handler.Handle(new AdminRefundWalletCommand(AdminId, reader.Id, 40_000, "Hoàn ngoại lệ", PaymentExceptionId: own.Id), default))
            .IsSuccess.Should().BeTrue();

        (await BalanceAsync(db, reader.Id)).Should().Be(40_000m);
    }

    [Fact]
    public async Task Refund_SentTwice_CreditsWalletOnce()
    {
        await using var db = InMemoryDb.Create();
        var (reader, _) = await SeedAsync(db);
        db.PaymentTransactions.Add(ApprovedOrder(reader.Id, "PF400", 50_000m));
        await db.SaveChangesAsync();
        var handler = new AdminRefundWalletCommandHandler(db);

        var command = new AdminRefundWalletCommand(AdminId, reader.Id, 10_000, "Bấm hai lần", "PF400");
        var first = await handler.Handle(command, default);
        var second = await handler.Handle(command, default);
        var keyed = new AdminRefundWalletCommand(AdminId, reader.Id, 5_000, "Có khoá", "PF400", IdempotencyKey: "click-1");
        var third = await handler.Handle(keyed, default);
        var fourth = await handler.Handle(keyed with { Reason = "Có khoá, sửa lý do" }, default);

        first.IsSuccess.Should().BeTrue();
        second.IsSuccess.Should().BeTrue();
        second.Value!.RefundOrderCode.Should().Be(first.Value!.RefundOrderCode);
        (await db.Notifications.CountAsync(n => n.UserId == reader.Id && n.Type == NotificationType.WalletRefundCredited)).Should().Be(2);
        fourth.Value!.RefundOrderCode.Should().Be(third.Value!.RefundOrderCode);
        (await BalanceAsync(db, reader.Id)).Should().Be(15_000m);
        (await db.PaymentTransactions.CountAsync(t => t.Type == PaymentTransactionType.Refund)).Should().Be(2);
    }

    [Fact]
    public async Task Refund_WalletChangedConcurrently_ReturnsConflict()
    {
        var dbName = Guid.NewGuid().ToString();
        await using var db = InMemoryDb.Create(databaseName: dbName);
        var (reader, _) = await SeedAsync(db);
        db.PaymentTransactions.Add(ApprovedOrder(reader.Id, "PF500", 50_000m));
        await db.SaveChangesAsync();

        // db đang giữ bản Ví cũ; một request khác cộng Ví trước.
        _ = await db.ReaderWallets.SingleAsync(w => w.UserId == reader.Id);
        await using (var otherRequest = InMemoryDb.Create(databaseName: dbName))
        {
            var wallet = await otherRequest.ReaderWallets.SingleAsync(w => w.UserId == reader.Id);
            await Task.Delay(5);
            wallet.AddBalance(1_000m);
            await otherRequest.SaveChangesAsync();
        }

        var result = await new AdminRefundWalletCommandHandler(db)
            .Handle(new AdminRefundWalletCommand(AdminId, reader.Id, 10_000, "Đụng nhau", "PF500"), default);

        result.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
    }
}
