using PanelForge.Application.Features.Story.Common;
using PanelForge.Application.Features.Story.Facts;
using System.Security.Claims;
using PanelForge.Domain.Entities.Story;
using PanelForge.Application.Features.Story.Commands.ChapterSummaries;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PanelForge.API.Common.Attributes;
using PanelForge.Application.Common;
using PanelForge.Application.Features.Story.Commands.AssignChapterToArcs;
using PanelForge.Application.Features.Story.Commands.CloseStoryArc;
using PanelForge.Application.Features.Story.Commands.CreateStoryArc;
using PanelForge.Application.Features.Story.Commands.PlotThreads;
using PanelForge.Application.Features.Story.Commands.ReopenStoryArc;
using PanelForge.Application.Features.Story.Commands.ReorderStoryArcs;
using PanelForge.Application.Features.Story.Commands.UpdateChapterStoryTime;
using PanelForge.Application.Features.Story.Commands.UpdateStoryArc;
using PanelForge.Application.Features.Story.Models;
using PanelForge.Application.Features.Story.Queries.GetPlotThreads;
using PanelForge.Application.Features.Story.Queries.GetSeriesLinkGraph;
using PanelForge.Application.Features.Story.Queries.GetStoryOutline;
using PanelForge.Domain.Enums;

namespace PanelForge.API.Controllers;

