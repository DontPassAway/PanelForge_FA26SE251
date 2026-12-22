using System.Reflection;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using PanelForge.API.Controllers;
using PanelForge.Application.Common;
using PanelForge.Application.Features.Payments.Commands.CreateTopup;
using PanelForge.Application.Features.Payments.Models;
using PanelForge.Application.Features.StudioPlans.Commands.PurchaseStudioPlan;
using PanelForge.Application.Features.StudioPlans.Commands.SaveStudioPlan;
using PanelForge.Application.Features.StudioPlans.Models;
using PanelForge.Application.Features.StudioPlans.Queries.GetAdminStudioPlans;
using PanelForge.Application.Features.StudioPlans.Queries.GetStudioPlans;
using PanelForge.Domain.Entities.Audit;
using PanelForge.Domain.Entities.Identity;
using PanelForge.Domain.Entities.Payments;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.Infrastructure.Persistence.Seeders;
using PanelForge.UnitTests.Common;
using Xunit;

namespace PanelForge.UnitTests.Application.Payments;

/// <summary>
/// D13 (2026-11-28): Admin bán danh mục gói Studio; mua bằng Ví. Lần đầu cấp CanCreateStudio (BR-22),
/// mọi lần mua cộng tài nguyên gói vào kho (D12). Giá do server quyết định; Admin / Publisher không mua được.
/// </summary>
public class StudioPlanTests
{
    private const long Gb = 1024L * 1024 * 1024;

    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    private readonly User _admin = User.Create("admin@pf.test", "Ada Admin", role: SystemRole.Admin);
    private readonly User _reader = User.Create("reader@pf.test", "Rin Reader");

    public StudioPlanTests()
    {
        _db.Users.AddRange(_admin, _reader);
        _db.SaveChanges();
    }

    private static SaveStudioPlanRequest Plan(
        string name = "Khởi đầu", int priceVnd = 100_000, long storageBytes = 5 * Gb, long aiTokens = 1_000_000,
        bool isActive = true, int sortOrder = 1, bool highlighted = false, StudioPlanKind kind = StudioPlanKind.OpenStudio,
        int? maxStudios = 1) =>
        new(name, "Mô tả", priceVnd, storageBytes, aiTokens, highlighted, sortOrder, isActive, kind,
            kind == StudioPlanKind.OpenStudio ? maxStudios : null);

    private Task<Result<AdminStudioPlansDto>> Save(SaveStudioPlanRequest plan, Guid? id = null) =>
        new SaveStudioPlanCommandHandler(_db).Handle(new SaveStudioPlanCommand(_admin.Id, id, plan), default);

    private async Task<Guid> CreatePlan(SaveStudioPlanRequest plan)
    {
        var result = await Save(plan);
        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        return result.Value!.Plans.Single(p => p.Name == plan.Name).Id;
    }

    private Task<Result<PurchaseStudioPlanResponse>> Purchase(Guid userId, Guid planId, int expectedPriceVnd) =>
        new PurchaseStudioPlanCommandHandler(_db, new DefaultBankSettings())
            .Handle(new PurchaseStudioPlanCommand(userId, planId, expectedPriceVnd), default);

    private Task<IReadOnlyList<StudioPlanDto>> PublicPlans() =>
        new GetStudioPlansQueryHandler(_db).Handle(new GetStudioPlansQuery(), default)
            .ContinueWith(t => t.Result.Value!);

    private void FundWallet(Guid userId, decimal balanceVnd)
    {
        _db.ReaderWallets.Add(ReaderWallet.Create(userId, balanceVnd));
        _db.SaveChanges();
    }

    [Fact]
    public async Task NoPlans_CatalogIsEmpty()
    {
        (await PublicPlans()).Should().BeEmpty();
    }

    [Fact]
    public async Task Catalog_ListsOnlyActivePlans_InSortOrder()
    {
        await CreatePlan(Plan("Chuyên nghiệp", 900_000, 100 * Gb, 20_000_000, sortOrder: 3));
        await CreatePlan(Plan("Khởi đầu", 100_000, sortOrder: 1));
        await CreatePlan(Plan("Đã ẩn", 50_000, isActive: false, sortOrder: 0));

        var plans = await PublicPlans();

        plans.Select(p => p.Name).Should().Equal("Khởi đầu", "Chuyên nghiệp");
    }

    [Fact]
    public async Task Update_ChangesPlan_AndWritesAuditWithBeforeAndAfter()
    {
        var id = await CreatePlan(Plan());

        var updated = await Save(Plan(priceVnd: 150_000, highlighted: true), id);

        var plan = updated.Value!.Plans.Single();
        plan.PriceVnd.Should().Be(150_000);
        plan.IsHighlighted.Should().BeTrue();
        plan.ChangedByName.Should().Be("Ada Admin");
        _db.AuditLogs.Count(a => a.Action == "STUDIO_PLAN_CREATED").Should().Be(1);
        _db.AuditLogs.Single(a => a.Action == "STUDIO_PLAN_UPDATED").Details.Should().MatchRegex("100.000đ.*→.*150.000đ");
    }

