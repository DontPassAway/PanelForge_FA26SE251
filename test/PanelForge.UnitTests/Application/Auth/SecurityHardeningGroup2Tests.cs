using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Moq;
using PanelForge.API.Authentication;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Authentication;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Auth.Commands.DisableTwoFactor;
using PanelForge.Application.Features.Auth.Commands.ForgotPassword;
using PanelForge.Application.Features.Auth.Commands.Login;
using PanelForge.Application.Features.Auth.Commands.Register;
using PanelForge.Application.Features.Auth.Common;
using PanelForge.Application.Features.Bible.Common;
using PanelForge.Domain.Entities.Audit;
using PanelForge.Domain.Entities.Identity;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.Infrastructure.Persistence.Seeders;
using PanelForge.UnitTests.Common;

namespace PanelForge.UnitTests.Application.Auth;

public sealed class SecurityHardeningGroup2Tests
{
    [Fact]
    public async Task DevUserSeeder_WithoutAdminPassword_ShouldNotSeedAdmin()
    {
        var options = new DbContextOptionsBuilder<PanelForgeDbContext>()
            .UseInMemoryDatabase($"dev_seed_no_admin_{Guid.NewGuid()}")
            .Options;
        await using var db = new PanelForgeDbContext(options);
        var hasher = new Mock<IPasswordHasher>();
        hasher.Setup(h => h.HashPassword(It.IsAny<string>())).Returns<string>(p => $"hash:{p}");

        await DevUserSeeder.SeedAsync(db, hasher.Object, adminPassword: null);

        var users = await db.Users.ToListAsync();
        users.Should().NotContain(u => u.Role == SystemRole.Admin);
        users.Should().Contain(u => u.Email == "producer@panelforge.com");
    }

    [Fact]
    public async Task DevUserSeeder_WithAdminPassword_ShouldSeedAdminUsingConfiguredPassword()
    {
        var options = new DbContextOptionsBuilder<PanelForgeDbContext>()
            .UseInMemoryDatabase($"dev_seed_with_admin_{Guid.NewGuid()}")
            .Options;
        await using var db = new PanelForgeDbContext(options);
        var hasher = new Mock<IPasswordHasher>();
        hasher.Setup(h => h.HashPassword(It.IsAny<string>())).Returns<string>(p => $"hash:{p}");

        await DevUserSeeder.SeedAsync(db, hasher.Object, adminPassword: "EnvAdminPassword!99");

        var admin = await db.Users.FirstOrDefaultAsync(u => u.Role == SystemRole.Admin);
        admin.Should().NotBeNull();
        admin!.PasswordHash.Should().Be("hash:EnvAdminPassword!99");
        admin.PasswordHash.Should().NotBe($"hash:{DevUserSeeder.DefaultPassword}");
    }

