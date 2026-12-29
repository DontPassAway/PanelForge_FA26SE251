using PanelForge.Application.Common;
using System.Security.Claims;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PanelForge.Application.Features.Payments.Commands.CreateTopup;
using PanelForge.Application.Features.StudioPlans.Commands.PurchaseStudioPlan;
using PanelForge.Application.Features.StudioPlans.Models;
using PanelForge.Application.Features.StudioResources.Commands.PurchaseStudioResources;
using PanelForge.Application.Features.StudioResources.Models;
using PanelForge.Application.Features.Payments.Commands.ReportTransactionIssue;
using PanelForge.Application.Features.Payments.Commands.UnlockChapter;
using PanelForge.Application.Features.Payments.Commands.VerifyGooglePlayPurchase;
using PanelForge.Application.Features.Payments.Models;
using PanelForge.Application.Features.Payments.Queries.GetMyPurchases;
using PanelForge.Application.Features.Payments.Queries.GetMyWallet;
using PanelForge.Application.Features.Payments.Queries.GetMyWalletOrders;
using PanelForge.Application.Features.Payments.Queries.GetTransactionStatus;

namespace PanelForge.API.Controllers;

/// <summary>
/// API Quản lý Ví độc giả, Mở khóa chương truyện và Nạp tiền VietQR cho Mobile App.
/// </summary>
[ApiController]
[Route("api/wallet")]
[Authorize]
public class WalletController : ControllerBase
{
    private readonly IMediator _mediator;

    public WalletController(IMediator mediator)
    {
        _mediator = mediator;
    }

    private Guid GetCurrentUserId()
    {
        var claim = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        return Guid.TryParse(claim, out var userId) ? userId : Guid.Empty;
    }

