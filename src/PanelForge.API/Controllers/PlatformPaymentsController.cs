using System.Security.Claims;
using PanelForge.Application.Features.Payments.Commands.ApprovePayment;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PanelForge.Application.Common;
using PanelForge.Application.Features.Payments.Commands.UpdatePlatformBankAccount;
using PanelForge.Application.Features.Payments.Models;
using PanelForge.Application.Features.Payments.Queries.ExportPlatformPayments;
using PanelForge.Application.Features.Payments.Queries.GetPlatformBankAccount;
using PanelForge.Application.Features.Payments.Queries.GetPlatformMonthlyRevenue;
using PanelForge.Application.Features.Payments.Queries.GetWorkspacePayments;

namespace PanelForge.API.Controllers;

/// <summary>
/// Sổ mua gói Studio, tài nguyên và cấu hình ngân hàng của nền tảng.
/// </summary>
[ApiController]
[Route("api/platform/payments")]
[Authorize]
public class PlatformPaymentsController : ControllerBase
{
    private readonly IMediator _mediator;

    public PlatformPaymentsController(IMediator mediator) => _mediator = mediator;

    private Guid GetCurrentUserId()
    {
        var claim = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        return Guid.TryParse(claim, out var userId) ? userId : Guid.Empty;
    }

    /// <summary>GET /api/platform/payments — KPI và danh sách giao dịch nền tảng (mọi loại).</summary>
    [HttpGet]
    [Authorize(Roles = "Admin")]
    [ProducesResponseType(typeof(WorkspacePaymentsResponseDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetPayments(
        [FromQuery] string? status,
        [FromQuery] Guid? seriesId,
        [FromQuery] string? search,
        [FromQuery] int pageIndex = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken cancellationToken = default,
        [FromQuery] string? packageType = null,
        [FromQuery] string? type = null,
        [FromQuery] DateTime? from = null,
        [FromQuery] DateTime? to = null)
        => ToActionResult(await _mediator.Send(
            new GetWorkspacePaymentsQuery(null, status, seriesId, search, pageIndex, pageSize, PackageType: type ?? packageType, From: from, To: to), cancellationToken));

    /// <summary>GET /api/platform/payments/monthly?months=12 — doanh thu theo tháng.</summary>
    [HttpGet("monthly")]
    [Authorize(Roles = "Admin")]
    [ProducesResponseType(typeof(IReadOnlyList<PlatformMonthlyRevenueDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetMonthlyRevenue([FromQuery] int months = 12, CancellationToken cancellationToken = default)
        => ToActionResult(await _mediator.Send(new GetPlatformMonthlyRevenueQuery(months), cancellationToken));

    /// <summary>GET /api/platform/payments/export — xuất CSV sổ giao dịch theo bộ lọc.</summary>
    [HttpGet("export")]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> ExportPayments(
        [FromQuery] string? type = null,
        [FromQuery] string? status = null,
        [FromQuery] string? search = null,
        [FromQuery] DateTime? from = null,
        [FromQuery] DateTime? to = null,
        CancellationToken cancellationToken = default)
    {
        var result = await _mediator.Send(new ExportPlatformPaymentsQuery(type, status, search, from, to), cancellationToken);
        if (!result.IsSuccess) return ToError(result);
        return File(result.Value!.Content, "text/csv; charset=utf-8", result.Value.FileName);
    }

    /// <summary>GET /api/platform/payments/bank-account — tài khoản nhận tiền đang dùng và lịch sử thay đổi.</summary>
    [HttpGet("bank-account")]
    [Authorize(Roles = "Admin")]
    [ProducesResponseType(typeof(PlatformBankAccountResponseDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetBankAccount(CancellationToken cancellationToken)
        => ToActionResult(await _mediator.Send(new GetPlatformBankAccountQuery(), cancellationToken));

    /// <summary>PUT /api/platform/payments/bank-account — Admin đổi tài khoản nhận tiền (Q43, Q44), bắt buộc mã 2FA.</summary>
    [HttpPut("bank-account")]
    [Authorize(Roles = "Admin")]
    [ProducesResponseType(typeof(PlatformBankAccountDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> UpdateBankAccount(
        [FromBody] UpdatePlatformBankAccountRequest request,
        CancellationToken cancellationToken)
        => ToActionResult(await _mediator.Send(new UpdatePlatformBankAccountCommand(
            GetCurrentUserId(), request.BankBin, request.BankName, request.AccountNo, request.AccountName, request.TwoFactorCode),
            cancellationToken));

    [HttpPost("{id:guid}/approve")]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> ApproveTopup(Guid id, CancellationToken cancellationToken)
        => ToActionResult(await _mediator.Send(new ApprovePaymentCommand(null, id, GetCurrentUserId()), cancellationToken));

    private IActionResult ToActionResult<T>(Result<T> result) => result.IsSuccess ? Ok(result.Value) : ToError(result);

    private IActionResult ToError<T>(Result<T> result) => result.ErrorCode switch
    {
        ResultErrorCodes.NotFound => NotFound(new { message = result.ErrorMessage, code = result.ErrorCode }),
        ResultErrorCodes.Unauthorized => Unauthorized(new { message = result.ErrorMessage, code = result.ErrorCode }),
        ResultErrorCodes.Forbidden => StatusCode(StatusCodes.Status403Forbidden, new { message = result.ErrorMessage, code = result.ErrorCode }),
        _ => BadRequest(new { message = result.ErrorMessage, code = result.ErrorCode })
    };
}
