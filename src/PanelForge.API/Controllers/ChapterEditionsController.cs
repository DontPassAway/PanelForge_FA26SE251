using System.Security.Claims;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PanelForge.API.Common.Attributes;
using PanelForge.Application.Common;
using PanelForge.Application.Features.Chapters.Commands.Editions;
using PanelForge.Application.Features.Chapters.Models;
using PanelForge.Application.Features.Chapters.Queries.GetChapterEditions;
using PanelForge.Application.Features.Chapters.Queries.GetEditionPageArt;
using PanelForge.Application.Features.Chapters.Queries.GetEditionPages;
using PanelForge.Application.Features.Chapters.Queries.GetEditionReadiness;
using PanelForge.Application.Features.Chapters.Queries.GetMyEditionTasks;
using PanelForge.Application.Features.Chapters.Queries.GetTranslationWorkspace;
using PanelForge.Application.Features.Translation;
using PanelForge.Domain.Enums;

namespace PanelForge.API.Controllers;

[ApiController]
[Authorize]
public sealed class ChapterEditionsController : ControllerBase
{
    private readonly IMediator _mediator;

    public ChapterEditionsController(IMediator mediator)
    {
        _mediator = mediator;
    }

    private Guid GetCurrentUserId()
    {
        var claim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        return Guid.TryParse(claim, out var userId) ? userId : Guid.Empty;
    }

    private IActionResult ToActionResult<T>(Result<T> result) => result.IsSuccess
        ? Ok(result.Value)
        : result.ErrorCode switch
        {
            ResultErrorCodes.NotFound => NotFound(new { error = result.ErrorMessage }),
            ResultErrorCodes.Forbidden => StatusCode(StatusCodes.Status403Forbidden, new { error = result.ErrorMessage, code = result.ErrorCode }),
            ResultErrorCodes.Conflict or ResultErrorCodes.StaleData or ResultErrorCodes.CanonLocked => Conflict(new { error = result.ErrorMessage, code = result.ErrorCode }),
            TranslationErrors.SourceUnavailable => Conflict(new { error = result.ErrorMessage, code = result.ErrorCode }),
            ResultErrorCodes.AiQuotaExceeded or ResultErrorCodes.AiTokensExhausted => StatusCode(StatusCodes.Status429TooManyRequests, new { error = result.ErrorMessage, code = result.ErrorCode }),
            ResultErrorCodes.AiDisabled => StatusCode(StatusCodes.Status403Forbidden, new { error = result.ErrorMessage, code = result.ErrorCode }),
            TranslationErrors.Unavailable or TranslationErrors.InvalidOutput or ResultErrorCodes.AiUnavailable
                or ResultErrorCodes.AiNotConfigured or ResultErrorCodes.AiProvidersUnavailable =>
                StatusCode(StatusCodes.Status503ServiceUnavailable, new { error = result.ErrorMessage, code = result.ErrorCode }),
            _ => BadRequest(new { error = result.ErrorMessage, code = result.ErrorCode })
        };

    /// <summary>
    /// GET /api/chapters/{chapterId}/editions
    /// Danh sách ấn bản ngôn ngữ của chương (BR-34).
    /// </summary>
    [HttpGet("api/chapters/{chapterId:guid}/editions")]
    [RequireWorkspaceRole]
    [AllowPublisherRead]
    public async Task<IActionResult> GetEditions(Guid chapterId, CancellationToken ct)
    {
        var result = await _mediator.Send(new GetChapterEditionsQuery(chapterId), ct);
        return ToActionResult(result);
    }

    /// <summary>
    /// POST /api/chapters/{chapterId}/editions/{lang}/open — Producer mở ấn bản dịch (rẽ nhánh từ bản gốc đã duyệt khóa)
    /// và có thể giao cho một Letterer của Series.
    /// </summary>
    [HttpPost("api/chapters/{chapterId:guid}/editions/{lang}/open")]
    [RequireWorkspaceRole(WorkspaceRole.Producer)]
    public async Task<IActionResult> OpenEdition(
        Guid chapterId, string lang, [FromBody] OpenEditionRequest req, CancellationToken ct) =>
        ToActionResult(await _mediator.Send(new OpenEditionCommand(chapterId, lang, req.AssigneeUserId, GetCurrentUserId(), req.DueDate), ct));