    [Fact]
    public async Task Update_UnknownPlan_IsNotFound()
    {
        (await Save(Plan(), Guid.NewGuid())).ErrorCode.Should().Be(ResultErrorCodes.NotFound);
    }

    [Theory]
    [InlineData("", 100_000, 1L, 0L)]
    [InlineData("Gói", 999, 1L, 0L)]
    [InlineData("Gói", 50_000_001, 1L, 0L)]
    [InlineData("Gói", 100_000, 0L, 0L)]
    [InlineData("Gói", 100_000, -1L, 10L)]
    public async Task Save_InvalidPlan_IsValidationError(string name, int priceVnd, long storageBytes, long aiTokens)
    {
        var result = await Save(Plan(name, priceVnd, storageBytes, aiTokens));

        result.ErrorCode.Should().Be(ResultErrorCodes.Validation);
        result.ErrorMessage.Should().NotContain("Parameter");
        _db.StudioPlans.Should().BeEmpty();
    }

    [Fact]
    public async Task FirstPurchase_DeductsWallet_GrantsStudioCreation_AddsPlanResources_AndRecordsPlatformTransaction()
    {
        var id = await CreatePlan(Plan(storageBytes: 20 * Gb, aiTokens: 5_000_000));
        FundWallet(_reader.Id, 120_000m);

        var result = await Purchase(_reader.Id, id, 100_000);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value!.RemainingBalanceVnd.Should().Be(20_000);
        result.Value.OpenedStudio.Should().BeTrue();
        (await _db.Users.SingleAsync(u => u.Id == _reader.Id)).CanCreateStudio.Should().BeTrue();

        var pool = await _db.StudioResourcePools.SingleAsync(p => p.OwnerId == _reader.Id);
        pool.StorageBytes.Should().Be(20 * Gb);
        pool.Tokens.Should().Be(5_000_000);

        var tx = await _db.PaymentTransactions.SingleAsync();
        tx.Type.Should().Be(PaymentTransactionType.StudioPackage);
        tx.Status.Should().Be(PaymentTransactionStatus.Approved);
        tx.AmountVnd.Should().Be(100_000m);
        tx.StudioPlanId.Should().Be(id);
        tx.WorkspaceId.Should().BeNull("doanh thu gói thuộc nền tảng, không tính cho Workspace nào");
        _db.AuditLogs.Count(a => a.Action == "STUDIO_PLAN_PURCHASED").Should().Be(1);

        var admin = await new GetAdminStudioPlansQueryHandler(_db).Handle(new GetAdminStudioPlansQuery(), default);
        admin.Value!.Plans.Single().PurchaseCount.Should().Be(1);
    }

    [Fact]
    public async Task SecondPurchase_AddsResourcesToPool_WithoutReopeningStudio()
    {
        var starter = await CreatePlan(Plan("Khởi đầu", 100_000, 5 * Gb, 1_000_000));
        var pro = await CreatePlan(Plan("Chuyên nghiệp", 300_000, 50 * Gb, 10_000_000, sortOrder: 2));
        FundWallet(_reader.Id, 500_000m);
        (await Purchase(_reader.Id, starter, 100_000)).IsSuccess.Should().BeTrue();

        var second = await Purchase(_reader.Id, pro, 300_000);

        second.IsSuccess.Should().BeTrue(second.ErrorMessage);
        second.Value!.OpenedStudio.Should().BeFalse();
        var pool = await _db.StudioResourcePools.SingleAsync(p => p.OwnerId == _reader.Id);
        pool.StorageBytes.Should().Be(55 * Gb);
        pool.Tokens.Should().Be(11_000_000);
        (await _db.ReaderWallets.SingleAsync()).BalanceVnd.Should().Be(100_000m);
    }

    [Fact]
    public async Task Purchase_HiddenPlan_IsNotFound()
    {
        var id = await CreatePlan(Plan(isActive: false));
        FundWallet(_reader.Id, 300_000m);

        (await Purchase(_reader.Id, id, 100_000)).ErrorCode.Should().Be(ResultErrorCodes.NotFound);
    }

