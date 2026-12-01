using PanelForge.Application.Features.Assignments.Commands.ReturnWorkFromReview;
using PanelForge.Application.Features.Assignments.Commands.ObjectChangeRequest;
using PanelForge.Application.Features.Assignments.Commands.KeepChangeRequest;
using System.Security.Claims;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PanelForge.API.Common.Attributes;
using PanelForge.Application.Common;
using PanelForge.Application.Features.Assignments.Commands.ApproveAssignment;
using PanelForge.Application.Features.Assignments.Commands.CreateAssignment;
using PanelForge.Application.Features.Assignments.Commands.CreateBulkAssignment;
using PanelForge.Application.Features.Assignments.Commands.CreateAssignmentPlan;
using PanelForge.Application.Features.Assignments.Queries.GetAssignmentPlanTemplate;
using PanelForge.Application.Features.Assignments.Commands.DeleteAssignment;
using PanelForge.Application.Features.Assignments.Commands.OpenAssignmentReview;
using PanelForge.Application.Features.Assignments.Commands.RejectChangeRequest;
using PanelForge.Application.Features.Assignments.Commands.ReopenChangeRequest;
using PanelForge.Application.Features.Assignments.Commands.RequestAssignmentChanges;
using PanelForge.Application.Features.Assignments.Commands.ResolveChangeRequest;
using PanelForge.Application.Features.Assignments.Commands.ResolveImpactReview;
using PanelForge.Application.Features.Assignments.Commands.StartAssignment;
using PanelForge.Application.Features.Assignments.Commands.SubmitAssignment;
using PanelForge.Application.Features.Assignments.Commands.TransferAssignmentScope;
using PanelForge.Application.Features.Assignments.Commands.UpdateAssignment;
using PanelForge.Application.Features.Assignments.Commands.VerifyChangeRequest;
using PanelForge.Application.Features.Assignments.Queries.GetAssigneeSuggestions;
using PanelForge.Application.Features.Assignments.Queries.GetAssignmentSubmissions;
using PanelForge.Application.Features.Assignments.Queries.GetChangeRequestsByChapter;
using PanelForge.Application.Features.Assignments.Models;
using PanelForge.Application.Features.Assignments.Queries.GetAssignmentsByChapter;
using PanelForge.Application.Features.Assignments.Queries.GetEditorReviewQueue;
using PanelForge.Application.Features.Assignments.Queries.GetMyWorkspaceAssignments;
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

    /// <summary>POST /api/chapters/{chapterId}/assignments — Producer giao việc cho Chapter, Page hoặc Panel (UC-05).</summary>
    [HttpPost("api/chapters/{chapterId:guid}/assignments")]
    [RequireWorkspaceRole(WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(AssignmentDto), StatusCodes.Status201Created)]
    public async Task<IActionResult> Create(
        Guid chapterId, [FromBody] CreateAssignmentRequest body, CancellationToken ct)
    {
        var result = await _mediator.Send(new CreateAssignmentCommand(
            chapterId, GetCurrentUserId(), body.EntityType, body.TargetEntityId, body.PipelineStageId,
            body.AssigneeUserId, body.Brief, body.ReferenceNotes, body.DueDate, body.Priority,
            body.DependsOnAssignmentId, body.DependsOnAssignmentIds), ct);

        return result.IsSuccess
            ? CreatedAtAction(nameof(GetByChapter), new { chapterId }, result.Value)
            : Error(result);
    }

    /// <summary>POST /api/chapters/{chapterId}/assignments/bulk — giao cả chương / dải trang theo granularity của stage; dryRun = xem trước.</summary>
    [HttpPost("api/chapters/{chapterId:guid}/assignments/bulk")]
    [RequireWorkspaceRole(WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(BulkAssignmentResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(BulkAssignmentResultDto), StatusCodes.Status201Created)]
    public async Task<IActionResult> CreateBulk(
        Guid chapterId, [FromBody] CreateBulkAssignmentRequest body, CancellationToken ct)
    {
        var result = await _mediator.Send(new CreateBulkAssignmentCommand(
            chapterId, GetCurrentUserId(), body.PipelineStageId, body.AssigneeUserId, body.Brief, body.PageIds,
            body.ReferenceNotes, body.DueDate, body.Priority, body.DryRun), ct);

        if (!result.IsSuccess) return Error(result);
        return body.DryRun
            ? Ok(result.Value)
            : CreatedAtAction(nameof(GetByChapter), new { chapterId }, result.Value);
    }

    /// <summary>POST /api/chapters/{chapterId}/assignments/plan — giao nhiều stage một lần (all-or-nothing); dryRun = xem trước.</summary>
    [HttpPost("api/chapters/{chapterId:guid}/assignments/plan")]
    [RequireWorkspaceRole(WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(AssignmentPlanResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(AssignmentPlanResultDto), StatusCodes.Status201Created)]
    public async Task<IActionResult> CreatePlan(Guid chapterId, [FromBody] CreateAssignmentPlanRequest body, CancellationToken ct)
    {
        var result = await _mediator.Send(new CreateAssignmentPlanCommand(chapterId, GetCurrentUserId(), body), ct);
        if (!result.IsSuccess) return Error(result);
        return body.DryRun
            ? Ok(result.Value)
            : CreatedAtAction(nameof(GetByChapter), new { chapterId }, result.Value);
    }

    /// <summary>GET /api/chapters/{chapterId}/assignments/plan-template — đội đã giao ở chương gần nhất trước đó của Series.</summary>
    [HttpGet("api/chapters/{chapterId:guid}/assignments/plan-template")]
    [RequireWorkspaceRole(WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(AssignmentPlanTemplateDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> PlanTemplate(Guid chapterId, CancellationToken ct)
    {
        var result = await _mediator.Send(new GetAssignmentPlanTemplateQuery(chapterId), ct);
        return result.IsSuccess ? Ok(result.Value) : Error(result);
    }

    /// <summary>GET /api/chapters/{chapterId}/assignments/assignee-suggestions?pipelineStageId= — ứng viên đã xếp hạng cho stage.</summary>
    [HttpGet("api/chapters/{chapterId:guid}/assignments/assignee-suggestions")]
    [RequireWorkspaceRole(WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(IReadOnlyList<AssigneeSuggestionDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> AssigneeSuggestions(Guid chapterId, [FromQuery] Guid pipelineStageId, CancellationToken ct)
    {
        var result = await _mediator.Send(new GetAssigneeSuggestionsQuery(chapterId, pipelineStageId), ct);
        return result.IsSuccess ? Ok(result.Value) : Error(result);
    }

    /// <summary>GET /api/chapters/{chapterId}/assignments?assigneeUserId=&amp;status= — mọi thành viên Workspace.</summary>
    [HttpGet("api/chapters/{chapterId:guid}/assignments")]
    [RequireWorkspaceRole]
    [ProducesResponseType(typeof(IReadOnlyList<AssignmentDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetByChapter(
        Guid chapterId, [FromQuery] Guid? assigneeUserId, [FromQuery] AssignmentStatus? status, CancellationToken ct)
    {
        var result = await _mediator.Send(new GetAssignmentsByChapterQuery(chapterId, assigneeUserId, status), ct);
        return result.IsSuccess ? Ok(result.Value) : Error(result);
    }

    /// <summary>GET /api/workspaces/{workspaceId}/my-assignments — danh sách việc cá nhân toàn bộ Studio (Cross-Chapter Worklist).</summary>
    [HttpGet("api/workspaces/{workspaceId:guid}/my-assignments")]
    [RequireWorkspaceRole]
    [ProducesResponseType(typeof(IReadOnlyList<WorkspaceAssignmentDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetMyWorkspaceAssignments(
        Guid workspaceId, [FromQuery] AssignmentStatus? status, [FromQuery] Guid? seriesId, CancellationToken ct)
    {
        var result = await _mediator.Send(new GetMyWorkspaceAssignmentsQuery(
            workspaceId, GetCurrentUserId(), status, seriesId), ct);
        return result.IsSuccess ? Ok(result.Value) : Error(result);
    }

    /// <summary>GET /api/series/{seriesId}/editor/review-queue?gate=&amp;status= — Editor xem hàng đợi thẩm định toàn Series (Gate 1 &amp; Gate 2).</summary>
    [HttpGet("api/series/{seriesId:guid}/editor/review-queue")]
    [RequireWorkspaceRole(WorkspaceRole.Editor, WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(IReadOnlyList<EditorReviewQueueItemDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetEditorReviewQueue(
        Guid seriesId, [FromQuery] string? gate, [FromQuery] AssignmentStatus? status, CancellationToken ct)
    {
        var result = await _mediator.Send(
            new GetEditorReviewQueueQuery(seriesId, GetCurrentUserId(), gate, status), ct);
        return result.IsSuccess ? Ok(result.Value) : Error(result);
    }

    /// <summary>GET /api/series/{seriesId}/editor/review-stats — tổng quan duyệt theo chương cho Editor (CF3): hàng chờ, yêu cầu sửa, phát hiện nhất quán, quyết định 30 ngày.</summary>
    [HttpGet("api/series/{seriesId:guid}/editor/review-stats")]
    [RequireWorkspaceRole(WorkspaceRole.Editor, WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(SeriesReviewStatsDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetSeriesReviewStats(Guid seriesId, CancellationToken ct)
    {
        var result = await _mediator.Send(new GetSeriesReviewStatsQuery(seriesId), ct);
        return result.IsSuccess ? Ok(result.Value) : Error(result);
    }

    /// <summary>PUT /api/chapters/{chapterId}/assignments/{assignmentId} — Producer sửa, giao lại, đổi dependency.</summary>
    [HttpPut("api/chapters/{chapterId:guid}/assignments/{assignmentId:guid}")]
    [RequireWorkspaceRole(WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(AssignmentDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Update(
        Guid chapterId, Guid assignmentId, [FromBody] UpdateAssignmentRequest body, CancellationToken ct)
    {
        var result = await _mediator.Send(new UpdateAssignmentCommand(
            chapterId, assignmentId, GetCurrentUserId(), body.Brief, body.ReferenceNotes, body.DueDate,
            body.Priority, body.AssigneeUserId, body.DependsOnAssignmentId, body.DependsOnAssignmentIds), ct);
        return result.IsSuccess ? Ok(result.Value) : Error(result);
    }

    /// <summary>DELETE /api/chapters/{chapterId}/assignments/{assignmentId}?reason= — Producer huỷ Assignment, lý do bắt buộc (UC-05).</summary>
    [HttpDelete("api/chapters/{chapterId:guid}/assignments/{assignmentId:guid}")]
    [RequireWorkspaceRole(WorkspaceRole.Producer)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Delete(Guid chapterId, Guid assignmentId, [FromQuery] string? reason, CancellationToken ct)
    {
        var result = await _mediator.Send(new DeleteAssignmentCommand(chapterId, assignmentId, GetCurrentUserId(), reason), ct);
        return result.IsSuccess ? NoContent() : Error(result);
    }

    /// <summary>
    /// POST .../assignments/{assignmentId}/transfer — Producer chuyển giao trang/khung của việc cả chương (Artist/Letterer) sang
    /// người khác; trả các việc mới tạo. Lý do bắt buộc.
    /// </summary>
    [HttpPost("api/chapters/{chapterId:guid}/assignments/{assignmentId:guid}/transfer")]
    [RequireWorkspaceRole(WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(IReadOnlyList<AssignmentDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> Transfer(
        Guid chapterId, Guid assignmentId, [FromBody] TransferAssignmentScopeRequest body, CancellationToken ct)
    {
        var result = await _mediator.Send(new TransferAssignmentScopeCommand(
            chapterId, assignmentId, GetCurrentUserId(), body.TargetType, body.TargetIds ?? [], body.NewAssigneeUserId,
            body.Reason ?? "", body.Brief, body.DueDate), ct);
        return result.IsSuccess ? Ok(result.Value) : Error(result);
    }

    /// <summary>POST .../assignments/{assignmentId}/impact-review — Editor/Producer quyết giữ kết quả hay làm lại (lý do bắt buộc).</summary>
    [HttpPost("api/chapters/{chapterId:guid}/assignments/{assignmentId:guid}/impact-review")]
    [RequireWorkspaceRole(WorkspaceRole.Editor, WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(AssignmentDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> ResolveImpactReview(
        Guid chapterId, Guid assignmentId, [FromBody] ResolveImpactReviewRequest body, CancellationToken ct)
    {
        var result = await _mediator.Send(new ResolveImpactReviewCommand(
            chapterId, assignmentId, GetCurrentUserId(), body.Decision, body.Reason ?? ""), ct);
        return result.IsSuccess ? Ok(result.Value) : Error(result);
    }

    /// <summary>POST .../assignments/{assignmentId}/start — chỉ người được giao.</summary>
    [HttpPost("api/chapters/{chapterId:guid}/assignments/{assignmentId:guid}/start")]
    [RequireWorkspaceRole]
    [ProducesResponseType(typeof(AssignmentDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Start(Guid chapterId, Guid assignmentId, CancellationToken ct)
    {
        var result = await _mediator.Send(new StartAssignmentCommand(chapterId, assignmentId, GetCurrentUserId()), ct);
        return result.IsSuccess ? Ok(result.Value) : Error(result);
    }

    /// <summary>POST .../assignments/{assignmentId}/submit — chỉ người được giao.</summary>
    [HttpPost("api/chapters/{chapterId:guid}/assignments/{assignmentId:guid}/submit")]
    [RequireWorkspaceRole]
    [ProducesResponseType(typeof(AssignmentDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Submit(Guid chapterId, Guid assignmentId, CancellationToken ct)
    {
        var result = await _mediator.Send(new SubmitAssignmentCommand(chapterId, assignmentId, GetCurrentUserId()), ct);
        return result.IsSuccess ? Ok(result.Value) : Error(result);
    }

    /// <summary>POST .../assignments/{assignmentId}/open-review — Editor/Producer mở việc đã nộp (CF3). Không tự duyệt việc của mình.</summary>
    [HttpPost("api/chapters/{chapterId:guid}/assignments/{assignmentId:guid}/open-review")]
    [RequireWorkspaceRole(WorkspaceRole.Editor, WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(AssignmentDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> OpenReview(Guid chapterId, Guid assignmentId, CancellationToken ct)
    {
        var result = await _mediator.Send(new OpenAssignmentReviewCommand(chapterId, assignmentId, GetCurrentUserId()), ct);
        return result.IsSuccess ? Ok(result.Value) : Error(result);
    }

    /// <summary>POST .../assignments/{assignmentId}/approve — duyệt cổng, mở stage kế tiếp (CF3 bước 6, BR-06, BR-19).</summary>
    [HttpPost("api/chapters/{chapterId:guid}/assignments/{assignmentId:guid}/approve")]
    [RequireWorkspaceRole(WorkspaceRole.Editor, WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(AssignmentDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Approve(
        Guid chapterId, Guid assignmentId, [FromBody] ApproveAssignmentRequest? body, CancellationToken ct)
    {
        var result = await _mediator.Send(
            new ApproveAssignmentCommand(chapterId, assignmentId, GetCurrentUserId(), body?.ExpectedSubmissionId), ct);
        return result.IsSuccess ? Ok(result.Value) : Error(result);
    }

    /// <summary>POST .../assignments/{assignmentId}/request-changes — trả về, comment bắt buộc (CF3 bước 7, BR-06).</summary>
    [HttpPost("api/chapters/{chapterId:guid}/assignments/{assignmentId:guid}/request-changes")]
    [RequireWorkspaceRole(WorkspaceRole.Editor, WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(AssignmentDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> RequestChanges(
        Guid chapterId, Guid assignmentId, [FromBody] RequestAssignmentChangesRequest body, CancellationToken ct)
    {
        var result = await _mediator.Send(
            new RequestAssignmentChangesCommand(
                chapterId, assignmentId, GetCurrentUserId(), body.Comment, body.Changes, body.ExpectedSubmissionId), ct);
        return result.IsSuccess ? Ok(result.Value) : Error(result);
    }

    /// <summary>
    /// POST .../assignments/{reviewAssignmentId}/return-work — từ màn duyệt cả chương (vd 7. Review), trả việc của một trang/khung
    /// về người làm kèm mô tả + vùng khoanh. Body: { targetAssignmentId, description, regionJson?, panelId?, assetReferenceId?, dueDate? }.
    /// </summary>
    [HttpPost("api/chapters/{chapterId:guid}/assignments/{reviewAssignmentId:guid}/return-work")]
    [RequireWorkspaceRole(WorkspaceRole.Editor, WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(ChangeRequestDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> ReturnWorkFromReview(
        Guid chapterId, Guid reviewAssignmentId, [FromBody] ReturnWorkFromReviewRequest body, CancellationToken ct)
    {
        var result = await _mediator.Send(new ReturnWorkFromReviewCommand(
            chapterId, reviewAssignmentId, body.TargetAssignmentId, GetCurrentUserId(), body.Description ?? "",
            body.RegionJson, body.PanelId, body.AssetReferenceId, body.DueDate, body.GroupId, body.Layer), ct);
        return result.IsSuccess ? Ok(result.Value) : Error(result);
    }

    /// <summary>GET .../assignments/{assignmentId}/submissions — lịch sử các lần nộp (mọi thành viên Workspace).</summary>
    [HttpGet("api/chapters/{chapterId:guid}/assignments/{assignmentId:guid}/submissions")]
    [RequireWorkspaceRole]
    [ProducesResponseType(typeof(IReadOnlyList<SubmissionDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetSubmissions(Guid chapterId, Guid assignmentId, CancellationToken ct)
    {
        var result = await _mediator.Send(new GetAssignmentSubmissionsQuery(chapterId, assignmentId), ct);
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

/// <summary>Body trả việc từ màn duyệt cả chương.</summary>
public sealed record ReturnWorkFromReviewRequest(
    Guid TargetAssignmentId, string? Description, string? RegionJson = null, Guid? PanelId = null,
    Guid? AssetReferenceId = null, DateTime? DueDate = null, Guid? GroupId = null,
    ChangeRequestLayer Layer = ChangeRequestLayer.Artwork);

/// <summary>Body chuyển giao trang/khung: <c>targetType</c> = Page | Panel.</summary>
public sealed record TransferAssignmentScopeRequest(
    WorkflowEntityType TargetType, IReadOnlyList<Guid>? TargetIds, Guid NewAssigneeUserId, string? Reason,
    string? Brief = null, DateTime? DueDate = null);

/// <summary>Body quyết định kiểm tra ảnh hưởng: <c>decision</c> = Keep | Rework.</summary>
public sealed record ResolveImpactReviewRequest(ImpactReviewDecision Decision, string? Reason);

public sealed record ObjectChangeRequestRequest(string? Reason, string? Comment = null);

public sealed record KeepChangeRequestRequest(string? Reason, string? Comment = null);
