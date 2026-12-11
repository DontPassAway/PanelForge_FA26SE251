using PanelForge.Application.Features.Payments.Queries.GetWorkspacePayments;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Features.StudioPlans.Commands.PurchaseStudioPlan;
using PanelForge.Application.Features.StudioPlans.Commands.SaveStudioPlan;
using PanelForge.Application.Features.StudioPlans.Models;
using PanelForge.Application.Features.Admin.Commands.UpdateWorkspaceQuota;
using PanelForge.Application.Features.Payments.Models;
using PanelForge.Application.Features.Publisher.Queries.GetPublisherRevenue;
using PanelForge.Application.Features.Quotas.Commands.ApproveQuotaIncreaseRequest;
using PanelForge.Application.Features.Quotas.Commands.SubmitQuotaIncreaseRequest;
using PanelForge.Application.Features.Quotas.Commands.UpdateWorkspaceResources;
using PanelForge.Application.Features.StudioResources.Commands.AllocateStudioResources;
using PanelForge.Application.Features.StudioResources.Commands.PurchaseStudioResources;
using PanelForge.Application.Features.StudioResources.Commands.SetStudioResourcePrice;
using PanelForge.Application.Features.StudioResources.Common;
using PanelForge.Application.Features.StudioResources.Models;
using PanelForge.Application.Features.StudioResources.Queries.GetMyStudioResources;
using PanelForge.Application.Features.Workspaces.Commands.CreateWorkspace;
using PanelForge.Application.Features.Workspaces.Models;
using PanelForge.Domain.Entities.Identity;
using PanelForge.Domain.Entities.Payments;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.UnitTests.Common;
using Xunit;

namespace PanelForge.UnitTests.Application.StudioResources;

/// <summary>
/// D12 (2026-11-28, sửa 2026-12-09): gói Mở Studio kèm kho tài nguyên; một gói tạo được nhiều Studio; Producer chia
/// dung lượng cho từng Studio, còn token AI mua một lần thì mọi Studio của chủ dùng chung; thiếu thì báo; hết thì mua thêm bằng Ví.
/// </summary>
public class StudioResourcePoolTests
{
    private const long Gb = 1L << 30;

    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    private readonly WorkspaceDefaultsSettings _defaults = new() { StorageQuotaBytes = 5 * Gb, MonthlyTokenQuota = 1_000_000 };
    private readonly User _admin = User.Create("admin@pf.test", "Ada Admin", role: SystemRole.Admin);
    private readonly User _producer = User.Create("producer@pf.test", "Pia Producer");

    public StudioResourcePoolTests()
    {
        _db.Users.AddRange(_admin, _producer);
        _db.SaveChanges();
    }

    private async Task BuyPackage(int maxStudios = 10, int priceVnd = 100_000, string name = "Khởi đầu",
        long? storageBytes = null, long? aiTokens = null)
    {
        var plans = await new SaveStudioPlanCommandHandler(_db).Handle(new SaveStudioPlanCommand(_admin.Id, null,
            new SaveStudioPlanRequest(name, null, priceVnd, storageBytes ?? _defaults.StorageQuotaBytes,
                aiTokens ?? _defaults.MonthlyTokenQuota,
                false, 1, true, MaxStudios: maxStudios)), default);
        plans.IsSuccess.Should().BeTrue(plans.ErrorMessage);
        if (!await _db.ReaderWallets.AnyAsync(w => w.UserId == _producer.Id))
            _db.ReaderWallets.Add(ReaderWallet.Create(_producer.Id, 1_000_000m));
        await _db.SaveChangesAsync();
        var bought = await new PurchaseStudioPlanCommandHandler(_db, new DefaultBankSettings())
            .Handle(new PurchaseStudioPlanCommand(_producer.Id, plans.Value!.Plans.Single(p => p.Name == name).Id, priceVnd), default);
        bought.IsSuccess.Should().BeTrue(bought.ErrorMessage);
    }

    private Task<Result<WorkspaceDto>> Create(string name, long? storage = null) =>
        new CreateWorkspaceCommandHandler(_db, _defaults)
            .Handle(new CreateWorkspaceCommand(_producer.Id, name, storage), default);

    private async Task<StudioResourcesDto> Resources() =>
        (await new GetMyStudioResourcesQueryHandler(_db, _defaults).Handle(new GetMyStudioResourcesQuery(_producer.Id), default)).Value!;

