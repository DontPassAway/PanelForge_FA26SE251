using System.Security.Claims;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using PanelForge.API.Common.Attributes;
using PanelForge.Application.Features.Series.Commands.CreateSeries;
using PanelForge.Application.Features.Series.Commands.DeleteSeries;
using PanelForge.Application.Features.Series.Commands.SetSeriesCover;
using PanelForge.Application.Features.Series.Commands.SetSeriesSchedulePolicy;
using PanelForge.Application.Features.Series.Commands.SetSeriesStoryArc;
using PanelForge.Application.Features.Series.Queries.GetSeriesCover;
using PanelForge.Application.Features.Series.Commands.SetSeriesImage;
using PanelForge.Application.Features.Series.Queries.GetSeriesImage;
using PanelForge.Domain.Entities.Content;
using PanelForge.Application.Features.Series.Commands.UpdateSeries;
using PanelForge.Application.Features.Series.Models;
using PanelForge.Application.Features.Translation;
using PanelForge.Application.Features.Series.Queries.GetSeriesById;
using PanelForge.Application.Features.Series.Queries.GetSeriesList;
using PanelForge.Domain.Enums;
using PanelForge.API.Common;
using PanelForge.Application.Common;

namespace PanelForge.API.Controllers;

[ApiController]
[Authorize]
public sealed class SeriesController : ControllerBase
{
    private readonly IMediator _mediator;

    public SeriesController(IMediator mediator)
    {
        _mediator = mediator;
    }

    private Guid GetCurrentUserId()
    {
        var claim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value;
        return Guid.TryParse(claim, out var userId) ? userId : Guid.Empty;
    }

