using System.Security.Claims;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PanelForge.Application.Common;
using PanelForge.Application.Features.Notifications.Reader;

namespace PanelForge.API.Controllers;

/// <summary>Thân request đăng ký / gỡ token push.</summary>
public sealed record PushDeviceRequest(string Token, string? Platform);

/// <summary>
/// Tùy chọn thông báo (M18) và thiết bị nhận push của độc giả (TASK-43).
/// Chỉ thao tác trên dữ liệu của chính người gọi nên không cần quyền theo Workspace.
/// </summary>
[ApiController]
[Authorize]
[Route("api/users/me")]
public sealed class ReaderNotificationSettingsController : ControllerBase
{
    private readonly IMediator _mediator;

    public ReaderNotificationSettingsController(IMediator mediator) => _mediator = mediator;

    private Guid? CallerId()
    {
        var claim = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        return Guid.TryParse(claim, out var id) ? id : null;
    }

    private IActionResult FromResult<T>(Result<T> result, Func<T, IActionResult> ok) =>
        result.IsSuccess ? ok(result.Value!) : BadRequest(new { message = result.ErrorMessage });

    /// <summary>GET /api/users/me/notification-preferences — chưa lưu lần nào thì trả mặc định (bật hết, không giờ yên lặng).</summary>
    [HttpGet("notification-preferences")]
    [ProducesResponseType(typeof(NotificationPreferencesDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetPreferences(CancellationToken ct)
    {
        if (CallerId() is not { } userId) return Unauthorized();
        return FromResult(await _mediator.Send(new GetMyNotificationPreferencesQuery(userId), ct), Ok);
    }

    /// <summary>PUT /api/users/me/notification-preferences — ghi đè toàn bộ tùy chọn.</summary>
    [HttpPut("notification-preferences")]
    [ProducesResponseType(typeof(NotificationPreferencesDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> UpdatePreferences([FromBody] NotificationPreferencesDto body, CancellationToken ct)
    {
        if (CallerId() is not { } userId) return Unauthorized();
        return FromResult(await _mediator.Send(new UpdateMyNotificationPreferencesCommand(userId, body), ct), Ok);
    }

    /// <summary>POST /api/users/me/push-devices — đăng ký token FCM của máy này (gọi lại khi token đổi).</summary>
    [HttpPost("push-devices")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> RegisterDevice([FromBody] PushDeviceRequest body, CancellationToken ct)
    {
        if (CallerId() is not { } userId) return Unauthorized();
        var result = await _mediator.Send(new RegisterPushDeviceCommand(userId, body.Token, body.Platform ?? ""), ct);
        return FromResult(result, _ => NoContent());
    }

    /// <summary>POST /api/users/me/push-devices/unregister — gỡ token của máy này (đăng xuất, tắt push).</summary>
    [HttpPost("push-devices/unregister")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> UnregisterDevice([FromBody] PushDeviceRequest body, CancellationToken ct)
    {
        if (CallerId() is not { } userId) return Unauthorized();
        var result = await _mediator.Send(new UnregisterPushDeviceCommand(userId, body.Token), ct);
        return FromResult(result, _ => NoContent());
    }
}

/// <summary>Thân request thông báo hệ thống.</summary>
public sealed record SystemAnnouncementRequest(string Title, string Message);

/// <summary>Admin gửi thông báo hệ thống (bảo trì, đổi điều khoản) tới mọi tài khoản đang hoạt động (TASK-43).</summary>
[ApiController]
[Authorize(Roles = "Admin")]
[Route("api/admin/announcements")]
public sealed class AdminAnnouncementsController : ControllerBase
{
    private readonly IMediator _mediator;

    public AdminAnnouncementsController(IMediator mediator) => _mediator = mediator;

    /// <summary>POST /api/admin/announcements — trả số tài khoản nhận được.</summary>
    [HttpPost]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Send([FromBody] SystemAnnouncementRequest body, CancellationToken ct)
    {
        var claim = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        if (!Guid.TryParse(claim, out var adminId)) return Unauthorized();
        var result = await _mediator.Send(new SendSystemAnnouncementCommand(adminId, body.Title, body.Message), ct);
        return result.IsSuccess ? Ok(new { recipients = result.Value }) : BadRequest(new { message = result.ErrorMessage });
    }
}
