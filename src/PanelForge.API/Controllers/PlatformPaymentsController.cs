using System.Security.Claims;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PanelForge.Application.Common;
using PanelForge.Application.Features.Payments.Commands.UpdatePlatformBankAccount;
using PanelForge.Application.Features.Payments.Models;
using PanelForge.Application.Features.Payments.Queries.GetPlatformBankAccount;

namespace PanelForge.API.Controllers;

/// <summary>
/// Cấu hình thanh toán cấp nền tảng (BR-32): tài khoản ngân hàng đã liên kết SePay nhận mọi tiền VietQR.
/// Tài khoản ngân hàng Studio tự khai chỉ để hiển thị, không dùng sinh QR. Chỉ Admin.
/// </summary>
[ApiController]
[Route("api/platform/payments")]
[Authorize(Roles = "Admin")]
public class PlatformPaymentsController : ControllerBase
{
    private readonly IMediator _mediator;

    public PlatformPaymentsController(IMediator mediator) => _mediator = mediator;

    private Guid GetCurrentUserId()
    {
        var claim = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        return Guid.TryParse(claim, out var userId) ? userId : Guid.Empty;
    }

    /// <summary>GET /api/platform/payments/bank-account — tài khoản nhận tiền đang dùng và lịch sử thay đổi.</summary>
    [HttpGet("bank-account")]
    [ProducesResponseType(typeof(PlatformBankAccountResponseDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetBankAccount(CancellationToken cancellationToken)
        => ToActionResult(await _mediator.Send(new GetPlatformBankAccountQuery(), cancellationToken));

    /// <summary>PUT /api/platform/payments/bank-account — Admin đổi tài khoản nhận tiền, bắt buộc mã 2FA.</summary>
    [HttpPut("bank-account")]
    [ProducesResponseType(typeof(PlatformBankAccountDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> UpdateBankAccount(
        [FromBody] UpdatePlatformBankAccountRequest request,
        CancellationToken cancellationToken)
        => ToActionResult(await _mediator.Send(new UpdatePlatformBankAccountCommand(
            GetCurrentUserId(), request.BankBin, request.BankName, request.AccountNo, request.AccountName, request.TwoFactorCode),
            cancellationToken));

    private IActionResult ToActionResult<T>(Result<T> result) => result.IsSuccess ? Ok(result.Value) : result.ErrorCode switch
    {
        ResultErrorCodes.NotFound => NotFound(new { message = result.ErrorMessage, code = result.ErrorCode }),
        ResultErrorCodes.Unauthorized => Unauthorized(new { message = result.ErrorMessage, code = result.ErrorCode }),
        ResultErrorCodes.Forbidden => StatusCode(StatusCodes.Status403Forbidden, new { message = result.ErrorMessage, code = result.ErrorCode }),
        _ => BadRequest(new { message = result.ErrorMessage, code = result.ErrorCode })
    };
}
