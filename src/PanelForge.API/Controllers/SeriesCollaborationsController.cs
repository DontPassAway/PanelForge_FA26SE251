using System.Security.Claims;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PanelForge.Application.Common;
using PanelForge.Application.Features.SeriesCollaborations;

namespace PanelForge.API.Controllers;

/// <summary>Hợp tác Writer–Studio (spec V3 §15). Quyền do handler kiểm: chủ Series viết riêng, Producer của Studio nhận.</summary>
[ApiController]
[Authorize]
public sealed class SeriesCollaborationsController(IMediator mediator) : ControllerBase
{
    private Guid CurrentUserId =>
        Guid.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var id) ? id : Guid.Empty;

    [HttpPost("api/series/{seriesId:guid}/collaborations")]
    [ProducesResponseType(typeof(SeriesCollaborationDto), StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Propose(Guid seriesId, [FromBody] ProposeSeriesCollaborationRequest body, CancellationToken ct)
    {
        var result = await mediator.Send(new ProposeSeriesCollaborationCommand(
            seriesId, CurrentUserId, body.ProducerEmail, body.SampleChapterIds, body.TermsAccepted, body.Message, body.StudioWorkspaceId), ct);
        return result.IsSuccess ? StatusCode(StatusCodes.Status201Created, result.Value) : ToError(result);
    }

    [HttpGet("api/series-collaborations/mine")]
    [ProducesResponseType(typeof(IReadOnlyList<SeriesCollaborationDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> Mine(CancellationToken ct) =>
        ToResult(await mediator.Send(new GetMySeriesCollaborationsQuery(CurrentUserId), ct));

    [HttpGet("api/workspaces/{workspaceId:guid}/collaborations")]
    [ProducesResponseType(typeof(IReadOnlyList<SeriesCollaborationDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> Inbox(Guid workspaceId, CancellationToken ct) =>
        ToResult(await mediator.Send(new GetStudioCollaborationInboxQuery(workspaceId, CurrentUserId), ct));

    [HttpGet("api/series-collaborations/{id:guid}/samples/{chapterId:guid}")]
    [ProducesResponseType(typeof(CollaborationSampleScriptDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Sample(Guid id, Guid chapterId, CancellationToken ct) =>
        ToResult(await mediator.Send(new GetCollaborationSampleQuery(id, chapterId, CurrentUserId), ct));

    [HttpPost("api/series-collaborations/{id:guid}/withdraw")]
    [ProducesResponseType(typeof(SeriesCollaborationDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Withdraw(Guid id, CancellationToken ct) =>
        ToResult(await mediator.Send(new WithdrawSeriesCollaborationCommand(id, CurrentUserId), ct));

    [HttpPost("api/series-collaborations/{id:guid}/decline")]
    [ProducesResponseType(typeof(SeriesCollaborationDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Decline(Guid id, [FromBody] DeclineSeriesCollaborationRequest body, CancellationToken ct) =>
        ToResult(await mediator.Send(new DeclineSeriesCollaborationCommand(id, CurrentUserId, body.Reason), ct));

    [HttpPost("api/series-collaborations/{id:guid}/accept")]
    [ProducesResponseType(typeof(SeriesCollaborationDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Accept(Guid id, [FromBody] AcceptSeriesCollaborationRequest body, CancellationToken ct) =>
        ToResult(await mediator.Send(new AcceptSeriesCollaborationCommand(id, CurrentUserId, body.ReadingDirection), ct));

    [HttpGet("api/series/{sourceSeriesId:guid}/studio-chapters")]
    [ProducesResponseType(typeof(IReadOnlyList<StudioChapterStateDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> StudioChapters(Guid sourceSeriesId, CancellationToken ct) =>
        ToResult(await mediator.Send(new GetStudioChapterStatesQuery(sourceSeriesId, CurrentUserId), ct));

    [HttpPost("api/series/{sourceSeriesId:guid}/chapters/{chapterId:guid}/send-to-studio")]
    [ProducesResponseType(typeof(SentChapterDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> SendChapterToStudio(Guid sourceSeriesId, Guid chapterId, CancellationToken ct) =>
        ToResult(await mediator.Send(new SendChapterToStudioCommand(sourceSeriesId, chapterId, CurrentUserId), ct));

    private IActionResult ToResult<T>(Result<T> result) => result.IsSuccess ? Ok(result.Value) : ToError(result);

    private IActionResult ToError<T>(Result<T> result) => result.ErrorCode switch
    {
        ResultErrorCodes.NotFound => NotFound(new { error = result.ErrorMessage, code = result.ErrorCode }),
        ResultErrorCodes.Conflict or ResultErrorCodes.StaleData or ResultErrorCodes.CanonLocked => Conflict(new { error = result.ErrorMessage, code = result.ErrorCode }),
        ResultErrorCodes.Forbidden => StatusCode(StatusCodes.Status403Forbidden, new { error = result.ErrorMessage, code = result.ErrorCode }),
        _ => BadRequest(new { error = result.ErrorMessage, code = result.ErrorCode, details = result.ErrorDetails })
    };
}
