using System.Security.Claims;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PanelForge.API.Common.Attributes;
using PanelForge.Application.Common;
using PanelForge.Application.Features.Story.Commands.AssignChapterToArcs;
using PanelForge.Application.Features.Story.Commands.CloseStoryArc;
using PanelForge.Application.Features.Story.Commands.CreateStoryArc;
using PanelForge.Application.Features.Story.Commands.ReopenStoryArc;
using PanelForge.Application.Features.Story.Commands.ReorderStoryArcs;
using PanelForge.Application.Features.Story.Commands.UpdateChapterStoryTime;
using PanelForge.Application.Features.Story.Commands.UpdateStoryArc;
using PanelForge.Application.Features.Story.Models;
using PanelForge.Application.Features.Story.Queries.GetStoryOutline;
using PanelForge.Domain.Enums;

namespace PanelForge.API.Controllers;

/// <summary>Lớp cốt truyện (spec V3 §7): arc và thời gian truyện của chương. Handler kiểm lại quyền theo vai trong Series.</summary>
[ApiController]
[Authorize]
[Route("api/series/{seriesId:guid}/story")]
public sealed class StoryController(IMediator mediator) : ControllerBase
{
    private Guid CurrentUserId =>
        Guid.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var id) ? id : Guid.Empty;

    [HttpGet("outline")]
    [RequireWorkspaceRole(WorkspaceRole.Producer, WorkspaceRole.Writer, WorkspaceRole.Artist, WorkspaceRole.Letterer,
        WorkspaceRole.Editor, WorkspaceRole.Publisher)]
    [ProducesResponseType(typeof(StoryOutlineDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetOutline(Guid seriesId, CancellationToken ct) =>
        ToResult(await mediator.Send(new GetStoryOutlineQuery(seriesId, CurrentUserId), ct));

    [HttpPost("arcs")]
    [RequireWorkspaceRole(WorkspaceRole.Writer)]
    [ProducesResponseType(typeof(StoryArcDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> CreateArc(Guid seriesId, [FromBody] SaveStoryArcRequest body, CancellationToken ct) =>
        ToResult(await mediator.Send(new CreateStoryArcCommand(seriesId, CurrentUserId, body.Title, body.Goal), ct));

    // Khai báo trước arcs/{arcId} cho dễ đọc; {arcId:guid} không khớp "order" nên không va route
    [HttpPut("arcs/order")]
    [RequireWorkspaceRole(WorkspaceRole.Writer)]
    [ProducesResponseType(typeof(IReadOnlyList<StoryArcDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> ReorderArcs(Guid seriesId, [FromBody] ReorderStoryArcsRequest body, CancellationToken ct) =>
        ToResult(await mediator.Send(new ReorderStoryArcsCommand(seriesId, CurrentUserId, body.Arcs), ct));

    [HttpPut("arcs/{arcId:guid}")]
    [RequireWorkspaceRole(WorkspaceRole.Writer)]
    [ProducesResponseType(typeof(StoryArcDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> UpdateArc(Guid seriesId, Guid arcId, [FromBody] UpdateStoryArcRequest body, CancellationToken ct) =>
        ToResult(await mediator.Send(
            new UpdateStoryArcCommand(seriesId, arcId, CurrentUserId, body.Title, body.Goal, body.RowVersion), ct));

    [HttpPost("arcs/{arcId:guid}/close")]
    [RequireWorkspaceRole(WorkspaceRole.Writer)]
    [ProducesResponseType(typeof(StoryArcDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> CloseArc(Guid seriesId, Guid arcId, [FromBody] CloseStoryArcRequest body, CancellationToken ct) =>
        ToResult(await mediator.Send(new CloseStoryArcCommand(seriesId, arcId, CurrentUserId, body.RowVersion), ct));

    [HttpPost("arcs/{arcId:guid}/reopen")]
    [RequireWorkspaceRole(WorkspaceRole.Writer)]
    [ProducesResponseType(typeof(StoryArcDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> ReopenArc(Guid seriesId, Guid arcId, [FromBody] ReopenStoryArcRequest body, CancellationToken ct) =>
        ToResult(await mediator.Send(
            new ReopenStoryArcCommand(seriesId, arcId, CurrentUserId, body.Reason, body.RowVersion), ct));

    [HttpPut("chapters/{chapterId:guid}/arcs")]
    [RequireWorkspaceRole(WorkspaceRole.Producer, WorkspaceRole.Writer)]
    [ProducesResponseType(typeof(StoryChapterDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> AssignChapterArcs(
        Guid seriesId, Guid chapterId, [FromBody] AssignChapterArcsRequest body, CancellationToken ct) =>
        ToResult(await mediator.Send(
            new AssignChapterToArcsCommand(seriesId, chapterId, CurrentUserId, body.ArcIds, body.RowVersion), ct));

    [HttpPut("chapters/{chapterId:guid}/story-time")]
    [RequireWorkspaceRole(WorkspaceRole.Writer)]
    [ProducesResponseType(typeof(StoryChapterDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> UpdateChapterStoryTime(
        Guid seriesId, Guid chapterId, [FromBody] UpdateChapterStoryTimeRequest body, CancellationToken ct) =>
        ToResult(await mediator.Send(new UpdateChapterStoryTimeCommand(
            seriesId, chapterId, CurrentUserId, body.InStoryOrder, body.StoryTimeLabel, body.RowVersion), ct));

    private IActionResult ToResult<T>(Result<T> result) => result.IsSuccess
        ? Ok(result.Value)
        : result.ErrorCode switch
        {
            ResultErrorCodes.NotFound => NotFound(new { error = result.ErrorMessage, code = result.ErrorCode }),
            ResultErrorCodes.Conflict => Conflict(new { error = result.ErrorMessage, code = result.ErrorCode }),
            ResultErrorCodes.Forbidden => StatusCode(StatusCodes.Status403Forbidden, new { error = result.ErrorMessage, code = result.ErrorCode }),
            _ => BadRequest(new { error = result.ErrorMessage, code = result.ErrorCode })
        };
}

public sealed record SaveStoryArcRequest(string Title, string? Goal);
public sealed record UpdateStoryArcRequest(string Title, string? Goal, uint RowVersion);
public sealed record ReorderStoryArcsRequest(IReadOnlyList<StoryArcOrderItem> Arcs);
public sealed record CloseStoryArcRequest(uint RowVersion);
public sealed record ReopenStoryArcRequest(string Reason, uint RowVersion);
public sealed record AssignChapterArcsRequest(IReadOnlyList<Guid> ArcIds, uint RowVersion);
public sealed record UpdateChapterStoryTimeRequest(int? InStoryOrder, string? StoryTimeLabel, uint RowVersion);
