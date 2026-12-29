using System.Security.Claims;
using System.Text.Json.Serialization;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PanelForge.API.Common.Attributes;
using PanelForge.Application.Common;
using PanelForge.Application.Features.Chapters.Commands.FreezeScript;
using PanelForge.Application.Features.Chapters.Models;
using PanelForge.Application.Features.Chapters.Queries.GetChapterStoryboard;
using PanelForge.Application.Features.ScriptComments;
using PanelForge.Application.Features.ScriptLines.Commands.RestoreScriptVersion;
using PanelForge.Application.Features.ScriptLines.Commands.SaveChapterScript;
using PanelForge.Application.Features.ScriptLines.Commands.ScriptWorkingCopy;
using PanelForge.Application.Features.ScriptLines.Models;
using PanelForge.Application.Features.ScriptLines.Queries.GetChapterScriptLines;
using PanelForge.Application.Features.ScriptVersions;
using PanelForge.Domain.Enums;

namespace PanelForge.API.Controllers;

/// <summary>R-BE1: kịch bản, dòng, phiên bản, bản làm việc và góp ý kịch bản của một chương. URL giữ nguyên như khi ở ChaptersController.</summary>
[ApiController]
[Authorize]
public sealed class ChapterScriptController : ControllerBase
{
    private readonly IMediator _mediator;

    public ChapterScriptController(IMediator mediator)
    {
        _mediator = mediator;
    }

    private Guid GetCurrentUserId()
    {
        var claim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        return Guid.TryParse(claim, out var userId) ? userId : Guid.Empty;
    }