    [Fact]
    public async Task Purchase_WithStaleExpectedPrice_IsPriceChanged()
    {
        var id = await CreatePlan(Plan());
        FundWallet(_reader.Id, 300_000m);
        await Save(Plan(priceVnd: 120_000), id);

        var result = await Purchase(_reader.Id, id, 100_000);

        result.ErrorCode.Should().Be(ResultErrorCodes.PriceChanged);
        (await _db.ReaderWallets.SingleAsync()).BalanceVnd.Should().Be(300_000m);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(50_000)]
    public async Task Purchase_WithInsufficientBalance_IsValidation_AndDoesNotGrant(int? balanceVnd)
    {
        var id = await CreatePlan(Plan());
        if (balanceVnd.HasValue) FundWallet(_reader.Id, balanceVnd.Value);

        var result = await Purchase(_reader.Id, id, 100_000);

        result.ErrorCode.Should().Be(ResultErrorCodes.Validation);
        (await _db.Users.SingleAsync(u => u.Id == _reader.Id)).CanCreateStudio.Should().BeFalse();
        _db.PaymentTransactions.Should().BeEmpty();
        _db.StudioResourcePools.Should().BeEmpty();
    }

    [Fact]
    public async Task Purchase_ByAdmin_IsForbidden()
    {
        var staff = User.Create("admin@pf.test", "Admin Staff", role: SystemRole.Admin);
        _db.Users.Add(staff);
        var id = await CreatePlan(Plan());
        FundWallet(staff.Id, 500_000m);

        (await Purchase(staff.Id, id, 100_000)).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
    }

    [Fact]
    public async Task StudioPackage_CannotBeOrderedThroughVietQrTopup()
    {
        await CreatePlan(Plan());

        var result = await new CreateTopupCommandHandler(_db, new DefaultBankSettings())
            .Handle(new CreateTopupCommand(_reader.Id, new TopupRequest(AmountVnd: 100_000, Purpose: "StudioPackage")), default);

        result.IsSuccess.Should().BeFalse();
        _db.PaymentTransactions.Should().BeEmpty();
    }

    // ─── Q67: gói mở Studio 0đ đã ngừng cấp; OPS-43: gói mua thêm ────────────────

    /// <summary>Gói 0đ tạo trước Q67: domain không cho tạo nữa nên đặt giá thẳng qua EF như dòng cũ trong DB.</summary>
    private async Task<Guid> SeedLegacyFreePlan()
    {
        var id = await CreatePlan(Plan("Miễn phí", 1_000, 1 * Gb, 200_000, sortOrder: 0));
        var plan = await _db.StudioPlans.SingleAsync(p => p.Id == id);
        _db.Entry(plan).Property(p => p.PriceVnd).CurrentValue = 0;
        await _db.SaveChangesAsync();
        return id;
    }

    [Theory]
    [InlineData(StudioPlanKind.OpenStudio, true)]
    [InlineData(StudioPlanKind.OpenStudio, false)]
    [InlineData(StudioPlanKind.TopUp, true)]
    public async Task Create_FreePlan_IsValidationError(StudioPlanKind kind, bool isActive)
    {
        var result = await Save(Plan("Miễn phí", 0, kind: kind, isActive: isActive));

        result.ErrorCode.Should().Be(ResultErrorCodes.Validation);
        _db.StudioPlans.Should().BeEmpty();
    }

    [Fact]
    public async Task Update_PaidPlanToFree_IsValidationError()
    {
        var id = await CreatePlan(Plan());

        (await Save(Plan(priceVnd: 0, isActive: false), id)).ErrorCode.Should().Be(ResultErrorCodes.Validation);
    }