    private Task<Result<StudioResourcesDto>> Allocate(Guid workspaceId, long storage, Guid? by = null) =>
        new AllocateStudioResourcesCommandHandler(_db, _defaults)
            .Handle(new AllocateStudioResourcesCommand(by ?? _producer.Id, workspaceId, storage), default);

    [Fact]
    public async Task PackagePurchase_GrantsPoolForOneStudio_AtPolicyDefaults()
    {
        await BuyPackage();

        var resources = await Resources();

        resources.HasPool.Should().BeTrue();
        resources.Storage.Should().Be(new ResourceBudgetDto(5 * Gb, 0, 5 * Gb));
        resources.Tokens.Should().Be(new TokenPoolDto(1_000_000, 0, 1_000_000));
    }

    [Fact]
    public async Task CreateStudio_TakesStorageShareFromPool_SharesTokens_AndFailsWhenStorageIsShort()
    {
        await BuyPackage();

        var first = await Create("Studio A", 3 * Gb);
        first.IsSuccess.Should().BeTrue(first.ErrorMessage);
        var ai = await _db.WorkspaceAiConfigs.SingleAsync(c => c.WorkspaceId == first.Value!.Id);
        ai.IsPrepaidTokenBudget.Should().BeTrue("token của kho là token mua một lần");
        ai.MonthlyTokenQuota.Should().Be(0, "Studio dùng chung token của kho, không có phần riêng");

        var resources = await Resources();
        resources.Storage!.Remaining.Should().Be(2 * Gb);
        resources.Tokens!.Remaining.Should().Be(1_000_000);

        var second = await Create("Studio B", 3 * Gb);
        second.ErrorCode.Should().Be(ResultErrorCodes.InsufficientStudioResources);
        _db.StudioWorkspaces.Count().Should().Be(1);

        var fits = await Create("Studio B", 2 * Gb);
        fits.IsSuccess.Should().BeTrue("một gói tạo được nhiều Studio khi kho còn đủ");
        (await Resources()).Studios.Should().HaveCount(2);
    }

    [Fact]
    public async Task FreePlanPool_SmallerThanPolicy_DefaultShareIsPoolRemainder()
    {
        await BuyPackage(maxStudios: 1, priceVnd: 0, name: "Miễn phí", storageBytes: Gb, aiTokens: 200_000);

        var before = await Resources();
        before.SuggestedStorageBytes.Should().Be(Gb, "gợi ý không vượt kho còn lại");

        var created = await Create("Studio đầu tiên");
        created.IsSuccess.Should().BeTrue(created.ErrorMessage);
        var workspace = await _db.StudioWorkspaces.SingleAsync();
        workspace.StorageQuotaBytes.Should().Be(Gb);
        (await _db.WorkspaceAiConfigs.SingleAsync(c => c.WorkspaceId == workspace.Id)).MonthlyTokenQuota.Should().Be(0);

        var after = await Resources();
        after.Storage!.Remaining.Should().Be(0);
        after.SuggestedStorageBytes.Should().Be(0);
    }

    [Fact]
    public async Task CreateStudio_WithoutShare_WhenPoolEmpty_IsInsufficientResources()
    {
        await BuyPackage(maxStudios: 3, storageBytes: Gb, aiTokens: 200_000);
        (await Create("A")).IsSuccess.Should().BeTrue();

        var second = await Create("B");

        second.ErrorCode.Should().Be(ResultErrorCodes.InsufficientStudioResources);
    }

    [Fact]
    public async Task CreateStudio_BeyondPlanStudioLimit_IsStudioLimitReached_UntilHigherPlan()
    {
        await BuyPackage(maxStudios: 1, priceVnd: 50_000, name: "Một Studio");
        (await Create("Studio 1", 1 * Gb)).IsSuccess.Should().BeTrue();

        var second = await Create("Studio 2", 1 * Gb);

        second.ErrorCode.Should().Be(ResultErrorCodes.StudioLimitReached);
        (await Resources()).MaxStudios.Should().Be(1);

        await BuyPackage(maxStudios: 3, priceVnd: 100_000, name: "Ba Studio");
        (await Create("Studio 2", 1 * Gb)).IsSuccess.Should().BeTrue();
        (await Resources()).MaxStudios.Should().Be(3);
    }

    [Fact]
    public async Task StudioLimit_TakesHighestPlan_NotSum()
    {
        await BuyPackage(maxStudios: 5, priceVnd: 100_000, name: "Năm Studio");
        await BuyPackage(maxStudios: 3, priceVnd: 50_000, name: "Ba Studio");

        (await Resources()).MaxStudios.Should().Be(5);
    }

