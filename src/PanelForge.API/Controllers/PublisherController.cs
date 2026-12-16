using System.Security.Claims;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PanelForge.API.Common.Attributes;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Common.Models;
using PanelForge.Application.Features.Publisher.Models;
using PanelForge.Application.Features.Publisher.Queries.GetPublisherRevenue;
using PanelForge.Application.Features.Publisher.Queries.GetPublisherChapters;
using PanelForge.Application.Features.Publisher.Queries.GetPublisherSeries;
using PanelForge.Application.Features.Publisher.Queries.GetPublisherSeriesDetail;
using PanelForge.Application.Features.Publisher.Queries.GetPublisherWorkspaces;
using PanelForge.Application.Features.Workspaces.Queries.GetReaderTimeseries;

namespace PanelForge.API.Controllers;

[ApiController]
[Authorize]
[Route("api/publisher")]
public sealed class PublisherController : ControllerBase
{
    private readonly IMediator _mediator;
    private readonly IWorkspaceAuthorizationService _authorization;

    public PublisherController(IMediator mediator, IWorkspaceAuthorizationService authorization)
    {
        _mediator = mediator;
        _authorization = authorization;
    }

    /// <summary>
    /// Spec Q44: Publisher chỉ thấy các Studio mình là thành viên vai Publisher.
    /// Lọc theo một <paramref name="workspaceId"/> ngoài phạm vi đó trả 403.
    /// </summary>
    private async Task<(IReadOnlyCollection<Guid>? Scope, IActionResult? Denied)> ResolvePublisherScopeAsync(
        Guid? workspaceId, CancellationToken ct)
    {
        if (!User.IsInRole("Publisher"))
            return (null, Forbid());

        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub"), out var userId))
            return (null, Unauthorized(new { message = "Chưa xác thực danh tính người dùng." }));

        var scope = await _authorization.GetPublisherWorkspaceIdsAsync(userId, ct);
        if (workspaceId is { } wsId && wsId != Guid.Empty && !scope.Contains(wsId))
        {
            return (null, StatusCode(StatusCodes.Status403Forbidden,
                new { message = "Bạn không phải Publisher của Studio này." }));
        }

        return (scope, null);
    }

