using PanelForge.Application.Features.Assignments.Commands.ObjectChangeRequest;
using PanelForge.Application.Features.Assignments.Commands.KeepChangeRequest;
using System.Security.Claims;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PanelForge.API.Common.Attributes;
using PanelForge.Application.Common;
using PanelForge.Application.Features.Assignments.Commands.RejectChangeRequest;
using PanelForge.Application.Features.Assignments.Commands.ReopenChangeRequest;
using PanelForge.Application.Features.Assignments.Commands.ResolveChangeRequest;
using PanelForge.Application.Features.Assignments.Commands.VerifyChangeRequest;
using PanelForge.Application.Features.Assignments.Queries.GetChangeRequestsByChapter;
using PanelForge.Application.Features.Assignments.Models;
using PanelForge.Application.Features.Progress.Queries.GetSeriesProgress;
using PanelForge.Application.Features.Progress.Queries.GetSeriesReviewStats;
using PanelForge.Application.Features.Progress.Queries.GetStageProgressByChapter;
using PanelForge.Domain.Enums;

namespace PanelForge.API.Controllers;

[ApiController]
[Authorize]
public sealed class AssignmentsController : ControllerBase
{
    private readonly IMediator _mediator;

    public AssignmentsController(IMediator mediator) => _mediator = mediator;

