using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;
using PanelForge.Application.Common.Interfaces.Authentication;
using PanelForge.Domain.Entities.Identity;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Authentication;
using PanelForge.Infrastructure.Persistence.Seeders;
using PanelForge.UnitTests.Common;
using Xunit;

namespace PanelForge.UnitTests.Infrastructure.Authentication;

/// <summary>Bản test: Admin demo seed sẵn 2FA, nhận mã cố định; bản chính thức không nhận mã đó.</summary>
public class DemoAdminTwoFactorTests
{
    private const string AdminPassword = "Seed#Admin1";

    private static IPasswordHasher Hasher()
    {
        var hasher = new Mock<IPasswordHasher>();
        hasher.Setup(h => h.HashPassword(It.IsAny<string>())).Returns("hash");
        return hasher.Object;
    }

    [Fact]
    public async Task Seed_CreatesAdminWithTwoFactorEnabled()
    {
        var db = InMemoryDb.Create();

        await DevUserSeeder.SeedAsync(db, Hasher(), AdminPassword);

        var admin = await db.Users.SingleAsync(u => u.Email == DevUserSeeder.DemoAdminEmail);
        admin.Role.Should().Be(SystemRole.Admin);
        admin.TwoFactorEnabled.Should().BeTrue();
        admin.TwoFactorSecret.Should().Be(DevUserSeeder.DemoTwoFactorSecret);
    }

    [Fact]
    public async Task Seed_UpgradesExistingAccountToAdminWithTwoFactor()
    {
        var db = InMemoryDb.Create();
        var bcrypt = new BcryptPasswordHasher();
        db.Users.Add(User.Create(DevUserSeeder.DemoAdminEmail, "Danh", bcrypt.HashPassword("mat-khau-rieng"), role: SystemRole.User));
        await db.SaveChangesAsync();

        await DevUserSeeder.SeedAsync(db, bcrypt, AdminPassword);

        var admin = await db.Users.SingleAsync(u => u.Email == DevUserSeeder.DemoAdminEmail);
        admin.Role.Should().Be(SystemRole.Admin);
        admin.TwoFactorEnabled.Should().BeTrue();
        admin.IsEmailConfirmed.Should().BeTrue();
        bcrypt.VerifyPassword(AdminPassword, admin.PasswordHash!).Should().BeTrue("mật khẩu đưa về Seed:AdminPassword");
    }

    [Fact]
    public void FixedCode_WorksRepeatedly_OnlyForDemoSecret_AndOnlyWhenEnabled()
    {
        var demo = new OtpNetTotpService(acceptDemoCode: true);
        var user = User.Create("x@panelforge.vn", "X");
        user.SetTwoFactorSecret(DevUserSeeder.DemoTwoFactorSecret);

        var first = demo.MatchTimeStep(DevUserSeeder.DemoTwoFactorSecret, DevUserSeeder.DemoTwoFactorCode);
        first.Should().NotBeNull();
        user.TryConsumeTwoFactorStep(first!.Value).Should().BeTrue();
        Thread.Sleep(1100);
        user.TryConsumeTwoFactorStep(demo.MatchTimeStep(DevUserSeeder.DemoTwoFactorSecret, DevUserSeeder.DemoTwoFactorCode)!.Value)
            .Should().BeTrue("mã cố định dùng lại được ở lần lưu sau");

        demo.MatchTimeStep(new OtpNetTotpService().GenerateSecret(), DevUserSeeder.DemoTwoFactorCode)
            .Should().BeNull("tài khoản khác không nhận mã cố định");
        new OtpNetTotpService(acceptDemoCode: false).MatchTimeStep(DevUserSeeder.DemoTwoFactorSecret, DevUserSeeder.DemoTwoFactorCode)
            .Should().BeNull("bản chính thức không nhận mã cố định");
    }
}