    /// <summary>
    /// GET /api/publisher/chapters
    /// Danh sách chương đã bàn giao cho Publisher Portal (chỉ Publisher).
    /// <c>language</c> (vi/en/ja) chỉ lấy chương có ấn bản ngôn ngữ đó đã bàn giao.
    /// </summary>
    [HttpGet("chapters")]
    [Authorize(Roles = "Publisher")]
    [ProducesResponseType(typeof(PagedResult<PublisherChapterDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> GetChapters(
        [FromQuery] string? status,
        [FromQuery] Guid? workspaceId,
        [FromQuery] Guid? seriesId,
        [FromQuery] string? search,
        [FromQuery] int pageIndex = 1,
        [FromQuery] int pageSize = 50,
        [FromQuery] string? language = null,
        CancellationToken ct = default)
    {
        var (scope, denied) = await ResolvePublisherScopeAsync(workspaceId, ct);
        if (denied is not null) return denied;

        var result = await _mediator.Send(new GetPublisherChaptersQuery(
            Status: status,
            WorkspaceId: workspaceId,
            SeriesId: seriesId,
            Search: search,
            PageIndex: pageIndex,
            PageSize: pageSize,
            ScopeWorkspaceIds: scope,
            Language: language
        ), ct);

        return result.IsSuccess
            ? Ok(result.Value)
            : BadRequest(new { error = result.ErrorMessage, code = result.ErrorCode });
    }

    /// <summary>
    /// GET /api/publisher/series
    /// Danh sách Series toàn hệ thống cho Publisher Portal (chỉ Publisher).
    /// Không truyền <c>page</c>/<c>pageSize</c>: trả mảng như cũ. Có truyền: trả <c>PagedResult</c> kèm <c>totalCount</c>.
    /// </summary>
    [HttpGet("series")]
    [Authorize(Roles = "Publisher")]
    [ProducesResponseType(typeof(IReadOnlyList<PublisherSeriesListItemDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetSeries(
        [FromQuery] string? filter,
        [FromQuery] Guid? workspaceId,
        [FromQuery] string? search,
        [FromQuery] string? sortBy,
        [FromQuery] int? page = null,
        [FromQuery] int? pageSize = null,
        CancellationToken ct = default)
    {
        var (scope, denied) = await ResolvePublisherScopeAsync(workspaceId, ct);
        if (denied is not null) return denied;

        var result = await _mediator.Send(new GetPublisherSeriesQuery(
            Filter: filter,
            WorkspaceId: workspaceId,
            Search: search,
            SortBy: sortBy,
            ScopeWorkspaceIds: scope,
            Page: page,
            PageSize: pageSize
        ), ct);

        return page.HasValue || pageSize.HasValue ? Ok(result.Value) : Ok(result.Value!.Items);
    }

    /// <summary>
    /// GET /api/publisher/series/{seriesId}
    /// Chi tiết bộ truyện &amp; danh sách chương dành cho Publisher (chỉ Publisher).
    /// </summary>
    [HttpGet("series/{seriesId:guid}")]
    [Authorize(Roles = "Publisher")]
    [RequireStudioPublisher]
    [ProducesResponseType(typeof(PublisherSeriesDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetSeriesDetail(
        [FromRoute] Guid seriesId,
        CancellationToken ct = default)
    {
        var result = await _mediator.Send(new GetPublisherSeriesDetailQuery(seriesId), ct);
        if (!result.IsSuccess)
        {
            return result.ErrorCode == ResultErrorCodes.NotFound
                ? NotFound(new { message = result.ErrorMessage })
                : BadRequest(new { message = result.ErrorMessage });
        }

        return Ok(result.Value);
    }

    /// <summary>
    /// GET /api/publisher/revenue?workspaceId&amp;search&amp;language&amp;page&amp;pageSize
    /// Dashboard BR-32: Doanh thu &amp; lượt đọc theo bộ truyện (Publisher của Studio).
    /// GAP-06: <c>language</c> lọc theo ấn bản ngôn ngữ; luôn trả <c>byLanguage</c>.
    /// <c>page</c>/<c>pageSize</c> chỉ cắt <c>series</c>; <c>totalCount</c> là tổng số bộ truyện.
    /// </summary>
    [HttpGet("revenue")]
    [Authorize(Roles = "Publisher")]
    [ProducesResponseType(typeof(PublisherRevenueDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetRevenue(
        [FromQuery] Guid? workspaceId,
        [FromQuery] string? search,
        [FromQuery] string? language = null,
        [FromQuery] int? page = null,
        [FromQuery] int? pageSize = null,
        CancellationToken ct = default)
    {
        var (scope, denied) = await ResolvePublisherScopeAsync(workspaceId, ct);
        if (denied is not null) return denied;

        var result = await _mediator.Send(new GetPublisherRevenueQuery(workspaceId, search, language, scope, page, pageSize), ct);
        return result.IsSuccess
            ? Ok(result.Value)
            : BadRequest(new { error = result.ErrorMessage, code = result.ErrorCode });
    }

    /// <summary>
    /// GET /api/publisher/revenue/timeseries?from&amp;to&amp;granularity&amp;workspaceId&amp;seriesId
    /// Dashboard BR-32: lượt đọc và doanh thu mở khóa chương theo ngày/tuần/tháng (Publisher của Studio).
    /// </summary>
    [HttpGet("revenue/timeseries")]
    [Authorize(Roles = "Publisher")]
    [ProducesResponseType(typeof(ReaderTimeseriesDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetRevenueTimeseries(
        [FromQuery] DateTime from,
        [FromQuery] DateTime to,
        [FromQuery] TimeseriesGranularity granularity = TimeseriesGranularity.Day,
        [FromQuery] Guid? workspaceId = null,
        [FromQuery] Guid? seriesId = null,
        CancellationToken ct = default)
    {
        var (scope, denied) = await ResolvePublisherScopeAsync(workspaceId, ct);
        if (denied is not null) return denied;

        var result = await _mediator.Send(
            new GetReaderTimeseriesQuery(workspaceId, seriesId, from, to, granularity, IncludeRevenue: true, scope), ct);
        if (!result.IsSuccess)
        {
            return result.ErrorCode == ResultErrorCodes.NotFound
                ? NotFound(new { message = result.ErrorMessage })
                : BadRequest(new { message = result.ErrorMessage });
        }

        return Ok(result.Value);
    }

    /// <summary>
    /// GET /api/publisher/workspaces
    /// Danh sách Studio Workspaces cho bộ lọc Dashboard BR-32 (Publisher của Studio).
    /// </summary>
    [HttpGet("workspaces")]
    [Authorize(Roles = "Publisher")]
    [ProducesResponseType(typeof(IReadOnlyList<PublisherWorkspaceDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetWorkspaces(CancellationToken ct = default)
    {
        var (scope, denied) = await ResolvePublisherScopeAsync(null, ct);
        if (denied is not null) return denied;

        var result = await _mediator.Send(new GetPublisherWorkspacesQuery(scope), ct);
        return Ok(result.Value);
    }
}
