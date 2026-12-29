using Microsoft.AspNetCore.Mvc.ModelBinding;
using System.Security.Claims;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PanelForge.API.Common.Attributes;
using PanelForge.Application.Common;
using PanelForge.Application.Features.TaskGrid.Commands.AcknowledgeAiMarks;
using PanelForge.Application.Features.TaskGrid.Commands.ClearPanelAiMarks;
using PanelForge.Application.Features.TaskGrid.Queries.GetAiBackgroundQuestions;
using PanelForge.Application.Features.AiImages.Common;
using PanelForge.Application.Features.TaskGrid.Commands.AcknowledgeBalloonCheck;
using PanelForge.Application.Features.TaskGrid.Commands.ApproveStageTask;
using PanelForge.Application.Features.TaskGrid.Commands.AssignStageTaskLots;
using PanelForge.Application.Features.TaskGrid.Commands.ConfirmChapterReview;
using PanelForge.Application.Features.TaskGrid.Commands.GenerateStageTasks;
using PanelForge.Application.Features.TaskGrid.Commands.ReopenStageTask;
using PanelForge.Application.Features.TaskGrid.Commands.RollbackToPencil;
using PanelForge.Application.Features.TaskGrid.Commands.RequestStageTaskChanges;
using PanelForge.Application.Features.TaskGrid.Commands.ResolveStageTaskImpact;
using PanelForge.Application.Features.TaskGrid.Commands.StartStageTask;
using PanelForge.Application.Features.TaskGrid.Commands.UnassignStageTasks;
using PanelForge.Application.Features.TaskGrid.Commands.WithdrawStageTask;
using PanelForge.Application.Features.TaskGrid.Commands.UpdateStageTaskLot;
using PanelForge.Application.Features.TaskGrid.Commands.ClaimStageTaskReview;
using PanelForge.Application.Features.TaskGrid.Commands.SubmitStageTasks;
using PanelForge.Application.Features.TaskGrid.Commands.ApproveStageTasks;
using PanelForge.Application.Features.TaskGrid.Models;
using PanelForge.Application.Features.TaskGrid.Queries.GetAutoAssignPlan;
using PanelForge.Application.Features.TaskGrid.Queries.GetChapterTaskGrid;
using PanelForge.Application.Features.TaskGrid.Queries.GetReworkCandidates;
using PanelForge.Application.Features.TaskGrid.Queries.GetStageTaskSubmissions;
using PanelForge.Application.Features.TaskGrid.Queries.GetMyTaskLots;
using PanelForge.Application.Features.TaskGrid.Queries.GetMyWork;
using PanelForge.Application.Features.TaskGrid.Queries.GetSeriesActiveTasks;
using PanelForge.Application.Features.TaskGrid.Queries.GetTaskGridReviewQueue;
using PanelForge.Application.Features.TaskGrid.Queries.GetUnreviewedAiMarks;
using PanelForge.Application.Features.TaskGrid.Queries.PreviewLotDueChange;
using PanelForge.Domain.Enums;

namespace PanelForge.API.Controllers;

/// <summary>Lưới giao việc V3 (Trang × Công đoạn). Chạy song song với /assignments cũ cho tới Clean Cutover.</summary>
[ApiController]
[Authorize]
[Route("api/chapters/{chapterId:guid}/task-grid")]
public sealed class TaskGridController : ControllerBase
{
    private readonly IMediator _mediator;

    public TaskGridController(IMediator mediator) => _mediator = mediator;

