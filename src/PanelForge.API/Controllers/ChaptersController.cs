using PanelForge.Application.Features.Chapters.Commands.ArchiveChapter;
using PanelForge.Application.Features.Chapters.Commands.RestoreChapter;
using System.Security.Claims;
using System.Text.Json.Serialization;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PanelForge.API.Common;
using PanelForge.API.Common.Attributes;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Models;
using PanelForge.Application.Features.Chapters.Commands.ApproveChapter;
using PanelForge.Application.Features.Chapters.Commands.HandOffChapter;
using PanelForge.Application.Features.Chapters.Common;
using PanelForge.Application.Features.Chapters.Queries.GetChapterLockGate;
using PanelForge.Application.Features.Chapters.Commands.CreateChapter;
using PanelForge.Application.Features.Chapters.Commands.DeleteChapter;
using PanelForge.Application.Features.Chapters.Commands.Editions;
using PanelForge.Application.Features.Chapters.Commands.PublishChapter;
using PanelForge.Application.Features.Chapters.Commands.ReopenChapter;
using PanelForge.Application.Features.Chapters.Commands.SetChapterCover;
using PanelForge.Application.Features.Chapters.Commands.SetChapterOutline;
using PanelForge.Application.Features.Chapters.Queries.GetChapterCover;
using PanelForge.Application.Features.Chapters.Commands.UpdateChapter;
using PanelForge.Application.Features.Chapters.Models;
using PanelForge.Application.Features.Chapters.Queries.GetChapterById;
using PanelForge.Application.Features.Chapters.Queries.GetChapterReadiness;
using PanelForge.Application.Features.Chapters.Queries.GetChapterReviews;
using PanelForge.Application.Features.Chapters.Queries.GetChapterSnapshot;
using PanelForge.Application.Features.Chapters.Queries.GetChapterSnapshots;
using PanelForge.Application.Features.Chapters.Queries.GetChaptersBySeries;
using PanelForge.Application.Features.Consistency.Commands;
using PanelForge.Application.Features.Consistency.Models;
using PanelForge.Application.Features.Consistency.Queries;
using PanelForge.Application.Features.Chapters.Queries.GetChapterCast;
using PanelForge.Application.Features.Chapters.Commands.FreezeScript;
using PanelForge.Application.Features.ScriptComments;
using PanelForge.Application.Features.ScriptVersions;
using PanelForge.Application.Features.ScriptLines.Queries.GetChapterScriptLines;
using PanelForge.Application.Features.Assignments.Models;
using PanelForge.Application.Features.Assignments.Commands.StartChapterProduction;
using PanelForge.Application.Features.Bible.Models;
using PanelForge.Application.Features.ScriptLines.Commands.RestoreScriptVersion;
using PanelForge.Application.Features.ScriptLines.Commands.ScriptWorkingCopy;
using PanelForge.Application.Features.ScriptLines.Commands.SaveChapterScript;
using PanelForge.Application.Features.ScriptLines.Models;
using PanelForge.Domain.Enums;

namespace PanelForge.API.Controllers;

[ApiController]
[Authorize]
public sealed class ChaptersController : ControllerBase
{
    private readonly IMediator _mediator;

    public ChaptersController(IMediator mediator)
    {
        _mediator = mediator;
    }

    private Guid GetCurrentUserId()
    {
        var claim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        return Guid.TryParse(claim, out var userId) ? userId : Guid.Empty;
    }

