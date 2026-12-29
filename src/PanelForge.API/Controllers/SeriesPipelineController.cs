using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PanelForge.API.Common.Attributes;
using PanelForge.Application.Common;
using PanelForge.Application.Features.SeriesPipeline.Queries.GetSeriesPipeline;
using PanelForge.Application.Features.SeriesPipeline.Models;
using PanelForge.Domain.Enums;

namespace PanelForge.API.Controllers;

/// <summary>
/// UC-03 bước 3: xem pipeline của Series. Mọi Series dùng mẫu STANDARD_MANGA, không sửa riêng (quyết định 2026-12-10).
/// </summary>
[ApiController]
[Authorize]
public class SeriesPipelineController : ControllerBase
{
    private readonly IMediator _mediator;

    public SeriesPipelineController(IMediator mediator) => _mediator = mediator;

    /// <summary>GET /api/series/{seriesId}/pipeline — xem stage và transition của pipeline Series.</summary>
    [HttpGet("api/series/{seriesId:guid}/pipeline")]
    [RequireWorkspaceRole]
    [ProducesResponseType(typeof(SeriesPipelineDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetPipeline([FromRoute] Guid seriesId, CancellationToken cancellationToken)
        => ToActionResult(await _mediator.Send(new GetSeriesPipelineQuery(seriesId), cancellationToken));

    private IActionResult ToActionResult(Result<SeriesPipelineDto> result)
    {
        if (result.IsSuccess) return Ok(result.Value);

        return result.ErrorCode switch
        {
            ResultErrorCodes.NotFound => NotFound(new { error = result.ErrorMessage }),
            ResultErrorCodes.Conflict or ResultErrorCodes.StaleData or ResultErrorCodes.CanonLocked => Conflict(new { error = result.ErrorMessage, code = result.ErrorCode }),
            _ => BadRequest(new { error = result.ErrorMessage })
        };
    }
}
