using System.Security.Claims;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Readership;

namespace PanelForge.API.Controllers;

/// <summary>
/// RDR-04: độc giả đánh giá 1–5 sao cho từng chương (Web + Mobile). Xem điểm không cần đăng nhập; đánh giá thì cần.
/// Tách khỏi <see cref="CatalogController"/> vì controller đó <c>[AllowAnonymous]</c> toàn bộ.
/// </summary>
[ApiController]
[Route("api/catalog/chapters/{chapterId:guid}/rating")]
public sealed class ChapterRatingsController : ControllerBase
{
    private readonly IMediator _mediator;
    private readonly ICurrentUserService _currentUser;

    public ChapterRatingsController(IMediator mediator, ICurrentUserService currentUser)
    {
        _mediator = mediator;
        _currentUser = currentUser;
    }

    /// <summary>GET /api/catalog/chapters/{chapterId}/rating — điểm trung bình, số lượt và đánh giá của tôi (nếu đã đăng nhập).</summary>
    [HttpGet]
    [AllowAnonymous]
    [ProducesResponseType(typeof(ChapterRatingSummaryDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Get([FromRoute] Guid chapterId, CancellationToken ct)
    {
        var result = await _mediator.Send(new GetChapterRatingQuery(chapterId, _currentUser.UserId), ct);
        return result.IsSuccess ? Ok(result.Value) : NotFound(new { message = result.ErrorMessage });
    }

    /// <summary>PUT /api/catalog/chapters/{chapterId}/rating — tạo hoặc sửa đánh giá của người đang đăng nhập.</summary>
    [HttpPut]
    [Authorize]
    [ProducesResponseType(typeof(ChapterRatingSummaryDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Rate([FromRoute] Guid chapterId, [FromBody] RateChapterRequest request, CancellationToken ct)
    {
        var claim = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        if (!Guid.TryParse(claim, out var userId)) return Unauthorized(new { message = "Chưa xác thực người dùng." });

        var result = await _mediator.Send(new RateChapterCommand(chapterId, userId, request.Stars, request.Language), ct);
        if (result.IsSuccess) return Ok(result.Value);
        return result.ErrorCode is ResultErrorCodes.NotFound or ResultErrorCodes.EditionNotPublished
            ? NotFound(new { message = result.ErrorMessage, code = result.ErrorCode })
            : BadRequest(new { message = result.ErrorMessage });
    }
}
