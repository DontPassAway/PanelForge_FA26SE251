using System.Security.Claims;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.RateLimiting;
using PanelForge.API.Authentication;
using PanelForge.Application.Common;
using PanelForge.Application.Features.Auth.Common;
using PanelForge.Application.Features.Auth.Models;
using PanelForge.Application.Features.Auth.Commands.ChangePassword;
using PanelForge.Application.Features.Auth.Commands.DisableTwoFactor;
using PanelForge.Application.Features.Auth.Commands.EnableTwoFactor;
using PanelForge.Application.Features.Auth.Commands.ExternalLogin;
using PanelForge.Application.Features.Auth.Commands.ForgetDevice;
using PanelForge.Application.Features.Auth.Commands.ForgotPassword;
using PanelForge.Application.Features.Auth.Commands.Login;
using PanelForge.Application.Features.Auth.Commands.Logout;
using PanelForge.Application.Features.Auth.Commands.RefreshToken;
using PanelForge.Application.Features.Auth.Commands.Register;
using PanelForge.Application.Features.Auth.Commands.ResendVerificationEmail;
using PanelForge.Application.Features.Auth.Commands.ResetPassword;
using PanelForge.Application.Features.Auth.Commands.RevokeSession;
using PanelForge.Application.Features.Auth.Commands.RevokeSessions;
using PanelForge.Application.Features.Auth.Commands.SendChangePasswordOtp;
using PanelForge.Application.Features.Auth.Commands.VerifyEmail;
using PanelForge.Application.Features.Auth.Commands.VerifyTwoFactor;
using PanelForge.Application.Features.Auth.Commands.RegenerateRecoveryCodes;
using PanelForge.Application.Features.Auth.Queries.CheckEmail;
using PanelForge.Application.Features.Auth.Queries.GetActiveSessions;
using PanelForge.Application.Features.Auth.Queries.GetLandingContext;
using PanelForge.API.Common;

namespace PanelForge.API.Controllers;

[ApiController]
[Route("api/[controller]")]
public class AuthController : ControllerBase
{
    private const string RememberDeviceCookie = "pf_remember_device";
    private const string RememberDeviceHeader = "X-Remember-Device-Token";

    private readonly IMediator _mediator;

    public AuthController(IMediator mediator)
    {
        _mediator = mediator;
    }