    /// <summary>
    /// POST /api/series/{seriesId}/chapters
    /// Tạo một tập/chương mới cho Series (UC-03, Release Calendar).
    /// </summary>
    [HttpPost("api/series/{seriesId:guid}/chapters")]
    [RequireWorkspaceRole(WorkspaceRole.Producer, WorkspaceRole.Writer)]
    [ProducesResponseType(typeof(ChapterDto), StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> CreateChapter(
        [FromRoute] Guid seriesId,
        [FromBody] CreateChapterRequest body,
        CancellationToken cancellationToken)
    {
        var command = new CreateChapterCommand(
            SeriesId: seriesId,
            UserId: GetCurrentUserId(),
            ChapterNumber: body.ChapterNumber,
            Title: body.Title,
            TargetReleaseDate: body.TargetReleaseDate,
            Outline: body.Outline,
            TargetPageCount: body.TargetPageCount
        );

        var result = await _mediator.Send(command, cancellationToken);
        if (!result.IsSuccess)
        {
            if (result.ErrorMessage?.Contains("không tồn tại") == true)
                return NotFound(new { error = result.ErrorMessage });

            return this.ConflictOrNull(result) ?? BadRequest(new { error = result.ErrorMessage });
        }

        return CreatedAtAction(nameof(GetChapterById), new { chapterId = result.Value!.Id }, result.Value);
    }

    /// <summary>
    /// GET /api/series/{seriesId}/chapters?pageIndex=1&pageSize=20
    /// Lấy danh sách chương của Series có hỗ trợ phân trang (Release Calendar).
    /// </summary>
    [HttpGet("api/series/{seriesId:guid}/chapters")]
    [RequireWorkspaceRole]
    [ProducesResponseType(typeof(PagedResult<ChapterDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetChaptersBySeries(
        [FromRoute] Guid seriesId,
        [FromQuery] int pageIndex = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] bool archived = false,
        CancellationToken cancellationToken = default)
    {
        var query = new GetChaptersBySeriesQuery(seriesId, pageIndex, pageSize, archived);
        var result = await _mediator.Send(query, cancellationToken);
        return Ok(result.Value);
    }

    /// <summary>
    /// GET /api/chapters/{chapterId}
    /// Lấy thông tin chi tiết của một chương kèm danh sách Page.
    /// </summary>
    [HttpGet("api/chapters/{chapterId:guid}")]
    [RequireWorkspaceRole]
    [ProducesResponseType(typeof(ChapterDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetChapterById(
        [FromRoute] Guid chapterId,
        CancellationToken cancellationToken)
    {
        var query = new GetChapterByIdQuery(chapterId);
        var result = await _mediator.Send(query, cancellationToken);

        if (!result.IsSuccess)
            return NotFound(new { error = result.ErrorMessage });

        return Ok(result.Value);
    }

    /// <summary>
    /// PUT /api/chapters/{chapterId}/cover (multipart/form-data: file) — Producer đặt ảnh bìa chương (PNG/JPEG/WebP, giới hạn theo upload-limits).
    /// Trả <c>value</c> = coverUrl mới (cũng có trong ChapterDto.coverUrl).
    /// </summary>
    [HttpPut("api/chapters/{chapterId:guid}/cover")]
    [RequireWorkspaceRole(WorkspaceRole.Producer)]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(PanelForge.Domain.Entities.Workspaces.UploadLimitPolicy.ImageCeilingBytes + 1024 * 1024)]
    [RequestFormLimits(MultipartBodyLengthLimit = PanelForge.Domain.Entities.Workspaces.UploadLimitPolicy.ImageCeilingBytes + 1024 * 1024)]
    [ProducesResponseType(typeof(TextValueResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> SetCover([FromRoute] Guid chapterId, IFormFile? file, CancellationToken cancellationToken)
    {
        if (file is null || file.Length == 0)
            return BadRequest(new { error = "Thiếu file ảnh bìa." });

        using var buffer = new MemoryStream();
        await file.CopyToAsync(buffer, cancellationToken);
        return CoverResult(await _mediator.Send(new SetChapterCoverCommand(chapterId, GetCurrentUserId(), buffer.ToArray()), cancellationToken));
    }

    /// <summary>DELETE /api/chapters/{chapterId}/cover — Producer xoá ảnh bìa chương (FE quay về badge số tập).</summary>
    [HttpDelete("api/chapters/{chapterId:guid}/cover")]
    [RequireWorkspaceRole(WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(TextValueResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ClearCover([FromRoute] Guid chapterId, CancellationToken cancellationToken)
        => CoverResult(await _mediator.Send(new SetChapterCoverCommand(chapterId, GetCurrentUserId(), null), cancellationToken));

    /// <summary>
    /// GET /api/chapters/{chapterId}/cover — ảnh bìa hiện tại, mọi thành viên Workspace. Cần Bearer: FE tải bằng fetch rồi
    /// hiển thị qua blob URL. Dùng đúng <c>coverUrl</c> trong DTO (có <c>?v=</c> theo nội dung) để không dính cache bìa cũ.
    /// </summary>
    [HttpGet("api/chapters/{chapterId:guid}/cover")]
    [RequireWorkspaceRole]
    [ProducesResponseType(typeof(FileResult), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetCover([FromRoute] Guid chapterId, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new GetChapterCoverQuery(chapterId), cancellationToken);
        if (!result.IsSuccess)
            return NotFound(new { error = result.ErrorMessage });

        Response.Headers.CacheControl = "private, max-age=86400";
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        return File(result.Value!.Content, result.Value.ContentType);
    }

    private IActionResult CoverResult(Result<string?> result)
        => result.IsSuccess
            ? Ok(new TextValueResponse(result.Value))
            : result.ErrorCode switch
            {
                ResultErrorCodes.NotFound => NotFound(new { error = result.ErrorMessage }),
                ResultErrorCodes.FileTooLarge => StatusCode(
                    StatusCodes.Status413PayloadTooLarge, new { error = result.ErrorMessage, code = result.ErrorCode }),
                _ => BadRequest(new { error = result.ErrorMessage, code = result.ErrorCode })
            };

    /// <summary>
    /// PUT /api/chapters/{chapterId}
    /// Cập nhật tên, ngày phát hành mục tiêu hoặc duyệt tăng Version của chương (Release Calendar).
    /// </summary>
    [HttpPut("api/chapters/{chapterId:guid}")]
    [RequireWorkspaceRole(WorkspaceRole.Producer, WorkspaceRole.Writer, WorkspaceRole.Editor, WorkspaceRole.Publisher)]
    [ProducesResponseType(typeof(ChapterDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> UpdateChapter(
        [FromRoute] Guid chapterId,
        [FromBody] UpdateChapterRequest body,
        CancellationToken cancellationToken)
    {
        var command = new UpdateChapterCommand(
            ChapterId: chapterId,
            UserId: GetCurrentUserId(),
            Title: body.Title,
            TargetReleaseDate: body.TargetReleaseDate,
            IncrementVersion: body.IncrementVersion,
            Outline: body.Outline,
            ExpectedChapterVersion: body.ExpectedChapterVersion,
            ChapterNumber: body.ChapterNumber,
            TargetPageCount: body.TargetPageCount
        );

        var result = await _mediator.Send(command, cancellationToken);
        if (!result.IsSuccess)
        {
            if (result.ErrorMessage?.Contains("không tồn tại") == true)
                return NotFound(new { error = result.ErrorMessage });

            return this.ConflictOrNull(result) ?? BadRequest(new { error = result.ErrorMessage });
        }

        return Ok(result.Value);
    }

    /// <summary>
    /// DELETE /api/chapters/{chapterId}
    /// Xóa mềm một chương (Soft-delete).
    /// </summary>
    [HttpDelete("api/chapters/{chapterId:guid}")]
    [RequireWorkspaceRole(WorkspaceRole.Producer, WorkspaceRole.Writer)]
    [ProducesResponseType(typeof(MessageResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> DeleteChapter(
        [FromRoute] Guid chapterId,
        CancellationToken cancellationToken)
    {
        var command = new DeleteChapterCommand(chapterId, GetCurrentUserId());
        var result = await _mediator.Send(command, cancellationToken);

        if (!result.IsSuccess)
            return this.ConflictOrNull(result) ?? NotFound(new { error = result.ErrorMessage });

        return Ok(new { message = $"Chương {chapterId} đã được xóa thành công." });
    }

    /// <summary>POST /api/chapters/{chapterId}/archive — REL-11: lưu trữ chương đã có dữ liệu (không xoá).</summary>
    [HttpPost("api/chapters/{chapterId:guid}/archive")]
    [RequireWorkspaceRole(WorkspaceRole.Producer)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> ArchiveChapter([FromRoute] Guid chapterId, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new ArchiveChapterCommand(chapterId, GetCurrentUserId()), cancellationToken);
        if (result.IsSuccess) return NoContent();
        return this.ConflictOrNull(result) ?? NotFound(new { error = result.ErrorMessage });
    }

    /// <summary>POST /api/chapters/{chapterId}/restore — REL-11: khôi phục chương đã lưu trữ.</summary>
    [HttpPost("api/chapters/{chapterId:guid}/restore")]
    [RequireWorkspaceRole(WorkspaceRole.Producer)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> RestoreChapter([FromRoute] Guid chapterId, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new RestoreChapterCommand(chapterId, GetCurrentUserId()), cancellationToken);
        if (result.IsSuccess) return NoContent();
        return this.ConflictOrNull(result) ?? NotFound(new { error = result.ErrorMessage });
    }

    /// <summary>
    /// GET /api/chapters/{chapterId}/cast
    /// BIB-12, Q16, Q19, Q21: Lấy Danh sách & Bản đồ thực thể chương kèm submitGate và gate.
    /// </summary>
    [HttpGet("api/chapters/{chapterId:guid}/cast")]
    [RequireWorkspaceRole]
    [ProducesResponseType(typeof(ChapterCastDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetChapterCast(
        [FromRoute] Guid chapterId,
        CancellationToken cancellationToken) =>
        ToActionResult(await _mediator.Send(new GetChapterCastQuery(chapterId, GetCurrentUserId()), cancellationToken));

    /// <summary>
    /// GET /api/chapters/{chapterId}/readiness
    /// Đánh giá tập trung Pre-production Readiness, phiên bản kịch bản (Latest/Approved/Production),
    /// Series Bible phạm vi chương và tiến độ sản xuất (Task/Page/Panel tách biệt).
    /// </summary>
    [HttpGet("api/chapters/{chapterId:guid}/readiness")]
    [RequireWorkspaceRole]
    [ProducesResponseType(typeof(ChapterReadinessDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetChapterReadiness(
        [FromRoute] Guid chapterId,
        CancellationToken cancellationToken) =>
        ToActionResult(await _mediator.Send(new GetChapterReadinessQuery(chapterId, GetCurrentUserId()), cancellationToken));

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
    [RequireWorkspaceRole(WorkspaceRole.Editor, WorkspaceRole.Producer)]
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

    /// <summary>
    /// POST /api/chapters/{chapterId}/start-production — Gate 1 one action:
    /// kiểm Bible, đóng băng script, sinh lưới và chuyển chương sang InProduction trong một transaction.
    /// Không giao việc: Producer giao trên Lưới V3 sau đó.
    /// </summary>
    [HttpPost("api/chapters/{chapterId:guid}/start-production")]
    [RequireWorkspaceRole(WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(StartChapterProductionResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> StartChapterProduction(
        [FromRoute] Guid chapterId,
        [FromBody] StartChapterProductionRequest body,
        CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new StartChapterProductionCommand(
            chapterId, GetCurrentUserId(), body.ExpectedSubmittedVersionId),
            cancellationToken);
        if (!result.IsSuccess && result.ErrorCode == ResultErrorCodes.Conflict &&
            result.ErrorDetails is IReadOnlyList<ChapterCastBlockerDto> blockers)
            return Conflict(new { error = result.ErrorMessage, code = result.ErrorCode, blockers });

        return ToActionResult(result);
    }

    /// <summary>
    /// GET /api/chapters/{chapterId}/lock-gate — Producer xem MỌI điều kiện chưa đạt trước khi duyệt chương (tất định, không LLM).
    /// Item blocking = POST /approve sẽ trả 409 với đúng message đó.
    /// </summary>
    [HttpGet("api/chapters/{chapterId:guid}/lock-gate")]
    [RequireWorkspaceRole(WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(ChapterLockGateDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetChapterLockGate([FromRoute] Guid chapterId, CancellationToken cancellationToken) =>
        ToActionResult(await _mediator.Send(new GetChapterLockGateQuery(chapterId), cancellationToken));

    [HttpPost("api/chapters/{chapterId:guid}/approve")]
    [RequireWorkspaceRole(WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(ChapterReviewDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> ApproveChapter([FromRoute] Guid chapterId, CancellationToken cancellationToken) =>
        ToActionResult(await _mediator.Send(new ApproveChapterCommand(chapterId, GetCurrentUserId()), cancellationToken));

    /// <summary>
    /// POST /api/chapters/{chapterId}/hand-off
    /// Producer bàn giao chương đã nghiệm thu (Gate 3) sang cho Publisher để phát hành.
    /// </summary>
    [HttpPost("api/chapters/{chapterId:guid}/hand-off")]
    [RequireWorkspaceRole(WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(ChapterReviewDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> HandOffChapter([FromRoute] Guid chapterId, CancellationToken cancellationToken) =>
        ToActionResult(await _mediator.Send(new HandOffChapterCommand(chapterId, GetCurrentUserId()), cancellationToken));

    /// <summary>
    /// POST /api/chapters/{chapterId}/reopen
    /// Producer mở lại chương đã duyệt để sản xuất lại (ChapterApproved → InProduction, bắt buộc lý do).
    /// </summary>
    [HttpPost("api/chapters/{chapterId:guid}/reopen")]
    [RequireWorkspaceRole(WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(ChapterReviewDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> ReopenChapter(
        [FromRoute] Guid chapterId, [FromBody] ReopenChapterRequest body, CancellationToken cancellationToken) =>
        ToActionResult(await _mediator.Send(new ReopenChapterCommand(chapterId, GetCurrentUserId(), body.Comment), cancellationToken));

    /// <summary>
    /// POST /api/chapters/{chapterId}/publish
    /// Publisher phát hành hoặc lên lịch ấn bản sau khi Producer bàn giao (ChapterApproved → HandedOffAndPublished).
    /// </summary>
    [HttpPost("api/chapters/{chapterId:guid}/publish")]
    [RequireWorkspaceRole(WorkspaceRole.Publisher)]
    [ProducesResponseType(typeof(ChapterReviewDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> PublishChapter(
        [FromRoute] Guid chapterId, [FromBody] PublishChapterRequest? body, CancellationToken cancellationToken) =>
        ToActionResult(await _mediator.Send(new PublishChapterCommand(chapterId, GetCurrentUserId(), body?.PublishAt), cancellationToken));

    /// <summary>
    /// POST /api/chapters/{chapterId}/schedule
    /// Publisher lên lịch phát hành ấn bản chương.
    /// </summary>
    [HttpPost("api/chapters/{chapterId:guid}/schedule")]
    [RequireWorkspaceRole(WorkspaceRole.Publisher)]
    [ProducesResponseType(typeof(ChapterReviewDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> ScheduleChapter(
        [FromRoute] Guid chapterId, [FromBody] PublishChapterRequest? body, CancellationToken cancellationToken) =>
        ToActionResult(await _mediator.Send(new PublishChapterCommand(chapterId, GetCurrentUserId(), body?.PublishAt), cancellationToken));

    /// <summary>
    /// POST /api/editions/{editionId}/publish
    /// Publisher phát hành ấn bản theo editionId.
    /// </summary>
    [HttpPost("api/editions/{editionId:guid}/publish")]
    [Authorize(Roles = "Publisher")]
    [RequireStudioPublisher]
    [ProducesResponseType(typeof(ChapterReviewDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> PublishEdition(
        [FromRoute] Guid editionId, [FromBody] PublishChapterRequest? body, CancellationToken cancellationToken) =>
        ToActionResult(await _mediator.Send(new PublishEditionByIdCommand(editionId, GetCurrentUserId(), body?.PublishAt, IsSchedule: false), cancellationToken));

    /// <summary>
    /// POST /api/editions/{editionId}/schedule
    /// Publisher lên lịch phát hành ấn bản theo editionId.
    /// </summary>
    [HttpPost("api/editions/{editionId:guid}/schedule")]
    [Authorize(Roles = "Publisher")]
    [RequireStudioPublisher]
    [ProducesResponseType(typeof(ChapterReviewDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> ScheduleEdition(
        [FromRoute] Guid editionId, [FromBody] PublishChapterRequest? body, CancellationToken cancellationToken) =>
        ToActionResult(await _mediator.Send(new PublishEditionByIdCommand(editionId, GetCurrentUserId(), body?.PublishAt, IsSchedule: true), cancellationToken));

    /// <summary>GET /api/chapters/{chapterId}/reviews — lịch sử phê duyệt cấp Chapter (thành viên Workspace).</summary>
    [HttpGet("api/chapters/{chapterId:guid}/reviews")]
    [RequireWorkspaceRole]
    [AllowPublisherRead]
    [ProducesResponseType(typeof(IReadOnlyList<ChapterReviewDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetChapterReviews([FromRoute] Guid chapterId, CancellationToken cancellationToken) =>
        ToActionResult(await _mediator.Send(new GetChapterReviewsQuery(chapterId), cancellationToken));

    /// <summary>GET /api/chapters/{chapterId}/snapshots — CF4 / 4.1: các bản chụp bất biến lúc Producer duyệt, mới nhất trước (thành viên Workspace).</summary>
    [HttpGet("api/chapters/{chapterId:guid}/snapshots")]
    [RequireWorkspaceRole]
    [AllowPublisherRead]
    [ProducesResponseType(typeof(IReadOnlyList<ChapterSnapshotDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetChapterSnapshots([FromRoute] Guid chapterId, CancellationToken cancellationToken) =>
        ToActionResult(await _mediator.Send(new GetChapterSnapshotsQuery(chapterId), cancellationToken));

    /// <summary>GET /api/chapters/{chapterId}/snapshots/{snapshotId} — manifest của một snapshot kèm kết quả kiểm hash.</summary>
    [HttpGet("api/chapters/{chapterId:guid}/snapshots/{snapshotId:guid}")]
    [RequireWorkspaceRole]
    [AllowPublisherRead]
    [ProducesResponseType(typeof(ChapterSnapshotDetailDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetChapterSnapshot(
        [FromRoute] Guid chapterId, [FromRoute] Guid snapshotId, CancellationToken cancellationToken) =>
        ToActionResult(await _mediator.Send(new GetChapterSnapshotQuery(chapterId, snapshotId), cancellationToken));

    /// <summary>PUT /api/chapters/{chapterId}/outline — Producer/Writer ghi outline chương (rỗng = xoá). Trả outline đã lưu.</summary>
    [HttpPut("api/chapters/{chapterId:guid}/outline")]
    [RequireWorkspaceRole(WorkspaceRole.Producer, WorkspaceRole.Writer)]
    [ProducesResponseType(typeof(TextValueResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> SetOutline(
        [FromRoute] Guid chapterId, [FromBody] SetChapterOutlineRequest body, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new SetChapterOutlineCommand(chapterId, GetCurrentUserId(), body.Outline, body.ExpectedChapterVersion), cancellationToken);
        return result.IsSuccess ? Ok(new TextValueResponse(result.Value)) : ToActionResult(result);
    }

    /// <summary>
    /// POST /api/chapters/{chapterId}/consistency-check — CF3: chạy kiểm tra nhất quán bằng code trên script của chương
    /// (so với Series Bible hiệu lực ở chương). Producer, Editor, Writer.
    /// </summary>
    [HttpPost("api/chapters/{chapterId:guid}/consistency-check")]
    [RequireWorkspaceRole(WorkspaceRole.Producer, WorkspaceRole.Editor, WorkspaceRole.Writer)]
    [ProducesResponseType(typeof(ConsistencyCheckResultDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> RunConsistencyCheck([FromRoute] Guid chapterId, CancellationToken cancellationToken) =>
        ToActionResult(await _mediator.Send(new RunConsistencyCheckCommand(chapterId, GetCurrentUserId()), cancellationToken));

    /// <summary>GET /api/chapters/{chapterId}/consistency-findings?status= — finding của chương (thành viên Workspace).</summary>
    [HttpGet("api/chapters/{chapterId:guid}/consistency-findings")]
    [RequireWorkspaceRole]
    [ProducesResponseType(typeof(IReadOnlyList<ConsistencyFindingDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetConsistencyFindings(
        [FromRoute] Guid chapterId, [FromQuery] ConsistencyFindingStatus? status, CancellationToken cancellationToken) =>
        ToActionResult(await _mediator.Send(new GetConsistencyFindingsQuery(chapterId, status), cancellationToken));

    /// <summary>
    /// POST /api/chapters/{chapterId}/consistency-findings/{findingId}/triage — CF3 bước 5 (BR-21): Editor/Producer phân loại
    /// finding đang mở. Body { decision: Confirmed|Rejected|Ignored|NeedsClarification, note }.
    /// </summary>
    [HttpPost("api/chapters/{chapterId:guid}/consistency-findings/{findingId:guid}/triage")]
    [RequireWorkspaceRole(WorkspaceRole.Producer, WorkspaceRole.Editor)]
    [ProducesResponseType(typeof(ConsistencyFindingDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> TriageConsistencyFinding(
        [FromRoute] Guid chapterId, [FromRoute] Guid findingId, [FromBody] TriageConsistencyFindingRequest body,
        CancellationToken cancellationToken) =>
        ToActionResult(await _mediator.Send(
            new TriageConsistencyFindingCommand(chapterId, findingId, GetCurrentUserId(), body.Decision, body.Note), cancellationToken));

    /// <summary>
    /// GET /api/chapters/{chapterId}/visual-consistency-report — Báo cáo nhất quán hình ảnh cho Editor (CF3, V1.2).
    /// </summary>
    [HttpGet("api/chapters/{chapterId:guid}/visual-consistency-report")]
    [RequireWorkspaceRole(WorkspaceRole.Producer, WorkspaceRole.Editor, WorkspaceRole.Writer, WorkspaceRole.Artist)]
    [ProducesResponseType(typeof(VisualConsistencyReportDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetVisualConsistencyReport(
        [FromRoute] Guid chapterId, [FromQuery] decimal? threshold, CancellationToken cancellationToken) =>
        ToActionResult(await _mediator.Send(new GetVisualConsistencyReportQuery(chapterId, threshold), cancellationToken));

    /// <summary>
    /// POST /api/chapters/{chapterId}/visual-consistency-check — Chạy kiểm tra nhất quán hình ảnh so với Character Sheet khóa.
    /// </summary>
    [HttpPost("api/chapters/{chapterId:guid}/visual-consistency-check")]
    [RequireWorkspaceRole(WorkspaceRole.Producer, WorkspaceRole.Editor)]
    [ProducesResponseType(typeof(VisualConsistencyReportDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> RunVisualConsistencyCheck(
        [FromRoute] Guid chapterId, [FromBody] RunVisualConsistencyCheckRequest? body, CancellationToken cancellationToken) =>
        ToActionResult(await _mediator.Send(new RunVisualConsistencyCheckCommand(chapterId, GetCurrentUserId(), body?.Threshold), cancellationToken));

    private IActionResult ToActionResult<T>(Result<T> result) => result.IsSuccess ? Ok(result.Value) : result.ErrorCode switch
    {
        ResultErrorCodes.NotFound => NotFound(new { error = result.ErrorMessage, code = result.ErrorCode }),
        ResultErrorCodes.Forbidden or ResultErrorCodes.AiDisabled =>
            StatusCode(StatusCodes.Status403Forbidden, new { error = result.ErrorMessage, code = result.ErrorCode }),
        ResultErrorCodes.AiQuotaExceeded =>
            StatusCode(StatusCodes.Status429TooManyRequests, new { error = result.ErrorMessage, code = result.ErrorCode }),
        ResultErrorCodes.AiUnavailable or ResultErrorCodes.AiNotConfigured or ResultErrorCodes.AiProvidersUnavailable =>
            StatusCode(StatusCodes.Status503ServiceUnavailable, new { error = result.ErrorMessage, code = result.ErrorCode }),
        ResultErrorCodes.Conflict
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

public sealed record SetChapterOutlineRequest(string? Outline, long? ExpectedChapterVersion = null);

/// <summary>Giá trị text vừa lưu (null = đã xoá).</summary>
public sealed record TextValueResponse(string? Value);
