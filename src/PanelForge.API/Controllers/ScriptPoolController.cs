using System.Security.Claims;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PanelForge.API.Common.Attributes;
using PanelForge.Application.Common;
using PanelForge.Application.Features.ScriptPool;
using PanelForge.Domain.Enums;

namespace PanelForge.API.Controllers;

/// <summary>STY-12 / MK-3 (spec V3 §5.3): Kho kịch bản của Series. Handler kiểm vai trong Series.</summary>
[ApiController]
[Authorize]
public sealed class ScriptPoolController(IMediator mediator) : ControllerBase
{
    private Guid CurrentUserId =>
        Guid.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var id) ? id : Guid.Empty;

    /// <summary>GET /api/series/{seriesId}/script-pool: chương InReview chia ba tầng, cảnh báo Gate 1 theo dòng.</summary>
    [HttpGet("api/series/{seriesId:guid}/script-pool")]
    [RequireWorkspaceRole(WorkspaceRole.Producer, WorkspaceRole.Writer, WorkspaceRole.Editor)]
    [ProducesResponseType(typeof(ScriptPoolDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetScriptPool([FromRoute] Guid seriesId, CancellationToken cancellationToken) =>
        ToActionResult(await mediator.Send(new GetSeriesScriptPoolQuery(seriesId, CurrentUserId), cancellationToken));

    /// <summary>PUT /api/series/{seriesId}/script-pool/reminder-days: Producer đặt N (0 là tắt, 0..365).</summary>
    [HttpPut("api/series/{seriesId:guid}/script-pool/reminder-days")]
    [RequireWorkspaceRole(WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(ScriptPoolReminderDaysDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> SetReminderDays(
        [FromRoute] Guid seriesId, [FromBody] SetScriptPoolReminderDaysRequest body, CancellationToken cancellationToken) =>
        ToActionResult(await mediator.Send(
            new SetScriptPoolReminderDaysCommand(seriesId, CurrentUserId, body.Days), cancellationToken));

    private IActionResult ToActionResult<T>(Result<T> result) => result.IsSuccess ? Ok(result.Value) : result.ErrorCode switch
    {
        ResultErrorCodes.NotFound => NotFound(new { error = result.ErrorMessage, code = result.ErrorCode }),
        ResultErrorCodes.Forbidden => StatusCode(StatusCodes.Status403Forbidden, new { error = result.ErrorMessage, code = result.ErrorCode }),
        _ => BadRequest(new { error = result.ErrorMessage, code = result.ErrorCode })
    };
}