    /// <summary>
    /// PUT /api/chapters/{chapterId}/script — SCR-14: lưu cả cây Trang → Panel → dòng của chương trong một request, một transaction.
    /// </summary>
    [HttpPut("api/chapters/{chapterId:guid}/script")]
    [RequireWorkspaceRole(WorkspaceRole.Writer)]
    [ProducesResponseType(typeof(SaveChapterScriptResult), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> SaveChapterScript(
        [FromRoute] Guid chapterId,
        [FromBody] ChapterScriptBody body,
        [FromQuery] string? message,
        CancellationToken cancellationToken) =>
        ToActionResult(await _mediator.Send(
            new SaveChapterScriptCommand(chapterId, GetCurrentUserId(), body, message), cancellationToken));

    /// <summary>
    /// PUT /api/chapters/{chapterId}/script/working-copy — D9c tự động lưu: ghi đè bản nháp của chương (cùng cây như PUT script),
    /// KHÔNG tạo phiên bản. <c>baseVersionId</c> phải là phiên bản mới nhất (lệch → 409). Lưu / gửi duyệt từ trình soạn thảo xoá nháp.
    /// </summary>
    [HttpPut("api/chapters/{chapterId:guid}/script/working-copy")]
    [RequireWorkspaceRole(WorkspaceRole.Writer)]
    [ProducesResponseType(typeof(ScriptWorkingCopySummaryDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> SaveScriptWorkingCopy(
        [FromRoute] Guid chapterId, [FromBody] ScriptWorkingCopyBody body, CancellationToken cancellationToken) =>
        ToActionResult(await _mediator.Send(new SaveScriptWorkingCopyCommand(chapterId, GetCurrentUserId(), body), cancellationToken));

    /// <summary>GET /api/chapters/{chapterId}/script/working-copy — bản nháp tự lưu của chương (204 khi không có).</summary>
    [HttpGet("api/chapters/{chapterId:guid}/script/working-copy")]
    [RequireWorkspaceRole]
    [ProducesResponseType(typeof(ScriptWorkingCopyDraftDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> GetScriptWorkingCopyDraft([FromRoute] Guid chapterId, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new GetScriptWorkingCopyDraftQuery(chapterId, GetCurrentUserId()), cancellationToken);
        return result is { IsSuccess: true, Value: null } ? NoContent() : ToActionResult(result);
    }

    /// <summary>DELETE /api/chapters/{chapterId}/script/working-copy — Writer bỏ bản nháp tự lưu (trả true nếu có nháp bị xoá).</summary>
    [HttpDelete("api/chapters/{chapterId:guid}/script/working-copy")]
    [RequireWorkspaceRole(WorkspaceRole.Writer)]
    [ProducesResponseType(typeof(bool), StatusCodes.Status200OK)]
    public async Task<IActionResult> DiscardScriptWorkingCopy([FromRoute] Guid chapterId, CancellationToken cancellationToken) =>
        ToActionResult(await _mediator.Send(new DiscardScriptWorkingCopyCommand(chapterId, GetCurrentUserId()), cancellationToken));

    /// <summary>
    /// POST /api/chapters/{chapterId}/script/submit — SCR-14: lưu cả kịch bản rồi gửi duyệt trong cùng một transaction.
    /// </summary>
    [HttpPost("api/chapters/{chapterId:guid}/script/submit")]
    [RequireWorkspaceRole(WorkspaceRole.Writer)]
    [ProducesResponseType(typeof(SubmitChapterScriptResult), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> SubmitChapterScript(
        [FromRoute] Guid chapterId,
        [FromBody] ChapterScriptBody body,
        [FromQuery] string? message,
        CancellationToken cancellationToken) =>
        ToActionResult(await _mediator.Send(
            new SubmitChapterScriptCommand(chapterId, GetCurrentUserId(), body, message), cancellationToken));

    /// <summary>GET /api/chapters/{chapterId}/script-lines — toàn bộ dòng kịch bản của chương theo thứ tự (TASK-74.4, thay GET scenes/{id}).</summary>
    [HttpGet("api/chapters/{chapterId:guid}/script-lines")]
    [RequireWorkspaceRole]
    [ProducesResponseType(typeof(IReadOnlyList<ChapterScriptLineDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetChapterScriptLines([FromRoute] Guid chapterId, CancellationToken cancellationToken) =>
        ToActionResult(await _mediator.Send(new GetChapterScriptLinesQuery(chapterId, GetCurrentUserId()), cancellationToken));

    /// <summary>
    /// GET /api/chapters/{chapterId}/storyboard — MIG-10: kịch bản liên kết (trang, panel, dòng, mục Bible theo panel, dấu mốc tuyến).
    /// GY-1: Writer đọc bản sống, vai khác đọc bản gửi gần nhất (chưa gửi → 409), sau Gate 1 mọi vai đọc bản khoá.
    /// </summary>
    [HttpGet("api/chapters/{chapterId:guid}/storyboard")]
    [RequireWorkspaceRole]
    [ProducesResponseType(typeof(ChapterStoryboardDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetChapterStoryboard([FromRoute] Guid chapterId, CancellationToken cancellationToken) =>
        ToActionResult(await _mediator.Send(new GetChapterStoryboardQuery(chapterId, GetCurrentUserId()), cancellationToken));

    /// <summary>GET /api/chapters/{chapterId}/script-versions — phiên bản kịch bản (lưu = commit, gửi duyệt = push), mới nhất trước.</summary>
    [HttpGet("api/chapters/{chapterId:guid}/script-versions")]
    [RequireWorkspaceRole]
    [ProducesResponseType(typeof(IReadOnlyList<ScriptVersionSummaryDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetScriptVersions([FromRoute] Guid chapterId, CancellationToken cancellationToken) =>
        ToActionResult(await _mediator.Send(new GetScriptVersionsQuery(chapterId, GetCurrentUserId()), cancellationToken));

    /// <summary>GET /api/chapters/{chapterId}/script-versions/working-copy — kịch bản hiện tại (chưa commit) dạng hàng để so sánh.</summary>
    [HttpGet("api/chapters/{chapterId:guid}/script-versions/working-copy")]
    [RequireWorkspaceRole]
    [ProducesResponseType(typeof(ScriptWorkingCopyDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetScriptWorkingCopy([FromRoute] Guid chapterId, CancellationToken cancellationToken) =>
        ToActionResult(await _mediator.Send(new GetScriptWorkingCopyQuery(chapterId, GetCurrentUserId()), cancellationToken));

    /// <summary>GET /api/chapters/{chapterId}/script-versions/{versionId} — một phiên bản kèm các hàng kịch bản.</summary>
    [HttpGet("api/chapters/{chapterId:guid}/script-versions/{versionId:guid}")]
    [RequireWorkspaceRole]
    [ProducesResponseType(typeof(ScriptVersionDetailDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetScriptVersion(
        [FromRoute] Guid chapterId, [FromRoute] Guid versionId, CancellationToken cancellationToken) =>
        ToActionResult(await _mediator.Send(new GetScriptVersionQuery(chapterId, versionId, GetCurrentUserId()), cancellationToken));

    /// <summary>
    /// POST /api/chapters/{chapterId}/script-versions/{versionId}/restore — SCR-23: Writer khôi phục cả kịch bản về một phiên bản cũ.
    /// Tạo phiên bản mới ở đầu lịch sử (không sửa bản cũ); cùng luật với PUT script (Frozen, expectedRevisionId lệch → 409).
    /// </summary>
    [HttpPost("api/chapters/{chapterId:guid}/script-versions/{versionId:guid}/restore")]
    [RequireWorkspaceRole(WorkspaceRole.Writer)]
    [ProducesResponseType(typeof(SaveChapterScriptResult), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> RestoreScriptVersion(
        [FromRoute] Guid chapterId, [FromRoute] Guid versionId, [FromBody] RestoreScriptVersionRequest body,
        CancellationToken cancellationToken) =>
        ToActionResult(await _mediator.Send(
            new RestoreScriptVersionCommand(chapterId, versionId, GetCurrentUserId(), body.ExpectedRevisionId), cancellationToken));

    /// <summary>
    /// POST /api/chapters/{chapterId}/recall-script — D12: chỉ Writer rút kịch bản về sửa (InReview → Draft).
    /// </summary>
    [HttpPost("api/chapters/{chapterId:guid}/recall-script")]
    [RequireWorkspaceRole(WorkspaceRole.Writer)]
    [ProducesResponseType(typeof(ChapterDetailDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> RecallScript([FromRoute] Guid chapterId, CancellationToken cancellationToken) =>
        ToActionResult(await _mediator.Send(new RecallScriptCommand(chapterId, GetCurrentUserId()), cancellationToken));

    /// <summary>GET /api/chapters/{chapterId}/script-comments — D12: góp ý theo dòng trên kịch bản (mọi thành viên đọc).</summary>
    [HttpGet("api/chapters/{chapterId:guid}/script-comments")]
    [RequireWorkspaceRole]
    [ProducesResponseType(typeof(IReadOnlyList<ScriptCommentDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetScriptComments([FromRoute] Guid chapterId, CancellationToken cancellationToken) =>
        ToActionResult(await _mediator.Send(new GetScriptCommentsQuery(chapterId, GetCurrentUserId()), cancellationToken));

    /// <summary>POST /api/chapters/{chapterId}/script-comments — D12: Editor / Producer góp ý theo dòng, không đổi trạng thái kịch bản.</summary>
    [HttpPost("api/chapters/{chapterId:guid}/script-comments")]
    [RequireWorkspaceRole(WorkspaceRole.Editor, WorkspaceRole.Producer, AllowStudioReaders = true)]
    [ProducesResponseType(typeof(ScriptCommentDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> AddScriptComment(
        [FromRoute] Guid chapterId,
        [FromBody] AddScriptCommentRequest body,
        CancellationToken cancellationToken) =>
        ToActionResult(await _mediator.Send(new AddScriptCommentCommand(
            chapterId, GetCurrentUserId(), body.ScriptLineId, body.QuotedText, body.Body), cancellationToken));

    /// <summary>POST /api/chapters/{chapterId}/script-comments/{commentId}/close — BR-37.4: Writer đóng góp ý (Fixed / Kept).</summary>
    [HttpPost("api/chapters/{chapterId:guid}/script-comments/{commentId:guid}/close")]
    [RequireWorkspaceRole(WorkspaceRole.Writer)]
    [ProducesResponseType(typeof(ScriptCommentDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> CloseScriptComment(
        [FromRoute] Guid chapterId,
        [FromRoute] Guid commentId,
        [FromBody] CloseScriptCommentRequest body,
        CancellationToken cancellationToken) =>
        ToActionResult(await _mediator.Send(new CloseScriptCommentCommand(
            chapterId, commentId, GetCurrentUserId(), body.Resolution, body.Reply), cancellationToken));

    /// <summary>
    /// POST /api/chapters/{chapterId}/script-comments/{commentId}/reopen — GY-4: người góp ý mở lại góp ý Writer đã đóng,
    /// một lần, bắt buộc lý do (tối đa 500 ký tự). Lần thứ hai hoặc kịch bản đã Frozen → 409.
    /// </summary>
    [HttpPost("api/chapters/{chapterId:guid}/script-comments/{commentId:guid}/reopen")]
    [RequireWorkspaceRole(WorkspaceRole.Editor, WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(ScriptCommentDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> ReopenScriptComment(
        [FromRoute] Guid chapterId,
        [FromRoute] Guid commentId,
        [FromBody] ReopenScriptCommentRequest body,
        CancellationToken cancellationToken) =>
        ToActionResult(await _mediator.Send(new ReopenScriptCommentCommand(
            chapterId, commentId, GetCurrentUserId(), body.Reason), cancellationToken));

    /// <summary>POST /api/chapters/{chapterId}/script-comments/{commentId}/withdraw — BR-37.5: Tác giả rút góp ý.</summary>
    [HttpPost("api/chapters/{chapterId:guid}/script-comments/{commentId:guid}/withdraw")]
    [RequireWorkspaceRole]
    [ProducesResponseType(typeof(ScriptCommentDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> WithdrawScriptComment(
        [FromRoute] Guid chapterId,
        [FromRoute] Guid commentId,
        CancellationToken cancellationToken) =>
        ToActionResult(await _mediator.Send(new WithdrawScriptCommentCommand(
            chapterId, commentId, GetCurrentUserId()), cancellationToken));

    private IActionResult ToActionResult<T>(Result<T> result) => result.IsSuccess ? Ok(result.Value) : result.ErrorCode switch
    {
        ResultErrorCodes.NotFound => NotFound(new { error = result.ErrorMessage, code = result.ErrorCode }),
        ResultErrorCodes.Forbidden or ResultErrorCodes.AiDisabled =>
            StatusCode(StatusCodes.Status403Forbidden, new { error = result.ErrorMessage, code = result.ErrorCode }),
        ResultErrorCodes.AiQuotaExceeded or ResultErrorCodes.AiTokensExhausted =>
            StatusCode(StatusCodes.Status429TooManyRequests, new { error = result.ErrorMessage, code = result.ErrorCode }),
        ResultErrorCodes.AiUnavailable or ResultErrorCodes.AiNotConfigured or ResultErrorCodes.AiProvidersUnavailable =>
            StatusCode(StatusCodes.Status503ServiceUnavailable, new { error = result.ErrorMessage, code = result.ErrorCode }),
        ResultErrorCodes.Conflict or ResultErrorCodes.StaleData or ResultErrorCodes.CanonLocked
            or ResultErrorCodes.ChapterReadOnly
            or ResultErrorCodes.HashMismatch
            or ResultErrorCodes.BibleGateBlocked
            or ResultErrorCodes.ActiveArtworkOnRemovedPage
            or ResultErrorCodes.CannotDeleteActiveProductionPage
            or ResultErrorCodes.ScriptVersionOutdated
            or ResultErrorCodes.ScriptManifestOutdated
            or ResultErrorCodes.UnsavedScriptDraft
            or ResultErrorCodes.ChapterPageLimit
            => Conflict(new { error = result.ErrorMessage, code = result.ErrorCode, details = result.ErrorDetails }),
        _ => BadRequest(new { error = result.ErrorMessage, code = result.ErrorCode, details = result.ErrorDetails })
    };
}

public sealed record SubmitScriptRequest(string? Message);

/// <param name="ExpectedRevisionId">Phiên bản kịch bản mới nhất client đang thấy (null khi chương chưa có phiên bản).</param>
public sealed record RestoreScriptVersionRequest(Guid? ExpectedRevisionId);
public sealed record AddScriptCommentRequest(Guid? ScriptLineId, string? QuotedText, string Body);

public sealed record CloseScriptCommentRequest(
    [property: JsonConverter(typeof(JsonStringEnumConverter))]
    ScriptCommentResolution Resolution,
    string? Reply);

public sealed record ReopenScriptCommentRequest(string? Reason);