    [Fact]
    public async Task Login_AfterMaxPasswordFailures_ShouldBlockEvenWithValidPassword()
    {
        var user = User.Create("victim@panelforge.com", "Victim", "hashed_pw");
        user.ConfirmEmail();
        var logs = Enumerable.Range(0, SecurityAudit.MaxPasswordFailures)
            .Select(_ => SecurityAudit.Event(SecurityAudit.LoginFailed, user, "fail"))
            .ToList();

        var db = new Mock<IPanelForgeDbContext>();
        db.Setup(x => x.Users).Returns(DbSetMockHelper.CreateDbSetMock(new List<User> { user }));
        db.Setup(x => x.AuditLogs).Returns(DbSetMockHelper.CreateDbSetMock(logs));

        var hasher = new Mock<IPasswordHasher>();
        hasher.Setup(h => h.VerifyPassword("CorrectPw!1", "hashed_pw")).Returns(true);
        var jwt = new Mock<IJwtTokenGenerator>();

        var handler = new LoginCommandHandler(db.Object, hasher.Object, jwt.Object);
        var result = await handler.Handle(new LoginCommand("victim@panelforge.com", "CorrectPw!1"), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(ResultErrorCodes.Unauthorized);
        hasher.Verify(h => h.VerifyPassword(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task Login_WhenUserNotFound_ShouldStillRunPasswordHasherForConstantTiming()
    {
        var db = new Mock<IPanelForgeDbContext>();
        db.Setup(x => x.Users).Returns(DbSetMockHelper.CreateDbSetMock(new List<User>()));

        var hasher = new Mock<IPasswordHasher>();
        hasher.Setup(h => h.VerifyPassword(It.IsAny<string>(), It.IsAny<string>())).Returns(false);
        var jwt = new Mock<IJwtTokenGenerator>();

        var handler = new LoginCommandHandler(db.Object, hasher.Object, jwt.Object);
        var result = await handler.Handle(new LoginCommand("missing@panelforge.com", "AnyPw!1"), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        hasher.Verify(h => h.VerifyPassword("AnyPw!1", It.IsAny<string>()), Times.Once);
    }

    [Fact]
    public async Task RegisterAndForgotPassword_ShouldStoreHashedOtpNotPlaintext()
    {
        var users = new List<User>();
        var db = new Mock<IPanelForgeDbContext>();
        db.Setup(x => x.Users).Returns(DbSetMockHelper.CreateDbSetMock(users));
        db.Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);

        var hasher = new Mock<IPasswordHasher>();
        hasher.Setup(h => h.HashPassword(It.IsAny<string>())).Returns("pw_hash");

        string? sentVerifyOtp = null;
        string? sentResetOtp = null;
        var email = new Mock<IEmailService>();
        email.Setup(e => e.SendEmailVerificationAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .Callback<string, string, string, TimeSpan, CancellationToken>((_, otp, _, _, _) => sentVerifyOtp = otp)
            .ReturnsAsync(true);
        email.Setup(e => e.SendPasswordResetEmailAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .Callback<string, string, string, TimeSpan, CancellationToken>((_, otp, _, _, _) => sentResetOtp = otp)
            .ReturnsAsync(true);

        var reg = await new RegisterCommandHandler(db.Object, hasher.Object, email.Object)
            .Handle(new RegisterCommand("otp@panelforge.com", "Secret!123", "Otp User", null), CancellationToken.None);

        reg.IsSuccess.Should().BeTrue();
        var created = users.Single();
        sentVerifyOtp.Should().NotBeNullOrEmpty();
        created.EmailVerificationToken.Should().NotBe(sentVerifyOtp);
        created.EmailVerificationToken.Should().HaveLength(64);
        AuthSecrets.OtpMatches(created.EmailVerificationToken, sentVerifyOtp).Should().BeTrue();

        await new ForgotPasswordCommandHandler(db.Object, email.Object)
            .Handle(new ForgotPasswordCommand("otp@panelforge.com"), CancellationToken.None);

        sentResetOtp.Should().NotBeNullOrEmpty();
        created.PasswordResetToken.Should().NotBe(sentResetOtp);
        created.PasswordResetToken.Should().HaveLength(64);
        AuthSecrets.OtpMatches(created.PasswordResetToken, sentResetOtp).Should().BeTrue();
    }

    [Fact]
    public async Task DisableTwoFactor_AfterMaxFailures_ShouldBlockEvenWithValidCode()
    {
        var user = User.Create("2fa@panelforge.com", "TwoFa User", "hashed_pw");
        user.SetTwoFactorSecret("JBSWY3DPEHPK3PXP");
        user.EnableTwoFactor();
        var logs = Enumerable.Range(0, SecurityAudit.MaxTwoFactorFailures)
            .Select(_ => SecurityAudit.Event(SecurityAudit.TwoFactorFailed, user, "fail"))
            .ToList();

        var db = new Mock<IPanelForgeDbContext>();
        db.Setup(x => x.Users).Returns(DbSetMockHelper.CreateDbSetMock(new List<User> { user }));
        db.Setup(x => x.AuditLogs).Returns(DbSetMockHelper.CreateDbSetMock(logs));

        var hasher = new Mock<IPasswordHasher>();
        hasher.Setup(h => h.VerifyPassword("ValidPw!1", "hashed_pw")).Returns(true);
        var totp = new Mock<ITotpService>();

        var handler = new DisableTwoFactorCommandHandler(db.Object, hasher.Object, totp.Object);
        var result = await handler.Handle(new DisableTwoFactorCommand(user.Id, "123456", "ValidPw!1"), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(ResultErrorCodes.Unauthorized);
        totp.Verify(t => t.MatchTimeStep(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task BibleImageReader_WhenDataUrlExceedsLimit_ShouldReturnNull()
    {
        var db = new Mock<IPanelForgeDbContext>();
        var storage = new Mock<IAssetStorage>();
        var oversized = "data:image/png;base64," + new string('A', BibleImageReader.MaxDataUrlLength);

        var bytes = await BibleImageReader.ReadAsync(db.Object, storage.Object, Guid.NewGuid(), oversized, CancellationToken.None);

        bytes.Should().BeNull();
    }

    [Fact]
    public void PaginationGuard_WhenPageIsIntMaxValue_ShouldClampWithoutNegativeOverflow()
    {
        var skip = PaginationGuard.SafeSkip(int.MaxValue, 20);
        skip.Should().Be(int.MaxValue);
        PaginationGuard.SafeSkip(0, 20).Should().Be(0);
        PaginationGuard.SafeSkip(3, 20).Should().Be(40);
    }

    [Fact]
    public void AuthCookies_ClearWithHttpsRequest_ShouldIncludeSecureAndSameSiteNone()
    {
        var context = new DefaultHttpContext();
        context.Request.Scheme = "https";
        context.Request.IsHttps = true;

        AuthCookies.Clear(context.Response, context.Request);

        var setCookie = context.Response.Headers.SetCookie.ToString();
        setCookie.Should().Contain("pf_access=");
        setCookie.Should().Contain("pf_refresh=");
        setCookie.Should().Contain("secure");
        setCookie.Should().Contain("samesite=none");
    }
}
