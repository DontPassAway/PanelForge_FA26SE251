using System.Security.Claims;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PanelForge.Application.Features.Payments.Commands.ApprovePayment;
using PanelForge.Application.Features.Payments.Commands.RejectPayment;
using PanelForge.Application.Features.Payments.Commands.UpdateStudioBankAccount;
using PanelForge.Application.Common;
using PanelForge.Application.Features.Payments.Models;
using PanelForge.Application.Features.Payments.Queries.GetStudioBankAccount;
using PanelForge.Application.Features.Payments.Queries.GetWorkspacePayments;
using PanelForge.Domain.Enums;

namespace PanelForge.API.Controllers;

/// <summary>
/// API giao dịch VietQR của một Studio và tài khoản ngân hàng Studio nhận tiền mở khoá chương (Q52).
/// Producer/Owner cấu hình tài khoản và đối soát tiền vào tài khoản Studio; Publisher của Studio chỉ xem; tiền vào
/// tài khoản nền tảng (nạp Ví, Studio chưa khai tài khoản) do Admin đối soát (Q13, Q44). Quyền theo Studio kiểm tra trong handler
/// vì một người có thể là Publisher ở Studio này và Producer ở Studio khác.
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
    /// Giao dịch VietQR và KPI của Studio: Admin, Producer/Owner hoặc Publisher của Studio (BR-32, Q44, Q52).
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
        => ToActionResult(await _mediator.Send(
            new GetWorkspacePaymentsQuery(workspaceId, status, seriesId, search, pageIndex, pageSize,
                IsAdmin ? null : GetCurrentUserId()),
            cancellationToken));

    /// <summary>
    /// POST /api/workspaces/{workspaceId}/payments/{transactionId}/approve
    /// Đối soát tay giao dịch VietQR: tiền vào tài khoản Studio do Producer/Owner duyệt, vào tài khoản nền tảng do Admin (Q52).
    /// </summary>
    [HttpPost("{transactionId:guid}/approve")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<IActionResult> ApprovePayment(
        [FromRoute] Guid workspaceId,
        [FromRoute] Guid transactionId,
        CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(
            new ApprovePaymentCommand(workspaceId, transactionId, GetCurrentUserId(), IsAdmin),
            cancellationToken);
        return result.IsSuccess ? Ok(new { message = result.Value }) : ToError(result);
    }

    /// <summary>
    /// POST /api/workspaces/{workspaceId}/payments/{transactionId}/reject
    /// Từ chối giao dịch kèm lý do, cùng quyền với duyệt (Q52).
    /// </summary>
    [HttpPost("{transactionId:guid}/reject")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<IActionResult> RejectPayment(
        [FromRoute] Guid workspaceId,
        [FromRoute] Guid transactionId,
        [FromBody] RejectPaymentRequest request,
        CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(
            new RejectPaymentCommand(workspaceId, transactionId, GetCurrentUserId(), request.Reason, IsAdmin),
            cancellationToken);
        return result.IsSuccess ? Ok(new { message = result.Value }) : ToError(result);
    }

    /// <summary>GET /api/workspaces/{workspaceId}/payments/bank-account — tài khoản Studio nhận tiền mở khoá (Q52).</summary>
    [HttpGet("bank-account")]
    [ProducesResponseType(typeof(StudioBankAccountResponseDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetBankAccount([FromRoute] Guid workspaceId, CancellationToken cancellationToken)
        => ToActionResult(await _mediator.Send(new GetStudioBankAccountQuery(GetCurrentUserId(), workspaceId), cancellationToken));

    /// <summary>PUT /api/workspaces/{workspaceId}/payments/bank-account — Producer/Owner đổi tài khoản nhận tiền, bắt buộc 2FA (Q52).</summary>
    [HttpPut("bank-account")]
    [ProducesResponseType(typeof(PlatformBankAccountDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> UpdateBankAccount(
        [FromRoute] Guid workspaceId,
        [FromBody] UpdatePlatformBankAccountRequest request,
        CancellationToken cancellationToken)
        => ToActionResult(await _mediator.Send(new UpdateStudioBankAccountCommand(
            GetCurrentUserId(), workspaceId, request.BankBin, request.BankName, request.AccountNo, request.AccountName,
            request.TwoFactorCode), cancellationToken));

    private IActionResult ToActionResult<T>(Result<T> result) => result.IsSuccess ? Ok(result.Value) : ToError(result);

    private IActionResult ToError<T>(Result<T> result) => result.ErrorCode switch
    {
        ResultErrorCodes.Forbidden => StatusCode(StatusCodes.Status403Forbidden, new { message = result.ErrorMessage, code = result.ErrorCode }),
        ResultErrorCodes.NotFound => NotFound(new { message = result.ErrorMessage, code = result.ErrorCode }),
        ResultErrorCodes.Unauthorized => Unauthorized(new { message = result.ErrorMessage, code = result.ErrorCode }),
        _ => BadRequest(new { message = result.ErrorMessage, code = result.ErrorCode })
    };
}
