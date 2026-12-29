using System.Security.Claims;
using PanelForge.Application.Features.AiImages.Commands.CreateAiPageDraft;
using PanelForge.Application.Features.AiImages.Commands.CreateAiPatchDraft;
using PanelForge.Application.Features.AiImages.Queries.PageDrafts;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PanelForge.API.Common.Attributes;
using PanelForge.Application.Common;
using PanelForge.Application.Features.AiImages.Commands.AiChapterSubmissions;
using PanelForge.Application.Features.AiImages.Commands.CheckAiImageDraftConsistency;
using PanelForge.Application.Features.Consistency.Models;
using PanelForge.Application.Features.AiImages.Commands.CreateAiImageDraft;
using PanelForge.Application.Features.AiImages.Commands.CreateBibleAiImageDraft;
using PanelForge.Application.Features.AiImages.Commands.UseBibleAiImageDraft;
using PanelForge.Application.Features.AiImages.Queries.ListBibleAiImageDrafts;
using PanelForge.Application.Features.Bible.Models;
using PanelForge.Application.Features.AiImages.Commands.DiscardAiImageDraft;
using PanelForge.Application.Features.AiImages.Commands.DownloadAiImageDraft;
using PanelForge.Application.Features.AiImages.Commands.DownloadAiImageDraftPage;
using PanelForge.Application.Features.AiImages.Commands.ReviewAiPage;
using PanelForge.Application.Features.AiImages.Commands.UseAiImageDraft;
using PanelForge.Application.Features.AiImages.Models;
using PanelForge.Application.Features.AiImages.Queries.GetAiImageDraft;
using PanelForge.Application.Features.AiImages.Queries.GetAiImageDraftImage;
using PanelForge.Application.Features.AiImages.Queries.GetAiImageUsage;
using PanelForge.Application.Features.AiImages.Queries.GetChapterAiReview;
using PanelForge.Application.Features.AiImages.Queries.GetSeriesAiProgress;
using PanelForge.Application.Features.AiImages.Queries.GetPanelAiVersionGraph;
using PanelForge.Domain.Enums;
using PanelForge.Application.Features.AiImages.Queries.ListPanelAiImageDrafts;
using PanelForge.Application.Features.Assets.Models;

namespace PanelForge.API.Controllers;

/// <summary>
/// Nháp ảnh AI theo panel (KE_HOACH_AI_SINH_ANH, TASK-425.5/6/9/11/13). Sinh ảnh là job chạy nền: POST trả 202 + nháp (Queued),
/// client hỏi GET cho tới khi Ready/Failed. Nháp không phải version: chỉ "Dùng" mới tạo version artwork có nguồn AI.
/// </summary>
[ApiController]
[Authorize]
public sealed class AiImageDraftsController : ControllerBase
{
    private readonly IMediator _mediator;

    public AiImageDraftsController(IMediator mediator) => _mediator = mediator;

    [HttpGet("api/chapters/{chapterId:guid}/pages/{pageId:guid}/ai-image-estimate")]
    [RequireWorkspaceRole]
    [ProducesResponseType(typeof(AiPageEstimateDto), 200)]
    [ProducesResponseType(400)]
    [ProducesResponseType(401)]
    [ProducesResponseType(403)]
    [ProducesResponseType(404)]
    public async Task<IActionResult> Estimate(Guid chapterId, Guid pageId, [FromQuery] Guid? stageId,
        CancellationToken ct, [FromQuery] AiImageDraftKind kind = AiImageDraftKind.Page,
        [FromQuery] Guid? panelId = null, [FromQuery] Guid? changeRequestId = null)
    {
        var result = await _mediator.Send(
            new GetAiImageEstimateQuery(chapterId, pageId, stageId ?? Guid.Empty, CurrentUserId, kind, panelId, changeRequestId), ct);
        return result.IsSuccess ? Ok(result.Value) : ToError(result);
    }

    [HttpPost("api/chapters/{chapterId:guid}/pages/{pageId:guid}/ai-image-drafts")]
    [RequireWorkspaceRole]
    [ProducesResponseType(typeof(AiImageDraftDto), 202)]
    [ProducesResponseType(400)]
    [ProducesResponseType(401)]
    [ProducesResponseType(403)]
    [ProducesResponseType(404)]
    [ProducesResponseType(409)]
    [ProducesResponseType(429)]
    [ProducesResponseType(503)]
    public async Task<IActionResult> CreatePage(Guid chapterId, Guid pageId, [FromBody] CreateAiPageDraftRequest body, CancellationToken ct)
    {
        var result = await _mediator.Send(new CreateAiPageDraftCommand(chapterId, pageId, body.StageId, CurrentUserId, body.Instruction), ct);
        return result.IsSuccess ? Accepted(result.Value) : ToError(result);
    }

