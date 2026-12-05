using System.Security.Claims;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Models;
using PanelForge.Application.Features.Account.Queries.GetAccountOverview;
using PanelForge.Application.Features.Account.Queries.GetAccountRoles;
using PanelForge.Application.Features.Account.Queries.GetAccountStatistics;
using PanelForge.Application.Features.Account.Queries.GetLoginHistory;
using PanelForge.Application.Features.Account.Queries.GetMySeries;
using PanelForge.Application.Features.Account.Queries.GetRecentProjects;
using PanelForge.Application.Features.Account.Queries.GetSecurityActivities;

namespace PanelForge.API.Controllers;

/// <summary>
/// Thông tin của chính tài khoản đang đăng nhập, dùng chung cho mọi vai trò. Tài khoản luôn lấy từ token, không nhận userId
/// từ client. Thao tác phiên, mật khẩu và 2FA nằm ở /api/auth. Xem docs/api/account-profile-api.md.
/// </summary>
[ApiController]
[Route("api/account")]
[Authorize]
public class AccountController(ISender sender) : ControllerBase
{
    /// <summary>GET /api/account/me — hồ sơ và tổng quan bảo mật (một lần gọi đủ cho đầu trang và thẻ bảo mật).</summary>
    [HttpGet("me")]
    [ProducesResponseType(typeof(AccountOverviewDto), StatusCodes.Status200OK)]
    public Task<IActionResult> GetOverview(CancellationToken ct)
        => Send(userId => new GetAccountOverviewQuery(userId, CurrentSessionId()), ct);

    /// <summary>GET /api/account/login-history — pageSize tối đa 100; from/to là giờ UTC.</summary>
    [HttpGet("login-history")]
    [ProducesResponseType(typeof(PagedResult<LoginHistoryEntryDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public Task<IActionResult> GetLoginHistory(
        CancellationToken ct, [FromQuery] int page = 1, [FromQuery] int pageSize = 20,
        [FromQuery] bool? success = null, [FromQuery] DateTime? from = null, [FromQuery] DateTime? to = null)
        => Send(userId => new GetLoginHistoryQuery(userId, page, pageSize, success, from, to), ct);

    /// <summary>GET /api/account/security-activities — pageSize tối đa 100.</summary>
    [HttpGet("security-activities")]
    [ProducesResponseType(typeof(PagedResult<SecurityActivityDto>), StatusCodes.Status200OK)]
    public Task<IActionResult> GetSecurityActivities(
        CancellationToken ct, [FromQuery] int page = 1, [FromQuery] int pageSize = 20)
        => Send(userId => new GetSecurityActivitiesQuery(userId, page, pageSize), ct);

    /// <summary>GET /api/account/roles — vai trò hệ thống, theo Studio và theo Series.</summary>
    [HttpGet("roles")]
    [ProducesResponseType(typeof(AccountRolesDto), StatusCodes.Status200OK)]
    public Task<IActionResult> GetRoles(CancellationToken ct)
        => Send(userId => new GetAccountRolesQuery(userId), ct);

    /// <summary>GET /api/account/projects/recent — limit tối đa 50.</summary>
    [HttpGet("projects/recent")]
    [ProducesResponseType(typeof(IReadOnlyList<RecentProjectDto>), StatusCodes.Status200OK)]
    public Task<IActionResult> GetRecentProjects(CancellationToken ct, [FromQuery] int limit = 6)
        => Send(userId => new GetRecentProjectsQuery(userId, limit), ct);

    /// <summary>GET /api/me/series — Series của tôi xuyên Studio, kèm vai và tiến độ phần việc của tôi (CTR-01).</summary>
    [HttpGet("~/api/me/series")]
    [ProducesResponseType(typeof(IReadOnlyList<MySeriesDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public Task<IActionResult> GetMySeries(CancellationToken ct, [FromQuery] Guid? workspaceId = null)
        => Send(userId => new GetMySeriesQuery(userId, workspaceId), ct);

    /// <summary>GET /api/account/statistics — bỏ trống workspaceId = mọi Studio; 403 khi không thuộc Studio đó.</summary>
    [HttpGet("statistics")]
    [ProducesResponseType(typeof(AccountStatisticsDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public Task<IActionResult> GetStatistics(CancellationToken ct, [FromQuery] Guid? workspaceId = null)
        => Send(userId => new GetAccountStatisticsQuery(userId, workspaceId), ct);

    private async Task<IActionResult> Send<T>(Func<Guid, IRequest<Result<T>>> request, CancellationToken ct)
    {
        var sub = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        if (!Guid.TryParse(sub, out var userId))
            return Unauthorized(new { message = "Không xác định được danh tính người dùng." });

        var result = await sender.Send(request(userId), ct);
        if (result.IsSuccess) return Ok(result.Value);

        return StatusCode(result.ErrorCode switch
        {
            ResultErrorCodes.NotFound => StatusCodes.Status404NotFound,
            ResultErrorCodes.Forbidden => StatusCodes.Status403Forbidden,
            _ => StatusCodes.Status400BadRequest
        }, new { message = result.ErrorMessage });
    }

    private Guid? CurrentSessionId() => Guid.TryParse(User.FindFirstValue("session_id"), out var id) ? id : null;
}