/// <summary>Lớp cốt truyện (spec V3 §7): arc và thời gian truyện của chương. Handler kiểm lại quyền theo vai trong Series.</summary>
[ApiController]
[Authorize]
[Route("api/series/{seriesId:guid}/story")]
public sealed class StoryController(IMediator mediator) : ControllerBase
{
    [HttpGet("facts")]
    [RequireWorkspaceRole(WorkspaceRole.Writer, WorkspaceRole.Editor, WorkspaceRole.Producer, WorkspaceRole.Publisher, WorkspaceRole.Artist, WorkspaceRole.Letterer)]
    [ProducesResponseType(typeof(List<StoryFactDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetFacts(Guid seriesId, Guid? subjectEntryId, decimal? atChapter, CancellationToken ct) =>
        ToResult(await mediator.Send(new GetFactsQuery(seriesId, CurrentUserId, subjectEntryId, atChapter), ct));

    [HttpPost("facts")]
    [RequireWorkspaceRole(WorkspaceRole.Writer, WorkspaceRole.Editor, WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(StoryFactDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> CreateFact(Guid seriesId, FactInput body, CancellationToken ct) =>
        ToResult(await mediator.Send(new CreateFactCommand(seriesId, CurrentUserId, body), ct));

    [HttpPut("facts/{factId:guid}")]
    [RequireWorkspaceRole(WorkspaceRole.Writer, WorkspaceRole.Editor, WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(StoryFactDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> UpdateFact(Guid seriesId, Guid factId, UpdateFactInput body, CancellationToken ct) =>
        ToResult(await mediator.Send(new UpdateFactCommand(seriesId, CurrentUserId, factId, body), ct));

    [HttpPost("facts/{factId:guid}/end")]
    [RequireWorkspaceRole(WorkspaceRole.Writer, WorkspaceRole.Editor, WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(StoryFactDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> EndFact(Guid seriesId, Guid factId, EndFactInput body, CancellationToken ct) =>
        ToResult(await mediator.Send(new EndFactCommand(seriesId, CurrentUserId, factId, body), ct));

    [HttpDelete("facts/{factId:guid}")]
    [RequireWorkspaceRole(WorkspaceRole.Writer, WorkspaceRole.Editor, WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(StoryFactDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> DeleteFact(Guid seriesId, Guid factId, [FromQuery, Microsoft.AspNetCore.Mvc.ModelBinding.BindRequired] uint rowVersion, CancellationToken ct) =>
        ToResult(await mediator.Send(new DeleteFactCommand(seriesId, CurrentUserId, factId, rowVersion), ct));

    private Guid CurrentUserId =>
        Guid.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var id) ? id : Guid.Empty;

    [HttpPut("chapters/{chapterId:guid}/summary")]
    [RequireWorkspaceRole(WorkspaceRole.Writer, WorkspaceRole.Editor, WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(ChapterSummaryDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> SaveSummary(Guid seriesId, Guid chapterId, SaveChapterSummaryRequest body, CancellationToken ct) =>
        ToResult(await mediator.Send(new SaveChapterSummaryCommand(seriesId, chapterId, CurrentUserId, body.Text,
            body.Source, body.SuggestionId, body.RowVersion), ct));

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
    [RequireWorkspaceRole(WorkspaceRole.Writer, WorkspaceRole.Editor, WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(IReadOnlyList<StoryArcDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> ReorderArcs(Guid seriesId, [FromBody] ReorderStoryArcsRequest body, CancellationToken ct) =>
        ToResult(await mediator.Send(new ReorderStoryArcsCommand(seriesId, CurrentUserId, body.Arcs), ct));

    [HttpPut("arcs/{arcId:guid}")]
    [RequireWorkspaceRole(WorkspaceRole.Writer, WorkspaceRole.Editor, WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(StoryArcDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> UpdateArc(Guid seriesId, Guid arcId, [FromBody] UpdateStoryArcRequest body, CancellationToken ct) =>
        ToResult(await mediator.Send(
            new UpdateStoryArcCommand(seriesId, arcId, CurrentUserId, body.Title, body.Goal, body.RowVersion), ct));

    [HttpPost("arcs/{arcId:guid}/close")]
    [RequireWorkspaceRole(WorkspaceRole.Writer)]
    [ProducesResponseType(typeof(ClosedStoryArcDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> CloseArc(Guid seriesId, Guid arcId, [FromBody] CloseStoryArcRequest body, CancellationToken ct) =>
        ToResult(await mediator.Send(new CloseStoryArcCommand(seriesId, arcId, CurrentUserId, body.RowVersion, body.Resolutions), ct));

    [HttpPost("arcs/{arcId:guid}/reopen")]
    [RequireWorkspaceRole(WorkspaceRole.Writer)]
    [ProducesResponseType(typeof(StoryArcDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> ReopenArc(Guid seriesId, Guid arcId, [FromBody] ReopenStoryArcRequest body, CancellationToken ct) =>
        ToResult(await mediator.Send(
            new ReopenStoryArcCommand(seriesId, arcId, CurrentUserId, body.Reason, body.RowVersion), ct));

    [HttpPut("chapters/{chapterId:guid}/arcs")]
    [RequireWorkspaceRole(WorkspaceRole.Writer, WorkspaceRole.Editor, WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(StoryChapterDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> AssignChapterArcs(
        Guid seriesId, Guid chapterId, [FromBody] AssignChapterArcsRequest body, CancellationToken ct) =>
        ToResult(await mediator.Send(
            new AssignChapterToArcsCommand(seriesId, chapterId, CurrentUserId, body.ArcIds, body.RowVersion), ct));

    [HttpPut("chapters/{chapterId:guid}/story-time")]
    [RequireWorkspaceRole(WorkspaceRole.Writer, WorkspaceRole.Editor, WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(StoryChapterDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> UpdateChapterStoryTime(
        Guid seriesId, Guid chapterId, [FromBody] UpdateChapterStoryTimeRequest body, CancellationToken ct) =>
        ToResult(await mediator.Send(new UpdateChapterStoryTimeCommand(
            seriesId, chapterId, CurrentUserId, body.InStoryOrder, body.StoryTimeLabel, body.RowVersion), ct));

    /// <summary>MIG-13: bảng Liên kết. Publisher không xem (khác khung cốt truyện).</summary>
    [HttpGet("link-graph")]
    [RequireWorkspaceRole(WorkspaceRole.Producer, WorkspaceRole.Writer, WorkspaceRole.Artist, WorkspaceRole.Letterer, WorkspaceRole.Editor)]
    [ProducesResponseType(typeof(SeriesLinkGraphDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetLinkGraph(Guid seriesId, CancellationToken ct) =>
        ToResult(await mediator.Send(new GetSeriesLinkGraphQuery(seriesId, CurrentUserId), ct));

    [HttpGet("threads")]
    [RequireWorkspaceRole(WorkspaceRole.Producer, WorkspaceRole.Writer, WorkspaceRole.Artist, WorkspaceRole.Letterer,
        WorkspaceRole.Editor, WorkspaceRole.Publisher)]
    [ProducesResponseType(typeof(IReadOnlyList<PlotThreadDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetThreads(Guid seriesId, CancellationToken ct) =>
        ToResult(await mediator.Send(new GetPlotThreadsQuery(seriesId, CurrentUserId), ct));

    [HttpPost("threads")]
    [RequireWorkspaceRole(WorkspaceRole.Writer)]
    [ProducesResponseType(typeof(PlotThreadChangeDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> CreateThread(Guid seriesId, [FromBody] CreatePlotThreadRequest body, CancellationToken ct) =>
        ToResult(await mediator.Send(new CreatePlotThreadCommand(
            seriesId, CurrentUserId, body.Title, body.Kind, body.Setup, body.PlannedPayoffChapter), ct));

    [HttpPut("threads/{threadId:guid}")]
    [RequireWorkspaceRole(WorkspaceRole.Writer, WorkspaceRole.Editor, WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(PlotThreadChangeDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> UpdateThread(Guid seriesId, Guid threadId, [FromBody] UpdatePlotThreadRequest body, CancellationToken ct) =>
        ToResult(await mediator.Send(new UpdatePlotThreadCommand(
            seriesId, threadId, CurrentUserId, body.Title, body.Kind, body.RowVersion), ct));

    [HttpPost("threads/{threadId:guid}/beats")]
    [RequireWorkspaceRole(WorkspaceRole.Writer, WorkspaceRole.Editor, WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(PlotThreadChangeDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> AddBeat(Guid seriesId, Guid threadId, [FromBody] AddThreadBeatRequest body, CancellationToken ct) =>
        ToResult(await mediator.Send(new AddThreadBeatCommand(seriesId, threadId, CurrentUserId, body.BeatKind,
            new BeatAnchorInput(body.ChapterId, body.ScriptLineId, body.QuotedText), body.RowVersion), ct));

    [HttpPost("threads/{threadId:guid}/beats/{beatId:guid}/retract")]
    [RequireWorkspaceRole(WorkspaceRole.Writer, WorkspaceRole.Editor, WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(PlotThreadChangeDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> RetractBeat(Guid seriesId, Guid threadId, Guid beatId, [FromBody] ThreadReasonRequest body, CancellationToken ct) =>
        ToResult(await mediator.Send(new RetractThreadBeatCommand(
            seriesId, threadId, beatId, CurrentUserId, body.Reason, body.RowVersion), ct));

    [HttpPost("threads/{threadId:guid}/abandon")]
    [RequireWorkspaceRole(WorkspaceRole.Writer)]
    [ProducesResponseType(typeof(PlotThreadChangeDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> AbandonThread(Guid seriesId, Guid threadId, [FromBody] ThreadReasonRequest body, CancellationToken ct) =>
        ToResult(await mediator.Send(new AbandonPlotThreadCommand(seriesId, threadId, CurrentUserId, body.Reason, body.RowVersion), ct));

    [HttpPost("threads/{threadId:guid}/reopen")]
    [RequireWorkspaceRole(WorkspaceRole.Writer)]
    [ProducesResponseType(typeof(PlotThreadChangeDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> ReopenThread(Guid seriesId, Guid threadId, [FromBody] ThreadReasonRequest body, CancellationToken ct) =>
        ToResult(await mediator.Send(new ReopenPlotThreadCommand(seriesId, threadId, CurrentUserId, body.Reason, body.RowVersion), ct));

    [HttpPut("threads/{threadId:guid}/planned-payoff")]
    [RequireWorkspaceRole(WorkspaceRole.Writer, WorkspaceRole.Editor, WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(PlotThreadChangeDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> MovePlannedPayoff(Guid seriesId, Guid threadId, [FromBody] MovePlannedPayoffRequest body, CancellationToken ct) =>
        ToResult(await mediator.Send(new MovePlannedPayoffCommand(
            seriesId, threadId, CurrentUserId, body.PlannedPayoffChapter, body.RowVersion), ct));

    [HttpPut("threads/{threadId:guid}/entries/{bibleEntryId:guid}")]
    [RequireWorkspaceRole(WorkspaceRole.Writer, WorkspaceRole.Editor, WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(PlotThreadChangeDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> LinkEntry(Guid seriesId, Guid threadId, Guid bibleEntryId, CancellationToken ct) =>
        ToResult(await mediator.Send(new SetPlotThreadEntryCommand(seriesId, threadId, bibleEntryId, CurrentUserId, true), ct));

    [HttpDelete("threads/{threadId:guid}/entries/{bibleEntryId:guid}")]
    [RequireWorkspaceRole(WorkspaceRole.Writer, WorkspaceRole.Editor, WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(PlotThreadChangeDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> UnlinkEntry(Guid seriesId, Guid threadId, Guid bibleEntryId, CancellationToken ct) =>
        ToResult(await mediator.Send(new SetPlotThreadEntryCommand(seriesId, threadId, bibleEntryId, CurrentUserId, false), ct));

    [HttpGet("revisions")]
    [RequireWorkspaceRole(WorkspaceRole.Writer, WorkspaceRole.Editor, WorkspaceRole.Producer, WorkspaceRole.Artist, WorkspaceRole.Letterer, WorkspaceRole.Publisher)]
    public async Task<IActionResult> GetHistory(Guid seriesId, [FromQuery, Microsoft.AspNetCore.Mvc.ModelBinding.BindRequired] StoryTargetType targetType, [FromQuery, Microsoft.AspNetCore.Mvc.ModelBinding.BindRequired] Guid targetId, CancellationToken ct) =>
        ToResult(await mediator.Send(new StoryHistoryQuery(seriesId, CurrentUserId, targetType, targetId), ct));

    [HttpGet("comments")]
    [RequireWorkspaceRole(WorkspaceRole.Writer, WorkspaceRole.Editor, WorkspaceRole.Producer, WorkspaceRole.Artist, WorkspaceRole.Letterer, WorkspaceRole.Publisher)]
    public async Task<IActionResult> GetComments(Guid seriesId, [FromQuery, Microsoft.AspNetCore.Mvc.ModelBinding.BindRequired] StoryTargetType targetType, [FromQuery, Microsoft.AspNetCore.Mvc.ModelBinding.BindRequired] Guid targetId, CancellationToken ct) =>
        ToResult(await mediator.Send(new StoryCommentsQuery(seriesId, CurrentUserId, targetType, targetId), ct));

    [HttpPost("comments")]
    [RequireWorkspaceRole(WorkspaceRole.Writer, WorkspaceRole.Editor, WorkspaceRole.Producer, WorkspaceRole.Artist, WorkspaceRole.Letterer, AllowStudioReaders = true)]
    public async Task<IActionResult> AddComment(Guid seriesId, StoryCommentInput body, CancellationToken ct) =>
        ToResult(await mediator.Send(new AddStoryComment(seriesId, CurrentUserId, body.TargetType, body.TargetId, body.Body, null), ct));

    [HttpPost("comments/{commentId:guid}/replies")]
    [RequireWorkspaceRole(WorkspaceRole.Writer, WorkspaceRole.Editor, WorkspaceRole.Producer, WorkspaceRole.Artist, WorkspaceRole.Letterer, AllowStudioReaders = true)]
    public async Task<IActionResult> Reply(Guid seriesId, Guid commentId, StoryReplyInput body, CancellationToken ct) =>
        ToResult(await mediator.Send(new AddStoryComment(seriesId, CurrentUserId, default, default, body.Body, commentId), ct));

    [HttpPost("comments/{commentId:guid}/resolve")]
    [RequireWorkspaceRole(WorkspaceRole.Writer, WorkspaceRole.Editor, WorkspaceRole.Producer, WorkspaceRole.Artist, WorkspaceRole.Letterer)]
    public async Task<IActionResult> Resolve(Guid seriesId, Guid commentId, CancellationToken ct) =>
        ToResult(await mediator.Send(new ResolveStoryComment(seriesId, CurrentUserId, commentId), ct));

    [HttpPost("revisions/{revisionId:guid}/revert")]
    [RequireWorkspaceRole(WorkspaceRole.Writer)]
    public async Task<IActionResult> Revert(Guid seriesId, Guid revisionId, StoryRevertInput body, CancellationToken ct) =>
        ToResult(await mediator.Send(new RevertStoryRevision(seriesId, CurrentUserId, revisionId, body.RowVersion), ct));

    private IActionResult ToResult<T>(Result<T> result) => result.IsSuccess
        ? Ok(result.Value)
        : result.ErrorCode switch
        {
            ResultErrorCodes.NotFound => NotFound(new { error = result.ErrorMessage, code = result.ErrorCode }),
            ResultErrorCodes.Conflict or ResultErrorCodes.StaleData or ResultErrorCodes.CanonLocked => Conflict(new { error = result.ErrorMessage, code = result.ErrorCode, details = result.ErrorDetails }),
            ResultErrorCodes.Forbidden => StatusCode(StatusCodes.Status403Forbidden, new { error = result.ErrorMessage, code = result.ErrorCode }),
            _ => BadRequest(new { error = result.ErrorMessage, code = result.ErrorCode })
        };
}

public sealed record SaveChapterSummaryRequest(string Text, ChapterSummarySource Source = ChapterSummarySource.Manual,
    Guid? SuggestionId = null, uint? RowVersion = null);
public sealed record SaveStoryArcRequest(string Title, string? Goal);
public sealed record UpdateStoryArcRequest(string Title, string? Goal, uint RowVersion);
public sealed record ReorderStoryArcsRequest(IReadOnlyList<StoryArcOrderItem> Arcs);
public sealed record CloseStoryArcRequest(uint RowVersion, IReadOnlyList<ArcThreadResolution>? Resolutions = null);
public sealed record ReopenStoryArcRequest(string Reason, uint RowVersion);
public sealed record AssignChapterArcsRequest(IReadOnlyList<Guid> ArcIds, uint RowVersion);
public sealed record UpdateChapterStoryTimeRequest(int? InStoryOrder, string? StoryTimeLabel, uint RowVersion);
public sealed record CreatePlotThreadRequest(string Title, PlotThreadKind Kind, BeatAnchorInput Setup, decimal? PlannedPayoffChapter = null);
public sealed record UpdatePlotThreadRequest(string Title, PlotThreadKind Kind, uint RowVersion);
public sealed record AddThreadBeatRequest(
    PlotBeatKind BeatKind, Guid ChapterId, Guid? ScriptLineId, string? QuotedText, uint RowVersion);
public sealed record ThreadReasonRequest(string Reason, uint RowVersion);
public sealed record MovePlannedPayoffRequest(decimal? PlannedPayoffChapter, uint RowVersion);

public sealed record StoryCommentInput([property: System.Text.Json.Serialization.JsonRequired] StoryTargetType TargetType, Guid TargetId, string Body);
public sealed record StoryReplyInput(string Body);
public sealed record StoryRevertInput([property: System.Text.Json.Serialization.JsonRequired] uint RowVersion);
