using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Admin.Queries.GetAdminStudioRevenue;
using PanelForge.Application.Features.Admin.Queries.GetAdminUserDetail;
using PanelForge.Application.Features.Admin.Queries.GetStorageUsage;
using PanelForge.Application.Features.Admin.Queries.GetSystemHealth;
using PanelForge.Application.Features.Payments.Commands.AdminRefundWallet;
using PanelForge.Application.Features.Payments.Commands.ProcessSePayWebhook;
using PanelForge.Application.Features.Payments.Commands.ResolvePaymentException;
using PanelForge.Application.Features.Payments.Queries.GetPaymentExceptions;
using PanelForge.Application.Features.Payments.Queries.GetPlatformMonthlyRevenue;
using PanelForge.Application.Features.Payments.Queries.GetSepayReconciliation;
using PanelForge.Application.Features.Payments.Queries.GetWorkspacePayments;
using PanelForge.Domain.Entities.Identity;
using PanelForge.Domain.Entities.Payments;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.UnitTests.Common;
using Xunit;

namespace PanelForge.UnitTests.Application.Admin;

public class AdminConsoleNewApisTests
{
    [Fact]
    public async Task PlatformMonthlyRevenue_Returns12Months_WithZeroForEmptyMonths_ADM04()
    {
        await using var db = InMemoryDb.Create();
        var user = User.Create("r@test.local", "Reader");
        db.Users.Add(user);
        var tx = PaymentTransaction.Create(user.Id, "PF1000000001", PaymentTransactionType.Topup, 50_000m, "", "970422", "0123", "TEST");
        tx.Approve(null, DateTime.UtcNow);
        db.PaymentTransactions.Add(tx);
        await db.SaveChangesAsync();

        var res = await new GetPlatformMonthlyRevenueQueryHandler(db).Handle(new GetPlatformMonthlyRevenueQuery(12), default);
        res.IsSuccess.Should().BeTrue();
        res.Value!.Should().HaveCount(12);
        res.Value!.Last().IsCurrentMonth.Should().BeTrue();
        res.Value!.Last().TopupsVnd.Should().Be(50_000m);
        res.Value!.First().TopupsVnd.Should().Be(0m);
    }

    [Fact]
    public async Task SePayWebhook_CreatesPaymentException_Once_AndRefundResolvesAndBlocksDuplicate_ADM05()
    {
        await using var db = InMemoryDb.Create();
        var admin = User.Create("admin@test.local", "Admin");
        var reader = User.Create("reader@test.local", "Reader");
        db.Users.AddRange(admin, reader);

        var tx = PaymentTransaction.Create(reader.Id, "PF2000000001", PaymentTransactionType.Topup, 50_000m, "", "970422", "0123", "TEST");
        tx.Approve(null, DateTime.UtcNow, "sepay:100");
        db.PaymentTransactions.Add(tx);
        await db.SaveChangesAsync();

        var webhook = new ProcessSePayWebhookCommandHandler(db, Mock.Of<Microsoft.Extensions.Logging.ILogger<ProcessSePayWebhookCommandHandler>>());
        var payload = new SePayWebhookPayload(101, "VCB", null, "0123", "PF2000000001", "PF2000000001", "in", 50_000, 50_000, null, "FT101", null);
        (await webhook.Handle(new ProcessSePayWebhookCommand(payload), default)).Value.Should().Be(SePayWebhookOutcome.IgnoredPaidTwice);
        (await webhook.Handle(new ProcessSePayWebhookCommand(payload), default)).Value.Should().Be(SePayWebhookOutcome.IgnoredPaidTwice);

        var exceptions = (await new GetPaymentExceptionsQueryHandler(db).Handle(new GetPaymentExceptionsQuery("Open"), default)).Value!;
        exceptions.Should().ContainSingle().Which.Reason.Should().Be("PaidTwice");

        var refundHandler = new AdminRefundWalletCommandHandler(db);
        var refund = await refundHandler.Handle(new AdminRefundWalletCommand(admin.Id, reader.Id, 50_000, "Trả hai lần", "PF2000000001", exceptions[0].Id), default);
        refund.IsSuccess.Should().BeTrue();

        var secondRefund = await refundHandler.Handle(new AdminRefundWalletCommand(admin.Id, reader.Id, 50_000, "Trả lần nữa", "PF2000000001", exceptions[0].Id), default);
        secondRefund.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
    }