    [Fact]
    public void LegacyUnlimitedPool_StaysUnlimited_WhenOwnerBuysAnotherOpenStudioPlan()
    {
        var pool = StudioResourcePool.Create(_producer.Id, 0, 0);

        pool.ApplyPlanStudioLimit(3, opensStudio: false);

        pool.MaxStudios.Should().BeNull();
    }

    [Fact]
    public async Task CreateStudio_WithoutPool_KeepsLegacyPolicyQuota()
    {
        _producer.GrantStudioCreation();
        await _db.SaveChangesAsync();

        var created = await Create("Legacy", 1);

        created.Value!.StorageQuotaBytes.Should().Be(5 * Gb, "Producer chưa có kho giữ hạn mức do chính sách Admin đặt");
        (await _db.WorkspaceAiConfigs.SingleAsync()).IsPrepaidTokenBudget.Should().BeFalse();
        (await Resources()).HasPool.Should().BeFalse();
    }

    [Fact]
    public async Task Allocate_RespectsPool_UsedStorage_AndOwnership()
    {
        await BuyPackage();
        var a = (await Create("A", 2 * Gb)).Value!;
        var b = (await Create("B", 2 * Gb)).Value!;

        (await Allocate(a.Id, 3 * Gb)).IsSuccess.Should().BeTrue();
        (await Allocate(a.Id, 3 * Gb + 1)).ErrorCode.Should().Be(ResultErrorCodes.InsufficientStudioResources);

        var workspace = await _db.StudioWorkspaces.SingleAsync(w => w.Id == b.Id);
        workspace.UpdateUsedStorage(Gb + 5);
        await _db.SaveChangesAsync();
        (await Allocate(b.Id, Gb)).ErrorCode.Should().Be(ResultErrorCodes.Validation, "không chia thấp hơn phần đã dùng");

        var member = User.Create("member@pf.test", "Mai Member");
        _db.Users.Add(member);
        await _db.SaveChangesAsync();
        (await Allocate(a.Id, Gb, member.Id)).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);