    /// <summary>
    /// POST /api/chapters/{chapterId}/editions/open — TASK-56.2: Producer mở nhiều ấn bản dịch trong một lần. Tất cả hoặc
    /// không; lỗi trả <c>errors[]</c> theo từng ngôn ngữ.
    /// </summary>
    [HttpPost("api/chapters/{chapterId:guid}/editions/open")]
    [RequireWorkspaceRole(WorkspaceRole.Producer)]
    public async Task<IActionResult> OpenEditions(Guid chapterId, [FromBody] OpenEditionsRequest req, CancellationToken ct)
    {
        var result = await _mediator.Send(new OpenEditionsCommand(chapterId, req.Editions ?? [], GetCurrentUserId()), ct);
        if (result.IsSuccess || result.ErrorDetails is null) return ToActionResult(result);
        var body = new { error = result.ErrorMessage, code = result.ErrorCode, errors = result.ErrorDetails };
        return result.ErrorCode is ResultErrorCodes.Conflict or ResultErrorCodes.StaleData or ResultErrorCodes.CanonLocked ? Conflict(body) : BadRequest(body);
    }
    /// <summary>PUT /api/chapters/{chapterId}/editions/{lang}/assignee — Producer đổi người làm (ấn bản đã mở, đang Draft).</summary>
    [HttpPut("api/chapters/{chapterId:guid}/editions/{lang}/assignee")]
    [RequireWorkspaceRole(WorkspaceRole.Producer)]
    public async Task<IActionResult> AssignEdition(
        Guid chapterId, string lang, [FromBody] AssignEditionRequest req, CancellationToken ct) =>
        ToActionResult(await _mediator.Send(new AssignEditionCommand(chapterId, lang, req.AssigneeUserId, GetCurrentUserId(), req.DueDate), ct));

    /// <summary>
    /// POST /api/chapters/{chapterId}/editions/{lang}/reassign-departed — Producer giao lại ấn bản của người dịch đã rời,
    /// kể cả khi InReview hoặc trang đang chờ duyệt (UHC-P6). pageIds null = cả ấn bản; 409 khi người cũ vẫn trong đội ngũ.
    /// </summary>
    [HttpPost("api/chapters/{chapterId:guid}/editions/{lang}/reassign-departed")]
    [RequireWorkspaceRole(WorkspaceRole.Producer)]
    public async Task<IActionResult> ReassignDepartedTranslator(
        Guid chapterId, string lang, [FromBody] ReassignDepartedTranslatorRequest req, CancellationToken ct) =>
        ToActionResult(await _mediator.Send(new ReassignDepartedTranslatorCommand(
            chapterId, lang, req.AssigneeUserId, GetCurrentUserId(), req.PageIds), ct));

    /// <summary>
    /// GET /api/chapters/{chapterId}/editions/{lang}/workspace — dữ liệu màn dịch / màn thẩm định: từng trang có bóng gốc
    /// (chỉ đọc), lớp bóng bản dịch, cảnh báo tràn chữ; canEdit = người gọi sửa được lúc này.
    /// </summary>
    [HttpGet("api/chapters/{chapterId:guid}/editions/{lang}/workspace")]
    [RequireWorkspaceRole]
    public async Task<IActionResult> GetTranslationWorkspace(Guid chapterId, string lang, CancellationToken ct) =>
        ToActionResult(await _mediator.Send(new GetTranslationWorkspaceQuery(chapterId, lang, GetCurrentUserId()), ct));

    /// <summary>GET /api/chapters/{chapterId}/pages/{pageId}/edition-art — tranh đã duyệt của trang, không có lớp chữ (nền màn dịch).</summary>
    [HttpGet("api/chapters/{chapterId:guid}/pages/{pageId:guid}/edition-art")]
    [RequireWorkspaceRole]
    public async Task<IActionResult> GetEditionPageArt(Guid chapterId, Guid pageId, CancellationToken ct)
    {
        var result = await _mediator.Send(new GetEditionPageArtQuery(chapterId, pageId), ct);
        if (!result.IsSuccess) return ToActionResult(result);
        Response.Headers.CacheControl = "private, max-age=300";
        return File(result.Value!.Content, result.Value.ContentType);
    }