    [HttpPost("api/chapters/{chapterId:guid}/pages/{pageId:guid}/ai-image-drafts/patch")]
    [RequireWorkspaceRole]
    [ProducesResponseType(typeof(AiImageDraftDto), 202)]
    [ProducesResponseType(400)]
    [ProducesResponseType(401)]
    [ProducesResponseType(403)]
    [ProducesResponseType(404)]
    [ProducesResponseType(409)]
    [ProducesResponseType(429)]
    [ProducesResponseType(503)]
    public async Task<IActionResult> CreatePatch(Guid chapterId, Guid pageId, [FromBody] CreateAiPatchDraftRequest body, CancellationToken ct)
    {
        var result = await _mediator.Send(
            new CreateAiPatchDraftCommand(chapterId, pageId, body.ChangeRequestId, body.PanelId, CurrentUserId), ct);
        return result.IsSuccess ? Accepted(result.Value) : ToError(result);
    }

    [HttpGet("api/chapters/{chapterId:guid}/pages/{pageId:guid}/ai-image-drafts")]
    [RequireWorkspaceRole]
    [ProducesResponseType(typeof(IReadOnlyList<AiImageDraftDto>), 200)]
    [ProducesResponseType(400)]
    [ProducesResponseType(401)]
    [ProducesResponseType(403)]
    [ProducesResponseType(404)]
    public async Task<IActionResult> ListPage(Guid chapterId, Guid pageId, [FromQuery] Guid stageId,
        [FromQuery] bool includeDiscarded, CancellationToken ct)
    {
        var result = await _mediator.Send(new ListPageAiImageDraftsQuery(chapterId, pageId, stageId, CurrentUserId, includeDiscarded), ct);
        return result.IsSuccess ? Ok(result.Value) : ToError(result);
    }

