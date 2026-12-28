using System.Security.Claims;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PanelForge.Application.Common;
using PanelForge.Application.Features.MemberWork.Models;
using PanelForge.Application.Features.MemberWork.Queries.GetMemberOpenWork;
using PanelForge.Application.Features.SeriesWork.Commands.SetWorkSlot;
using PanelForge.Application.Features.SeriesWork.Models;
using PanelForge.Application.Features.SeriesWork.Queries.GetAssignableMembers;
using PanelForge.Application.Features.SeriesWork.Queries.GetWorkSlots;
using PanelForge.Domain.Enums;

namespace PanelForge.API.Controllers;

/// <summary>Plan 41: phân việc theo khe trong Series (thay <c>/series/{id}/members</c>).</summary>
[ApiController]
[Authorize]
[Route("api/series/{seriesId:guid}")]
public sealed class SeriesWorkController(IMediator mediator) : ControllerBase
{
    private Guid CurrentUserId =>
        Guid.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value, out var id) ? id : Guid.Empty;

    /// <summary>Thành viên Studio kèm <c>isEligible</c>/<c>blockedReason</c> cho loại việc. Chỉ Producer.</summary>
    [HttpGet("assignable-members")]
    [ProducesResponseType(typeof(IReadOnlyList<AssignableMemberDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetAssignableMembers(Guid seriesId, [FromQuery] WorkType workType, [FromQuery] Guid? chapterId, CancellationToken ct) =>
        ToResult(await mediator.Send(new GetAssignableMembersQuery(CurrentUserId, seriesId, workType, chapterId), ct));

    [HttpGet("work-slots")]
    [ProducesResponseType(typeof(IReadOnlyList<WorkSlotDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetWorkSlots(Guid seriesId, CancellationToken ct) =>
        ToResult(await mediator.Send(new GetWorkSlotsQuery(CurrentUserId, seriesId), ct));

    /// <summary>Thay cả khe mặc định của một loại việc. Người bị luật xung đột chặn → 409 <c>WORK_CONFLICT</c>.</summary>
    [HttpPut("work-slots/{workType}")]
    [ProducesResponseType(typeof(IReadOnlyList<WorkSlotDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> SetWorkSlot(Guid seriesId, WorkType workType, [FromBody] SetWorkSlotRequest request, CancellationToken ct) =>
        ToResult(await mediator.Send(new SetWorkSlotCommand(CurrentUserId, seriesId, workType, request.UserIds ?? []), ct));

    /// <summary>Việc còn mở của một người trong Series (hộp gỡ người).</summary>
    [HttpGet("members/{userId:guid}/open-work")]
    [ProducesResponseType(typeof(MemberOpenWorkDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetMemberOpenWork(Guid seriesId, Guid userId, CancellationToken ct) =>
        ToResult(await mediator.Send(new GetMemberOpenWorkQuery(CurrentUserId, null, userId, seriesId), ct));

    private IActionResult ToResult<T>(Result<T> result)
    {
        if (result.IsSuccess) return Ok(result.Value);
        var body = new { message = result.ErrorMessage, code = result.ErrorCode, errorDetails = result.ErrorDetails };
        return result.ErrorCode switch
        {
            ResultErrorCodes.Forbidden => StatusCode(StatusCodes.Status403Forbidden, body),
            ResultErrorCodes.NotFound => NotFound(body),
            ResultErrorCodes.WorkConflict or ResultErrorCodes.Conflict => Conflict(body),
            _ => BadRequest(body)
        };
    }
}