    /// <summary>GET /api/me/edition-tasks — ấn bản dịch đang giao cho tôi (chưa phát hành).</summary>
    [HttpGet("api/me/edition-tasks")]
    public async Task<IActionResult> GetMyEditionTasks(CancellationToken ct) =>
        ToActionResult(await _mediator.Send(new GetMyEditionTasksQuery(GetCurrentUserId()), ct));

    /// <summary>POST /api/pages/{pageId}/translations/{lang}/elements — thêm bóng trên lớp bản dịch (người được giao / Producer).</summary>
    [HttpPost("api/pages/{pageId:guid}/translations/{lang}/elements")]
    [RequireWorkspaceRole]
    public async Task<IActionResult> AddTranslationElement(
        Guid pageId, string lang, [FromBody] UpsertTranslationElementRequest req, CancellationToken ct) =>
        ToActionResult(await _mediator.Send(ToUpsert(pageId, lang, null, req), ct));

    /// <summary>PUT /api/pages/{pageId}/translations/{lang}/elements/{elementId} — sửa toàn bộ trạng thái một bóng (BR-11: expectedVersion).</summary>
    [HttpPut("api/pages/{pageId:guid}/translations/{lang}/elements/{elementId:guid}")]
    [RequireWorkspaceRole]
    public async Task<IActionResult> UpdateTranslationElement(
        Guid pageId, string lang, Guid elementId, [FromBody] UpsertTranslationElementRequest req, CancellationToken ct) =>
        ToActionResult(await _mediator.Send(ToUpsert(pageId, lang, elementId, req), ct));

    /// <summary>DELETE /api/pages/{pageId}/translations/{lang}/elements/{elementId}?expectedVersion= — xóa mềm bóng khỏi lớp bản dịch.</summary>
    [HttpDelete("api/pages/{pageId:guid}/translations/{lang}/elements/{elementId:guid}")]
    [RequireWorkspaceRole]
    public async Task<IActionResult> RemoveTranslationElement(
        Guid pageId, string lang, Guid elementId, [FromQuery] int? expectedVersion, CancellationToken ct) =>
        ToActionResult(await _mediator.Send(
            new RemoveTranslationElementCommand(pageId, lang, elementId, expectedVersion, GetCurrentUserId()), ct));

    private UpsertTranslationElementCommand ToUpsert(Guid pageId, string lang, Guid? elementId, UpsertTranslationElementRequest r) =>
        new(pageId, lang, elementId, r.ElementType, r.X, r.Y, r.Width, r.Height, r.Rotation, r.ZIndex,
            r.Text, r.Style, r.OverflowAckReason, r.ExpectedVersion, GetCurrentUserId(), r.Disposition, r.DispositionReason,
            r.AcceptanceToken, r.Gloss, r.GlossX, r.GlossY);

    /// <summary>
    /// GET /api/chapters/{chapterId}/editions/{lang}/pages
    /// Danh sách tiến độ và trạng thái thẩm định từng trang của ấn bản ngôn ngữ (TASK-10.6).
    /// </summary>
    [HttpGet("api/chapters/{chapterId:guid}/editions/{lang}/pages")]
    [RequireWorkspaceRole]
    public async Task<IActionResult> GetEditionPages(Guid chapterId, string lang, CancellationToken ct) =>
        ToActionResult(await _mediator.Send(new GetEditionPagesQuery(chapterId, lang, GetCurrentUserId()), ct));

    /// <summary>
    /// GET /api/chapters/{chapterId}/editions/readiness — trang nào đã đủ điều kiện dịch (BR-34),
    /// dùng chung cho mọi ngôn ngữ, kể cả khi chưa mở ấn bản.
    /// </summary>
    [HttpGet("api/chapters/{chapterId:guid}/editions/readiness")]
    [RequireWorkspaceRole]
    public async Task<IActionResult> GetEditionReadiness(Guid chapterId, CancellationToken ct) =>
        ToActionResult(await _mediator.Send(new GetEditionReadinessQuery(chapterId), ct));