    [EnableRateLimiting("auth")]
    [HttpPost("register")]
    [ProducesResponseType(typeof(AuthResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Register([FromBody] RegisterRequest request, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(
            new RegisterCommand(request.Email, request.Password, request.FullName, request.PhoneNumber),
            cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : ToError(result);
    }

    /// <summary>Luồng Email-First (Mobile): email đã có tài khoản chưa → { exists }. Giới hạn tần suất như các endpoint auth.</summary>
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    [HttpPost("check-email")]
    [ProducesResponseType(typeof(CheckEmailResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> CheckEmail([FromBody] CheckEmailRequest request, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new CheckEmailQuery(request.Email), cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : ToError(result);
    }

    [EnableRateLimiting("auth")]
    [HttpPost("login")]
    [ProducesResponseType(typeof(AuthResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> Login([FromBody] LoginRequest request, CancellationToken cancellationToken)
    {
        var rememberDeviceToken = Request.Cookies[RememberDeviceCookie]
            ?? Request.Headers[RememberDeviceHeader].FirstOrDefault()
            ?? request.RememberDeviceToken;

        var userAgent = Request.Headers.UserAgent.ToString();
        var ipAddress = HttpContext.Connection.RemoteIpAddress?.ToString();
        var deviceName = DeviceDetector.DetectDevice(userAgent);

        var result = await _mediator.Send(
            new LoginCommand(request.Email, request.Password, rememberDeviceToken, deviceName, ipAddress, userAgent), cancellationToken);
        return result.IsSuccess ? AuthOk(result.Value!) : ToError(result);
    }

    [Authorize]
    [HttpPost("logout")]
    [ProducesResponseType(typeof(MessageResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> Logout(
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] LogoutRequest? request, CancellationToken cancellationToken)
    {
        if (GetCurrentUserId() is { } userId)
            await _mediator.Send(new LogoutCommand(
                userId, request?.RefreshToken ?? Request.Cookies[AuthCookies.Refresh], GetCurrentSessionId()), cancellationToken);
        AuthCookies.Clear(Response, Request);
        return Ok(new { message = "Đăng xuất thành công." });
    }

    /// <summary>Đổi refresh token (body, hoặc cookie HttpOnly pf_refresh) lấy access JWT mới (xoay vòng refresh token).</summary>
    [EnableRateLimiting("auth")]
    [HttpPost("refresh")]
    [ProducesResponseType(typeof(AuthResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> Refresh(
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] RefreshTokenRequest? request, CancellationToken cancellationToken)
    {
        var refreshToken = request?.RefreshToken;
        if (string.IsNullOrWhiteSpace(refreshToken))
        {
            // Lấy từ cookie → bắt buộc header chống CSRF (trang khác không tự gắn được header tuỳ chỉnh).
            if (!AuthCookies.HasCsrfHeader(Request))
                return Unauthorized(new { message = "Thiếu header X-Requested-With." });
            refreshToken = Request.Cookies[AuthCookies.Refresh];
        }

        var userAgent = Request.Headers.UserAgent.ToString();
        var ipAddress = HttpContext.Connection.RemoteIpAddress?.ToString();

        var result = await _mediator.Send(new RefreshTokenCommand(refreshToken ?? string.Empty, ipAddress, userAgent), cancellationToken);
        if (!result.IsSuccess)
            AuthCookies.Clear(Response, Request);
        return result.IsSuccess ? AuthOk(result.Value!) : ToError(result);
    }

    [Authorize]
    [HttpGet("me")]
    public async Task<IActionResult> GetCurrentUser(CancellationToken cancellationToken)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? User.FindFirstValue("sub");
        var email = User.FindFirstValue(ClaimTypes.Email)
            ?? User.FindFirstValue("email");
        var name = User.FindFirstValue(ClaimTypes.Name)
            ?? User.FindFirstValue("name");
        var role = User.FindFirstValue(ClaimTypes.Role)
            ?? User.FindFirstValue("role")
            ?? "User";

        // BR-22: CanCreateStudio đọc từ DB (có thể đã được Admin cấp/thu hồi sau khi token phát hành)
        var canCreateStudio = false;
        // FE cần biết 2FA đang bật để mở màn quản lý thay vì gọi enable-2fa (bị từ chối khi 2FA đã bật)
        var twoFactorEnabled = false;
        var twoFactorRecoveryCodesLeft = 0;
        string? avatarUrl = null;
        if (Guid.TryParse(userId, out var parsedUserId))
        {
            var context = await _mediator.Send(new GetLandingContextQuery(parsedUserId), cancellationToken);
            canCreateStudio = context.IsSuccess && context.Value!.CanCreateStudio;
            twoFactorEnabled = context.IsSuccess && context.Value!.TwoFactorEnabled;
            twoFactorRecoveryCodesLeft = context.IsSuccess ? context.Value!.TwoFactorRecoveryCodesLeft : 0;

            var profile = await _mediator.Send(new PanelForge.Application.Features.Users.Queries.GetUserProfile.GetUserProfileQuery(parsedUserId, null), cancellationToken);
            if (profile is not null)
            {
                avatarUrl = profile.Avatar;
                if (string.IsNullOrWhiteSpace(name))
                {
                    name = profile.Username;
                }
            }
        }

        return Ok(new
        {
            Id = userId,
            Email = email,
            FullName = name,
            Role = role,
            CanCreateStudio = canCreateStudio,
            TwoFactorEnabled = twoFactorEnabled,
            TwoFactorRecoveryCodesLeft = twoFactorRecoveryCodesLeft,
            Avatar = avatarUrl,
            AvatarUrl = avatarUrl
        });
    }

    [Authorize]
    [HttpPost("send-change-password-otp")]
    [ProducesResponseType(typeof(MessageResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> SendChangePasswordOtp(CancellationToken cancellationToken)
    {
        if (GetCurrentUserId() is not { } userId)
            return UnknownUser();

        var result = await _mediator.Send(new SendChangePasswordOtpCommand(userId), cancellationToken);
        return result.IsSuccess
            ? Ok(new { message = "Mã xác thực OTP đã được gửi đến email của bạn." })
            : ToError(result);
    }

    [Authorize]
    [EnableRateLimiting("auth")]
    [HttpPost("change-password")]
    [ProducesResponseType(typeof(MessageResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> ChangePassword([FromBody] ChangePasswordRequest request, CancellationToken cancellationToken)
    {
        if (GetCurrentUserId() is not { } userId)
            return UnknownUser();

        var result = await _mediator.Send(new ChangePasswordCommand(
            userId, request.CurrentPassword, request.NewPassword, request.EmailOtp, request.OtpCode,
            request.CurrentRefreshToken ?? Request.Cookies[AuthCookies.Refresh], ClientIp(), ClientUserAgent()),
            cancellationToken);
        return result.IsSuccess
            ? Ok(new { message = "Đổi mật khẩu thành công." })
            : ToError(result);
    }

    [EnableRateLimiting("auth")]
    [HttpPost("forgot-password")]
    [ProducesResponseType(typeof(MessageResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> ForgotPassword([FromBody] ForgotPasswordRequest request, CancellationToken cancellationToken)
    {
        await _mediator.Send(new ForgotPasswordCommand(request.Email), cancellationToken);
        return Ok(new { message = "Nếu email tồn tại trong hệ thống, mã xác thực đặt lại mật khẩu đã được gửi đến hộp thư của bạn." });
    }

    [EnableRateLimiting("auth")]
    [HttpPost("reset-password")]
    [ProducesResponseType(typeof(MessageResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> ResetPassword([FromBody] ResetPasswordRequest request, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(
            new ResetPasswordCommand(request.Email, request.Token, request.NewPassword, ClientIp(), ClientUserAgent()), cancellationToken);
        return result.IsSuccess
            ? Ok(new { message = "Đặt lại mật khẩu thành công. Bạn hiện có thể đăng nhập bằng mật khẩu mới." })
            : ToError(result);
    }

    [EnableRateLimiting("auth")]
    [HttpPost("verify-email")]
    [ProducesResponseType(typeof(AuthResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> VerifyEmail([FromBody] VerifyEmailRequest request, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(
            new VerifyEmailCommand(request.Email, request.Token, ClientIp(), ClientUserAgent()), cancellationToken);
        // Xác thực email thành công = đăng nhập luôn: token đi qua cookie như /login, không nằm trong body.
        return result.IsSuccess ? AuthOk(result.Value!) : ToError(result);
    }

    [EnableRateLimiting("auth")]
    [HttpPost("resend-verification")]
    [ProducesResponseType(typeof(MessageResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> ResendVerification([FromBody] ResendVerificationRequest request, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new ResendVerificationEmailCommand(request.Email), cancellationToken);
        return result.IsSuccess
            ? Ok(new { message = "Mã xác thực mới đã được gửi đến email của bạn nếu tài khoản hợp lệ." })
            : ToError(result);
    }

    [EnableRateLimiting("auth")]
    [HttpPost("external-login")]
    [ProducesResponseType(typeof(AuthResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> ExternalLogin([FromBody] ExternalLoginRequest request, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(
            new ExternalLoginCommand(request.IdToken, ClientIp(), ClientUserAgent()), cancellationToken);
        return result.IsSuccess ? AuthOk(result.Value!) : ToError(result);
    }

    [Authorize]
    [HttpPost("enable-2fa")]
    [ProducesResponseType(typeof(EnableTwoFactorResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> EnableTwoFactor(CancellationToken cancellationToken)
    {
        if (GetCurrentUserId() is not { } userId)
            return UnknownUser();

        var result = await _mediator.Send(new EnableTwoFactorCommand(userId), cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : ToError(result);
    }

    [Authorize]
    [EnableRateLimiting("auth")]
    [HttpPost("disable-2fa")]
    [ProducesResponseType(typeof(MessageResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> DisableTwoFactor([FromBody] DisableTwoFactorRequest request, CancellationToken cancellationToken)
    {
        if (GetCurrentUserId() is not { } userId)
            return UnknownUser();

        var result = await _mediator.Send(
            new DisableTwoFactorCommand(userId, request.Code, request.CurrentPassword, ClientIp(), ClientUserAgent()), cancellationToken);
        if (!result.IsSuccess)
            return ToError(result);

        Response.Cookies.Delete(RememberDeviceCookie);
        return Ok(new { message = "Đã tắt bảo mật 2FA cho tài khoản của bạn." });
    }

    [Authorize]
    [EnableRateLimiting("auth")]
    [HttpPost("2fa/recovery-codes")]
    [ProducesResponseType(typeof(RecoveryCodesResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> RegenerateRecoveryCodes([FromBody] RegenerateRecoveryCodesRequest request, CancellationToken cancellationToken)
    {
        if (GetCurrentUserId() is not { } userId)
            return UnknownUser();

        var result = await _mediator.Send(new RegenerateRecoveryCodesCommand(
            userId, request.Code, ClientIp(), ClientUserAgent()), cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : ToError(result);
    }

    [EnableRateLimiting("auth")]
    [HttpPost("verify-2fa")]
    [ProducesResponseType(typeof(AuthResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> VerifyTwoFactor([FromBody] VerifyTwoFactorRequest request, CancellationToken cancellationToken)
    {
        // Có cookie thử thách (đã qua bước mật khẩu) → hoàn tất đăng nhập; không có → chỉ xác nhận bật 2FA cho user đang đăng nhập.
        var challengeEmail = TwoFactorChallengeCookie.Read(HttpContext);
        var result = await _mediator.Send(new VerifyTwoFactorCommand(
            GetCurrentUserId(), request.Code, request.Email, request.RememberDevice, request.DeviceName,
            ClientIp(), ClientUserAgent(), challengeEmail),
            cancellationToken);
        if (!result.IsSuccess)
            return ToError(result);

        if (challengeEmail is not null)
            TwoFactorChallengeCookie.Clear(HttpContext);

        var response = result.Value!;
        if (!string.IsNullOrEmpty(response.RememberDeviceToken))
        {
            Response.Cookies.Append(RememberDeviceCookie, response.RememberDeviceToken, new CookieOptions
            {
                HttpOnly = true,
                Secure = Request.IsHttps,
                SameSite = Request.IsHttps ? SameSiteMode.None : SameSiteMode.Lax, // FE và API khác site
                Expires = DateTimeOffset.UtcNow.AddDays(30)
            });
        }

        return AuthOk(response);
    }

    [HttpPost("forget-device")]
    [ProducesResponseType(typeof(MessageResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> ForgetDevice(CancellationToken cancellationToken)
    {
        var rememberDeviceToken = Request.Cookies[RememberDeviceCookie]
            ?? Request.Headers[RememberDeviceHeader].FirstOrDefault();

        await _mediator.Send(new ForgetDeviceCommand(rememberDeviceToken, GetCurrentUserId()), cancellationToken);

        Response.Cookies.Delete(RememberDeviceCookie);

        return Ok(new { message = "Thiết bị này đã được xóa khỏi danh sách thiết bị tin cậy." });
    }

    /// <summary>
    /// GET /api/auth/me/landing-context
    /// BR-23: Returns the authenticated user's system role, CanCreateStudio, workspace memberships
    /// and a suggested landing screen (AdminDashboard|YourWorkspaces|StudioCreation|PublicCatalog).
    /// UserId is always resolved from the JWT token, never from the request body.
    /// </summary>
    [Authorize]
    [HttpGet("me/landing-context")]
    [ProducesResponseType(typeof(LandingContextDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetLandingContext(CancellationToken cancellationToken)
    {
        if (GetCurrentUserId() is not { } userId)
            return UnknownUser();

        var result = await _mediator.Send(new GetLandingContextQuery(userId), cancellationToken);
        if (!result.IsSuccess)
            return NotFound(new { message = result.ErrorMessage });

        return Ok(result.Value);
    }

    /// <summary>
    /// GET /api/auth/sessions
    /// Danh sách thiết bị đang đăng nhập của tài khoản hiện tại cùng giới hạn thiết bị tối đa.
    /// </summary>
    [Authorize]
    [HttpGet("sessions")]
    [ProducesResponseType(typeof(ActiveSessionsResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetActiveSessions(CancellationToken cancellationToken)
    {
        if (GetCurrentUserId() is not { } userId)
            return UnknownUser();

        var result = await _mediator.Send(new GetActiveSessionsQuery(userId, GetCurrentSessionId()), cancellationToken);
        return Ok(result);
    }

    /// <summary>
    /// DELETE /api/auth/sessions/{sessionId}
    /// Đăng xuất từ xa một thiết bị cụ thể của tài khoản hiện tại.
    /// </summary>
    [Authorize]
    [HttpDelete("sessions/{sessionId:guid}")]
    [ProducesResponseType(typeof(MessageResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> RevokeSession([FromRoute] Guid sessionId, CancellationToken cancellationToken)
    {
        if (GetCurrentUserId() is not { } userId)
            return UnknownUser();

        var result = await _mediator.Send(new RevokeSessionCommand(userId, sessionId, ClientIp()), cancellationToken);
        if (!result.IsSuccess)
            return NotFound(new { message = result.ErrorMessage });

        return Ok(new { message = result.Value });
    }

    /// <summary>
    /// POST /api/auth/sessions/revoke-others
    /// Đăng xuất mọi thiết bị khác, giữ phiên đang dùng. Có hiệu lực ngay ở request kế tiếp của các thiết bị đó.
    /// </summary>
    [Authorize]
    [HttpPost("sessions/revoke-others")]
    [ProducesResponseType(typeof(RevokedSessionsResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> RevokeOtherSessions(CancellationToken cancellationToken)
    {
        // Không xác định được phiên hiện tại thì không thể giữ nó lại
        if (GetCurrentUserId() is not { } userId || GetCurrentSessionId() is not { } sessionId)
            return UnknownUser();

        var result = await _mediator.Send(
            new RevokeSessionsCommand(userId, sessionId, ClientIp(), ClientUserAgent()), cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : ToError(result);
    }

    /// <summary>
    /// POST /api/auth/sessions/revoke-all
    /// Đăng xuất mọi thiết bị, kể cả thiết bị này, và quên các thiết bị tin cậy. Client phải chuyển về màn đăng nhập.
    /// </summary>
    [Authorize]
    [HttpPost("sessions/revoke-all")]
    [ProducesResponseType(typeof(RevokedSessionsResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> RevokeAllSessions(CancellationToken cancellationToken)
    {
        if (GetCurrentUserId() is not { } userId)
            return UnknownUser();

        var result = await _mediator.Send(
            new RevokeSessionsCommand(userId, null, ClientIp(), ClientUserAgent()), cancellationToken);
        if (!result.IsSuccess)
            return ToError(result);

        AuthCookies.Clear(Response, Request);
        Response.Cookies.Delete(RememberDeviceCookie);
        return Ok(result.Value);
    }

    private Guid? GetCurrentUserId()
    {
        var userIdStr = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        return Guid.TryParse(userIdStr, out var userId) ? userId : null;
    }

    private Guid? GetCurrentSessionId()
    {
        // JwtTokenGenerator ghi mã phiên vào claim "session_id" ("sid" giữ lại cho token cũ).
        var sid = User.FindFirstValue("session_id") ?? User.FindFirstValue("sid");
        return Guid.TryParse(sid, out var sessionId) ? sessionId : null;
    }

    // Token chỉ nằm trong cookie HttpOnly; body không trả token/refreshToken (JS không đọc được → XSS không lấy được).
    private IActionResult AuthOk(AuthResponse response)
    {
        if (response.RequiresTwoFactor && !string.IsNullOrEmpty(response.TwoFactorEmail))
            TwoFactorChallengeCookie.Set(HttpContext, response.TwoFactorEmail);

        AuthCookies.Set(Request, Response, response);
        return Ok(response with { Token = null, RefreshToken = null });
    }

    private string? ClientIp() => HttpContext.Connection.RemoteIpAddress?.ToString();

    private string ClientUserAgent() => Request.Headers.UserAgent.ToString();

    private IActionResult UnknownUser()
        => Unauthorized(new { message = "Không xác định được danh tính người dùng." });

    // UNAUTHORIZED → 401, lỗi nghiệp vụ khác → 400; body { message } như trước
    private IActionResult ToError<T>(Result<T> result) => result.ErrorCode switch
    {
        ResultErrorCodes.Unauthorized => Unauthorized(new { message = result.ErrorMessage }),
        ResultErrorCodes.EmailDeliveryFailed => StatusCode(StatusCodes.Status503ServiceUnavailable,
            new { code = result.ErrorCode, message = result.ErrorMessage }),
        _ => BadRequest(new { message = result.ErrorMessage }),
    };
}

