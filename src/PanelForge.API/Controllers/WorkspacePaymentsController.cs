using System.Security.Claims;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PanelForge.Application.Common;
using PanelForge.Application.Features.Payments.Models;
using PanelForge.Application.Features.Payments.Queries.GetWorkspacePayments;
using PanelForge.Domain.Enums;

namespace PanelForge.API.Controllers;

/// <summary>
/// Sổ giao dịch mở khoá chương của một Studio, chỉ xem (Producer/Owner hoặc Publisher của Studio).
/// Mọi tiền vào tài khoản nền tảng do Admin cấu hình (Q13); đơn VietQR tự xác nhận qua SePay, Admin đối soát ở PlatformPaymentsController.
/// </summary>
[ApiController]
[Route("api/workspaces/{workspaceId:guid}/payments")]
[Authorize]
public class WorkspacePaymentsController : ControllerBase
{
    private readonly IMediator _mediator;

    public WorkspacePaymentsController(IMediator mediator)
    {
        _mediator = mediator;
    }

    private Guid GetCurrentUserId()
    {
        var claim = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        return Guid.TryParse(claim, out var userId) ? userId : Guid.Empty;
    }

    private bool IsAdmin => User.IsInRole("Admin");

    /// <summary>
    /// GET /api/workspaces/{workspaceId}/payments
    /// Giao dịch VietQR và KPI của Studio: Producer/Owner hoặc Publisher của Studio (BR-32, Q44).
    /// </summary>
    [HttpGet]
    [ProducesResponseType(typeof(WorkspacePaymentsResponseDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetWorkspacePayments(
        [FromRoute] Guid workspaceId,
        [FromQuery] string? status,
        [FromQuery] Guid? seriesId,
        [FromQuery] string? search,
        [FromQuery] int pageIndex = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken cancellationToken = default)
        => IsAdmin ? Forbid() : ToActionResult(await _mediator.Send(
            new GetWorkspacePaymentsQuery(workspaceId, status, seriesId, search, pageIndex, pageSize,
                GetCurrentUserId()),
            cancellationToken));

    private IActionResult ToActionResult<T>(Result<T> result) => result.IsSuccess ? Ok(result.Value) : ToError(result);

    private IActionResult ToError<T>(Result<T> result) => result.ErrorCode switch
    {
        ResultErrorCodes.Forbidden => StatusCode(StatusCodes.Status403Forbidden, new { message = result.ErrorMessage, code = result.ErrorCode }),
        ResultErrorCodes.NotFound => NotFound(new { message = result.ErrorMessage, code = result.ErrorCode }),
        ResultErrorCodes.Unauthorized => Unauthorized(new { message = result.ErrorMessage, code = result.ErrorCode }),
        _ => BadRequest(new { message = result.ErrorMessage, code = result.ErrorCode })
    };
}