    private Guid CurrentUserId =>
        Guid.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value, out var id) ? id : Guid.Empty;

    /// <summary>
    /// POST /api/series/{seriesId}/panels/{panelId}/ai-image-drafts — xếp job sinh ảnh. Công cụ (Tạo ảnh từ chữ / Lên nét / Tô phẳng)
    /// lấy theo bước người gọi đang giữ; purpose Reference = ảnh tham khảo chỉ xem. 202 + AiImageDraftDto (queuePosition).
    /// </summary>
    [HttpPost("api/series/{seriesId:guid}/panels/{panelId:guid}/ai-image-drafts")]
    [RequireWorkspaceRole]
    [ProducesResponseType(typeof(AiImageDraftDto), StatusCodes.Status202Accepted)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType(400)]
    [ProducesResponseType(401)]
    [ProducesResponseType(404)]
    [ProducesResponseType(409)]
    [ProducesResponseType(503)]
    public async Task<IActionResult> Create(
        [FromRoute] Guid seriesId, [FromRoute] Guid panelId, [FromBody] CreateAiImageDraftRequest? body, CancellationToken ct)
    {
        body ??= new CreateAiImageDraftRequest();
        var result = await _mediator.Send(new CreateAiImageDraftCommand(
            seriesId, panelId, CurrentUserId, body.Purpose, body.BackgroundOnly, body.Instruction,
            EditedPrompt: body.EditedPrompt, UsePreviousPanel: body.UsePreviousPanel, DiscardOldest: body.DiscardOldest), ct);
        return result.IsSuccess ? Accepted(result.Value) : ToError(result);
    }

    /// <summary>
    /// POST /api/series/{seriesId}/panels/{panelId}/ai-image-drafts/preview — xem prompt sẽ dùng (cùng body với tạo nháp), không lưu,
    /// không xếp hàng. editablePrompt là phần sửa được; lockedConstraints do server ghép, không sửa được (TASK-425.15).
    /// </summary>
    [HttpPost("api/series/{seriesId:guid}/panels/{panelId:guid}/ai-image-drafts/preview")]
    [RequireWorkspaceRole]
    [ProducesResponseType(typeof(AiImageDraftDto), StatusCodes.Status200OK)]
    [ProducesResponseType(400)]
    [ProducesResponseType(401)]
    [ProducesResponseType(403)]
    [ProducesResponseType(404)]
    [ProducesResponseType(409)]
    public async Task<IActionResult> Preview(
        [FromRoute] Guid seriesId, [FromRoute] Guid panelId, [FromBody] CreateAiImageDraftRequest? body, CancellationToken ct)
    {
        body ??= new CreateAiImageDraftRequest();
        var result = await _mediator.Send(new CreateAiImageDraftCommand(
            seriesId, panelId, CurrentUserId, body.Purpose, body.BackgroundOnly, body.Instruction,
            EditedPrompt: body.EditedPrompt, UsePreviousPanel: body.UsePreviousPanel, DryRun: true), ct);
        return result.IsSuccess ? Ok(result.Value) : ToError(result);
    }

    /// <summary>
    /// POST /api/series/{seriesId}/ai-image-drafts/batch — sinh nhiều khung một lượt (tối đa 6): mỗi panel một job, kiểm quyền riêng.
    /// 202 + danh sách { panelId, draft | errorCode, error } (một panel lỗi không chặn panel khác).
    /// </summary>
    [HttpPost("api/series/{seriesId:guid}/ai-image-drafts/batch")]
    [RequireWorkspaceRole]
    [ProducesResponseType(typeof(IReadOnlyList<AiImageDraftBatchItemDto>), StatusCodes.Status202Accepted)]
    [ProducesResponseType(400)]
    [ProducesResponseType(401)]
    [ProducesResponseType(403)]
    [ProducesResponseType(404)]
    public async Task<IActionResult> CreateBatch([FromRoute] Guid seriesId, [FromBody] CreateAiImageDraftBatchRequest body, CancellationToken ct)
    {
        var panelIds = body.PanelIds?.Distinct().ToList() ?? [];
        if (panelIds.Count == 0 || panelIds.Count > CreateAiImageDraftBatchRequest.MaxPanels)
            return BadRequest(new { code = ResultErrorCodes.Validation, error = $"panelIds cần 1–{CreateAiImageDraftBatchRequest.MaxPanels} panel." });
        var items = new List<AiImageDraftBatchItemDto>();
        foreach (var panelId in panelIds)
        {
            var r = await _mediator.Send(new CreateAiImageDraftCommand(seriesId, panelId, CurrentUserId, body.Purpose,
                body.BackgroundOnly, body.Instruction, UsePreviousPanel: body.UsePreviousPanel, DiscardOldest: body.DiscardOldest), ct);
            items.Add(new AiImageDraftBatchItemDto(panelId, r.IsSuccess ? r.Value : null, r.ErrorCode, r.ErrorMessage));
        }
        return Accepted(items);
    }

    /// <summary>GET /api/series/{seriesId}/panels/{panelId}/ai-version-graph — dòng version và dòng nháp AI của panel qua các bước (TASK-425.14).</summary>
    [HttpGet("api/series/{seriesId:guid}/panels/{panelId:guid}/ai-version-graph")]
    [RequireWorkspaceRole]
    [ProducesResponseType(typeof(AiVersionGraphDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> VersionGraph([FromRoute] Guid seriesId, [FromRoute] Guid panelId, CancellationToken ct)
    {
        var result = await _mediator.Send(new GetPanelAiVersionGraphQuery(seriesId, panelId, CurrentUserId), ct);
        return result.IsSuccess ? Ok(result.Value) : ToError(result);
    }

    /// <summary>
    /// GET /api/series/{seriesId}/ai-image-usage?from=&amp;to= — bảng chi phí + chỉ số AI sinh ảnh của Series (theo người, công cụ)
    /// và trạng thái quota ảnh. Producer/Editor. Mặc định từ đầu tháng UTC.
    /// </summary>
    [HttpGet("api/series/{seriesId:guid}/ai-image-usage")]
    [RequireWorkspaceRole(WorkspaceRole.Producer, WorkspaceRole.Editor)]
    [ProducesResponseType(typeof(AiImageUsageDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> SeriesUsage([FromRoute] Guid seriesId, [FromQuery] DateTime? from, [FromQuery] DateTime? to, CancellationToken ct)
    {
        var result = await _mediator.Send(new GetAiImageUsageQuery(Guid.Empty, seriesId, CurrentUserId, Utc(from), Utc(to)), ct);
        return result.IsSuccess ? Ok(result.Value) : ToError(result);
    }

    /// <summary>GET /api/workspaces/{workspaceId}/ai-image-usage?from=&amp;to= — như trên cho cả Studio, thêm bảng theo Series. Producer/Editor.</summary>
    [HttpGet("api/workspaces/{workspaceId:guid}/ai-image-usage")]
    [RequireWorkspaceRole(WorkspaceRole.Producer, WorkspaceRole.Editor)]
    [ProducesResponseType(typeof(AiImageUsageDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> WorkspaceUsage([FromRoute] Guid workspaceId, [FromQuery] DateTime? from, [FromQuery] DateTime? to, CancellationToken ct)
    {
        var result = await _mediator.Send(new GetAiImageUsageQuery(workspaceId, null, CurrentUserId, Utc(from), Utc(to)), ct);
        return result.IsSuccess ? Ok(result.Value) : ToError(result);
    }

    /// <summary>GET /api/series/{seriesId}/ai-progress — tiến độ ảnh AI theo chương (panel đã chốt, trang chờ duyệt / trả sửa / đã duyệt). Producer/Editor.</summary>
    [HttpGet("api/series/{seriesId:guid}/ai-progress")]
    [ProducesResponseType(typeof(IReadOnlyList<AiChapterProgressDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> SeriesAiProgress([FromRoute] Guid seriesId, CancellationToken ct)
    {
        var result = await _mediator.Send(new GetSeriesAiProgressQuery(seriesId, CurrentUserId), ct);
        return result.IsSuccess ? Ok(result.Value) : ToError(result);
    }

    /// <summary>GET /api/chapters/{chapterId}/ai-page-reviews — trạng thái ảnh AI và quyết định mới nhất của từng trang (Q45). Producer/Editor.</summary>
    [HttpGet("api/chapters/{chapterId:guid}/ai-page-reviews")]
    [ProducesResponseType(typeof(IReadOnlyList<AiPageReviewStateDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> ChapterAiReview([FromRoute] Guid chapterId, CancellationToken ct)
    {
        var result = await _mediator.Send(new GetChapterAiReviewQuery(chapterId, CurrentUserId), ct);
        return result.IsSuccess ? Ok(result.Value) : ToError(result);
    }

    /// <summary>
    /// POST /api/chapters/{chapterId}/pages/{pageId}/ai-review — Producer duyệt (<c>Approved</c>) hoặc trả sửa (<c>ChangesRequested</c>, cần
    /// <c>note</c>) ảnh AI của trang. 403 nếu người gọi đã sinh/chốt ảnh của trang (BR-06); 409 nếu trang còn panel chưa có ảnh chốt.
    /// </summary>
    [HttpPost("api/chapters/{chapterId:guid}/pages/{pageId:guid}/ai-review")]
    [ProducesResponseType(typeof(AiPageReviewStateDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> ReviewAiPage(
        [FromRoute] Guid chapterId, [FromRoute] Guid pageId, [FromBody] ReviewAiPageRequest body, CancellationToken ct)
    {
        var result = await _mediator.Send(new ReviewAiPageCommand(chapterId, pageId, CurrentUserId, body.Decision, body.Note), ct);
        return result.IsSuccess ? Ok(result.Value) : ToError(result);
    }

    /// <summary>GET /api/chapters/{chapterId}/ai-submission — trạng thái nộp chương ảnh AI (Editing | Submitted | Returned).</summary>
    [HttpGet("api/chapters/{chapterId:guid}/ai-submission")]
    [ProducesResponseType(typeof(AiChapterSubmissionDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> AiSubmission([FromRoute] Guid chapterId, CancellationToken ct)
    {
        var result = await _mediator.Send(new GetAiChapterSubmissionQuery(chapterId, CurrentUserId), ct);
        return result.IsSuccess ? Ok(result.Value) : ToError(result);
    }

    /// <summary>
    /// POST /api/chapters/{chapterId}/ai-submission — Editor nộp cả chương ảnh AI cho Producer. 409 nếu còn trang chưa đủ ảnh, còn ảnh
    /// đang sinh hoặc còn trang bị trả sửa chưa chốt lại.
    /// </summary>
    [HttpPost("api/chapters/{chapterId:guid}/ai-submission")]
    [ProducesResponseType(typeof(AiChapterSubmissionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> SubmitAiChapter([FromRoute] Guid chapterId, CancellationToken ct)
    {
        var result = await _mediator.Send(new SubmitAiChapterCommand(chapterId, CurrentUserId), ct);
        return result.IsSuccess ? Ok(result.Value) : ToError(result);
    }

    /// <summary>POST /api/chapters/{chapterId}/ai-submission/reopen — Editor bấm "Chỉnh sửa" để rút chương đã nộp về sửa ảnh.</summary>
    [HttpPost("api/chapters/{chapterId:guid}/ai-submission/reopen")]
    [ProducesResponseType(typeof(AiChapterSubmissionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> ReopenAiChapter([FromRoute] Guid chapterId, CancellationToken ct)
    {
        var result = await _mediator.Send(new ReopenAiChapterCommand(chapterId, CurrentUserId), ct);
        return result.IsSuccess ? Ok(result.Value) : ToError(result);
    }

    /// <summary>
    /// POST /api/chapters/{chapterId}/ai-review/approve-all — Producer duyệt mọi trang còn chờ của chương đã nộp. 409 nếu còn trang bị trả
    /// sửa / chưa đủ ảnh; 403 nếu người gọi đã sinh hoặc chốt ảnh (BR-06). Sau đó gọi duyệt chương như thường.
    /// </summary>
    [HttpPost("api/chapters/{chapterId:guid}/ai-review/approve-all")]
    [ProducesResponseType(typeof(IReadOnlyList<AiPageReviewStateDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> ApproveAllAiPages([FromRoute] Guid chapterId, CancellationToken ct)
    {
        var result = await _mediator.Send(new ApproveAllAiPagesCommand(chapterId, CurrentUserId), ct);
        return result.IsSuccess ? Ok(result.Value) : ToError(result);
    }

    private static DateTime? Utc(DateTime? d) => d is null ? null : DateTime.SpecifyKind(d.Value.ToUniversalTime(), DateTimeKind.Utc);

    /// <summary>GET /api/series/{seriesId}/panels/{panelId}/ai-image-drafts — nháp của panel, mới nhất trước (includeDiscarded=true để xem cả nháp đã bỏ).</summary>
    [HttpGet("api/series/{seriesId:guid}/panels/{panelId:guid}/ai-image-drafts")]
    [RequireWorkspaceRole]
    [ProducesResponseType(typeof(IReadOnlyList<AiImageDraftDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> List(
        [FromRoute] Guid seriesId, [FromRoute] Guid panelId, [FromQuery] bool includeDiscarded, CancellationToken ct)
    {
        var result = await _mediator.Send(new ListPanelAiImageDraftsQuery(seriesId, panelId, CurrentUserId, includeDiscarded), ct);
        return result.IsSuccess ? Ok(result.Value) : ToError(result);
    }

    /// <summary>GET /api/series/{seriesId}/ai-image-drafts/{draftId} — trạng thái job + vị trí hàng đợi.</summary>
    [HttpGet("api/series/{seriesId:guid}/ai-image-drafts/{draftId:guid}")]
    [RequireWorkspaceRole]
    [ProducesResponseType(typeof(AiImageDraftDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Get([FromRoute] Guid seriesId, [FromRoute] Guid draftId, CancellationToken ct)
    {
        var result = await _mediator.Send(new GetAiImageDraftQuery(seriesId, draftId, CurrentUserId), ct);
        return result.IsSuccess ? Ok(result.Value) : ToError(result);
    }

    /// <summary>
    /// GET /api/series/{seriesId}/ai-image-drafts/{draftId}/image — bản xem WebP để hiển thị (nháp để nộp rộng tối đa 1280px, ảnh tham khảo
    /// 768px). Không phải file gốc, không ghi gì; file gốc lấy qua POST .../download (TASK-425.27).
    /// </summary>
    [HttpGet("api/series/{seriesId:guid}/ai-image-drafts/{draftId:guid}/image")]
    [RequireWorkspaceRole]
    [ProducesResponseType(typeof(FileStreamResult), StatusCodes.Status200OK, "image/webp")]
    public async Task<IActionResult> Image([FromRoute] Guid seriesId, [FromRoute] Guid draftId, CancellationToken ct)
    {
        var result = await _mediator.Send(new GetAiImageDraftImageQuery(seriesId, draftId, CurrentUserId), ct);
        return result.IsSuccess ? File(result.Value!.Content, result.Value.ContentType, result.Value.FileName) : ToError(result);
    }

    /// <summary>
    /// POST /api/series/{seriesId}/ai-image-drafts/{draftId}/download — "Tải PNG gốc": trả file gốc và ghi lượt tải; lần tải lên artwork kế tiếp
    /// của người này ở cùng trang và bước mang nguồn AI (trừ khi khai báo declineDownloadedAi). Chỉ Artist được giao ô, ở mức "Nháp theo bước".
    /// </summary>
    [HttpPost("api/series/{seriesId:guid}/ai-image-drafts/{draftId:guid}/download")]
    [RequireWorkspaceRole]
    [ProducesResponseType(typeof(FileStreamResult), StatusCodes.Status200OK, "image/png", "image/jpeg", "image/webp")]
    public async Task<IActionResult> Download([FromRoute] Guid seriesId, [FromRoute] Guid draftId, CancellationToken ct)
    {
        var result = await _mediator.Send(new DownloadAiImageDraftCommand(seriesId, draftId, CurrentUserId), ct);
        return result.IsSuccess ? File(result.Value!.Content, result.Value.ContentType, result.Value.FileName) : ToError(result);
    }

    /// <summary>
    /// POST /api/series/{seriesId}/pages/{pageId}/ai-image-drafts/download — "Tải cả trang" (TASK-425.35): ZIP ảnh gốc của các nháp theo panel đã chọn
    /// (mỗi panel một nháp, cùng trang), chỉ dành cho Artist được giao ô. Mỗi ảnh ghi nhận như "Tải PNG gốc"; một nháp không tải được → lỗi kèm details.draftId, không ghi gì.
    /// </summary>
    [HttpPost("api/series/{seriesId:guid}/pages/{pageId:guid}/ai-image-drafts/download")]
    [RequireWorkspaceRole]
    [ProducesResponseType(typeof(FileStreamResult), StatusCodes.Status200OK, "application/zip")]
    public async Task<IActionResult> DownloadPage([FromRoute] Guid seriesId, [FromRoute] Guid pageId,
        [FromBody] DownloadAiImageDraftPageRequest body, CancellationToken ct)
    {
        var result = await _mediator.Send(new DownloadAiImageDraftPageCommand(seriesId, pageId, body.DraftIds, CurrentUserId), ct);
        return result.IsSuccess ? File(result.Value!.Content, result.Value.ContentType, result.Value.FileName) : ToError(result);
    }

    /// <summary>POST /api/series/{seriesId}/ai-image-drafts/{draftId}/use — "Dùng": tạo version artwork mới có nguồn AI. 200 + AssetReferenceDto.
    /// Body tuỳ chọn { acceptOutdatedContent }: 409 AI_DRAFT_OUTDATED khi dữ liệu panel đã đổi sau khi sinh (TASK-425.31).</summary>
    [HttpPost("api/series/{seriesId:guid}/ai-image-drafts/{draftId:guid}/use")]
    [RequireWorkspaceRole]
    [ProducesResponseType(typeof(AssetReferenceDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Use([FromRoute] Guid seriesId, [FromRoute] Guid draftId, [FromBody] UseAiImageDraftRequest? body,
        CancellationToken ct)
    {
        var result = await _mediator.Send(new UseAiImageDraftCommand(seriesId, draftId, CurrentUserId, body?.AcceptOutdatedContent ?? false), ct);
        return result.IsSuccess ? Ok(result.Value) : ToError(result);
    }

    /// <summary>
    /// POST /api/series/{seriesId}/bible/entries/{entryId}/ai-image-drafts — Artist xếp job sinh Model Sheet cho mục Bible
    /// (Plan 19 AIIMG-02). 202 + AiImageDraftDto (bibleEntryId).
    /// </summary>
    [HttpPost("api/series/{seriesId:guid}/bible/entries/{entryId:guid}/ai-image-drafts")]
    [RequireWorkspaceRole]
    [ProducesResponseType(typeof(AiImageDraftDto), StatusCodes.Status202Accepted)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(400)]
    [ProducesResponseType(401)]
    [ProducesResponseType(404)]
    [ProducesResponseType(409)]
    [ProducesResponseType(429)]
    [ProducesResponseType(503)]
    public async Task<IActionResult> CreateForBibleEntry(
        [FromRoute] Guid seriesId, [FromRoute] Guid entryId, [FromBody] CreateBibleAiImageDraftRequest? body, CancellationToken ct)
    {
        var result = await _mediator.Send(new CreateBibleAiImageDraftCommand(seriesId, entryId, CurrentUserId, body?.Instruction,
            body?.ParentDraftId, body?.TargetRevisionId), ct);
        return result.IsSuccess ? Accepted(result.Value) : ToError(result);
    }

    /// <summary>GET /api/series/{seriesId}/bible/entries/{entryId}/ai-image-drafts — nháp Model Sheet của mục, mới nhất trước.</summary>
    [HttpGet("api/series/{seriesId:guid}/bible/entries/{entryId:guid}/ai-image-drafts")]
    [RequireWorkspaceRole]
    [ProducesResponseType(typeof(IReadOnlyList<AiImageDraftDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> ListForBibleEntry(
        [FromRoute] Guid seriesId, [FromRoute] Guid entryId, [FromQuery] bool includeDiscarded, CancellationToken ct)
    {
        var result = await _mediator.Send(new ListBibleAiImageDraftsQuery(seriesId, entryId, CurrentUserId, includeDiscarded), ct);
        return result.IsSuccess ? Ok(result.Value) : ToError(result);
    }

    /// <summary>
    /// POST /api/series/{seriesId}/ai-image-drafts/{draftId}/use-in-bible — Artist nộp Model Sheet làm Concept cho bản hiện hành của mục;
    /// Canon do Editor khoá (BR-06). 200 + BibleEntryRevisionDto.
    /// </summary>
    [HttpPost("api/series/{seriesId:guid}/ai-image-drafts/{draftId:guid}/use-in-bible")]
    [RequireWorkspaceRole]
    [ProducesResponseType(typeof(BibleEntryRevisionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [ProducesResponseType(400)]
    [ProducesResponseType(401)]
    [ProducesResponseType(403)]
    [ProducesResponseType(404)]
    public async Task<IActionResult> UseInBible(
        [FromRoute] Guid seriesId, [FromRoute] Guid draftId, [FromBody] UseBibleAiImageDraftRequest? body, CancellationToken ct)
    {
        var result = await _mediator.Send(new UseBibleAiImageDraftCommand(seriesId, draftId, CurrentUserId,
            body?.ExpectedVersionNumber, body?.Note, body?.TargetRevisionId), ct);
        return result.IsSuccess ? Ok(result.Value) : ToError(result);
    }

    /// <summary>POST /api/series/{seriesId}/ai-image-drafts/{draftId}/discard — "Bỏ" nháp hoặc huỷ job còn chờ (người tạo, Producer hoặc Artist đang giữ ô).</summary>
    [HttpPost("api/series/{seriesId:guid}/ai-image-drafts/{draftId:guid}/discard")]
    [RequireWorkspaceRole]
    [ProducesResponseType(typeof(AiImageDraftDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Discard([FromRoute] Guid seriesId, [FromRoute] Guid draftId, CancellationToken ct)
    {
        var result = await _mediator.Send(new DiscardAiImageDraftCommand(seriesId, draftId, CurrentUserId), ct);
        return result.IsSuccess ? Ok(result.Value) : ToError(result);
    }

    /// <summary>
    /// POST /api/series/{seriesId}/ai-image-drafts/{draftId}/regenerate — "Sinh lại kèm yêu cầu": job mới cùng panel/mục đích,
    /// parentDraftId trỏ về nháp gốc (nháp gốc giữ nguyên để so). 202 + AiImageDraftDto.
    /// </summary>
    [HttpPost("api/series/{seriesId:guid}/ai-image-drafts/{draftId:guid}/regenerate")]
    [RequireWorkspaceRole]
    [ProducesResponseType(typeof(AiImageDraftDto), StatusCodes.Status202Accepted)]
    [ProducesResponseType(400)]
    [ProducesResponseType(401)]
    [ProducesResponseType(403)]
    [ProducesResponseType(404)]
    [ProducesResponseType(409)]
    [ProducesResponseType(429)]
    [ProducesResponseType(503)]
    public async Task<IActionResult> Regenerate(
        [FromRoute] Guid seriesId, [FromRoute] Guid draftId, [FromBody] RegenerateAiImageDraftRequest? body, CancellationToken ct)
    {
        var parent = await _mediator.Send(new GetAiImageDraftQuery(seriesId, draftId, CurrentUserId), ct);
        if (!parent.IsSuccess) return ToError(parent);
        if (parent.Value!.BibleEntryId is { } entryId)
        {
            var sheet = await _mediator.Send(new CreateBibleAiImageDraftCommand(seriesId, entryId, CurrentUserId, body?.Instruction, draftId), ct);
            return sheet.IsSuccess ? Accepted(sheet.Value) : ToError(sheet);
        }
        if (parent.Value is { Kind: AiImageDraftKind.Page, ChapterId: { } chapterId, PageId: { } pageId, PipelineStageId: { } stageId })
        {
            if (body?.EditedPrompt != null || body?.UseParentAsReference == true)
                return ToError(Result<AiImageDraftDto>.Failure("Nháp trang chỉ cho sửa lời dặn.", ResultErrorCodes.Validation));
            var page = await _mediator.Send(new CreateAiPageDraftCommand(chapterId, pageId, stageId, CurrentUserId,
                body?.Instruction, draftId), ct);
            return page.IsSuccess ? Accepted(page.Value) : ToError(page);
        }
        if (parent.Value.Kind == AiImageDraftKind.Patch)
        {
            if (body?.EditedPrompt != null || body?.UseParentAsReference == true)
                return ToError(Result<AiImageDraftDto>.Failure("Nháp vá khung chỉ cho sửa lời dặn.", ResultErrorCodes.Validation));
            if (parent.Value is not { ChapterId: { } patchChapterId, PageId: { } patchPageId,
                PatchPanelId: { } patchPanelId, ChangeRequestId: { } changeRequestId })
                return ToError(Result<AiImageDraftDto>.Failure("Nháp vá thiếu thông tin yêu cầu sửa hoặc khung tranh để sinh lại.", ResultErrorCodes.Conflict));
            var patch = await _mediator.Send(new CreateAiPatchDraftCommand(patchChapterId, patchPageId, changeRequestId,
                patchPanelId, CurrentUserId, body?.Instruction, draftId), ct);
            return patch.IsSuccess ? Accepted(patch.Value) : ToError(patch);
        }
        if (parent.Value.PanelId is not { } panelId)
            return ToError(Result<AiImageDraftDto>.Failure("Chưa hỗ trợ sinh lại nháp ảnh cả trang.", ResultErrorCodes.Validation));
        var result = await _mediator.Send(new CreateAiImageDraftCommand(seriesId, panelId, CurrentUserId,
            parent.Value.Purpose, parent.Value.BackgroundOnly, body?.Instruction, draftId, EditedPrompt: body?.EditedPrompt,
            DiscardOldest: body?.DiscardOldest ?? false, UseParentAsReference: body?.UseParentAsReference ?? false), ct);
        return result.IsSuccess ? Accepted(result.Value) : ToError(result);
    }

    /// <summary>
    /// POST /api/series/{seriesId}/ai-image-drafts/{draftId}/check-consistency — Vision so ảnh nháp panel với Model Sheet của các mục
    /// Bible đã dùng để sinh (Plan 19 §6.8). Chỉ cảnh báo: không lưu finding, không chặn "Dùng". Chỉ Editor của Series.
    /// </summary>
    [HttpPost("api/series/{seriesId:guid}/ai-image-drafts/{draftId:guid}/check-consistency")]
    [RequireWorkspaceRole]
    [ProducesResponseType(typeof(ImageConsistencyResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> CheckConsistency([FromRoute] Guid seriesId, [FromRoute] Guid draftId, CancellationToken ct)
    {
        var result = await _mediator.Send(new CheckAiImageDraftConsistencyCommand(seriesId, draftId, CurrentUserId), ct);
        return result.IsSuccess ? Ok(result.Value) : ToError(result);
    }

    private IActionResult ToError<T>(Result<T> result)
    {
        var body = new { code = result.ErrorCode ?? "BAD_REQUEST", error = result.ErrorMessage, details = result.ErrorDetails };
        return result.ErrorCode switch
        {
            ResultErrorCodes.NotFound => NotFound(body),
            ResultErrorCodes.Conflict or ResultErrorCodes.StaleData or ResultErrorCodes.CanonLocked or ResultErrorCodes.PageApproved or ResultErrorCodes.AiSheetMissing or ResultErrorCodes.AiSheetLimit or ResultErrorCodes.AiDraftLimit or ResultErrorCodes.AiDraftOutdated
                or ResultErrorCodes.AiChapterSubmitted or ResultErrorCodes.AiChapterNotSubmitted
                or ResultErrorCodes.AiChapterNotStarted or ResultErrorCodes.PatchBaseRequired
                or ResultErrorCodes.PatchChangeRequestClosed => Conflict(body),
            ResultErrorCodes.Forbidden or ResultErrorCodes.AiDisabled => StatusCode(StatusCodes.Status403Forbidden, body),
            ResultErrorCodes.Unauthorized => Unauthorized(body),
            ResultErrorCodes.AiQuotaExceeded or ResultErrorCodes.AiTokensExhausted or ResultErrorCodes.AiTriesExhausted => StatusCode(StatusCodes.Status429TooManyRequests, body),
            ResultErrorCodes.AiUnavailable or ResultErrorCodes.AiNotConfigured or ResultErrorCodes.AiProvidersUnavailable => StatusCode(StatusCodes.Status503ServiceUnavailable, body),
            _ => BadRequest(body)
        };
    }
}