    /// <summary>
    /// PUT /api/chapters/{chapterId}/editions/{lang}/pages/assignee — Producer chia trang cho nhiều Letterer
    /// (assigneeUserId null = trả về người phụ trách chính). Trang đang chờ duyệt / đã duyệt không đổi được (409).
    /// </summary>
    [HttpPut("api/chapters/{chapterId:guid}/editions/{lang}/pages/assignee")]
    [RequireWorkspaceRole(WorkspaceRole.Producer)]
    public async Task<IActionResult> AssignEditionPages(
        Guid chapterId, string lang, [FromBody] AssignEditionPagesRequest req, CancellationToken ct) =>
        ToActionResult(await _mediator.Send(new AssignEditionPagesCommand(
            chapterId, lang, req.PageIds ?? [], req.AssigneeUserId, GetCurrentUserId()), ct));

    /// <summary>
    /// POST /api/chapters/{chapterId}/editions/{lang}/pages/{pageId}/submit
    /// Letterer nộp bản dịch của một trang sau khi hoàn tất (Gate 2b cuốn chiếu, TASK-10.6).
    /// </summary>
    [HttpPost("api/chapters/{chapterId:guid}/editions/{lang}/pages/{pageId:guid}/submit")]
    [RequireWorkspaceRole(WorkspaceRole.Letterer)]
    public async Task<IActionResult> SubmitPageTranslation(
        Guid chapterId, string lang, Guid pageId, CancellationToken ct) =>
        ToActionResult(await _mediator.Send(new SubmitPageTranslationCommand(chapterId, lang, pageId, GetCurrentUserId()), ct));

    [HttpPost("api/chapters/{chapterId:guid}/editions/{lang}/pages/{pageId:guid}/suggestions/{sourceElementId:guid}")]
    [RequireWorkspaceRole(WorkspaceRole.Letterer)]
    public async Task<IActionResult> SuggestTranslation(
        Guid chapterId, string lang, Guid pageId, Guid sourceElementId, CancellationToken ct)
    {
        var result = await _mediator.Send(
            new AutoTranslateCommand(chapterId, lang, pageId, Guid.NewGuid(), [sourceElementId], GetCurrentUserId()), ct);
        if (!result.IsSuccess) return ToActionResult(result);
        var batch = result.Value!;
        var suggestion = batch.Elements.Single();
        return Ok(new { suggestion.Text, batch.Provider, suggestion.SourceText, suggestion.AcceptanceToken, batch.IsFallbackUsed });
    }

    /// <summary>
    /// POST .../suggestions/{sourceElementId}/sfx — gợi ý AI cho SFX (plan 14 §3.5, TASK-14.9): phiên âm, nghĩa,
    /// 2–3 chữ tương đương kèm vé chấp nhận, chú thích cho phương án giữ gốc. Không ghi bóng dịch.
    /// </summary>
    [HttpPost("api/chapters/{chapterId:guid}/editions/{lang}/pages/{pageId:guid}/suggestions/{sourceElementId:guid}/sfx")]
    [RequireWorkspaceRole(WorkspaceRole.Letterer)]
    public async Task<IActionResult> SuggestSfx(
        Guid chapterId, string lang, Guid pageId, Guid sourceElementId, CancellationToken ct) =>
        ToActionResult(await _mediator.Send(
            new SuggestSfxCommand(chapterId, lang, pageId, sourceElementId, Guid.NewGuid(), GetCurrentUserId()), ct));

    [HttpPost("api/chapters/{chapterId:guid}/editions/{lang}/auto-translate")]
    [RequireWorkspaceRole(WorkspaceRole.Letterer)]
    public async Task<IActionResult> AutoTranslate(
        Guid chapterId, string lang, [FromBody] AutoTranslateRequest request, CancellationToken ct) =>
        ToActionResult(await _mediator.Send(
            new AutoTranslateCommand(chapterId, lang, request.PageId, request.RequestId, request.ElementIds, GetCurrentUserId()), ct));