    [Fact]
    public async Task StudioRevenue_GroupsByStudioAndLanguage_ADM15()
    {
        await using var db = InMemoryDb.Create();
        var owner = User.Create("owner@test.local", "Owner");
        var reader = User.Create("reader@test.local", "Reader");
        db.Users.AddRange(owner, reader);
        var ws = StudioWorkspace.Create("Studio One", owner.Id, 1024);
        db.StudioWorkspaces.Add(ws);

        var tx = PaymentTransaction.Create(reader.Id, "PF3000000001", PaymentTransactionType.ChapterUnlock, 20_000m, "", "WALLET", "WALLET", "WALLET", workspaceId: ws.Id, language: "ja");
        tx.Approve(null, DateTime.UtcNow);
        db.PaymentTransactions.Add(tx);
        await db.SaveChangesAsync();

        var res = await new GetAdminStudioRevenueQueryHandler(db).Handle(new GetAdminStudioRevenueQuery(DateTime.UtcNow.ToString("yyyy-MM")), default);
        res.IsSuccess.Should().BeTrue();
        res.Value!.TotalRevenueVnd.Should().Be(20_000m);
        res.Value.Studios.Should().ContainSingle().Which.ByLanguage.Should().ContainSingle().Which.Language.Should().Be("ja");
    }

    [Fact]
    public async Task StorageUsage_RefreshMeasuresAndStoresSnapshot_ADM18()
    {
        await using var db = InMemoryDb.Create();
        var owner = User.Create("owner@test.local", "Owner");
        db.Users.Add(owner);
        var ws = StudioWorkspace.Create("Studio R2", owner.Id, 1024);
        db.StudioWorkspaces.Add(ws);
        await db.SaveChangesAsync();

        var storage = new Mock<IAssetStorage>();
        storage.Setup(s => s.ListAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(ToAsyncEnumerable(new StoredObject($"{ws.Id}/a.png", 512, DateTime.UtcNow)));

        var refreshed = await new RefreshStorageUsageCommandHandler(db, storage.Object).Handle(new RefreshStorageUsageCommand(), default);
        refreshed.IsSuccess.Should().BeTrue();
        refreshed.Value!.TotalBytes.Should().Be(512);

        var latest = await new GetStorageUsageQueryHandler(db).Handle(new GetStorageUsageQuery(), default);
        latest.IsSuccess.Should().BeTrue();
        latest.Value!.ObjectCount.Should().Be(1);
    }

    [Fact]
    public async Task SepayReconciliation_DetectsMatchedMismatchAndFetchError_ADM19()
    {
        await using var db = InMemoryDb.Create();
        var reader = User.Create("reader@test.local", "Reader");
        db.Users.Add(reader);
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var tx = PaymentTransaction.Create(reader.Id, "PF4000000001", PaymentTransactionType.Topup, 30_000m, "", "970422", "0123", "TEST");
        tx.Approve(null, DateTime.UtcNow, "sepay:401");
        db.PaymentTransactions.Add(tx);
        await db.SaveChangesAsync();

        var client = new Mock<ISepayTransactionsClient>();
        client.Setup(c => c.FetchIncomingAsync(today, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<IReadOnlyList<SepayExternalTx>>.Success([new SepayExternalTx(401, "FT401", "PF4000000001", 30_000m)]));

        var matched = await new RunSepayReconciliationCommandHandler(db, client.Object).Handle(new RunSepayReconciliationCommand(today), default);
        matched.Value!.Status.Should().Be("Matched");

        client.Setup(c => c.FetchIncomingAsync(today, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<IReadOnlyList<SepayExternalTx>>.Success([new SepayExternalTx(402, "401", tx.OrderCode, tx.AmountVnd)]));
        var mismatch = await new RunSepayReconciliationCommandHandler(db, client.Object).Handle(new(today), default);
        mismatch.Value!.Discrepancies.Should().HaveCount(2);

        client.Setup(c => c.FetchIncomingAsync(today, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<IReadOnlyList<SepayExternalTx>>.Failure("SePay 401"));
        var err = await new RunSepayReconciliationCommandHandler(db, client.Object).Handle(new RunSepayReconciliationCommand(today), default);
        err.Value!.Status.Should().Be("FetchError");
    }

    private static async IAsyncEnumerable<T> ToAsyncEnumerable<T>(params T[] items)
    {
        foreach (var item in items)
        {
            yield return item;
            await Task.CompletedTask;
        }
    }
}