    /// <summary>
    /// GET /api/wallet/me
    /// Lấy thông tin số dư ví, danh sách chương đã mở khóa và lịch sử giao dịch.
    /// <c>page</c>/<c>pageSize</c> (mặc định 1/50, tối đa 100) phân trang lịch sử; tổng ở <c>transactionsTotalCount</c>.
    /// </summary>
    [HttpGet("me")]
    [ProducesResponseType(typeof(UserWalletDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetMyWallet(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 50,
        CancellationToken cancellationToken = default)
    {
        var userId = GetCurrentUserId();
        if (userId == Guid.Empty) return Unauthorized(new { message = "Chưa xác thực người dùng." });

        var result = await _mediator.Send(new GetMyWalletQuery(userId, page, pageSize), cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : BadRequest(new { message = result.ErrorMessage });
    }

    /// <summary>
    /// GET /api/wallet/orders
    /// Đơn nạp / hoàn tiền vào Ví của độc giả, mọi trạng thái (Chờ thanh toán / Thành công / Bị từ chối / Hết hạn).
    /// </summary>
    [HttpGet("orders")]
    [ProducesResponseType(typeof(IReadOnlyList<WalletOrderDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetMyOrders(CancellationToken cancellationToken)
    {
        var userId = GetCurrentUserId();
        if (userId == Guid.Empty) return Unauthorized(new { message = "Chưa xác thực người dùng." });

        var result = await _mediator.Send(new GetMyWalletOrdersQuery(userId), cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : BadRequest(new { message = result.ErrorMessage });
    }

    /// <summary>
    /// GET /api/wallet/purchases
    /// Tập đã mua (theo ấn bản ngôn ngữ) của độc giả, mới nhất trước.
    /// </summary>
    [HttpGet("purchases")]
    [ProducesResponseType(typeof(IReadOnlyList<PurchasedEpisodeDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetMyPurchases(CancellationToken cancellationToken)
    {
        var userId = GetCurrentUserId();
        if (userId == Guid.Empty) return Unauthorized(new { message = "Chưa xác thực người dùng." });

        var result = await _mediator.Send(new GetMyPurchasesQuery(userId), cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : BadRequest(new { message = result.ErrorMessage });
    }

    /// <summary>
    /// POST /api/wallet/topup
    /// Tạo yêu cầu nạp tiền vào ví qua VietQR. Trả về mã đơn hàng và link mã QR chuẩn Napas.
    /// </summary>
    [HttpPost("topup")]
    [ProducesResponseType(typeof(TopupResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> CreateTopup([FromBody] TopupRequest request, CancellationToken cancellationToken)
    {
        var userId = GetCurrentUserId();
        if (userId == Guid.Empty) return Unauthorized(new { message = "Chưa xác thực người dùng." });

        var result = await _mediator.Send(new CreateTopupCommand(userId, request), cancellationToken);
        if (result.IsSuccess) return Ok(result.Value);
        return result.ErrorCode switch
        {
            ResultErrorCodes.NotFound or ResultErrorCodes.EditionNotPublished =>
                NotFound(new { message = result.ErrorMessage, code = result.ErrorCode }),
            ResultErrorCodes.Conflict or ResultErrorCodes.StaleData or ResultErrorCodes.CanonLocked or ResultErrorCodes.PriceChanged => Conflict(new { message = result.ErrorMessage, code = result.ErrorCode }),
            _ => BadRequest(new { message = result.ErrorMessage }),
        };
    }

    /// <summary>
    /// POST /api/wallet/unlock-chapter
    /// Mở khóa chương truyện bằng số dư ví (VNĐ).
    /// </summary>
    [HttpPost("unlock-chapter")]
    [ProducesResponseType(typeof(UnlockChapterResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> UnlockChapter([FromBody] UnlockChapterRequest request, CancellationToken cancellationToken)
    {
        var userId = GetCurrentUserId();
        if (userId == Guid.Empty) return Unauthorized(new { message = "Chưa xác thực người dùng." });

        var result = await _mediator.Send(new UnlockChapterCommand(userId, request), cancellationToken);
        if (result.IsSuccess) return Ok(result.Value);
        return result.ErrorCode switch
        {
            ResultErrorCodes.NotFound or ResultErrorCodes.EditionNotPublished =>
                NotFound(new { message = result.ErrorMessage, code = result.ErrorCode }),
            ResultErrorCodes.Conflict or ResultErrorCodes.StaleData or ResultErrorCodes.CanonLocked or ResultErrorCodes.PriceChanged => Conflict(new { message = result.ErrorMessage, code = result.ErrorCode }),
            _ => BadRequest(new { message = result.ErrorMessage }),
        };
    }

    /// <summary>
    /// POST /api/wallet/studio-plans/{id}/purchase
    /// Mua gói Studio bằng số dư Ví (D13): lần đầu cấp quyền tạo Studio, mọi lần cộng tài nguyên của gói vào kho.
    /// Gói mua thêm cần quyền tạo Studio trước (403). Gói mở Studio 0đ đã ngừng cấp (404, Q67).
    /// </summary>
    [HttpPost("studio-plans/{id:guid}/purchase")]
    [ProducesResponseType(typeof(PurchaseStudioPlanResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> PurchaseStudioPlan(
        Guid id, [FromBody] PurchaseStudioPlanRequest request, CancellationToken cancellationToken)
    {
        var userId = GetCurrentUserId();
        if (userId == Guid.Empty) return Unauthorized(new { message = "Chưa xác thực người dùng." });

        var result = await _mediator.Send(new PurchaseStudioPlanCommand(userId, id, request.ExpectedPriceVnd), cancellationToken);
        if (result.IsSuccess) return Ok(result.Value);
        var body = new { message = result.ErrorMessage, code = result.ErrorCode };
        return result.ErrorCode switch
        {
            ResultErrorCodes.Unauthorized => Unauthorized(body),
            ResultErrorCodes.Forbidden => StatusCode(StatusCodes.Status403Forbidden, body),
            ResultErrorCodes.NotFound => NotFound(body),
            ResultErrorCodes.PriceChanged or ResultErrorCodes.AlreadyOwned => Conflict(body),
            _ => BadRequest(body),
        };
    }

    /// <summary>
    /// GET /api/wallet/transactions/{orderCode}/status
    /// Mobile polling kiểm tra trạng thái giao dịch VietQR đã được duyệt hay chưa (yêu cầu đăng nhập; chỉ chủ đơn hoặc Publisher/Admin).
    /// </summary>
    [HttpGet("transactions/{orderCode}/status")]
    [ProducesResponseType(typeof(TransactionStatusDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetTransactionStatus([FromRoute] string orderCode, CancellationToken cancellationToken)
    {
        var userId = GetCurrentUserId();
        if (userId == Guid.Empty) return Unauthorized(new { message = "Chưa xác thực người dùng." });

        var result = await _mediator.Send(new GetTransactionStatusQuery(orderCode, userId), cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : NotFound(new { message = result.ErrorMessage });
    }

    /// <summary>
    /// POST /api/wallet/google-play/verify
    /// Xác thực giao dịch Google Play Billing (In-App Purchase) trên Android CH Play và cộng tiền vào Ví (có chống cộng trùng).
    /// </summary>
    [HttpPost("google-play/verify")]
    [ProducesResponseType(typeof(VerifyGooglePlayPurchaseResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> VerifyGooglePlayPurchase(
        [FromBody] VerifyGooglePlayPurchaseRequest request,
        CancellationToken cancellationToken)
    {
        var userId = GetCurrentUserId();
        if (userId == Guid.Empty) return Unauthorized(new { message = "Chưa xác thực người dùng." });

        var result = await _mediator.Send(
            new VerifyGooglePlayPurchaseCommand(userId, request.ProductId, request.PurchaseToken, request.PackageName),
            cancellationToken);
        if (result.IsSuccess) return Ok(result.Value);
        return result.ErrorCode switch
        {
            ResultErrorCodes.PaymentProviderUnavailable =>
                StatusCode(StatusCodes.Status503ServiceUnavailable, new { message = result.ErrorMessage }),
            ResultErrorCodes.Conflict or ResultErrorCodes.StaleData or ResultErrorCodes.CanonLocked => Conflict(new { message = result.ErrorMessage }),
            _ => BadRequest(new { message = result.ErrorMessage }),
        };
    }

    /// <summary>
    /// POST /api/wallet/transactions/{orderCode}/dispute
    /// Độc giả gửi báo cáo lỗi giao dịch để Admin kiểm tra đối soát.
    /// </summary>
    [HttpPost("transactions/{orderCode}/dispute")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<IActionResult> ReportTransactionIssue(
        [FromRoute] string orderCode,
        [FromBody] ReportTransactionIssueRequest request,
        CancellationToken cancellationToken)
    {
        var userId = GetCurrentUserId();
        if (userId == Guid.Empty) return Unauthorized(new { message = "Chưa xác thực người dùng." });

        var result = await _mediator.Send(
            new ReportTransactionIssueCommand(userId, orderCode, request.Reason),
            cancellationToken);
        return result.IsSuccess ? Ok(new { message = result.Value }) : BadRequest(new { message = result.ErrorMessage });
    }

}