        _db.AuditLogs.Count(l => l.Action == "STUDIO_RESOURCES_ALLOCATED").Should().Be(1);
    }

    [Fact]
    public void SharedPool_ReservesAndSettlesTokens_WithoutMonthlyReset()
    {
        var pool = StudioResourcePool.Create(_producer.Id, Gb, tokens: 1_000);

        pool.TryReserveTokens(600).Should().BeTrue();
        pool.TryReserveTokens(500).Should().BeFalse("hai Studio cùng kho không giữ quá phần còn lại");
        pool.SettleTokens(reserved: 600, actualUsed: 900);

        pool.UsedTokens.Should().Be(900);
        pool.RemainingTokens.Should().Be(100);
        pool.HasTokensFor(100).Should().BeTrue();
        pool.HasTokensFor(101).Should().BeFalse();
        pool.SettleTokens(reserved: 50, actualUsed: 0);
        pool.UsedTokens.Should().Be(850, "lượt lỗi trả lại phần đã giữ");
    }

    [Fact]
    public void SharedPoolStudio_IsNotBlockedByItsOwnMonthlyQuota()
    {
        var config = WorkspaceAiConfig.Create(Guid.NewGuid(), monthlyTokenQuota: 1_000);
        config.UseSharedTokenPool();
        config.RecordUsage(5_000);

        config.ResetMonthlyUsage();

        config.MonthlyTokenQuota.Should().Be(0);
        config.UsedTokensCurrentMonth.Should().Be(5_000, "token mua một lần không trả lại đầu tháng");
        config.TryReserveTokens(1_000_000).Should().BeTrue("kho chung chặn, không phải hạn mức riêng của Studio");
    }

    [Fact]
    public async Task BuyMore_FromWallet_AddsToPool_AtServerPrice()
    {
        await BuyPackage();
        var priceResult = await new SetStudioResourcePriceCommandHandler(_db)
            .Handle(new SetStudioResourcePriceCommand(_admin.Id, 20_000, 50_000), default);
        priceResult.IsSuccess.Should().BeTrue();

        var handler = new PurchaseStudioResourcesCommandHandler(_db, new DefaultBankSettings(), _defaults);
        (await handler.Handle(new PurchaseStudioResourcesCommand(_producer.Id, 2, 1, 80_000), default))
            .ErrorCode.Should().Be(ResultErrorCodes.PriceChanged);

        var bought = await handler.Handle(new PurchaseStudioResourcesCommand(_producer.Id, 2, 1, 90_000), default);

        bought.IsSuccess.Should().BeTrue(bought.ErrorMessage);
        bought.Value!.RemainingBalanceVnd.Should().Be(1_000_000 - 100_000 - 90_000);
        bought.Value.Resources.Storage!.Total.Should().Be(7 * Gb);
        bought.Value.Resources.Tokens!.Total.Should().Be(2_000_000);
        (await _db.PaymentTransactions.CountAsync(t => t.Type == PaymentTransactionType.StudioResources)).Should().Be(1);
    }

    [Fact]
    public async Task BuyMore_WithoutStudioPackage_IsForbidden()
    {
        await new SetStudioResourcePriceCommandHandler(_db).Handle(new SetStudioResourcePriceCommand(_admin.Id, 20_000, 50_000), default);

        var result = await new PurchaseStudioResourcesCommandHandler(_db, new DefaultBankSettings(), _defaults)
            .Handle(new PurchaseStudioResourcesCommand(_producer.Id, 1, 0, 20_000), default);

        result.ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
    }

    [Fact]
    public async Task BuyMore_ByLegacyProducer_StartsPoolFromCurrentAllocations()
    {
        _producer.GrantStudioCreation();
        _db.ReaderWallets.Add(ReaderWallet.Create(_producer.Id, 1_000_000m));
        await _db.SaveChangesAsync();
        (await Create("Legacy")).IsSuccess.Should().BeTrue();
        await new SetStudioResourcePriceCommandHandler(_db).Handle(new SetStudioResourcePriceCommand(_admin.Id, 20_000, 50_000), default);

        var bought = await new PurchaseStudioResourcesCommandHandler(_db, new DefaultBankSettings(), _defaults)
            .Handle(new PurchaseStudioResourcesCommand(_producer.Id, 10, 2, 300_000), default);

        bought.IsSuccess.Should().BeTrue(bought.ErrorMessage);
        bought.Value!.Resources.Storage.Should().Be(new ResourceBudgetDto(15 * Gb, 5 * Gb, 10 * Gb));
        bought.Value.Resources.Tokens.Should().Be(new TokenPoolDto(3_000_000, 0, 3_000_000));
    }

    // Admin đổi hạn mức Studio của Producer có kho: phải nằm trong kho, không tặng thêm ngoài phần đã mua.
    [Fact]
    public async Task AdminUpdateResources_OnPooledStudio_CannotExceedPool_OrSetStudioTokens()
    {
        await BuyPackage();
        var studio = (await Create("A", 2 * Gb)).Value!;
        var handler = new UpdateWorkspaceResourcesCommandHandler(_db, _defaults);

        var tooMuch = await handler.Handle(
            new UpdateWorkspaceResourcesCommand(studio.Id, _admin.Id, 6 * Gb, null, null, "Tăng"), default);
        var unlimited = await handler.Handle(
            new UpdateWorkspaceResourcesCommand(studio.Id, _admin.Id, 0, null, null, "Bỏ giới hạn"), default);
        var studioTokens = await handler.Handle(
            new UpdateWorkspaceResourcesCommand(studio.Id, _admin.Id, null, 1_000_000, null, "Token riêng"), default);
        var withinPool = await handler.Handle(
            new UpdateWorkspaceResourcesCommand(studio.Id, _admin.Id, 5 * Gb, null, null, "Dùng hết kho"), default);

        tooMuch.ErrorCode.Should().Be(ResultErrorCodes.InsufficientStudioResources);
        unlimited.ErrorCode.Should().Be(ResultErrorCodes.InsufficientStudioResources);
        studioTokens.ErrorCode.Should().Be(ResultErrorCodes.InsufficientStudioResources);
        studioTokens.ErrorMessage.Should().Be(StudioResourceLedger.SharedTokenPoolMessage);
        withinPool.IsSuccess.Should().BeTrue(withinPool.ErrorMessage);
        (await Resources()).Storage.Should().Be(new ResourceBudgetDto(5 * Gb, 5 * Gb, 0));
    }

    [Fact]
    public async Task AdminUpdateQuota_OnPooledStudio_CannotExceedPool()
    {
        await BuyPackage();
        var studio = (await Create("A", 2 * Gb)).Value!;

        var result = await new UpdateWorkspaceQuotaCommandHandler(_db).Handle(new UpdateWorkspaceQuotaCommand(studio.Id, 8 * Gb), default);

        result.ErrorCode.Should().Be(ResultErrorCodes.InsufficientStudioResources);
        (await _db.StudioWorkspaces.SingleAsync(w => w.Id == studio.Id)).StorageQuotaBytes.Should().Be(2 * Gb);
    }

    [Fact]
    public async Task ApproveIncrease_OnPooledStudio_BeyondPool_IsRejectedAndRequestStaysPending()
    {
        await BuyPackage();
        var studio = (await Create("A", 2 * Gb)).Value!;
        var submitted = await new SubmitQuotaIncreaseRequestCommandHandler(_db).Handle(
            new SubmitQuotaIncreaseRequestCommand(studio.Id, _producer.Id, QuotaResourceType.Storage, 10 * Gb, "Thêm bộ mới"), default);
        submitted.IsSuccess.Should().BeTrue(submitted.ErrorMessage);

        var approved = await new ApproveQuotaIncreaseRequestCommandHandler(_db).Handle(
            new ApproveQuotaIncreaseRequestCommand(submitted.Value!.Id, _admin.Id, 10 * Gb, null), default);

        approved.ErrorCode.Should().Be(ResultErrorCodes.InsufficientStudioResources);
        _db.ChangeTracker.Clear();
        (await _db.QuotaIncreaseRequests.SingleAsync()).Status.Should().Be(QuotaIncreaseRequestStatus.Pending);
        (await _db.StudioWorkspaces.SingleAsync(w => w.Id == studio.Id)).StorageQuotaBytes.Should().Be(2 * Gb);
    }

    [Fact]
    public async Task TokenIncreaseRequest_OnPooledStudio_IsRejected_OwnerBuysMoreInstead()
    {
        await BuyPackage();
        var studio = (await Create("A", 2 * Gb)).Value!;

        var submitted = await new SubmitQuotaIncreaseRequestCommandHandler(_db).Handle(
            new SubmitQuotaIncreaseRequestCommand(studio.Id, _producer.Id, QuotaResourceType.AiTokens, 5_000_000, "Thêm token"), default);

        submitted.ErrorCode.Should().Be(ResultErrorCodes.Validation);
        submitted.ErrorMessage.Should().Be(StudioResourceLedger.SharedTokenPoolMessage);
        _db.QuotaIncreaseRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task OnlyPlatformLedger_IncludesStudioPackageAndResourceSales()
    {
        await BuyPackage();
        await new SetStudioResourcePriceCommandHandler(_db).Handle(new SetStudioResourcePriceCommand(_admin.Id, 20_000, 50_000), default);
        (await new PurchaseStudioResourcesCommandHandler(_db, new DefaultBankSettings(), _defaults)
            .Handle(new PurchaseStudioResourcesCommand(_producer.Id, 1, 1, 70_000), default)).IsSuccess.Should().BeTrue();

        var summary = (await new GetPublisherRevenueQueryHandler(_db).Handle(new GetPublisherRevenueQuery(), default)).Value!.Summary;

        summary.StudioPackageRevenueVnd.Should().Be(0m);
        summary.StudioResourcesRevenueVnd.Should().Be(0m);
        summary.TotalRevenueVnd.Should().Be(0m);
        var platform = (await new GetWorkspacePaymentsQueryHandler(_db).Handle(new(null), default)).Value!;
        platform.Summary.TotalRevenueVnd.Should().Be(170_000m);
        platform.Summary.TotalUnlockRevenueVnd.Should().Be(0m);
        platform.Summary.PaidTransactionsCount.Should().Be(2);
        var handler = new GetWorkspacePaymentsQueryHandler(_db);
        var range = new GetWorkspacePaymentsQuery(null, PageIndex: 2, PageSize: 1, From: DateTime.UtcNow.AddDays(-1), To: DateTime.UtcNow.AddDays(1));
        var second = (await handler.Handle(range, default)).Value!;
        second.Transactions.Items.Should().ContainSingle();
        second.Summary.PackageSales!.Sum(x => x.RevenueVnd).Should().Be(170_000m);
        var extra = (await handler.Handle(range with { PackageType = "StudioResources" }, default)).Value!;
        extra.Summary.TotalRevenueVnd.Should().Be(70_000m);
        // Admin rebuild: lọc theo mọi loại giao dịch hợp lệ; sổ nền tảng không có doanh thu mở chương.
        (await handler.Handle(range with { PackageType = "ChapterUnlock" }, default)).Value!.Summary.TotalRevenueVnd.Should().Be(0m);
        (await handler.Handle(range with { To = range.From }, default)).IsSuccess.Should().BeFalse();
    }
}
