using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;
using OtpNet;
using PanelForge.API.Authentication;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Authentication;
using PanelForge.Application.Features.Account.Common;
using PanelForge.Application.Features.Account.Queries.GetAccountOverview;
using PanelForge.Application.Features.Account.Queries.GetLoginHistory;
using PanelForge.Application.Features.Account.Queries.GetSecurityActivities;
using PanelForge.Application.Features.Admin.Commands.ResetUserPasswordByAdmin;
using PanelForge.Application.Features.Auth.Commands.ChangePassword;
using PanelForge.Application.Features.Auth.Commands.Login;
using PanelForge.Application.Features.Auth.Commands.Logout;
using PanelForge.Application.Features.Auth.Commands.RefreshToken;
using PanelForge.Application.Features.Auth.Commands.RevokeSession;
using PanelForge.Application.Features.Auth.Commands.RevokeSessions;
using PanelForge.Application.Features.Auth.Commands.VerifyTwoFactor;
using PanelForge.Application.Features.Auth.Common;
using PanelForge.Domain.Entities.Identity;
using PanelForge.Infrastructure.Authentication;
using PanelForge.Infrastructure.Persistence;
using PanelForge.UnitTests.Common;
using Xunit;

namespace PanelForge.UnitTests.Application.Account;

/// <summary>Đăng nhập → phiên → thu hồi → lịch sử, chạy trên DbContext thật (InMemory) với các handler thật.</summary>
public class AccountSecurityFlowTests
{
    private const string Chrome = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";
    private const string Password = "Right-Pass1!";

    private readonly PanelForgeDbContext _db;
    private readonly Mock<IPasswordHasher> _hasher = new();
    private readonly Mock<IJwtTokenGenerator> _jwt = new();
    private readonly OtpNetTotpService _totp = new();
    private readonly User _user = NewUser("artist@example.com");
    private readonly User _other = NewUser("other@example.com");
    private Guid _lastSessionId;

    public AccountSecurityFlowTests()
    {
        _db = InMemoryDb.Create(new FakeCurrentUser(_user.Id, _user.Email));
        _hasher.Setup(h => h.HashPassword(It.IsAny<string>())).Returns((string p) => "hash:" + p);
        _hasher.Setup(h => h.VerifyPassword(It.IsAny<string>(), It.IsAny<string>())).Returns((string p, string h) => h == "hash:" + p);
        _jwt.Setup(j => j.GenerateToken(It.IsAny<User>(), It.IsAny<Guid>()))
            .Callback((User _, Guid sessionId) => _lastSessionId = sessionId)
            .Returns(("jwt", DateTime.UtcNow.AddMinutes(30)));
        _db.Users.AddRange(_user, _other);
        _db.SaveChanges();
    }

    private static User NewUser(string email)
    {
        var user = User.Create(email, "Name", "hash:" + Password);
        user.ConfirmEmail();
        return user;
    }

    private async Task<(string? RefreshToken, Guid SessionId, bool Ok)> LoginAsync(User user, string password = Password)
    {
        _lastSessionId = Guid.Empty;
        var result = await new LoginCommandHandler(_db, _hasher.Object, _jwt.Object).Handle(
            new LoginCommand(user.Email, password, IpAddress: "10.0.0.1", UserAgent: Chrome), default);
        return (result.Value?.RefreshToken, _lastSessionId, result.IsSuccess);
    }

    private Task<bool> AccessTokenWorks(User user, Guid sessionId)
        => AccessTokenGuard.IsValidAsync(_db, user.Id, sessionId, DateTime.UtcNow, default);

    private async Task<IReadOnlyList<LoginHistoryEntryDto>> HistoryAsync(User user, bool? success = null)
        => (await new GetLoginHistoryQueryHandler(_db).Handle(new GetLoginHistoryQuery(user.Id, 1, 100, success), default)).Value!.Items.ToList();

    private async Task<List<SecurityActivityDto>> ActivitiesAsync(User user)
        => (await new GetSecurityActivitiesQueryHandler(_db).Handle(new GetSecurityActivitiesQuery(user.Id, 1, 100), default)).Value!.Items.ToList();