    /// <summary>
    /// POST /api/chapters/{chapterId}/editions/{lang}/pages/{pageId}/recall
    /// Letterer rút lại trang đã nộp để chỉnh sửa thêm (khi còn ở trạng thái Submitted, TASK-10.6).
    /// </summary>
    [HttpPost("api/chapters/{chapterId:guid}/editions/{lang}/pages/{pageId:guid}/recall")]
    [RequireWorkspaceRole(WorkspaceRole.Letterer)]
    public async Task<IActionResult> RecallPageTranslation(
        Guid chapterId, string lang, Guid pageId, CancellationToken ct) =>
        ToActionResult(await _mediator.Send(new RecallPageTranslationCommand(chapterId, lang, pageId, GetCurrentUserId()), ct));

    /// <summary>
    /// POST /api/chapters/{chapterId}/editions/{lang}/pages/{pageId}/review
    /// Editor thẩm định bản dịch của một trang (Approved hoặc ReworkRequired, TASK-10.6).
    /// </summary>
    [HttpPost("api/chapters/{chapterId:guid}/editions/{lang}/pages/{pageId:guid}/review")]
    [RequireWorkspaceRole(WorkspaceRole.Editor, WorkspaceRole.Producer)]
    public async Task<IActionResult> ReviewPageTranslation(
        Guid chapterId, string lang, Guid pageId, [FromBody] ReviewPageTranslationRequest req, CancellationToken ct) =>
        ToActionResult(await _mediator.Send(new ReviewPageTranslationCommand(
            chapterId, lang, pageId, GetCurrentUserId(), req.Action, req.Note, req.Balloons), ct));

    /// <summary>
    /// POST /api/chapters/{chapterId}/editions/{lang}/review
    /// Editor thẩm định bản dịch (Gate 2b): duyệt hoặc yêu cầu sửa (ChangeRequest).
    /// </summary>
    [HttpPost("api/chapters/{chapterId:guid}/editions/{lang}/review")]
    [RequireWorkspaceRole(WorkspaceRole.Editor, WorkspaceRole.Producer)]
    public async Task<IActionResult> ReviewEdition(
        Guid chapterId, string lang, [FromBody] ReviewEditionRequest req, CancellationToken ct)
    {
        var userId = GetCurrentUserId();
        var result = await _mediator.Send(new ReviewEditionCommand(
            chapterId, lang, userId, req.Action, req.Comment, req.Balloons), ct);
        return ToActionResult(result);
    }

    /// <summary>
    /// POST /api/chapters/{chapterId}/editions/{lang}/approve
    /// Producer nghiệm thu ấn bản dịch (Gate 3b), tạo Snapshot SHA-256.
    /// </summary>
    [HttpPost("api/chapters/{chapterId:guid}/editions/{lang}/approve")]
    [RequireWorkspaceRole(WorkspaceRole.Producer)]
    public async Task<IActionResult> ApproveEdition(
        Guid chapterId, string lang, CancellationToken ct)
    {
        var userId = GetCurrentUserId();
        var result = await _mediator.Send(new ApproveEditionCommand(chapterId, lang, userId), ct);
        return ToActionResult(result);
    }

    /// <summary>
    /// POST /api/chapters/{chapterId}/editions/{lang}/hand-over — Producer bàn giao một ấn bản cho Publisher (IMP-6.1).
    /// Gọi lại khi đã bàn giao trả 200 cùng kết quả; chưa đủ điều kiện trả 409.
    /// </summary>
    [HttpPost("api/chapters/{chapterId:guid}/editions/{lang}/hand-over")]
    [RequireWorkspaceRole(WorkspaceRole.Producer)]
    public async Task<IActionResult> HandOverEdition(Guid chapterId, string lang, CancellationToken ct) =>
        ToActionResult(await _mediator.Send(new HandOverEditionCommand(chapterId, lang, GetCurrentUserId()), ct));

