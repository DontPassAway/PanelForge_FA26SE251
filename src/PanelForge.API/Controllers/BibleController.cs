using System.Security.Claims;
using MediatR;
using PanelForge.Application.Features.Bible.Commands.SubmitBibleConcept;
using PanelForge.Application.Features.Bible.Commands.AssignBibleDesign;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PanelForge.API.Common.Attributes;
using PanelForge.Application.Common;
using PanelForge.Application.Features.Bible.Commands.AddBibleEntryRevision;
using PanelForge.Application.Features.Bible.Commands.CancelReplacementRevision;
using PanelForge.Application.Features.Bible.Commands.ConfirmBibleEntryRevision;
using PanelForge.Application.Features.Bible.Commands.DefineBibleEntry;
using PanelForge.Application.Features.Bible.Commands.EndorseBibleRevision;
using PanelForge.Application.Features.Bible.Commands.SetBibleEntryCrowd;
using PanelForge.Application.Features.Bible.Commands.SetChapterCastRevision;
using PanelForge.Application.Features.Bible.Queries.PreviewChapterCastRevision;
using PanelForge.Application.Features.Bible.Commands.ConceptComments;
using PanelForge.Application.Features.Bible.Commands.DeleteBibleEntryRevision;
using PanelForge.Application.Features.Bible.Commands.CreateBibleEntry;
using PanelForge.Application.Features.Bible.Commands.UploadBibleReferenceImage;
using PanelForge.Application.Features.Bible.Queries.GetBibleConceptComments;
using PanelForge.Application.Features.Bible.Queries.GetBibleReferenceImage;
using PanelForge.Application.Features.Bible.Queries.GetPanelBible;
using PanelForge.Application.Features.Bible.Models;
using PanelForge.Application.Features.Bible.Queries.GetBibleEntriesAtChapter;
using PanelForge.Application.Features.Bible.Queries.GetBibleEntryHistory;
using PanelForge.Application.Features.Bible.Queries.GetBibleEntryUsages;
using PanelForge.Application.Features.Bible.Queries.GetSeriesBible;
using PanelForge.Application.Features.Bible.Commands.ReviewBibleEntryRevision;
using PanelForge.Application.Features.Bible.Queries.GetBibleDesignQueue;
using PanelForge.Application.Features.Bible.Queries.GetBibleWorkCells;
using PanelForge.Application.Features.Bible.Commands.Glossary;
using PanelForge.Application.Features.Bible.Queries.GetBibleGlossary;
using PanelForge.Domain.Enums;

namespace PanelForge.API.Controllers;

[ApiController]
[Authorize]
public sealed class BibleController : ControllerBase
{
    private readonly IMediator _mediator;

    public BibleController(IMediator mediator)
    {
        _mediator = mediator;
    }

    private Guid GetCurrentUserId()
    {
        var claim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value;
        return Guid.TryParse(claim, out var userId) ? userId : Guid.Empty;
    }