    [Fact]
    public async Task Update_LegacyFreePlan_CanOnlyBeHiddenOrPriced()
    {
        var id = await SeedLegacyFreePlan();

        (await Save(Plan("Miễn phí", 0), id)).ErrorCode.Should().Be(ResultErrorCodes.Validation);
        (await Save(Plan("Miễn phí", 0, isActive: false), id)).IsSuccess.Should().BeTrue();
        (await Save(Plan("Dùng thử", 10_000), id)).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task Purchase_LegacyFreePlan_IsRefused_AndGrantsNothing()
    {
        var id = await SeedLegacyFreePlan();

        var result = await Purchase(_reader.Id, id, 0);

        result.ErrorCode.Should().Be(ResultErrorCodes.NotFound);
        result.ErrorMessage.Should().Contain("ngừng cấp");
        (await _db.Users.SingleAsync(u => u.Id == _reader.Id)).CanCreateStudio.Should().BeFalse();
        _db.StudioResourcePools.Should().BeEmpty();
        _db.AuditLogs.Should().NotContain(a => a.Action == "STUDIO_PLAN_FREE_CLAIMED");
    }

    [Fact]
    public async Task DefaultCatalog_HasNoFreePlan()
    {
        await StudioPlanCatalogSeeder.SeedAsync(_db);

        _db.StudioPlans.Should().NotBeEmpty().And.OnlyContain(p => p.PriceVnd > 0);
    }

    [Fact]
    public async Task TopUp_WithoutStudioRight_IsForbidden_AndChargesNothing()
    {
        var id = await CreatePlan(Plan("+1 triệu token", 30_000, 0, 1_000_000, kind: StudioPlanKind.TopUp));
        FundWallet(_reader.Id, 100_000m);

        var result = await Purchase(_reader.Id, id, 30_000);

        result.ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        (await _db.ReaderWallets.SingleAsync()).BalanceVnd.Should().Be(100_000m);
        _db.StudioResourcePools.Should().BeEmpty();
    }

    [Fact]
    public async Task TopUp_ForStudioOwner_AddsToPool_WithoutReopeningStudio()
    {
        var starter = await CreatePlan(Plan(storageBytes: 1 * Gb, aiTokens: 200_000));
        var topUp = await CreatePlan(Plan("Combo", 50_000, 3 * Gb, 2_000_000, kind: StudioPlanKind.TopUp));
        FundWallet(_reader.Id, 160_000m);
        (await Purchase(_reader.Id, starter, 100_000)).IsSuccess.Should().BeTrue();

        var result = await Purchase(_reader.Id, topUp, 50_000);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value!.OpenedStudio.Should().BeFalse();
        result.Value.RemainingBalanceVnd.Should().Be(10_000);
        var pool = await _db.StudioResourcePools.SingleAsync(p => p.OwnerId == _reader.Id);
        pool.StorageBytes.Should().Be(4 * Gb);
        pool.Tokens.Should().Be(2_200_000);
        _db.PaymentTransactions.Select(t => t.StudioPlanId).Should().BeEquivalentTo(new Guid?[] { starter, topUp });
    }

    [Fact]
    public async Task Catalog_HidesLegacyFreePlan_WhileAdminStillCountsItsClaims()
    {
        var free = await SeedLegacyFreePlan();
        await CreatePlan(Plan("+5 GB", 20_000, 5 * Gb, 0, kind: StudioPlanKind.TopUp));
        _db.AuditLogs.Add(AuditLog.Create(action: "STUDIO_PLAN_FREE_CLAIMED", entityName: nameof(StudioPlan),
            entityId: free.ToString(), userId: _reader.Id));
        await _db.SaveChangesAsync();

        (await PublicPlans()).Select(p => (p.Name, p.Kind)).Should().Equal(("+5 GB", StudioPlanKind.TopUp));
        var admin = await new GetAdminStudioPlansQueryHandler(_db).Handle(new GetAdminStudioPlansQuery(), default);
        admin.Value!.Plans.Single(p => p.Id == free).PurchaseCount.Should().Be(1);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(101)]
    public async Task OpenStudioPlan_WithoutValidStudioCount_IsValidationError(int? maxStudios)
    {
        (await Save(Plan(maxStudios: maxStudios))).ErrorCode.Should().Be(ResultErrorCodes.Validation);
    }

    [Fact]
    public async Task TopUpPlan_IgnoresStudioCount()
    {
        var saved = await Save(new SaveStudioPlanRequest("+5 GB", null, 20_000, 5 * Gb, 0, false, 1, true,
            StudioPlanKind.TopUp, MaxStudios: 4));

        saved.Value!.Plans.Single().MaxStudios.Should().BeNull();
    }

    [Fact]
    public async Task Update_KeepsKind()
    {
        var id = await CreatePlan(Plan("+5 GB", 20_000, 5 * Gb, 0, kind: StudioPlanKind.TopUp));

        var updated = await Save(Plan("+5 GB", 25_000, 5 * Gb, 0, kind: StudioPlanKind.OpenStudio), id);

        updated.Value!.Plans.Single().Kind.Should().Be(StudioPlanKind.TopUp);
    }

    [Fact]
    public void Endpoints_AdminPlansAreAdminOnly_CatalogIsPublic_PurchaseNeedsLogin()
    {
        typeof(AdminController).GetCustomAttribute<AuthorizeAttribute>()!.Roles.Should().Be("Admin");
        typeof(AdminController).GetMethod(nameof(AdminController.CreateStudioPlan)).Should().NotBeNull();
        typeof(AdminController).GetMethod(nameof(AdminController.UpdateStudioPlan)).Should().NotBeNull();
        typeof(CatalogController).GetCustomAttribute<AllowAnonymousAttribute>().Should().NotBeNull();
        typeof(CatalogController).GetMethod(nameof(CatalogController.GetStudioPlans)).Should().NotBeNull();
        typeof(WalletController).GetCustomAttribute<AuthorizeAttribute>().Should().NotBeNull();
        typeof(WalletController).GetMethod(nameof(WalletController.PurchaseStudioPlan)).Should().NotBeNull();
    }
}