    /// <summary>
    /// POST /api/workspaces/{workspaceId}/series
    /// Tạo dự án truyện tranh mới trong Workspace (UC-03). 
    /// Task 7: Clones stages from PipelineTemplate (DB-backed).
    /// </summary>
    [HttpPost("api/workspaces/{workspaceId:guid}/series")]
    [RequireWorkspaceRole(WorkspaceRole.Producer, WorkspaceRole.Writer)] // Writer chỉ qua được ở không gian viết riêng; handler kiểm (COL-01)
    [ProducesResponseType(typeof(SeriesDto), StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> CreateSeries(
        [FromRoute] Guid workspaceId,
        [FromBody] CreateSeriesRequest body,
        CancellationToken cancellationToken)
    {
        var command = new CreateSeriesCommand(
            WorkspaceId: workspaceId,
            UserId: GetCurrentUserId(),
            Title: body.Title,
            Format: body.Format ?? "MANGA",
            ReadingDirection: body.ReadingDirection,
            Synopsis: body.Synopsis,
            Genre: body.Genre,
            StoryArc: body.StoryArc,
            AiImageLevel: body.AiImageLevel,
            ColorMode: body.ColorMode,
            ColorFirstPageCount: body.ColorFirstPageCount,
            ReaderLayout: body.ReaderLayout
        );

        var result = await _mediator.Send(command, cancellationToken);
        if (!result.IsSuccess)
        {
            if (result.ErrorMessage?.Contains("không tồn tại") == true)
                return NotFound(new { error = result.ErrorMessage });
            if (result.ErrorCode == ResultErrorCodes.Forbidden)
                return StatusCode(StatusCodes.Status403Forbidden, new { error = result.ErrorMessage });

            return BadRequest(new { error = result.ErrorMessage });
        }

        return CreatedAtAction(nameof(GetSeriesById), new { seriesId = result.Value!.Id }, result.Value);
    }

    /// <summary>
    /// GET /api/workspaces/{workspaceId}/series
    /// </summary>
    [HttpGet("api/workspaces/{workspaceId:guid}/series")]
    [RequireWorkspaceRole]
    [AllowPublisherRead]
    [ProducesResponseType(typeof(IReadOnlyList<SeriesDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetSeriesList(
        [FromRoute] Guid workspaceId,
        [FromQuery] string? search,
        CancellationToken cancellationToken)
    {
        var query = new GetSeriesListQuery(workspaceId, GetCurrentUserId(), search);
        var result = await _mediator.Send(query, cancellationToken);
        return Ok(result.Value);
    }

    /// <summary>
    /// GET /api/series/{seriesId}
    /// </summary>
    [HttpGet("api/series/{seriesId:guid}")]
    [RequireWorkspaceRole]
    [AllowPublisherRead]
    [ProducesResponseType(typeof(SeriesDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetSeriesById(
        [FromRoute] Guid seriesId,
        CancellationToken cancellationToken)
    {
        var query = new GetSeriesByIdQuery(seriesId, GetCurrentUserId());
        var result = await _mediator.Send(query, cancellationToken);

        if (!result.IsSuccess)
        {
            if (result.ErrorCode == ResultErrorCodes.Forbidden)
                return StatusCode(StatusCodes.Status403Forbidden, new { error = result.ErrorMessage });

            return NotFound(new { error = result.ErrorMessage });
        }

        return Ok(result.Value);
    }

    /// <summary>
    /// PUT /api/series/{seriesId}
    /// </summary>
    [HttpPut("api/series/{seriesId:guid}")]
    [RequireWorkspaceRole(WorkspaceRole.Producer, WorkspaceRole.Writer)] // Writer: COL-16, handler kiểm
    [ProducesResponseType(typeof(SeriesDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(401)]
    [ProducesResponseType(403)]
    [ProducesResponseType(409)]
    public async Task<IActionResult> UpdateSeries(
        [FromRoute] Guid seriesId,
        [FromBody] UpdateSeriesRequest body,
        CancellationToken cancellationToken)
    {
        var command = new UpdateSeriesCommand(
            SeriesId: seriesId,
            UserId: GetCurrentUserId(),
            Title: body.Title,
            Synopsis: body.Synopsis,
            ReadingDirection: body.ReadingDirection,
            Genre: body.Genre,
            Format: body.Format,
            ReleaseScheduleJson: body.ReleaseScheduleJson,
            StoryArc: body.StoryArc,
            IsCompleted: body.IsCompleted,
            AllowSoloCreatorReview: body.AllowSoloCreatorReview,
            AiImageLevel: body.AiImageLevel,
            AiReviewMode: body.AiReviewMode,
            ResetAiImageModelPin: body.ResetAiImageModelPin,
            ColorMode: body.ColorMode,
            ColorFirstPageCount: body.ColorFirstPageCount,
            ReaderLayout: body.ReaderLayout,
            AiEnabled: body.AiEnabled,
            AiTriesPerPageStage: body.AiTriesPerPageStage
        );

        var result = await _mediator.Send(command, cancellationToken);
        if (!result.IsSuccess)
        {
            if (result.ErrorMessage?.Contains("không tồn tại") == true)
                return NotFound(new { error = result.ErrorMessage });
            if (result.ErrorCode is ResultErrorCodes.Conflict or ResultErrorCodes.StaleData or ResultErrorCodes.CanonLocked)
                return Conflict(new { error = result.ErrorMessage, code = result.ErrorCode });

            return BadRequest(new { error = result.ErrorMessage });
        }

        return Ok(result.Value);
    }

    /// <summary>PUT /api/series/{seriesId}/story-arc — Producer/Writer ghi story arc (rỗng = xoá). Trả story arc đã lưu.</summary>
    [HttpPut("api/series/{seriesId:guid}/story-arc")]
    [RequireWorkspaceRole(WorkspaceRole.Producer, WorkspaceRole.Writer)]
    [ProducesResponseType(typeof(TextValueResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> SetStoryArc(
        [FromRoute] Guid seriesId, [FromBody] SetSeriesStoryArcRequest body, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new SetSeriesStoryArcCommand(seriesId, GetCurrentUserId(), body.StoryArc), cancellationToken);
        return result.IsSuccess ? Ok(new TextValueResponse(result.Value)) : NotFound(new { error = result.ErrorMessage });
    }

    /// <summary>PUT /api/series/{seriesId}/schedule-policy — SWS-D15/D17: Producer đặt khoá duyệt và nhịp nhắc việc.</summary>
    [HttpPut("api/series/{seriesId:guid}/schedule-policy")]
    [RequireWorkspaceRole(WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(SeriesDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> SetSchedulePolicy(
        [FromRoute] Guid seriesId,
        [FromBody] SetSeriesSchedulePolicyRequest body,
        CancellationToken cancellationToken)
    {
        if (body.ReviewerLockPolicy is not { } lockPolicy || body.SlaPreset is not { } slaPreset
            || !Enum.IsDefined(lockPolicy) || !Enum.IsDefined(slaPreset))
            return BadRequest(new { error = "Chính sách khoá duyệt hoặc nhịp nhắc việc không hợp lệ." });

        var result = await _mediator.Send(
            new SetSeriesSchedulePolicyCommand(seriesId, GetCurrentUserId(), lockPolicy, slaPreset),
            cancellationToken);

        if (!result.IsSuccess)
        {
            if (result.ErrorCode == ResultErrorCodes.NotFound)
                return NotFound(new { error = result.ErrorMessage });
            if (result.ErrorCode == ResultErrorCodes.Forbidden)
                return StatusCode(StatusCodes.Status403Forbidden, new { error = result.ErrorMessage });
            return BadRequest(new { error = result.ErrorMessage });
        }

        return Ok(result.Value);
    }

    /// <summary>
    /// PUT /api/series/{seriesId}/cover (multipart/form-data: file) — Producer đặt ảnh bìa (PNG/JPEG/WebP, giới hạn theo upload-limits).
    /// Trả <c>value</c> = coverUrl mới (cũng có trong SeriesDto.coverUrl).
    /// </summary>
    [HttpPut("api/series/{seriesId:guid}/cover")]
    [RequireWorkspaceRole(WorkspaceRole.Producer, WorkspaceRole.Writer)] // Writer: COL-16, handler kiểm
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(PanelForge.Domain.Entities.Workspaces.UploadLimitPolicy.ImageCeilingBytes + 1024 * 1024)]
    [RequestFormLimits(MultipartBodyLengthLimit = PanelForge.Domain.Entities.Workspaces.UploadLimitPolicy.ImageCeilingBytes + 1024 * 1024)]
    [ProducesResponseType(typeof(TextValueResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> SetCover([FromRoute] Guid seriesId, IFormFile? file, CancellationToken cancellationToken)
    {
        if (file is null || file.Length == 0)
            return BadRequest(new { error = "Thiếu file ảnh bìa." });

        using var buffer = new MemoryStream();
        await file.CopyToAsync(buffer, cancellationToken);
        return CoverResult(await _mediator.Send(new SetSeriesCoverCommand(seriesId, GetCurrentUserId(), buffer.ToArray()), cancellationToken));
    }

    /// <summary>DELETE /api/series/{seriesId}/cover — Producer xoá ảnh bìa (FE quay về bìa chữ cái).</summary>
    [HttpDelete("api/series/{seriesId:guid}/cover")]
    [RequireWorkspaceRole(WorkspaceRole.Producer, WorkspaceRole.Writer)] // Writer: COL-16, handler kiểm
    [ProducesResponseType(typeof(TextValueResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ClearCover([FromRoute] Guid seriesId, CancellationToken cancellationToken)
        => CoverResult(await _mediator.Send(new SetSeriesCoverCommand(seriesId, GetCurrentUserId(), null), cancellationToken));

    /// <summary>
    /// GET /api/series/{seriesId}/cover — ảnh bìa hiện tại, mọi thành viên Workspace. Cần Bearer: FE tải bằng fetch rồi
    /// hiển thị qua blob URL. Dùng đúng <c>coverUrl</c> trong DTO (có <c>?v=</c> theo nội dung) để không dính cache bìa cũ.
    /// </summary>
    [HttpGet("api/series/{seriesId:guid}/cover")]
    [RequireWorkspaceRole]
    [AllowPublisherRead]
    [ProducesResponseType(typeof(FileResult), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetCover([FromRoute] Guid seriesId, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new GetSeriesCoverQuery(seriesId), cancellationToken);
        if (!result.IsSuccess)
            return NotFound(new { error = result.ErrorMessage });

        Response.Headers.CacheControl = "private, max-age=86400";
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        return File(result.Value!.Content, result.Value.ContentType);
    }

    private IActionResult CoverResult(PanelForge.Application.Common.Result<string?> result)
        => result.IsSuccess
            ? Ok(new TextValueResponse(result.Value))
            : result.ErrorCode switch
            {
                PanelForge.Application.Common.ResultErrorCodes.NotFound => NotFound(new { error = result.ErrorMessage }),
                PanelForge.Application.Common.ResultErrorCodes.FileTooLarge => StatusCode(
                    StatusCodes.Status413PayloadTooLarge, new { error = result.ErrorMessage, code = result.ErrorCode }),
                _ => BadRequest(new { error = result.ErrorMessage, code = result.ErrorCode })
            };

    // ---- Avatar (vuông) & banner (ngang ~3:1) của Series: độc lập với bìa dọc; lưu qua IAssetStorage (R2) như bìa ----

    /// <summary>PUT /api/series/{seriesId}/{avatar|banner} (multipart: file) — Producer tải ảnh riêng (PNG/JPEG/WebP, giới hạn theo upload-limits).</summary>
    [HttpPut("api/series/{seriesId:guid}/{kind:regex(^(avatar|banner)$)}")]
    [RequireWorkspaceRole(WorkspaceRole.Producer, WorkspaceRole.Writer)] // Writer: COL-16, handler kiểm
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(PanelForge.Domain.Entities.Workspaces.UploadLimitPolicy.ImageCeilingBytes + 1024 * 1024)]
    [RequestFormLimits(MultipartBodyLengthLimit = PanelForge.Domain.Entities.Workspaces.UploadLimitPolicy.ImageCeilingBytes + 1024 * 1024)]
    [ProducesResponseType(typeof(TextValueResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> SetImage([FromRoute] Guid seriesId, [FromRoute] string kind, IFormFile? file, CancellationToken cancellationToken)
    {
        if (file is null || file.Length == 0)
            return BadRequest(new { error = "Thiếu file ảnh." });

        using var buffer = new MemoryStream();
        await file.CopyToAsync(buffer, cancellationToken);
        return CoverResult(await _mediator.Send(
            new SetSeriesImageCommand(seriesId, GetCurrentUserId(), ParseKind(kind), buffer.ToArray()), cancellationToken));
    }

    /// <summary>
    /// PUT /api/series/{seriesId}/{avatar|banner}/preset — body { presetId }. Backend đọc file mẫu từ danh mục có kiểm soát
    /// (Presets/series) rồi lưu lên kho asset (R2) theo đúng luồng tải ảnh; không nhận URL hay đường dẫn từ client.
    /// </summary>
    [HttpPut("api/series/{seriesId:guid}/{kind:regex(^(avatar|banner)$)}/preset")]
    [RequireWorkspaceRole(WorkspaceRole.Producer, WorkspaceRole.Writer)] // Writer: COL-16, handler kiểm
    [ProducesResponseType(typeof(TextValueResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> SetImagePreset([FromRoute] Guid seriesId, [FromRoute] string kind,
        [FromBody] SeriesImagePresetRequest request, [FromServices] IWebHostEnvironment env, CancellationToken cancellationToken)
    {
        var imageKind = ParseKind(kind);
        var ids = imageKind == SeriesImageKind.Avatar ? SeriesImagePresets.AvatarIds : SeriesImagePresets.BannerIds;
        if (string.IsNullOrWhiteSpace(request?.PresetId) || !ids.Contains(request.PresetId))
            return BadRequest(new { error = "Mẫu ảnh không tồn tại.", code = "INVALID_SERIES_IMAGE_PRESET" });

        // ID đã nằm trong danh mục cố định nên đường dẫn không thể bị điều khiển từ client
        var path = Path.Combine(env.ContentRootPath, "Presets", "series",
            imageKind == SeriesImageKind.Avatar ? "avatars" : "banners", request.PresetId + ".webp");
        if (!System.IO.File.Exists(path))
            return NotFound(new { error = "Không tìm thấy file ảnh mẫu trên máy chủ." });

        var bytes = await System.IO.File.ReadAllBytesAsync(path, cancellationToken);
        return CoverResult(await _mediator.Send(
            new SetSeriesImageCommand(seriesId, GetCurrentUserId(), imageKind, bytes), cancellationToken));
    }

    /// <summary>DELETE /api/series/{seriesId}/{avatar|banner} — Producer xoá (FE về fallback). File cũ giữ nguyên trên kho.</summary>
    [HttpDelete("api/series/{seriesId:guid}/{kind:regex(^(avatar|banner)$)}")]
    [RequireWorkspaceRole(WorkspaceRole.Producer, WorkspaceRole.Writer)] // Writer: COL-16, handler kiểm
    [ProducesResponseType(typeof(TextValueResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ClearImage([FromRoute] Guid seriesId, [FromRoute] string kind, CancellationToken cancellationToken)
        => CoverResult(await _mediator.Send(
            new SetSeriesImageCommand(seriesId, GetCurrentUserId(), ParseKind(kind), null), cancellationToken));

    /// <summary>GET /api/series/{seriesId}/{avatar|banner} — mọi thành viên Workspace; dùng URL trong DTO (có ?v= theo nội dung).</summary>
    [HttpGet("api/series/{seriesId:guid}/{kind:regex(^(avatar|banner)$)}")]
    [RequireWorkspaceRole]
    [ProducesResponseType(typeof(FileResult), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetImage([FromRoute] Guid seriesId, [FromRoute] string kind, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new GetSeriesImageQuery(seriesId, ParseKind(kind)), cancellationToken);
        if (!result.IsSuccess)
            return NotFound(new { error = result.ErrorMessage });

        Response.Headers.CacheControl = "private, max-age=86400";
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        return File(result.Value!.Content, result.Value.ContentType);
    }

    private static SeriesImageKind ParseKind(string kind)
        => kind == "avatar" ? SeriesImageKind.Avatar : SeriesImageKind.Banner;

    /// <summary>
    /// DELETE /api/series/{seriesId}
    /// </summary>
    [HttpDelete("api/series/{seriesId:guid}")]
    [RequireWorkspaceRole(WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(MessageResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> DeleteSeries(
        [FromRoute] Guid seriesId,
        CancellationToken cancellationToken)
    {
        var command = new DeleteSeriesCommand(seriesId, GetCurrentUserId());
        var result = await _mediator.Send(command, cancellationToken);

        if (!result.IsSuccess)
            return NotFound(new { error = result.ErrorMessage });

        return Ok(new { message = "Đã xoá Series." });
    }

    // ─── Task 8: Typography Presets (replaces old SeriesPreset JSON endpoint) ──

    // ─── Task 9: Consistency Rules (replaces old SeriesPreset JSON endpoint) ───

}

public sealed record SetSeriesStoryArcRequest(string? StoryArc);

public sealed record SetSeriesSchedulePolicyRequest(ReviewerLockPolicy? ReviewerLockPolicy, SlaPreset? SlaPreset);

public sealed record SeriesImagePresetRequest(string? PresetId);