    private Guid GetCurrentUserId() =>
        Guid.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var id) ? id : Guid.Empty;

    /// <summary>GET /api/series/{seriesId}/editor/review-stats — tổng quan duyệt theo chương cho Editor (CF3): hàng chờ, yêu cầu sửa, phát hiện nhất quán, quyết định 30 ngày.</summary>
    [HttpGet("api/series/{seriesId:guid}/editor/review-stats")]
    [RequireWorkspaceRole(WorkspaceRole.Editor, WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(SeriesReviewStatsDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetSeriesReviewStats(Guid seriesId, CancellationToken ct)
    {
        var result = await _mediator.Send(new GetSeriesReviewStatsQuery(seriesId), ct);
        return result.IsSuccess ? Ok(result.Value) : Error(result);
    }

    /// <summary>GET /api/chapters/{chapterId}/change-requests?assignmentId=&amp;stageTaskId=&amp;status=&amp;responsibleUserId= (mọi thành viên Workspace).</summary>
    [HttpGet("api/chapters/{chapterId:guid}/change-requests")]
    [RequireWorkspaceRole]
    [ProducesResponseType(typeof(IReadOnlyList<ChangeRequestDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetChangeRequests(
        Guid chapterId, [FromQuery] Guid? assignmentId, [FromQuery] ChangeRequestStatus? status,
        [FromQuery] Guid? responsibleUserId, CancellationToken ct, [FromQuery] Guid? stageTaskId = null)
    {
        var result = await _mediator.Send(
            new GetChangeRequestsByChapterQuery(chapterId, assignmentId, status, responsibleUserId, stageTaskId), ct);
        return result.IsSuccess ? Ok(result.Value) : Error(result);
    }

    /// <summary>POST .../change-requests/{changeRequestId}/resolve — chỉ người chịu trách nhiệm báo đã sửa (Open → Resolved).</summary>
    [HttpPost("api/chapters/{chapterId:guid}/change-requests/{changeRequestId:guid}/resolve")]
    [RequireWorkspaceRole]
    [ProducesResponseType(typeof(ChangeRequestDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> ResolveChangeRequest(
        Guid chapterId, Guid changeRequestId, [FromBody] ResolveChangeRequestRequest? body, CancellationToken ct)
    {
        var result = await _mediator.Send(
            new ResolveChangeRequestCommand(chapterId, changeRequestId, GetCurrentUserId(), body?.Note), ct);
        return result.IsSuccess ? Ok(result.Value) : Error(result);
    }

    /// <summary>POST .../change-requests/{changeRequestId}/verify — Editor/Producer xác minh đã đạt (Resolved → Verified), body tuỳ chọn { comment }.</summary>
    [HttpPost("api/chapters/{chapterId:guid}/change-requests/{changeRequestId:guid}/verify")]
    [RequireWorkspaceRole(WorkspaceRole.Editor, WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(ChangeRequestDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> VerifyChangeRequest(
        Guid chapterId, Guid changeRequestId, [FromBody] ChangeRequestCommentRequest? body, CancellationToken ct)
    {
        var result = await _mediator.Send(
            new VerifyChangeRequestCommand(chapterId, changeRequestId, GetCurrentUserId(), body?.Comment), ct);
        return result.IsSuccess ? Ok(result.Value) : Error(result);
    }

    /// <summary>POST .../change-requests/{changeRequestId}/reopen — Editor/Producer mở lại vì chưa đạt (Resolved → Open), comment bắt buộc.</summary>
    [HttpPost("api/chapters/{chapterId:guid}/change-requests/{changeRequestId:guid}/reopen")]
    [RequireWorkspaceRole(WorkspaceRole.Editor, WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(ChangeRequestDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> ReopenChangeRequest(
        Guid chapterId, Guid changeRequestId, [FromBody] ChangeRequestCommentRequest body, CancellationToken ct)
    {
        var result = await _mediator.Send(
            new ReopenChangeRequestCommand(chapterId, changeRequestId, GetCurrentUserId(), body.Comment), ct);
        return result.IsSuccess ? Ok(result.Value) : Error(result);
    }

    /// <summary>POST .../change-requests/{changeRequestId}/reject — BR-39: người tạo hoặc Producer chấp nhận phản đối, đóng yêu cầu (Open → Rejected), lý do bắt buộc.</summary>
    [HttpPost("api/chapters/{chapterId:guid}/change-requests/{changeRequestId:guid}/reject")]
    [RequireWorkspaceRole]
    [ProducesResponseType(typeof(ChangeRequestDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> RejectChangeRequest(
        Guid chapterId, Guid changeRequestId, [FromBody] ChangeRequestCommentRequest body, CancellationToken ct)
    {
        var result = await _mediator.Send(
            new RejectChangeRequestCommand(chapterId, changeRequestId, GetCurrentUserId(), body.Comment), ct);
        return result.IsSuccess ? Ok(result.Value) : Error(result);
    }

    /// <summary>POST .../change-requests/{changeRequestId}/object — BR-39: người chịu trách nhiệm phản đối yêu cầu sửa (ghi nhận lý do, CR vẫn Open).</summary>
    [HttpPost("api/chapters/{chapterId:guid}/change-requests/{changeRequestId:guid}/object")]
    [RequireWorkspaceRole]
    [ProducesResponseType(typeof(ChangeRequestDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> ObjectChangeRequest(
        Guid chapterId, Guid changeRequestId, [FromBody] ObjectChangeRequestRequest body, CancellationToken ct)
    {
        var reason = body.Reason ?? body.Comment ?? string.Empty;
        var result = await _mediator.Send(
            new ObjectChangeRequestCommand(chapterId, changeRequestId, GetCurrentUserId(), reason), ct);
        return result.IsSuccess ? Ok(result.Value) : Error(result);
    }

    /// <summary>POST .../change-requests/{changeRequestId}/keep — người tạo hoặc Producer bác phản đối, giữ nguyên yêu cầu sửa (CR vẫn Open, lý do bắt buộc).</summary>
    [HttpPost("api/chapters/{chapterId:guid}/change-requests/{changeRequestId:guid}/keep")]
    [RequireWorkspaceRole]
    [ProducesResponseType(typeof(ChangeRequestDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> KeepChangeRequest(
        Guid chapterId, Guid changeRequestId, [FromBody] KeepChangeRequestRequest body, CancellationToken ct)
    {
        var reason = body.Reason ?? body.Comment ?? string.Empty;
        var result = await _mediator.Send(
            new KeepChangeRequestCommand(chapterId, changeRequestId, GetCurrentUserId(), reason), ct);
        return result.IsSuccess ? Ok(result.Value) : Error(result);
    }

    /// <summary>GET /api/chapters/{chapterId}/stage-progress?pageId= — tiến độ theo Panel × Stage của Chapter (mọi thành viên).</summary>
    [HttpGet("api/chapters/{chapterId:guid}/stage-progress")]
    [RequireWorkspaceRole]
    [ProducesResponseType(typeof(IReadOnlyList<StageProgressDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetStageProgress(Guid chapterId, [FromQuery] Guid? pageId, CancellationToken ct)
    {
        var result = await _mediator.Send(new GetStageProgressByChapterQuery(chapterId, pageId), ct);
        return result.IsSuccess ? Ok(result.Value) : Error(result);
    }

    /// <summary>GET /api/series/{seriesId}/progress — tổng hợp tiến độ Series (UC-16): theo stage/panel, khối lượng việc, quá hạn, burndown. Mọi vai trong Series đều xem được bảng phân công (chỉ đọc, Kiên chốt 01/12); chỉ Producer phân công.</summary>
    [HttpGet("api/series/{seriesId:guid}/progress")]
    [RequireWorkspaceRole(WorkspaceRole.Producer, WorkspaceRole.Writer, WorkspaceRole.Artist, WorkspaceRole.Letterer, WorkspaceRole.Editor)]
    [ProducesResponseType(typeof(SeriesProgressDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetSeriesProgress(Guid seriesId, CancellationToken ct)
    {
        var result = await _mediator.Send(new GetSeriesProgressQuery(seriesId), ct);
        return result.IsSuccess ? Ok(result.Value) : Error(result);
    }

    private IActionResult Error<T>(Result<T> result) => result.ErrorCode switch
    {
        ResultErrorCodes.NotFound => NotFound(new { error = result.ErrorMessage }),
        ResultErrorCodes.Conflict => Conflict(new { error = result.ErrorMessage, code = result.ErrorCode }),
        ResultErrorCodes.Forbidden => StatusCode(StatusCodes.Status403Forbidden, new { error = result.ErrorMessage, code = result.ErrorCode }),
        _ => BadRequest(new { error = result.ErrorMessage })
    };
}




public sealed record ObjectChangeRequestRequest(string? Reason, string? Comment = null);

public sealed record KeepChangeRequestRequest(string? Reason, string? Comment = null);
