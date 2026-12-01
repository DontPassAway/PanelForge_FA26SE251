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
using PanelForge.Domain.Entities.Identity;
using PanelForge.Domain.Entities.Payments;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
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
        bool isActive = true, int sortOrder = 1, bool highlighted = false) =>
        new(name, "Mô tả", priceVnd, storageBytes, aiTokens, highlighted, sortOrder, isActive);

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

    [Theory]
    [InlineData(SystemRole.Admin)]
    [InlineData(SystemRole.Publisher)]
    public async Task Purchase_ByAdminOrPublisher_IsForbidden(SystemRole role)
    {
        var staff = User.Create($"{role}@pf.test", $"{role} Staff", role: role);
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