    private Guid CurrentUserId =>
        Guid.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var id) ? id : Guid.Empty;

    /// <summary>GET — lưới của chương: công đoạn (kèm tiền đề theo nhánh), trang, ô, lô.</summary>
    [HttpGet]
    [RequireWorkspaceRole(WorkspaceRole.Producer, WorkspaceRole.Writer, WorkspaceRole.Artist, WorkspaceRole.Letterer, WorkspaceRole.Editor)]
    [ProducesResponseType(typeof(TaskGridDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(Guid chapterId, CancellationToken ct) =>
        ToResult(await _mediator.Send(new GetChapterTaskGridQuery(chapterId), ct));

    /// <summary>POST /generate — Producer sinh các ô còn thiếu (gọi lại an toàn).</summary>
    [HttpPost("generate")]
    [RequireWorkspaceRole(WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(GenerateStageTasksResultDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Generate(Guid chapterId, CancellationToken ct) =>
        ToResult(await _mediator.Send(new GenerateStageTasksCommand(chapterId, CurrentUserId), ct));

    /// <summary>GET /auto-assign-plan — Producer/Editor xem phương án giao các ô chưa giao; không ghi, xác nhận bằng POST /lots.</summary>
    [HttpGet("auto-assign-plan")]
    [RequireWorkspaceRole(WorkspaceRole.Producer, WorkspaceRole.Editor)]
    [ProducesResponseType(typeof(AutoAssignPlanDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> AutoAssignPlan(Guid chapterId, CancellationToken ct) =>
        ToResult(await _mediator.Send(new GetAutoAssignPlanQuery(chapterId), ct));

    /// <summary>POST /lots — Producer/Editor giao ô chưa có người theo lô, tất cả hoặc không; dryRun = chỉ kiểm tra.
    /// reassign = đổi người ô đã giao (Producer; Editor ở công đoạn có cổng duyệt); ô đang làm dở cần confirmStartedWork,
    /// expectedRowVersions và reason (ASG-11). dryRun trả kết quả từng ô.</summary>
    [HttpPost("lots")]
    [RequireWorkspaceRole(WorkspaceRole.Producer, WorkspaceRole.Editor)]
    [ProducesResponseType(typeof(AssignStageTaskLotsResultDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> AssignLots(Guid chapterId, [FromBody] AssignStageTaskLotsRequest body, CancellationToken ct) =>
        ToResult(await _mediator.Send(new AssignStageTaskLotsCommand(
            chapterId, CurrentUserId, body.Lots, body.DryRun, body.Reassign, body.ConfirmStartedWork, body.ExpectedRowVersions,
            body.Reason, body.Note, body.Takeover), ct));

    /// <summary>POST /tasks/{taskId}/start — người nhận bắt đầu ô.</summary>
    [HttpPost("tasks/{taskId:guid}/start")]
    [RequireWorkspaceRole(WorkspaceRole.Producer, WorkspaceRole.Writer, WorkspaceRole.Artist, WorkspaceRole.Letterer, WorkspaceRole.Editor)]
    [ProducesResponseType(typeof(StageTaskDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Start(Guid chapterId, Guid taskId, CancellationToken ct) =>
        ToResult(await _mediator.Send(new StartStageTaskCommand(chapterId, taskId, CurrentUserId), ct));

    /// <summary>POST /tasks/submit — người nhận nộp danh sách ô, tất cả hoặc không.</summary>
    [HttpPost("tasks/submit")]
    [RequireWorkspaceRole(WorkspaceRole.Producer, WorkspaceRole.Writer, WorkspaceRole.Artist, WorkspaceRole.Letterer, WorkspaceRole.Editor)]
    [ProducesResponseType(typeof(IReadOnlyList<StageTaskDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> Submit(Guid chapterId, [FromBody] SubmitStageTasksRequest body, CancellationToken ct) =>
        ToResult(await _mediator.Send(new SubmitStageTasksCommand(chapterId, body.TaskIds, CurrentUserId, body.AiBackgroundAnswers), ct));

    /// <summary>GET /ai-background-questions?taskIds=... — panel cần hỏi "Bản này có giữ nền AI không?" trước khi nộp các ô này
    /// (bước vẽ cuối, panel từng dùng ảnh "chỉ nền" AI; TASK-425.29). Rỗng = không cần hỏi.</summary>
    [HttpGet("ai-background-questions")]
    [RequireWorkspaceRole(WorkspaceRole.Producer, WorkspaceRole.Writer, WorkspaceRole.Artist, WorkspaceRole.Letterer, WorkspaceRole.Editor)]
    [ProducesResponseType(typeof(IReadOnlyList<AiImageProvenanceRules.AiBackgroundQuestion>), StatusCodes.Status200OK)]
    public async Task<IActionResult> AiBackgroundQuestions(Guid chapterId, [FromQuery] Guid[] taskIds, CancellationToken ct) =>
        ToResult(await _mediator.Send(new GetAiBackgroundQuestionsQuery(chapterId, taskIds), ct));

    /// <summary>POST /chapter-review/confirm — Editor hoặc Producer đọc lại cả chương rồi xác nhận duyệt cấp chương (Q42).</summary>
    [HttpPost("chapter-review/confirm")]
    [RequireWorkspaceRole(WorkspaceRole.Editor, WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(StageTaskDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> ConfirmChapterReview(Guid chapterId, CancellationToken ct) =>
        ToResult(await _mediator.Send(new ConfirmChapterReviewCommand(chapterId, CurrentUserId), ct));

    /// <summary>POST /tasks/{taskId}/approve — Editor/Producer duyệt ô (BR-06: khác người làm).</summary>
    [HttpPost("tasks/{taskId:guid}/approve")]
    [RequireWorkspaceRole(WorkspaceRole.Editor, WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(StageTaskDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Approve(Guid chapterId, Guid taskId, [FromBody] ApproveStageTaskRequest body, CancellationToken ct) =>
        ToResult(await _mediator.Send(new ApproveStageTaskCommand(chapterId, taskId, CurrentUserId, body.SubmissionId, body.AcceptCurrentCanvas), ct));

    /// <summary>POST /tasks/approve — Editor/Producer duyệt nhiều ô một lần, tất cả hoặc không (Assign Automation N3).</summary>
    [HttpPost("tasks/approve")]
    [RequireWorkspaceRole(WorkspaceRole.Editor, WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(IReadOnlyList<StageTaskDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> ApproveMany(Guid chapterId, [FromBody] ApproveStageTasksRequest body, CancellationToken ct) =>
        ToResult(await _mediator.Send(new ApproveStageTasksCommand(chapterId, body.TaskIds, CurrentUserId, body.SubmissionIds), ct));

    /// <summary>GET /ai-marks — bản có ảnh AI đã cho qua bước không cổng, chờ Editor xác nhận (Series PassWithMark, TASK-425.22).</summary>
    [HttpGet("ai-marks")]
    [RequireWorkspaceRole(WorkspaceRole.Editor, WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(IReadOnlyList<AiMarkDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> AiMarks(Guid chapterId, CancellationToken ct) =>
        ToResult(await _mediator.Send(new GetUnreviewedAiMarksQuery(chapterId), ct));

    /// <summary>POST /ai-marks/acknowledge — Editor/Producer xác nhận gộp các bản AI, tất cả hoặc không (BR-06: khác người làm).
    /// Cổng duyệt kế tiếp của trang bị chặn tới khi xác nhận xong; bản cần sửa thì mở lại ô (POST /tasks/{taskId}/reopen).</summary>
    [HttpPost("ai-marks/acknowledge")]
    [RequireWorkspaceRole(WorkspaceRole.Editor, WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(IReadOnlyList<Guid>), StatusCodes.Status200OK)]
    public async Task<IActionResult> AcknowledgeAiMarks(Guid chapterId, [FromBody] AcknowledgeAiMarksRequest body, CancellationToken ct) =>
        ToResult(await _mediator.Send(new AcknowledgeAiMarksCommand(chapterId, body.SubmissionIds, CurrentUserId), ct));

    /// <summary>POST /ai-marks/clear-panels — Editor/Producer gỡ dấu tải AI theo từng panel khi duyệt (TASK-425.28), tất cả hoặc không.
    /// Mỗi version gỡ luôn các version trước của cùng panel và bước; ảnh AI dùng nguyên không gỡ được (409); BR-06 (403).</summary>
    [HttpPost("ai-marks/clear-panels")]
    [RequireWorkspaceRole(WorkspaceRole.Editor, WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(IReadOnlyList<Guid>), StatusCodes.Status200OK)]
    public async Task<IActionResult> ClearPanelAiMarks(Guid chapterId, [FromBody] ClearPanelAiMarksRequest body, CancellationToken ct) =>
        ToResult(await _mediator.Send(new ClearPanelAiMarksCommand(chapterId, body.AssetReferenceIds, CurrentUserId), ct));

    /// <summary>POST /tasks/{taskId}/request-changes — Editor/Producer trả ô về ReworkRequired (BR-06).</summary>
    [HttpPost("tasks/{taskId:guid}/request-changes")]
    [RequireWorkspaceRole(WorkspaceRole.Editor, WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(StageTaskDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> RequestChanges(Guid chapterId, Guid taskId, [FromBody] RequestStageTaskChangesRequest body, CancellationToken ct) =>
        ToResult(await _mediator.Send(new RequestStageTaskChangesCommand(chapterId, taskId, CurrentUserId, body.Items, body.Comment, body.Changes,
            ReworkDueDate: body.ReworkDueDate, ReassignToUserId: body.ReassignToUserId, LeaveForProducer: body.LeaveForProducer), ct));

    /// <summary>GET /tasks/{taskId}/rework-candidates?layer= — người nộp đã rời chưa, gợi ý và danh sách người nhận sửa (UHC-08).</summary>
    [HttpGet("tasks/{taskId:guid}/rework-candidates")]
    [RequireWorkspaceRole(WorkspaceRole.Editor, WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(ReworkCandidatesDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> ReworkCandidates(Guid chapterId, Guid taskId, [FromQuery] ChangeRequestLayer? layer, CancellationToken ct) =>
        ToResult(await _mediator.Send(new GetReworkCandidatesQuery(chapterId, taskId, CurrentUserId, layer), ct));

    /// <summary>GET /tasks/{taskId}/submissions — lịch sử lần nộp của ô, mới nhất trước.</summary>
    [HttpGet("tasks/{taskId:guid}/submissions")]
    [RequireWorkspaceRole(WorkspaceRole.Producer, WorkspaceRole.Writer, WorkspaceRole.Artist, WorkspaceRole.Letterer, WorkspaceRole.Editor)]
    [ProducesResponseType(typeof(IReadOnlyList<StageTaskSubmissionDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> Submissions(Guid chapterId, Guid taskId, CancellationToken ct) =>
        ToResult(await _mediator.Send(new GetStageTaskSubmissionsQuery(chapterId, taskId), ct));

    /// <summary>POST /tasks/{taskId}/reopen — Producer/Editor mở lại ô đã duyệt; ô hạ nguồn đã bắt đầu bị gắn cờ lỗi thời.</summary>
    [HttpPost("tasks/{taskId:guid}/reopen")]
    [RequireWorkspaceRole(WorkspaceRole.Editor, WorkspaceRole.Producer)] // REV-09 (Q27): Editor chính, Producer dự phòng
    [ProducesResponseType(typeof(ReopenStageTaskResultDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Reopen(Guid chapterId, Guid taskId, [FromBody] ReopenStageTaskRequest body, CancellationToken ct) =>
        ToResult(await _mediator.Send(new ReopenStageTaskCommand(chapterId, taskId, CurrentUserId, body.Reason, body.PanelIds, body.Items), ct));

    /// <summary>POST /tasks/{taskId}/rollback-to-pencil — Editor/Producer mở lại Pencil đã duyệt khi trang chưa vào duyệt ở công đoạn sau (BR-27.1, TASK-74.1).</summary>
    [HttpPost("tasks/{taskId:guid}/rollback-to-pencil")]
    [RequireWorkspaceRole(WorkspaceRole.Editor, WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(ReopenStageTaskResultDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> RollbackToPencil(Guid chapterId, Guid taskId, [FromBody] ReopenStageTaskRequest body, CancellationToken ct) =>
        ToResult(await _mediator.Send(new RollbackToPencilCommand(chapterId, taskId, CurrentUserId, body.Reason), ct));

    /// <summary>POST /pages/{pageId}/balloon-check/ack — người làm tranh/chữ của trang hoặc Producer gỡ cờ Check Balloon Fit (ART-06).</summary>
    [HttpPost("pages/{pageId:guid}/balloon-check/ack")]
    [RequireWorkspaceRole(WorkspaceRole.Producer, WorkspaceRole.Artist, WorkspaceRole.Letterer)]
    [ProducesResponseType(typeof(BalloonCheckAckDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> AcknowledgeBalloonCheck(Guid chapterId, Guid pageId, [FromBody] AcknowledgeBalloonCheckRequest? body, CancellationToken ct) =>
        ToResult(await _mediator.Send(new AcknowledgeBalloonCheckCommand(chapterId, pageId, CurrentUserId, body?.PanelId), ct));

    /// <summary>POST /tasks/{taskId}/resolve-impact — Producer/Editor xử lý Impact Review (keep / rework).</summary>
    [HttpPost("tasks/{taskId:guid}/resolve-impact")]
    [RequireWorkspaceRole(WorkspaceRole.Producer, WorkspaceRole.Editor)]
    [ProducesResponseType(typeof(StageTaskDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> ResolveImpact(Guid chapterId, Guid taskId, [FromBody] ResolveStageTaskImpactRequest body, CancellationToken ct) =>
        ToResult(await _mediator.Send(new ResolveStageTaskImpactCommand(chapterId, taskId, CurrentUserId, body.Keep), ct));

    /// <summary>GET /lots/{lotId}/due-change-preview — xem trước tác động lên khâu sau khi dời hạn lô.</summary>
    [HttpGet("lots/{lotId:guid}/due-change-preview")]
    [RequireWorkspaceRole(WorkspaceRole.Producer, WorkspaceRole.Editor)]
    [ProducesResponseType(typeof(LotDueChangePreviewDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> PreviewLotDueChange(Guid chapterId, Guid lotId, [FromQuery] DateTime newDueDate, CancellationToken ct) =>
        ToResult(await _mediator.Send(new PreviewLotDueChangeQuery(chapterId, lotId, newDueDate), ct));

    /// <summary>PATCH /lots/{lotId} — Producer/Editor sửa brief / hạn của lô.</summary>
    [HttpPatch("lots/{lotId:guid}")]
    [RequireWorkspaceRole(WorkspaceRole.Producer, WorkspaceRole.Editor)]
    [ProducesResponseType(typeof(StageTaskLotDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> UpdateLot(Guid chapterId, Guid lotId, [FromBody] UpdateStageTaskLotRequest body, CancellationToken ct) =>
        ToResult(await _mediator.Send(new UpdateStageTaskLotCommand(chapterId, lotId, CurrentUserId, body.Brief, body.DueDate, body.ClearDueDate, body.ExpectedRowVersion, body.ShiftDownstream), ct));

    /// <summary>POST /tasks/{taskId}/withdraw — người giữ ô rút bài đã nộp (chỉ khi còn Submitted).</summary>
    [HttpPost("tasks/{taskId:guid}/withdraw")]
    [RequireWorkspaceRole(WorkspaceRole.Producer, WorkspaceRole.Writer, WorkspaceRole.Artist, WorkspaceRole.Letterer, WorkspaceRole.Editor)]
    [ProducesResponseType(typeof(StageTaskDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Withdraw(Guid chapterId, Guid taskId, CancellationToken ct) =>
        ToResult(await _mediator.Send(new WithdrawStageTaskCommand(chapterId, taskId, CurrentUserId), ct));

    /// <summary>POST /tasks/{taskId}/open-review — Editor/Producer nhận duyệt ô (Submitted → UnderReview, BR-06).</summary>
    [HttpPost("tasks/{taskId:guid}/open-review")]
    [RequireWorkspaceRole(WorkspaceRole.Editor, WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(StageTaskDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> OpenReview(Guid chapterId, Guid taskId, CancellationToken ct) =>
        ToResult(await _mediator.Send(new ClaimStageTaskReviewCommand(chapterId, taskId, CurrentUserId, Open: true), ct));

    /// <summary>POST /tasks/{taskId}/release-review — người đang duyệt hoặc Producer trả ô về hàng đợi (UnderReview → Submitted).</summary>
    [HttpPost("tasks/{taskId:guid}/release-review")]
    [RequireWorkspaceRole(WorkspaceRole.Editor, WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(StageTaskDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> ReleaseReview(Guid chapterId, Guid taskId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] ReleaseReviewRequest? body, CancellationToken ct) =>
        ToResult(await _mediator.Send(new ClaimStageTaskReviewCommand(chapterId, taskId, CurrentUserId, Open: false, body?.Reason), ct));

    /// <summary>POST /tasks/unassign — Producer/Editor gỡ người khỏi danh sách ô, tất cả hoặc không.</summary>
    [HttpPost("tasks/unassign")]
    [RequireWorkspaceRole(WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(IReadOnlyList<StageTaskDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> Unassign(Guid chapterId, [FromBody] UnassignStageTasksRequest body, CancellationToken ct) =>
        ToResult(await _mediator.Send(new UnassignStageTasksCommand(chapterId, body.TaskIds, CurrentUserId), ct));

    // ─── Clean Cutover: xuyên chương ───────────────────────────────────────────

    /// <summary>GET /api/workspaces/{workspaceId}/my-task-lots — lô của tôi xuyên chương (thay my-assignments V2).</summary>
    [HttpGet("~/api/workspaces/{workspaceId:guid}/my-task-lots")]
    [RequireWorkspaceRole]
    [ProducesResponseType(typeof(IReadOnlyList<MyTaskLotDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> MyLots(Guid workspaceId, [FromQuery] Guid? seriesId, [FromQuery] bool includeCompleted = true,
        CancellationToken ct = default) =>
        ToResult(await _mediator.Send(new GetMyTaskLotsQuery(workspaceId, CurrentUserId, seriesId, includeCompleted), ct));

    /// <summary>GET /api/workspaces/{workspaceId}/task-grid/review-queue — ô chờ duyệt (thay editor/review-queue V2).</summary>
    /// <summary>UIQ-11q: việc của tôi xuyên mọi Studio (lô được giao + hàng chờ duyệt của Series tôi làm Editor).</summary>
    [HttpGet("~/api/me/work")]
    public async Task<IActionResult> MyWork(CancellationToken ct) =>
        ToResult(await _mediator.Send(new GetMyWorkQuery(CurrentUserId), ct));

    [HttpGet("~/api/workspaces/{workspaceId:guid}/task-grid/review-queue")]
    [RequireWorkspaceRole(WorkspaceRole.Editor, WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(IReadOnlyList<TaskGridReviewItemDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> ReviewQueue(Guid workspaceId, [FromQuery] Guid? seriesId, CancellationToken ct) =>
        ToResult(await _mediator.Send(new GetTaskGridReviewQueueQuery(workspaceId, seriesId), ct));

    /// <summary>GET /api/series/{seriesId}/task-grid/active — danh sách ô việc đang hoạt động của series (AG-16). Mọi vai trong Series xem được (chỉ đọc, Kiên chốt 01/12). `includeApproved=true` thêm ô đã duyệt.</summary>
    [HttpGet("~/api/series/{seriesId:guid}/task-grid/active")]
    [RequireWorkspaceRole(WorkspaceRole.Producer, WorkspaceRole.Writer, WorkspaceRole.Artist, WorkspaceRole.Letterer, WorkspaceRole.Editor)]
    [ProducesResponseType(typeof(IReadOnlyList<SeriesActiveTaskDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> ActiveTasks(Guid seriesId, [FromQuery] bool includeApproved, CancellationToken ct) =>
        ToResult(await _mediator.Send(new GetSeriesActiveTasksQuery(seriesId, includeApproved), ct));

    private IActionResult ToResult<T>(Result<T> result) => result.IsSuccess
        ? Ok(result.Value)
        : result.ErrorCode switch
        {
            ResultErrorCodes.NotFound => NotFound(new { error = result.ErrorMessage }),
            ResultErrorCodes.SubmissionCanvasChanged => Conflict(new { error = result.ErrorMessage, code = result.ErrorCode, details = result.ErrorDetails }),
            ResultErrorCodes.WorkConflict => Conflict(new { error = result.ErrorMessage, code = result.ErrorCode, errorDetails = result.ErrorDetails }),
            ResultErrorCodes.Conflict or ResultErrorCodes.StaleData or ResultErrorCodes.CanonLocked => Conflict(new { error = result.ErrorMessage, code = result.ErrorCode }),
            ResultErrorCodes.Forbidden => StatusCode(StatusCodes.Status403Forbidden, new { error = result.ErrorMessage, code = result.ErrorCode }),
            _ => BadRequest(new { error = result.ErrorMessage })
        };
}