    private async Task<Result<PanelForge.Application.Features.Auth.Models.AuthResponse>> RefreshAsync(string token)
        => await new RefreshTokenCommandHandler(_db, _jwt.Object).Handle(new RefreshTokenCommand(token), default);

    [Fact]
    public async Task LoginHistory_RecordsSuccessAndFailure_OnlyForTheirOwner()
    {
        await LoginAsync(_user);
        (await LoginAsync(_user, "wrong")).Ok.Should().BeFalse();
        await LoginAsync(_other);

        (await HistoryAsync(_user, success: true)).Should().ContainSingle().Which.Should().BeEquivalentTo(
            new { Success = true, Method = LoginMethod.Password, Browser = "Chrome", IpAddress = "10.0.0.1" });
        (await HistoryAsync(_user, success: false)).Should().ContainSingle()
            .Which.FailureReason.Should().Be(LoginFailureReason.InvalidCredentials);
        (await HistoryAsync(_user)).Should().HaveCount(2);
        (await HistoryAsync(_other)).Should().HaveCount(1);
    }

    [Fact]
    public async Task LoginHistory_PagesAndFiltersByDate()
    {
        for (var i = 0; i < 3; i++) await LoginAsync(_user);
        var handler = new GetLoginHistoryQueryHandler(_db);

        var page = (await handler.Handle(new GetLoginHistoryQuery(_user.Id, 2, 2), default)).Value!;
        page.Items.Should().ContainSingle();
        page.TotalCount.Should().Be(3);

        var tomorrow = DateTime.UtcNow.AddDays(1);
        (await handler.Handle(new GetLoginHistoryQuery(_user.Id, From: tomorrow), default)).Value!.TotalCount.Should().Be(0);
        (await handler.Handle(new GetLoginHistoryQuery(_user.Id, To: tomorrow), default)).Value!.TotalCount.Should().Be(3);
        (await handler.Handle(new GetLoginHistoryQuery(_user.Id, From: tomorrow, To: DateTime.UtcNow), default)).IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task FailedLogins_AreCappedPerHour()
    {
        // Khoá đăng nhập sau MaxPasswordFailures lần sai chặn trước giới hạn theo giờ, nên ghi trực tiếp qua SecurityAudit.
        for (var i = 0; i < SecurityAudit.MaxLoginFailuresPerHour + 3; i++)
        {
            await SecurityAudit.AddLoginFailureAsync(_db, _user, LoginFailureReason.InvalidCredentials, null, Chrome, default);
            await _db.SaveChangesAsync();
        }

        (await HistoryAsync(_user)).Should().HaveCount(SecurityAudit.MaxLoginFailuresPerHour);
    }

    [Fact]
    public async Task TwoFactor_PasswordStepIsNotALogin_AndWrongCodesAreBlocked()
    {
        var secret = _totp.GenerateSecret();
        _user.SetTwoFactorSecret(secret);
        _user.EnableTwoFactor();
        await _db.SaveChangesAsync();

        (await LoginAsync(_user)).SessionId.Should().BeEmpty();
        (await HistoryAsync(_user)).Should().BeEmpty();

        var verify = new VerifyTwoFactorCommandHandler(_db, _totp, _jwt.Object);
        VerifyTwoFactorCommand Command(string code) => new(null, code, null, false, null, ChallengeEmail: _user.Email);
        for (var i = 0; i < SecurityAudit.MaxTwoFactorFailures; i++)
            (await verify.Handle(Command("abc"), default)).IsSuccess.Should().BeFalse();

        var validCode = new Totp(Base32Encoding.ToBytes(secret)).ComputeTotp();
        (await verify.Handle(Command(validCode), default)).IsSuccess.Should().BeFalse("quá số lần sai thì mã đúng cũng bị từ chối");
        (await HistoryAsync(_user, success: true)).Should().BeEmpty();
        (await _db.AuditLogs.ToListAsync()).Should().NotContain(a => (a.ChangesJson + a.Details).Contains(validCode));
    }

    [Fact]
    public async Task RevokeOthers_KeepsCurrentSession_AndOtherAccounts()
    {
        var old = await LoginAsync(_user);
        var current = await LoginAsync(_user);
        var stranger = await LoginAsync(_other);

        var result = await new RevokeSessionsCommandHandler(_db).Handle(new RevokeSessionsCommand(_user.Id, current.SessionId), default);

        result.Value.Should().Be(new RevokedSessionsResponse(1, false));
        (await AccessTokenWorks(_user, old.SessionId)).Should().BeFalse("access token đã phát cũng phải hết hiệu lực ngay");
        (await AccessTokenWorks(_user, current.SessionId)).Should().BeTrue();
        (await AccessTokenWorks(_other, stranger.SessionId)).Should().BeTrue();
        (await ActivitiesAsync(_user)).Should().Contain(a => a.EventType == AccountSecurityEventType.OtherSessionsRevoked);
    }

    [Fact]
    public async Task RevokeAll_EndsEverySession_AndForgetsTrustedDevices()
    {
        var current = await LoginAsync(_user);
        _db.UserRememberedDevices.Add(UserRememberedDevice.Create(_user.Id, "mine", DateTime.UtcNow.AddDays(1)));
        _db.UserRememberedDevices.Add(UserRememberedDevice.Create(_other.Id, "theirs", DateTime.UtcNow.AddDays(1)));
        await _db.SaveChangesAsync();

        var result = await new RevokeSessionsCommandHandler(_db).Handle(new RevokeSessionsCommand(_user.Id, null), default);

        result.Value.Should().Be(new RevokedSessionsResponse(1, true));
        (await AccessTokenWorks(_user, current.SessionId)).Should().BeFalse();
        (await _db.UserRememberedDevices.SingleAsync()).UserId.Should().Be(_other.Id);
    }

    [Fact]
    public async Task RevokeSession_OfAnotherAccount_IsNotFound()
    {
        var stranger = await LoginAsync(_other);

        var result = await new RevokeSessionCommandHandler(_db).Handle(new RevokeSessionCommand(_user.Id, stranger.SessionId), default);

        result.ErrorCode.Should().Be(ResultErrorCodes.NotFound);
        (await AccessTokenWorks(_other, stranger.SessionId)).Should().BeTrue();
    }

    [Fact]
    public async Task RemotelySignedOutDevice_TryingToRefresh_DoesNotSignOutTheOthers()
    {
        var lost = await LoginAsync(_user);
        var current = await LoginAsync(_user);
        await new RevokeSessionCommandHandler(_db).Handle(new RevokeSessionCommand(_user.Id, lost.SessionId), default);

        (await RefreshAsync(lost.RefreshToken!)).ErrorCode.Should().Be(ResultErrorCodes.Unauthorized);

        (await AccessTokenWorks(_user, current.SessionId)).Should().BeTrue();
    }

    [Fact]
    public async Task RotatedTokenReused_SignsOutEverything()
    {
        var stolen = await LoginAsync(_user);
        var other = await LoginAsync(_user);
        (await RefreshAsync(stolen.RefreshToken!)).IsSuccess.Should().BeTrue();
        var rotated = await _db.RefreshTokens.SingleAsync(t => t.RevokedAt != null);
        _db.Entry(rotated).Property(t => t.RevokedAt).CurrentValue = DateTime.UtcNow.AddSeconds(-30);
        await _db.SaveChangesAsync();

        (await RefreshAsync(stolen.RefreshToken!)).ErrorCode.Should().Be(ResultErrorCodes.Unauthorized);

        (await AccessTokenWorks(_user, other.SessionId)).Should().BeFalse();
    }

    [Fact]
    public async Task SecondTab_RefreshingWithJustRotatedToken_StaysSignedIn_AndLogoutEndsBothTokens()
    {
        var tabs = await LoginAsync(_user);
        var other = await LoginAsync(_user);

        (await RefreshAsync(tabs.RefreshToken!)).IsSuccess.Should().BeTrue();
        var second = await RefreshAsync(tabs.RefreshToken!);

        second.IsSuccess.Should().BeTrue(second.ErrorMessage);
        (await AccessTokenWorks(_user, tabs.SessionId)).Should().BeTrue();
        (await AccessTokenWorks(_user, other.SessionId)).Should().BeTrue("không được đăng xuất thiết bị khác");

        await new LogoutCommandHandler(_db).Handle(new LogoutCommand(_user.Id, second.Value!.RefreshToken), default);

        (await AccessTokenWorks(_user, tabs.SessionId)).Should().BeFalse("cả hai token của phiên phải bị thu hồi");
        (await AccessTokenWorks(_user, other.SessionId)).Should().BeTrue();
        (await RefreshAsync(tabs.RefreshToken!)).ErrorCode.Should().Be(ResultErrorCodes.Unauthorized, "phiên đã đăng xuất thì hết thời gian châm chước");
    }

    [Fact]
    public async Task ChangePassword_UpdatesTimestampOnlyOnSuccess()
    {
        var before = _user.LastPasswordChangedAt;
        before.Should().NotBeNull();
        _user.SetPasswordResetToken(AuthSecrets.ChangePasswordOtp("123456"), DateTime.UtcNow.AddMinutes(5));
        await _db.SaveChangesAsync();
        var handler = new ChangePasswordCommandHandler(_db, _hasher.Object, _totp);

        (await handler.Handle(new ChangePasswordCommand(_user.Id, "wrong", "New-Pass1!", "123456", null), default)).IsSuccess.Should().BeFalse();
        _user.LastPasswordChangedAt.Should().Be(before);
        (await ActivitiesAsync(_user)).Should().NotContain(a => a.EventType == AccountSecurityEventType.PasswordChanged);

        await Task.Delay(20);
        (await handler.Handle(new ChangePasswordCommand(_user.Id, Password, "New-Pass1!", "123456", null), default)).IsSuccess.Should().BeTrue();
        _user.LastPasswordChangedAt.Should().BeAfter(before!.Value);
        (await ActivitiesAsync(_user)).Should().ContainSingle(a => a.EventType == AccountSecurityEventType.PasswordChanged);
    }

    [Fact]
    public async Task AdminPasswordReset_SignsOutTheUser_AndHidesTheAdminFromTheTimeline()
    {
        var admin = NewUser("admin@example.com");
        _db.Users.Add(admin);
        var session = await LoginAsync(_user);

        await new ResetUserPasswordByAdminCommandHandler(_db, _hasher.Object)
            .Handle(new ResetUserPasswordByAdminCommand(_user.Id, "New-Pass1!", admin.Id), default);

        (await AccessTokenWorks(_user, session.SessionId)).Should().BeFalse();
        (await ActivitiesAsync(_user)).Single(a => a.EventType == AccountSecurityEventType.PasswordResetByAdmin).IpAddress.Should().BeNull();
        (await ActivitiesAsync(admin)).Should().NotContain(a => a.EventType == AccountSecurityEventType.PasswordResetByAdmin);
    }

    [Fact]
    public async Task ProfileUpdate_AppearsInTimeline_ButInternalColumnChangesDoNot()
    {
        _user.SetPasswordResetToken("token", DateTime.UtcNow.AddMinutes(5));
        await _db.SaveChangesAsync();
        (await ActivitiesAsync(_user)).Should().BeEmpty();

        _user.UpdateProfile("New Name", null, null);
        await _db.SaveChangesAsync();
        (await ActivitiesAsync(_user)).Should().ContainSingle().Which.EventType.Should().Be(AccountSecurityEventType.ProfileUpdated);
        (await ActivitiesAsync(_other)).Should().BeEmpty();
    }

    [Fact]
    public async Task Overview_SummarisesTheCurrentAccount_WithoutSecrets()
    {
        await LoginAsync(_user);
        var current = await LoginAsync(_user);

        var overview = (await new GetAccountOverviewQueryHandler(_db)
            .Handle(new GetAccountOverviewQuery(_user.Id, current.SessionId), default)).Value!;

        overview.Email.Should().Be(_user.Email);
        overview.Security.ActiveSessionCount.Should().Be(2);
        overview.Security.CurrentSession!.SessionId.Should().Be(current.SessionId);
        overview.Security.LastSuccessfulLoginAt.Should().NotBeNull();
        var json = System.Text.Json.JsonSerializer.Serialize(overview);
        json.Should().NotContain("hash:").And.NotContain(current.RefreshToken!);
    }
}