    /// <summary>
    /// GET /api/series/{seriesId}/bible
    /// Lấy toàn bộ danh mục Series Bible kèm revision mới nhất của từng mục (UC-04).
    /// </summary>
    [HttpGet("api/series/{seriesId:guid}/bible")]
    [RequireWorkspaceRole]
    [AllowPublisherRead]
    [ProducesResponseType(typeof(SeriesBibleDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetSeriesBible(
        [FromRoute] Guid seriesId,
        CancellationToken cancellationToken)
    {
        var query = new GetSeriesBibleQuery(seriesId);
        var result = await _mediator.Send(query, cancellationToken);

        if (!result.IsSuccess)
            return NotFound(new { error = result.ErrorMessage });

        return Ok(result.Value);
    }

    /// <summary>
    /// GET /api/series/{seriesId}/bible/at-chapter/{chapterNumber}
    /// Lấy snapshot Series Bible có hiệu lực tại một Chapter cụ thể (BR-15).
    /// </summary>
    [HttpGet("api/series/{seriesId:guid}/bible/at-chapter/{chapterNumber:int}")]
    [RequireWorkspaceRole]
    [ProducesResponseType(typeof(IReadOnlyList<BibleEntryDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetBibleEntriesAtChapter(
        [FromRoute] Guid seriesId,
        [FromRoute] int chapterNumber,
        CancellationToken cancellationToken,
        [FromQuery] bool canonOnly = false)
    {
        var query = new GetBibleEntriesAtChapterQuery(seriesId, chapterNumber, canonOnly);
        var result = await _mediator.Send(query, cancellationToken);

        if (!result.IsSuccess)
            return NotFound(new { error = result.ErrorMessage });

        return Ok(result.Value);
    }

    /// <summary>
    /// POST /api/series/{seriesId}/bible/entries
    /// Thêm mục mới vào Series Bible (Tự động khởi tạo Version 1 - BR-18, CF1 Step 8).
    /// V2.6 (Q19/Q20): Chỉ Writer mới có quyền tạo mục Bible; Producer chỉ đọc Bible.
    /// </summary>
    [HttpPost("api/series/{seriesId:guid}/bible/entries")]
    [RequireWorkspaceRole(WorkspaceRole.Writer)]
    [ProducesResponseType(typeof(BibleEntryDto), StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> CreateBibleEntry(
        [FromRoute] Guid seriesId,
        [FromBody] CreateBibleEntryRequest body,
        CancellationToken cancellationToken)
    {
        var command = new CreateBibleEntryCommand(
            SeriesId: seriesId,
            UserId: GetCurrentUserId(),
            Category: body.Category,
            Name: body.Name,
            Description: body.Description,
            DetailsJson: body.EffectiveDetailsJson,
            ReferenceImageUrl: body.EffectiveImageUrl,
            StageName: body.EffectiveStageName,
            IsCrowd: body.IsCrowd,
            Age: body.Age,
            ArtistNotes: body.ArtistNotes,
            Code: body.Code,
            Subtitle: body.Subtitle,
            Priority: body.Priority,
            StrictCheck: body.StrictCheck,
            Aliases: body.Aliases
        );

        var result = await _mediator.Send(command, cancellationToken);
        if (!result.IsSuccess)
        {
            if (result.ErrorCode == ResultErrorCodes.Forbidden)
                return StatusCode(StatusCodes.Status403Forbidden, new { error = result.ErrorMessage });

            if (result.ErrorCode == ResultErrorCodes.NotFound || result.ErrorMessage?.Contains("không tồn tại") == true)
                return NotFound(new { error = result.ErrorMessage });

            if (result.ErrorCode == ResultErrorCodes.Conflict)
                return Conflict(new { error = result.ErrorMessage, code = result.ErrorCode });

            return BadRequest(new { error = result.ErrorMessage });
        }

        return CreatedAtAction(nameof(GetSeriesBible), new { seriesId }, result.Value);
    }

    /// <summary>
    /// POST /api/series/{seriesId}/bible/entries/{entryId}/revisions
    /// Tạo phiên bản sửa đổi mới cho BibleEntry có hiệu lực từ một Chapter (Append-only BR-01, BR-15).
    /// V2.6 (Q19/Q20): Chỉ Writer mới có quyền tạo revision text; Producer chỉ đọc.
    /// </summary>
    [HttpPost("api/series/{seriesId:guid}/bible/entries/{entryId:guid}/revisions")]
    [RequireWorkspaceRole(WorkspaceRole.Writer)]
    [ProducesResponseType(typeof(BibleEntryRevisionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> AddBibleEntryRevision(
        [FromRoute] Guid seriesId,
        [FromRoute] Guid entryId,
        [FromBody] AddBibleEntryRevisionRequest body,
        CancellationToken cancellationToken)
    {
        var command = new AddBibleEntryRevisionCommand(
            SeriesId: seriesId,
            BibleEntryId: entryId,
            UserId: GetCurrentUserId(),
            Summary: body.EffectiveSummary,
            Name: body.Name,
            Description: body.Description,
            DetailsJson: body.EffectiveDetailsJson,
            ReferenceImageUrl: body.EffectiveImageUrl,
            StageName: body.EffectiveStageName,
            ExpectedVersionNumber: body.ExpectedVersionNumber,
            IsNewVariant: body.IsNewVariant,
            TargetRevisionId: body.TargetRevisionId,
            Age: body.Age,
            ArtistNotes: body.ArtistNotes
        );

        var result = await _mediator.Send(command, cancellationToken);
        if (!result.IsSuccess)
        {
            return result.ErrorCode switch
            {
                ResultErrorCodes.NotFound => NotFound(new { error = result.ErrorMessage }),
                ResultErrorCodes.Forbidden => StatusCode(StatusCodes.Status403Forbidden, new { error = result.ErrorMessage }),
                ResultErrorCodes.Conflict => Conflict(new { error = result.ErrorMessage, code = result.ErrorCode }),
                _ => BadRequest(new { error = result.ErrorMessage })
            };
        }

        return Ok(result.Value);
    }

    /// <summary>
    /// POST /api/series/{seriesId}/bible/entries/{entryId}/variants
    /// Tạo biến thể tạo hình mới cho BibleEntry (BIB-02, Q16).
    /// </summary>
    [HttpPost("api/series/{seriesId:guid}/bible/entries/{entryId:guid}/variants")]
    [RequireWorkspaceRole(WorkspaceRole.Writer)]
    [ProducesResponseType(typeof(BibleEntryRevisionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> CreateBibleVariant(
        [FromRoute] Guid seriesId,
        [FromRoute] Guid entryId,
        [FromBody] CreateBibleVariantRequest body,
        CancellationToken cancellationToken)
    {
        var command = new AddBibleEntryRevisionCommand(
            SeriesId: seriesId,
            BibleEntryId: entryId,
            UserId: GetCurrentUserId(),
            Summary: body.Summary,
            Name: body.Name,
            Description: body.Description,
            DetailsJson: body.DetailsJson,
            ReferenceImageUrl: body.ReferenceImageUrl,
            StageName: body.EffectiveStageName,
            IsNewVariant: true,
            Age: body.Age,
            ArtistNotes: body.ArtistNotes,
            ChapterId: body.ChapterId,
            BindTo: body.BindTo
        );

        var result = await _mediator.Send(command, cancellationToken);
        if (!result.IsSuccess)
        {
            return result.ErrorCode switch
            {
                ResultErrorCodes.NotFound => NotFound(new { error = result.ErrorMessage }),
                ResultErrorCodes.Forbidden => StatusCode(StatusCodes.Status403Forbidden, new { error = result.ErrorMessage }),
                ResultErrorCodes.Conflict or ResultErrorCodes.ScriptFrozen => Conflict(new { error = result.ErrorMessage, code = result.ErrorCode }),
                _ => BadRequest(new { error = result.ErrorMessage })
            };
        }

        return Ok(result.Value);
    }

    /// <summary>
    /// POST /api/series/{seriesId}/bible/entries/{entryId}/revisions/{revisionId}/confirm
    /// V2.6 (Q20): Editor xác nhận bản vẽ Concept = khoá Canon (chỉ Editor; Editor khác Artist đã nộp).
    /// </summary>
    [HttpPost("api/series/{seriesId:guid}/bible/entries/{entryId:guid}/revisions/{revisionId:guid}/confirm")]
    [RequireWorkspaceRole(WorkspaceRole.Editor)]
    [ProducesResponseType(typeof(BibleEntryRevisionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> ConfirmBibleEntryRevision(
        [FromRoute] Guid seriesId,
        [FromRoute] Guid entryId,
        [FromRoute] Guid revisionId,
        [FromBody] ConfirmBibleRevisionRequest? body,
        CancellationToken cancellationToken)
    {
        if (body is null || !body.ConceptEventId.HasValue || body.ConceptEventId.Value == Guid.Empty)
        {
            return BadRequest(new { error = "ConceptEventId là bắt buộc." });
        }

        var result = await _mediator.Send(
            new ConfirmBibleEntryRevisionCommand(seriesId, entryId, revisionId, GetCurrentUserId(), body.ConceptEventId.Value),
            cancellationToken);

        if (!result.IsSuccess)
        {
            return result.ErrorCode switch
            {
                ResultErrorCodes.NotFound => NotFound(new { error = result.ErrorMessage }),
                ResultErrorCodes.Forbidden => StatusCode(StatusCodes.Status403Forbidden, new { error = result.ErrorMessage }),
                ResultErrorCodes.Conflict => Conflict(new { error = result.ErrorMessage, code = result.ErrorCode }),
                _ => BadRequest(new { error = result.ErrorMessage })
            };
        }

        return Ok(result.Value);
    }

    /// <summary>
    /// GET /api/series/{seriesId}/bible/design-queue
    /// V2.5: Lấy hàng đợi việc thiết kế Bible cho Artist (các mục ở trạng thái Draft hoặc ReworkRequired).
    /// </summary>
    [HttpGet("api/series/{seriesId:guid}/bible/design-queue")]
    [RequireWorkspaceRole]
    [ProducesResponseType(typeof(IReadOnlyList<BibleDesignQueueItemDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetBibleDesignQueue(
        [FromRoute] Guid seriesId,
        CancellationToken cancellationToken,
        [FromQuery] bool includeCompleted = false,
        [FromQuery] bool assignedToMe = false)
    {
        var result = await _mediator.Send(
            new GetBibleDesignQueueQuery(seriesId, includeCompleted, assignedToMe ? GetCurrentUserId() : null),
            cancellationToken);
        if (!result.IsSuccess)
            return result.ErrorCode == ResultErrorCodes.Forbidden
                ? StatusCode(StatusCodes.Status403Forbidden, new { error = result.ErrorMessage })
                : NotFound(new { error = result.ErrorMessage });

        return Ok(result.Value);
    }

    [HttpPost("api/series/{seriesId:guid}/bible/entries/{entryId:guid}/revisions/{revisionId:guid}/start-design")]
    [RequireWorkspaceRole(WorkspaceRole.Artist)]
    public async Task<IActionResult> StartBibleDesign(
        [FromRoute] Guid seriesId,
        [FromRoute] Guid entryId,
        [FromRoute] Guid revisionId,
        CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(
            new PanelForge.Application.Features.Bible.Commands.StartBibleDesign.StartBibleDesignCommand(
                seriesId, entryId, revisionId, GetCurrentUserId()), cancellationToken);
        if (result.IsSuccess) return NoContent();
        return result.ErrorCode switch
        {
            ResultErrorCodes.Forbidden => StatusCode(StatusCodes.Status403Forbidden, new { error = result.ErrorMessage }),
            ResultErrorCodes.NotFound => NotFound(new { error = result.ErrorMessage }),
            _ => Conflict(new { error = result.ErrorMessage })
        };
    }

    /// <summary>
    /// GET /api/series/{seriesId}/bible/work-cells?mine=true
    /// Plan 18 (BWC-BE): ô việc Bible suy ra từ trạng thái (ArtistDesign, EditorLock, WriterComplete, GateBlock).
    /// mine=true chỉ trả ô mà vai Series của người gọi làm được (không có GateBlock).
    /// </summary>
    [HttpGet("api/series/{seriesId:guid}/bible/work-cells")]
    [RequireWorkspaceRole]
    [ProducesResponseType(typeof(IReadOnlyList<BibleWorkCellDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetBibleWorkCells(
        [FromRoute] Guid seriesId,
        [FromQuery] bool mine,
        CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new GetBibleWorkCellsQuery(seriesId, GetCurrentUserId(), mine), cancellationToken);
        if (!result.IsSuccess)
            return NotFound(new { error = result.ErrorMessage });

        return Ok(result.Value);
    }

    /// <summary>
    /// POST /api/series/{seriesId}/bible/entries/{entryId}/revisions/{revisionId}/request-rework
    /// Writer/Editor (khi duyệt) hoặc Producer (thay vì khoá) yêu cầu Artist vẽ lại kèm nhận xét (-> ReworkRequired).
    /// </summary>
    [HttpPost("api/series/{seriesId:guid}/bible/entries/{entryId:guid}/revisions/{revisionId:guid}/request-rework")]
    [RequireWorkspaceRole(WorkspaceRole.Producer, WorkspaceRole.Writer, WorkspaceRole.Editor)]
    [ProducesResponseType(typeof(BibleEntryRevisionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> RequestReworkBibleEntryRevision(
        [FromRoute] Guid seriesId,
        [FromRoute] Guid entryId,
        [FromRoute] Guid revisionId,
        [FromBody] RequestReworkBibleRevisionRequest body,
        CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(
            new RequestReworkBibleEntryRevisionCommand(seriesId, entryId, revisionId, GetCurrentUserId(), body.EffectiveReason),
            cancellationToken);

        if (!result.IsSuccess)
        {
            return result.ErrorCode switch
            {
                ResultErrorCodes.NotFound => NotFound(new { error = result.ErrorMessage }),
                ResultErrorCodes.Forbidden => StatusCode(StatusCodes.Status403Forbidden, new { error = result.ErrorMessage }),
                ResultErrorCodes.Conflict => Conflict(new { error = result.ErrorMessage, code = result.ErrorCode }),
                _ => BadRequest(new { error = result.ErrorMessage })
            };
        }

        return Ok(result.Value);
    }

    /// <summary>
    /// POST /api/series/{seriesId}/bible/entries/{entryId}/concept
    /// V2.5: Artist tải lên bản vẽ thiết kế / Model Sheet cho phiên bản hiện hành (-> ConceptSubmitted). Chỉ ảnh = thêm sự kiện,
    /// không tăng version; kèm sửa nội dung = phiên bản mới; phiên bản đã khoá = 409 (dùng /supersede).
    /// </summary>
    [HttpPost("api/series/{seriesId:guid}/bible/entries/{entryId:guid}/concept")]
    [RequireWorkspaceRole(WorkspaceRole.Artist)]
    [ProducesResponseType(typeof(BibleEntryRevisionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> SubmitConceptArt(
        [FromRoute] Guid seriesId,
        [FromRoute] Guid entryId,
        [FromBody] SubmitConceptArtRequest body,
        CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(
            new SubmitBibleConceptCommand(seriesId, entryId, GetCurrentUserId(), body), cancellationToken);
        if (!result.IsSuccess)
        {
            return result.ErrorCode switch
            {
                ResultErrorCodes.NotFound => NotFound(new { error = result.ErrorMessage }),
                ResultErrorCodes.Forbidden => StatusCode(StatusCodes.Status403Forbidden, new { error = result.ErrorMessage }),
                ResultErrorCodes.Conflict => Conflict(new { error = result.ErrorMessage, code = result.ErrorCode }),
                _ => BadRequest(new { error = result.ErrorMessage })
            };
        }

        return Ok(result.Value);
    }

    /// <summary>PUT .../entries/{entryId}/assignee — Editor giao (hoặc bỏ giao khi artistUserId null) người vẽ cho cả mục.</summary>
    [HttpPut("api/series/{seriesId:guid}/bible/entries/{entryId:guid}/assignee")]
    [RequireWorkspaceRole(WorkspaceRole.Editor)]
    [ProducesResponseType(typeof(BibleDesignAssignmentDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> AssignEntryDesign(
        [FromRoute] Guid seriesId,
        [FromRoute] Guid entryId,
        [FromBody] AssignBibleDesignRequest body,
        CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new AssignBibleDesignCommand(seriesId, GetCurrentUserId(),
            [new BibleDesignAssignmentItem(entryId, null, body.ArtistUserId, body.DueDate)]), cancellationToken);
        return result.IsSuccess ? Ok(result.Value![0]) : AssignmentFailure(result);
    }

    /// <summary>PUT .../entries/{entryId}/revisions/{revisionId}/assignee — Editor giao người vẽ riêng cho một thời kỳ.</summary>
    [HttpPut("api/series/{seriesId:guid}/bible/entries/{entryId:guid}/revisions/{revisionId:guid}/assignee")]
    [RequireWorkspaceRole(WorkspaceRole.Editor)]
    [ProducesResponseType(typeof(BibleDesignAssignmentDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> AssignRevisionDesign(
        [FromRoute] Guid seriesId,
        [FromRoute] Guid entryId,
        [FromRoute] Guid revisionId,
        [FromBody] AssignBibleDesignRequest body,
        CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new AssignBibleDesignCommand(seriesId, GetCurrentUserId(),
            [new BibleDesignAssignmentItem(entryId, revisionId, body.ArtistUserId, body.DueDate)]), cancellationToken);
        return result.IsSuccess ? Ok(result.Value![0]) : AssignmentFailure(result);
    }

    /// <summary>POST .../bible/assignments — Editor giao nhiều mục/thời kỳ một lần; một dòng lỗi thì không lưu dòng nào.</summary>
    [HttpPost("api/series/{seriesId:guid}/bible/assignments")]
    [RequireWorkspaceRole(WorkspaceRole.Editor)]
    [ProducesResponseType(typeof(IReadOnlyList<BibleDesignAssignmentDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> AssignDesignBulk(
        [FromRoute] Guid seriesId,
        [FromBody] AssignBibleDesignBulkRequest body,
        CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(
            new AssignBibleDesignCommand(seriesId, GetCurrentUserId(), body.Items ?? []), cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : AssignmentFailure(result);
    }

    private IActionResult AssignmentFailure<T>(Result<T> result) => result.ErrorCode switch
    {
        ResultErrorCodes.NotFound => NotFound(new { error = result.ErrorMessage }),
        ResultErrorCodes.Forbidden => StatusCode(StatusCodes.Status403Forbidden, new { error = result.ErrorMessage }),
        ResultErrorCodes.Conflict => Conflict(new { error = result.ErrorMessage, code = result.ErrorCode }),
        _ => BadRequest(new { error = result.ErrorMessage })
    };

    /// <summary>
    /// POST /api/series/{seriesId}/bible/entries/{entryId}/revisions/{revisionId}/supersede
    /// Writer thay thế một bản character sheet đã khoá: tạo revision mới cùng chương, ghi lý do.
    /// V2.6 (Q19/Q20): Chỉ Writer mới có quyền supersede.
    /// </summary>
    [HttpPost("api/series/{seriesId:guid}/bible/entries/{entryId:guid}/revisions/{revisionId:guid}/supersede")]
    [RequireWorkspaceRole(WorkspaceRole.Writer)]
    [ProducesResponseType(typeof(BibleEntryRevisionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> SupersedeBibleEntryRevision(
        [FromRoute] Guid seriesId,
        [FromRoute] Guid entryId,
        [FromRoute] Guid revisionId,
        [FromBody] SupersedeBibleEntryRevisionRequest body,
        CancellationToken cancellationToken)
    {
        var command = new AddBibleEntryRevisionCommand(
            SeriesId: seriesId,
            BibleEntryId: entryId,
            UserId: GetCurrentUserId(),
            Summary: body.Reason,
            Name: body.Name,
            Description: body.Description,
            DetailsJson: body.EffectiveDetailsJson,
            ReferenceImageUrl: body.EffectiveImageUrl,
            ExpectedVersionNumber: body.ExpectedVersionNumber,
            SupersedesRevisionId: revisionId,
            SupersedeReason: body.Reason,
            StageName: body.EffectiveStageName,
            ChapterId: body.ChapterId,
            Age: body.Age,
            ArtistNotes: body.ArtistNotes
        );
        var result = await _mediator.Send(command, cancellationToken);
        if (!result.IsSuccess)
        {
            return result.ErrorCode switch
            {
                ResultErrorCodes.NotFound => NotFound(new { error = result.ErrorMessage }),
                ResultErrorCodes.Forbidden => StatusCode(StatusCodes.Status403Forbidden, new { error = result.ErrorMessage }),
                ResultErrorCodes.Conflict => Conflict(new { error = result.ErrorMessage, code = result.ErrorCode }),
                _ => BadRequest(new { error = result.ErrorMessage })
            };
        }

        return Ok(result.Value);
    }

    /// <summary>
    /// POST /api/series/{seriesId}/bible/entries/{entryId}/revisions/{revisionId}/cancel-replacement
    /// Writer huỷ bản thay thế chưa có sự kiện kiểm duyệt (Q23); binding đang trỏ bản đó quay về bản kế thừa.
    /// </summary>
    [HttpPost("api/series/{seriesId:guid}/bible/entries/{entryId:guid}/revisions/{revisionId:guid}/cancel-replacement")]
    [RequireWorkspaceRole(WorkspaceRole.Writer)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> CancelReplacementRevision(
        [FromRoute] Guid seriesId,
        [FromRoute] Guid entryId,
        [FromRoute] Guid revisionId,
        CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(
            new CancelReplacementRevisionCommand(seriesId, entryId, revisionId, GetCurrentUserId()),
            cancellationToken);

        if (!result.IsSuccess)
        {
            return result.ErrorCode switch
            {
                ResultErrorCodes.NotFound => NotFound(new { error = result.ErrorMessage }),
                ResultErrorCodes.Conflict => Conflict(new { error = result.ErrorMessage, code = result.ErrorCode }),
                _ => BadRequest(new { error = result.ErrorMessage })
            };
        }

        return Ok(new { success = true });
    }

    /// <summary>
    /// POST /api/series/{seriesId}/bible/revisions/{revisionId}/endorse
    /// Soft Writer endorsement (non-blocking) khi bản vẽ đang ở ConceptSubmitted.
    /// </summary>
    [HttpPost("api/series/{seriesId:guid}/bible/revisions/{revisionId:guid}/endorse")]
    [RequireWorkspaceRole(WorkspaceRole.Writer)]
    [ProducesResponseType(typeof(BibleEntryRevisionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> EndorseBibleRevision(
        [FromRoute] Guid seriesId,
        [FromRoute] Guid revisionId,
        [FromBody] EndorseBibleRevisionRequest? body,
        CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(
            new EndorseBibleRevisionCommand(seriesId, revisionId, GetCurrentUserId(), body?.Endorse),
            cancellationToken);

        if (!result.IsSuccess)
        {
            return result.ErrorCode switch
            {
                ResultErrorCodes.NotFound => NotFound(new { error = result.ErrorMessage }),
                ResultErrorCodes.Conflict => Conflict(new { error = result.ErrorMessage, code = result.ErrorCode }),
                _ => BadRequest(new { error = result.ErrorMessage })
            };
        }

        return Ok(result.Value);
    }

    /// <summary>
    /// DELETE /api/series/{seriesId}/bible/revisions/{revisionId}/cancel-replacement
    /// Writer huỷ bản thay thế chưa khoá và chưa có lịch sử kiểm duyệt.
    /// </summary>
    [HttpDelete("api/series/{seriesId:guid}/bible/revisions/{revisionId:guid}/cancel-replacement")]
    [RequireWorkspaceRole(WorkspaceRole.Writer)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> CancelReplacementRevisionById(
        [FromRoute] Guid seriesId,
        [FromRoute] Guid revisionId,
        CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(
            new CancelReplacementRevisionCommand(seriesId, null, revisionId, GetCurrentUserId()),
            cancellationToken);

        if (!result.IsSuccess)
        {
            return result.ErrorCode switch
            {
                ResultErrorCodes.NotFound => NotFound(new { error = result.ErrorMessage }),
                ResultErrorCodes.Conflict => Conflict(new { error = result.ErrorMessage, code = result.ErrorCode }),
                _ => BadRequest(new { error = result.ErrorMessage })
            };
        }

        return Ok(new { success = true });
    }

    /// <summary>
    /// POST /api/series/{seriesId}/bible/entries/{entryId}/crowd
    /// Bật/tắt cờ Quần chúng cho mục Bible (BIB-13, 7A, Q19). Chỉ Writer của Series (chốt 2026-12-03).
    /// </summary>
    [HttpPost("api/series/{seriesId:guid}/bible/entries/{entryId:guid}/crowd")]
    [RequireWorkspaceRole(WorkspaceRole.Writer)]
    [ProducesResponseType(typeof(BibleEntryDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> SetBibleEntryCrowd(
        [FromRoute] Guid seriesId,
        [FromRoute] Guid entryId,
        [FromBody] SetBibleEntryCrowdRequest request,
        CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(
            new SetBibleEntryCrowdCommand(seriesId, entryId, request.IsCrowd, GetCurrentUserId()),
            cancellationToken);

        if (!result.IsSuccess)
        {
            return result.ErrorCode switch
            {
                ResultErrorCodes.NotFound => NotFound(new { error = result.ErrorMessage }),
                ResultErrorCodes.Forbidden => StatusCode(StatusCodes.Status403Forbidden, new { error = result.ErrorMessage }),
                _ => BadRequest(new { error = result.ErrorMessage })
            };
        }

        return Ok(result.Value);
    }

    /// <summary>
    /// POST /api/series/{seriesId}/bible/entries/{entryId}/define
    /// Writer viết định nghĩa cho mục nháp (IsStub) (BIB-13, 4A, Q19).
    /// </summary>
    [HttpPost("api/series/{seriesId:guid}/bible/entries/{entryId:guid}/define")]
    [RequireWorkspaceRole(WorkspaceRole.Writer)]
    [ProducesResponseType(typeof(BibleEntryDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> DefineBibleEntry(
        [FromRoute] Guid seriesId,
        [FromRoute] Guid entryId,
        [FromBody] DefineBibleEntryRequest request,
        CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(
            new DefineBibleEntryCommand(
                SeriesId: seriesId,
                BibleEntryId: entryId,
                UserId: GetCurrentUserId(),
                Name: request.Name,
                Description: request.Description,
                DetailsJson: request.EffectiveDetailsJson,
                ReferenceImageUrl: request.ReferenceImageUrl,
                Age: request.Age,
                ArtistNotes: request.ArtistNotes,
                Subtitle: request.Subtitle,
                StageName: request.EffectiveStageName),
            cancellationToken);

        if (!result.IsSuccess)
        {
            return result.ErrorCode switch
            {
                ResultErrorCodes.NotFound => NotFound(new { error = result.ErrorMessage }),
                ResultErrorCodes.Forbidden => StatusCode(StatusCodes.Status403Forbidden, new { error = result.ErrorMessage }),
                ResultErrorCodes.Conflict => Conflict(new { error = result.ErrorMessage, code = result.ErrorCode }),
                _ => BadRequest(new { error = result.ErrorMessage })
            };
        }

        return Ok(result.Value);
    }

    /// <summary>
    /// POST /api/chapters/{chapterId}/cast/{entryId}/revision
    /// Writer đổi bản gắn cho chương hoặc trả về bản kế thừa (BIB-13, Q18, Q19, Q23, Q24).
    /// </summary>
    [HttpPost("api/chapters/{chapterId:guid}/cast/{entryId:guid}/revision")]
    [RequireWorkspaceRole(WorkspaceRole.Writer)]
    [ProducesResponseType(typeof(SetChapterCastRevisionResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> SetChapterCastRevision(
        [FromRoute] Guid chapterId,
        [FromRoute] Guid entryId,
        [FromBody] SetChapterCastRevisionRequest? request,
        CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(
            new SetChapterCastRevisionCommand(chapterId, entryId, request?.RevisionId, GetCurrentUserId()),
            cancellationToken);

        if (!result.IsSuccess)
        {
            return result.ErrorCode switch
            {
                ResultErrorCodes.NotFound => NotFound(new { error = result.ErrorMessage }),
                ResultErrorCodes.Forbidden => StatusCode(StatusCodes.Status403Forbidden, new { error = result.ErrorMessage }),
                ResultErrorCodes.Conflict => Conflict(new { error = result.ErrorMessage, code = result.ErrorCode }),
                _ => BadRequest(new { error = result.ErrorMessage })
            };
        }

        return Ok(result.Value);
    }

    /// <summary>
    /// GET /api/chapters/{chapterId}/cast/{entryId}/revision/preview?revisionId=
    /// Xem trước việc đổi bản (Q23 điểm 6): trả các chương sau sẽ kế thừa và cảnh báo chương đã đóng băng, không lưu.
    /// Bỏ trống revisionId = xem trước việc trả về bản kế thừa.
    /// </summary>
    [HttpGet("api/chapters/{chapterId:guid}/cast/{entryId:guid}/revision/preview")]
    [RequireWorkspaceRole(WorkspaceRole.Writer)]
    [ProducesResponseType(typeof(SetChapterCastRevisionResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> PreviewChapterCastRevision(
        [FromRoute] Guid chapterId,
        [FromRoute] Guid entryId,
        [FromQuery] Guid? revisionId,
        CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(
            new PreviewChapterCastRevisionQuery(chapterId, entryId, revisionId, GetCurrentUserId()),
            cancellationToken);

        if (!result.IsSuccess)
        {
            return result.ErrorCode switch
            {
                ResultErrorCodes.NotFound => NotFound(new { error = result.ErrorMessage }),
                ResultErrorCodes.Conflict => Conflict(new { error = result.ErrorMessage, code = result.ErrorCode }),
                _ => BadRequest(new { error = result.ErrorMessage })
            };
        }

        return Ok(result.Value);
    }

    /// <summary>
    /// POST /api/series/{seriesId}/bible/assets (multipart/form-data: file) — Artist tải ảnh reference sheet (PNG/JPEG/WebP, giới hạn theo upload-limits).
    /// Trả về <c>url</c> để gửi vào <c>referenceImageUrl</c> khi tạo mục hoặc thêm revision.
    /// </summary>
    [HttpPost("api/series/{seriesId:guid}/bible/assets")]
    [RequireWorkspaceRole(WorkspaceRole.Artist)]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(PanelForge.Domain.Entities.Workspaces.UploadLimitPolicy.ImageCeilingBytes + 1024 * 1024)]
    [RequestFormLimits(MultipartBodyLengthLimit = PanelForge.Domain.Entities.Workspaces.UploadLimitPolicy.ImageCeilingBytes + 1024 * 1024)]
    [ProducesResponseType(typeof(BibleReferenceImageDto), StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> UploadReferenceImage(
        [FromRoute] Guid seriesId, IFormFile? file, CancellationToken cancellationToken)
    {
        if (file is null || file.Length == 0)
            return BadRequest(new { error = "Thiếu file ảnh." });

        using var buffer = new MemoryStream();
        await file.CopyToAsync(buffer, cancellationToken);

        var result = await _mediator.Send(new UploadBibleReferenceImageCommand(seriesId, buffer.ToArray()), cancellationToken);
        if (result.IsSuccess) return Created(result.Value!.Url, result.Value);
        return result.ErrorCode == ResultErrorCodes.FileTooLarge
            ? StatusCode(StatusCodes.Status413PayloadTooLarge, new { error = result.ErrorMessage, code = result.ErrorCode })
            : BadRequest(new { error = result.ErrorMessage, code = result.ErrorCode });
    }

    /// <summary>
    /// GET /api/series/{seriesId}/bible/assets/{sha256} — ảnh reference sheet, mọi thành viên Workspace (FR-Artist-04).
    /// Cần Bearer: FE tải bằng fetch rồi hiển thị qua blob URL.
    /// </summary>
    [HttpGet("api/series/{seriesId:guid}/bible/assets/{sha256}")]
    [RequireWorkspaceRole]
    [ProducesResponseType(typeof(FileResult), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetReferenceImage(
        [FromRoute] Guid seriesId, [FromRoute] string sha256, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new GetBibleReferenceImageQuery(seriesId, sha256), cancellationToken);
        if (!result.IsSuccess)
            return NotFound(new { error = result.ErrorMessage });

        // Nội dung gắn theo hash nên không đổi; vẫn là tài sản nội bộ nên chỉ cache ở trình duyệt
        Response.Headers.CacheControl = "private, max-age=86400, immutable";
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        return File(result.Value!.Content, result.Value.ContentType);
    }

    /// <summary>
    /// GET /api/panels/{panelId}/bible — mục Bible của các nhân vật nói trong Panel, bản canon đã khoá
    /// có hiệu lực ở chương của Panel (UC-07 bước 1, BR-15). Dùng cho drawer tham chiếu trong task của Artist.
    /// </summary>
    [HttpGet("api/panels/{panelId:guid}/bible")]
    [RequireWorkspaceRole]
    [ProducesResponseType(typeof(IReadOnlyList<BibleEntryDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetPanelBible([FromRoute] Guid panelId, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new GetPanelBibleQuery(panelId), cancellationToken);
        if (!result.IsSuccess)
            return NotFound(new { error = result.ErrorMessage });

        return Ok(result.Value);
    }

    /// <summary>
    /// GET /api/series/{seriesId}/bible/entries/{entryId}/history
    /// Lấy toàn bộ lịch sử các phiên bản của một mục trong Bible (BR-18).
    /// </summary>
    [HttpGet("api/series/{seriesId:guid}/bible/entries/{entryId:guid}/history")]
    [RequireWorkspaceRole]
    [ProducesResponseType(typeof(IReadOnlyList<BibleEntryRevisionDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetBibleEntryHistory(
        [FromRoute] Guid seriesId,
        [FromRoute] Guid entryId,
        CancellationToken cancellationToken)
    {
        var query = new GetBibleEntryHistoryQuery(seriesId, entryId);
        var result = await _mediator.Send(query, cancellationToken);

        if (!result.IsSuccess)
            return NotFound(new { error = result.ErrorMessage });

        return Ok(result.Value);
    }
    /// <summary>
    /// GET /api/series/{seriesId}/bible/entries/{entryId}/usages
    /// Các chương có kịch bản dùng mục này (người nói hoặc @Tag) và đã đạt điều kiện Canon của Gate 1 chưa (BR-21).
    /// </summary>
    [HttpGet("api/series/{seriesId:guid}/bible/entries/{entryId:guid}/usages")]
    [RequireWorkspaceRole]
    [ProducesResponseType(typeof(IReadOnlyList<BibleEntryUsageDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetBibleEntryUsages(
        [FromRoute] Guid seriesId,
        [FromRoute] Guid entryId,
        CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new GetBibleEntryUsagesQuery(seriesId, entryId), cancellationToken);
        if (!result.IsSuccess)
            return NotFound(new { error = result.ErrorMessage });

        return Ok(result.Value);
    }

    /// <summary>
    /// DELETE /api/series/{seriesId}/bible/entries/{entryId}/revisions/{revisionId}
    /// Xóa một bản sửa đổi (revision) của mục Bible (chỉ cho phép nếu chưa khóa Canon và không phải bản gốc ban đầu).
    /// </summary>
    [HttpDelete("api/series/{seriesId:guid}/bible/entries/{entryId:guid}/revisions/{revisionId:guid}")]
    [RequireWorkspaceRole(WorkspaceRole.Writer)] // TASK-41.6 #3: Producer chỉ đọc Bible (Q19)
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> DeleteRevision(
        [FromRoute] Guid seriesId,
        [FromRoute] Guid entryId,
        [FromRoute] Guid revisionId,
        CancellationToken cancellationToken)
    {
        var userId = GetCurrentUserId();
        var result = await _mediator.Send(new DeleteBibleEntryRevisionCommand(seriesId, entryId, revisionId, userId), cancellationToken);
        if (!result.IsSuccess)
        {
            if (result.ErrorCode == ResultErrorCodes.NotFound) return NotFound(new { error = result.ErrorMessage });
            return BadRequest(new { error = result.ErrorMessage });
        }
        return NoContent();
    }

    /// <summary>
    /// GET /api/series/{seriesId}/bible/entries/{entryId}/revisions/{revisionId}/comments
    /// Lấy danh sách góp ý và thảo luận của một revision.
    /// </summary>
    [HttpGet("api/series/{seriesId:guid}/bible/entries/{entryId:guid}/revisions/{revisionId:guid}/comments")]
    [RequireWorkspaceRole]
    [ProducesResponseType(typeof(IReadOnlyList<BibleConceptCommentDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetConceptComments(
        [FromRoute] Guid seriesId,
        [FromRoute] Guid entryId,
        [FromRoute] Guid revisionId,
        CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(
            new GetBibleConceptCommentsQuery(seriesId, entryId, revisionId), cancellationToken);

        if (!result.IsSuccess)
            return NotFound(new { error = result.ErrorMessage });

        return Ok(result.Value);
    }

    /// <summary>
    /// POST /api/series/{seriesId}/bible/entries/{entryId}/revisions/{revisionId}/comments
    /// Thêm góp ý gốc cho một phiên bản ConceptArt (chỉ Writer và Editor).
    /// </summary>
    [HttpPost("api/series/{seriesId:guid}/bible/entries/{entryId:guid}/revisions/{revisionId:guid}/comments")]
    [RequireWorkspaceRole(WorkspaceRole.Writer, WorkspaceRole.Editor)]
    [ProducesResponseType(typeof(BibleConceptCommentDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> CreateConceptComment(
        [FromRoute] Guid seriesId,
        [FromRoute] Guid entryId,
        [FromRoute] Guid revisionId,
        [FromBody] CreateConceptCommentRequest body,
        CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(
            new CreateBibleConceptCommentCommand(seriesId, entryId, revisionId, GetCurrentUserId(), body), cancellationToken);

        if (!result.IsSuccess)
        {
            return result.ErrorCode switch
            {
                ResultErrorCodes.NotFound => NotFound(new { error = result.ErrorMessage }),
                ResultErrorCodes.Conflict => Conflict(new { error = result.ErrorMessage, code = result.ErrorCode }),
                _ => BadRequest(new { error = result.ErrorMessage })
            };
        }

        return Ok(result.Value);
    }

    /// <summary>
    /// POST /api/series/{seriesId}/bible/entries/{entryId}/revisions/{revisionId}/comments/{commentId}/replies
    /// Trả lời góp ý (chỉ Writer, Editor, Artist).
    /// </summary>
    [HttpPost("api/series/{seriesId:guid}/bible/entries/{entryId:guid}/revisions/{revisionId:guid}/comments/{commentId:guid}/replies")]
    [RequireWorkspaceRole(WorkspaceRole.Writer, WorkspaceRole.Editor, WorkspaceRole.Artist)]
    [ProducesResponseType(typeof(BibleConceptCommentDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ReplyConceptComment(
        [FromRoute] Guid seriesId,
        [FromRoute] Guid entryId,
        [FromRoute] Guid revisionId,
        [FromRoute] Guid commentId,
        [FromBody] ReplyConceptCommentRequest body,
        CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(
            new ReplyBibleConceptCommentCommand(seriesId, entryId, revisionId, commentId, GetCurrentUserId(), body), cancellationToken);

        if (!result.IsSuccess)
        {
            return result.ErrorCode switch
            {
                ResultErrorCodes.NotFound => NotFound(new { error = result.ErrorMessage }),
                _ => BadRequest(new { error = result.ErrorMessage })
            };
        }

        return Ok(result.Value);
    }

    /// <summary>
    /// POST /api/series/{seriesId}/bible/entries/{entryId}/revisions/{revisionId}/comments/{commentId}/resolve
    /// Đánh dấu góp ý đã được xử lý (chỉ Writer và Editor).
    /// </summary>
    [HttpPost("api/series/{seriesId:guid}/bible/entries/{entryId:guid}/revisions/{revisionId:guid}/comments/{commentId:guid}/resolve")]
    [RequireWorkspaceRole(WorkspaceRole.Writer, WorkspaceRole.Editor)]
    [ProducesResponseType(typeof(BibleConceptCommentDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ResolveConceptComment(
        [FromRoute] Guid seriesId,
        [FromRoute] Guid entryId,
        [FromRoute] Guid revisionId,
        [FromRoute] Guid commentId,
        [FromQuery] bool resolve = true,
        CancellationToken cancellationToken = default)
    {
        var result = await _mediator.Send(
            new ResolveBibleConceptCommentCommand(seriesId, entryId, revisionId, commentId, GetCurrentUserId(), resolve), cancellationToken);

        if (!result.IsSuccess)
        {
            return result.ErrorCode switch
            {
                ResultErrorCodes.NotFound => NotFound(new { error = result.ErrorMessage }),
                _ => BadRequest(new { error = result.ErrorMessage })
            };
        }

        return Ok(result.Value);
    }

    /// <summary>
    /// GET /api/series/{seriesId}/bible/glossary?lang=en
    /// Bảng thuật ngữ dịch của Series (BR-34, TASK-401): mọi mục có tên riêng kèm cách viết đã chốt (term null = chưa chốt).
    /// </summary>
    [HttpGet("api/series/{seriesId:guid}/bible/glossary")]
    [RequireWorkspaceRole]
    [ProducesResponseType(typeof(IReadOnlyList<BibleGlossaryRowDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetGlossary(
        [FromRoute] Guid seriesId, [FromQuery] string lang, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new GetBibleGlossaryQuery(seriesId, lang), cancellationToken);
        return GlossaryResult(result);
    }

    /// <summary>
    /// PUT /api/series/{seriesId}/bible/entries/{entryId}/glossary/{lang}
    /// Chốt hoặc đổi cách viết của mục trong ngôn ngữ dịch. Màn dịch cảnh báo bóng nào dùng khác (GLOSSARY_MISMATCH).
    /// Producer/Writer/Editor, hoặc Artist/Letterer đang được giao ấn bản đã mở ở đúng ngôn ngữ này (403 nếu không).
    /// </summary>
    [HttpPut("api/series/{seriesId:guid}/bible/entries/{entryId:guid}/glossary/{lang}")]
    [RequireWorkspaceRole(WorkspaceRole.Producer, WorkspaceRole.Writer, WorkspaceRole.Editor, WorkspaceRole.Artist, WorkspaceRole.Letterer)]
    [ProducesResponseType(typeof(BibleGlossaryTermDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> UpsertGlossaryTerm(
        [FromRoute] Guid seriesId, [FromRoute] Guid entryId, [FromRoute] string lang,
        [FromBody] UpsertGlossaryTermRequest body, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new UpsertBibleGlossaryTermCommand(seriesId, entryId, lang, body.Term, GetCurrentUserId()), cancellationToken);
        return GlossaryResult(result);
    }

    /// <summary>DELETE /api/series/{seriesId}/bible/entries/{entryId}/glossary/{lang}: bỏ thuật ngữ đã chốt.</summary>
    [HttpDelete("api/series/{seriesId:guid}/bible/entries/{entryId:guid}/glossary/{lang}")]
    [RequireWorkspaceRole(WorkspaceRole.Producer, WorkspaceRole.Writer, WorkspaceRole.Editor, WorkspaceRole.Artist, WorkspaceRole.Letterer)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> DeleteGlossaryTerm(
        [FromRoute] Guid seriesId, [FromRoute] Guid entryId, [FromRoute] string lang, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new DeleteBibleGlossaryTermCommand(seriesId, entryId, lang, GetCurrentUserId()), cancellationToken);
        return result.IsSuccess ? NoContent() : GlossaryResult(result);
    }

    private IActionResult GlossaryResult<T>(Result<T> result)
    {
        if (result.IsSuccess) return Ok(result.Value);
        return result.ErrorCode switch
        {
            ResultErrorCodes.NotFound => NotFound(new { error = result.ErrorMessage }),
            ResultErrorCodes.Conflict => Conflict(new { error = result.ErrorMessage, code = result.ErrorCode }),
            ResultErrorCodes.Forbidden => StatusCode(StatusCodes.Status403Forbidden, new { error = result.ErrorMessage }),
            _ => BadRequest(new { error = result.ErrorMessage })
        };
    }
}

public sealed record UpsertGlossaryTermRequest(string Term);

public sealed record SetBibleEntryCrowdRequest(bool IsCrowd);

public sealed record SetChapterCastRevisionRequest(Guid? RevisionId = null);

public sealed record DefineBibleEntryRequest(
    string Name,
    string Description,
    string? DetailsJson = null,
    string? ReferenceImageUrl = null,
    string? Age = null,
    string? ArtistNotes = null,
    string? Subtitle = null,
    string? Code = null,
    BiblePriority Priority = BiblePriority.Standard,
    bool StrictCheck = true,
    IReadOnlyList<string>? Aliases = null,
    string? StageName = null,
    string? VariantLabel = null
)
{
    public string? EffectiveStageName => !string.IsNullOrWhiteSpace(StageName) ? StageName.Trim() : VariantLabel?.Trim();
    public string EffectiveDetailsJson => (!string.IsNullOrWhiteSpace(Age) || !string.IsNullOrWhiteSpace(ArtistNotes))
        ? PanelForge.Application.Features.Bible.Common.BibleDetailsParser.Serialize(Age, ArtistNotes)
        : (string.IsNullOrWhiteSpace(DetailsJson) ? "{}" : PanelForge.Application.Features.Bible.Common.BibleDetailsParser.NormalizeJson(DetailsJson));
}