    /// <summary>
    /// POST /api/chapters/{chapterId}/editions/{lang}/send-back — Publisher trả lại ấn bản đã bàn giao, body
    /// <c>{ reason }</c> bắt buộc (IMP-6.2). Thiếu lý do 400; ấn bản chưa bàn giao hoặc đã phát hành 409.
    /// </summary>
    [HttpPost("api/chapters/{chapterId:guid}/editions/{lang}/send-back")]
    [RequireWorkspaceRole(WorkspaceRole.Publisher)]
    public async Task<IActionResult> SendBackEdition(
        Guid chapterId, string lang, [FromBody] SendBackEditionRequest req, CancellationToken ct) =>
        ToActionResult(await _mediator.Send(new SendBackEditionCommand(chapterId, lang, GetCurrentUserId(), req.Reason), ct));

    /// <summary>
    /// POST /api/chapters/{chapterId}/editions/{lang}/publish
    /// Publisher phát hành ấn bản dịch đã nghiệm thu (Approved) (BR-33, D1). Body tùy chọn
    /// <c>{ publishAt }</c>: thời điểm tương lai = hẹn giờ (GAP-01), bỏ trống = ngay.
    /// </summary>
    [HttpPost("api/chapters/{chapterId:guid}/editions/{lang}/publish")]
    [RequireWorkspaceRole(WorkspaceRole.Publisher)]
    public async Task<IActionResult> PublishEdition(
        Guid chapterId, string lang, [FromBody] PublishEditionRequest? req, CancellationToken ct)
    {
        var userId = GetCurrentUserId();
        var result = await _mediator.Send(new PublishEditionCommand(chapterId, lang, userId, req?.PublishAt), ct);
        return ToActionResult(result);
    }

    /// <summary>
    /// POST /api/chapters/{chapterId}/editions/{lang}/schedule — GAP-01: Publisher hẹn giờ phát hành ấn bản dịch
    /// độc lập với chương gốc. Ấn bản chỉ lên Catalog từ <c>publishAt</c>; DTO trả <c>scheduledPublishAt</c>.
    /// </summary>
    [HttpPost("api/chapters/{chapterId:guid}/editions/{lang}/schedule")]
    [RequireWorkspaceRole(WorkspaceRole.Publisher)]
    public async Task<IActionResult> ScheduleEdition(
        Guid chapterId, string lang, [FromBody] ScheduleEditionRequest req, CancellationToken ct)
    {
        if (req.PublishAt.ToUniversalTime() <= DateTime.UtcNow)
            return BadRequest(new { error = "Thời điểm hẹn giờ phải ở tương lai.", code = ResultErrorCodes.Validation });
        return ToActionResult(await _mediator.Send(
            new PublishEditionCommand(chapterId, lang, GetCurrentUserId(), req.PublishAt), ct));
    }

    /// <summary>
    /// DELETE /api/chapters/{chapterId}/editions/{lang}/schedule — GAP-01: hủy hẹn giờ ấn bản dịch chưa tới giờ
    /// (về Approved). POST .../unschedule là bí danh cho client không gửi được DELETE.
    /// </summary>
    [HttpDelete("api/chapters/{chapterId:guid}/editions/{lang}/schedule")]
    [HttpPost("api/chapters/{chapterId:guid}/editions/{lang}/unschedule")]
    [RequireWorkspaceRole(WorkspaceRole.Publisher)]
    public async Task<IActionResult> UnscheduleEdition(Guid chapterId, string lang, CancellationToken ct) =>
        ToActionResult(await _mediator.Send(new UnscheduleEditionCommand(chapterId, lang, GetCurrentUserId()), ct));

    /// <summary>
    /// POST /api/chapters/{chapterId}/editions/{lang}/reopen
    /// Producer mở lại ấn bản về Draft kèm lý do.
    /// </summary>
    [HttpPost("api/chapters/{chapterId:guid}/editions/{lang}/reopen")]
    [RequireWorkspaceRole(WorkspaceRole.Producer)]
    public async Task<IActionResult> ReopenEdition(
        Guid chapterId, string lang, [FromBody] ReopenEditionRequest req, CancellationToken ct)
    {
        var userId = GetCurrentUserId();
        var result = await _mediator.Send(new ReopenEditionCommand(chapterId, lang, userId, req.Reason), ct);
        return ToActionResult(result);
    }
}
