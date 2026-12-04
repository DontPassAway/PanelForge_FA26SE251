using System.Reflection;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Moq;
using PanelForge.API.Controllers;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Authentication;
using PanelForge.Application.Features.Payments.Commands.CreateTopup;
using PanelForge.Application.Features.Payments.Commands.UpdatePlatformBankAccount;
using PanelForge.Application.Features.Payments.Models;
using PanelForge.Application.Features.Payments.Queries.GetPlatformBankAccount;
using PanelForge.Domain.Entities.Identity;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.UnitTests.Common;
using Xunit;

namespace PanelForge.UnitTests.Application.Payments;

/// <summary>
/// BR-32: tiền VietQR vào một tài khoản nền tảng đã liên kết SePay. Admin cấu hình (bắt buộc 2FA, append-only, có audit);
/// tài khoản ngân hàng Studio tự khai chỉ để hiển thị.
/// </summary>
public class PlatformBankAccountTests
{
    private readonly PanelForgeDbContext _db = InMemoryDb.Create();

    private User Admin(bool twoFactor)
    {
        var user = User.Create("admin@panelforge.vn", "Quản Trị", role: SystemRole.Admin);
        if (twoFactor)
        {
            user.SetTwoFactorSecret("JBSWY3DPEHPK3PXP");
            user.EnableTwoFactor();
        }
        _db.Users.Add(user);
        _db.SaveChanges();
        return user;
    }

    private static ITotpService Totp(long? step = 1000)
    {
        var mock = new Mock<ITotpService>();
        mock.Setup(t => t.MatchTimeStep(It.IsAny<string>(), "123456")).Returns(step);
        return mock.Object;
    }

    private Task<Result<PlatformBankAccountDto>> Update(Guid userId, string code = "123456", string accountNo = "9988776655") =>
        new UpdatePlatformBankAccountCommandHandler(_db, Totp())
            .Handle(new UpdatePlatformBankAccountCommand(userId, "970436", "Vietcombank", accountNo, "panelforge jsc", code), default);

    [Fact]
    public void PlatformPaymentsController_IsAdminOnly() =>
        typeof(PlatformPaymentsController).GetCustomAttribute<AuthorizeAttribute>()!.Roles.Should().Be("Admin");

    [Fact]
    public async Task GetPlatformBankAccount_WithoutRecord_FallsBackToDefaultBank()
    {
        var configured = new DefaultBankSettings { Bin = "970436", Name = "Vietcombank", AccountNo = "1029384756", AccountName = "PANELFORGE JSC" };

        var dto = (await new GetPlatformBankAccountQueryHandler(_db, configured).Handle(new GetPlatformBankAccountQuery(), default)).Value!;

        dto.Current.AccountNo.Should().Be("1029384756");
        dto.Current.IsConfigured.Should().BeFalse();
        dto.History.Should().BeEmpty();
    }

    [Fact]
    public async Task UpdatePlatformBankAccount_WithValidCode_AppendsRecordAndAudit()
    {
        var admin = Admin(twoFactor: true);

        (await Update(admin.Id)).IsSuccess.Should().BeTrue();
        (await new UpdatePlatformBankAccountCommandHandler(_db, Totp(step: 1001))
            .Handle(new UpdatePlatformBankAccountCommand(admin.Id, "970422", "MB Bank", "0011223344", "PANELFORGE JSC", "123456"), default))
            .IsSuccess.Should().BeTrue();

        (await _db.PlatformBankAccounts.CountAsync()).Should().Be(2, "append-only: đổi tài khoản thêm bản ghi mới, không ghi đè");
        var dto = (await new GetPlatformBankAccountQueryHandler(_db, new DefaultBankSettings()).Handle(new GetPlatformBankAccountQuery(), default)).Value!;
        dto.Current.AccountNo.Should().Be("0011223344");
        dto.Current.IsConfigured.Should().BeTrue();
        dto.History.Should().HaveCount(2);

        var audits = await _db.AuditLogs.Where(a => a.Action == "PLATFORM_BANK_ACCOUNT_CHANGED").ToListAsync();
        audits.Should().HaveCount(2);
        audits.Should().OnlyContain(a => a.UserId == admin.Id);
    }

    [Fact]
    public async Task UpdatePlatformBankAccount_WithoutTwoFactor_IsForbidden()
    {
        var admin = Admin(twoFactor: false);

        var result = await Update(admin.Id);

        result.ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        (await _db.PlatformBankAccounts.AnyAsync()).Should().BeFalse();
    }

    [Fact]
    public async Task UpdatePlatformBankAccount_WithWrongOrReusedCode_IsRejected()
    {
        var admin = Admin(twoFactor: true);

        (await Update(admin.Id, code: "000000")).IsSuccess.Should().BeFalse();
        (await Update(admin.Id)).IsSuccess.Should().BeTrue();
        (await Update(admin.Id, accountNo: "5566778899")).IsSuccess.Should().BeFalse("mã TOTP đã dùng không dùng lại được");

        (await _db.PlatformBankAccounts.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task UpdatePlatformBankAccount_WithInvalidAccountNo_IsValidationError()
    {
        var admin = Admin(twoFactor: true);

        var result = await Update(admin.Id, accountNo: "12-34");

        result.ErrorCode.Should().Be(ResultErrorCodes.Validation);
        (await _db.PlatformBankAccounts.AnyAsync()).Should().BeFalse();
    }

    [Fact]
    public async Task CreateTopup_PaysLatestPlatformAccount_NotStudioAccount()
    {
        var admin = Admin(twoFactor: true);
        (await Update(admin.Id)).IsSuccess.Should().BeTrue();
        var studio = StudioWorkspace.Create("Studio Moon", Guid.NewGuid());
        studio.UpdateBankInfo("970422", "MB Bank", "111222333", "STUDIO");
        _db.StudioWorkspaces.Add(studio);
        await _db.SaveChangesAsync();

        var order = (await new CreateTopupCommandHandler(_db, new DefaultBankSettings())
            .Handle(new CreateTopupCommand(Guid.NewGuid(), new TopupRequest(AmountVnd: 50000, WorkspaceId: studio.Id)), default)).Value!;

        order.AccountNumber.Should().Be("9988776655");
        order.QrCodeUrl.Should().Contain("970436-9988776655");
    }
}
