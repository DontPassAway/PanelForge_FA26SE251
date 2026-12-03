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
    /// IMP-0.4: Publisher chỉ thấy các Studio đang cấp quyền phát hành cho mình; Admin không bị giới hạn (null).
    /// Lọc theo một <paramref name="workspaceId"/> chưa cấp quyền trả 403.
    /// </summary>
    private async Task<(IReadOnlyCollection<Guid>? Scope, IActionResult? Denied)> ResolvePublisherScopeAsync(
        Guid? workspaceId, CancellationToken ct)
    {
        if (!User.IsInRole("Publisher"))
            return (null, null);

        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub"), out var userId))
            return (null, Unauthorized(new { message = "Chưa xác thực danh tính người dùng." }));

        var scope = await _authorization.GetPublisherWorkspaceIdsAsync(userId, ct);
        if (workspaceId is { } wsId && wsId != Guid.Empty && !scope.Contains(wsId))
        {
            return (null, StatusCode(StatusCodes.Status403Forbidden,
                new { message = "Studio này chưa cấp quyền phát hành cho tài khoản Publisher của bạn." }));
        }

        return (scope, null);
    }

    /// <summary>
    /// GET /api/publisher/chapters
    /// Danh sách chương đã bàn giao cho Publisher Portal (chỉ Publisher).
    /// </summary>
    [HttpGet("chapters")]
    [Authorize(Roles = "Publisher")]
    [ProducesResponseType(typeof(PagedResult<PublisherChapterDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetChapters(
        [FromQuery] string? status,
        [FromQuery] Guid? workspaceId,
        [FromQuery] Guid? seriesId,
        [FromQuery] string? search,
        [FromQuery] int pageIndex = 1,
        [FromQuery] int pageSize = 50,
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
            ScopeWorkspaceIds: scope
        ), ct);

        return Ok(result.Value);
    }

    /// <summary>
    /// GET /api/publisher/series
    /// Danh sách Series toàn hệ thống cho Publisher Portal (chỉ Publisher).
    /// </summary>
    [HttpGet("series")]
    [Authorize(Roles = "Publisher")]
    [ProducesResponseType(typeof(IReadOnlyList<PublisherSeriesListItemDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetSeries(
        [FromQuery] string? filter,
        [FromQuery] Guid? workspaceId,
        [FromQuery] string? search,
        [FromQuery] string? sortBy,
        CancellationToken ct = default)
    {
        var (scope, denied) = await ResolvePublisherScopeAsync(workspaceId, ct);
        if (denied is not null) return denied;

        var result = await _mediator.Send(new GetPublisherSeriesQuery(
            Filter: filter,
            WorkspaceId: workspaceId,
            Search: search,
            SortBy: sortBy,
            ScopeWorkspaceIds: scope
        ), ct);

        return Ok(result.Value);
    }

    /// <summary>
    /// GET /api/publisher/series/{seriesId}
    /// Chi tiết bộ truyện &amp; danh sách chương dành cho Publisher (chỉ Publisher).
    /// </summary>
    [HttpGet("series/{seriesId:guid}")]
    [Authorize(Roles = "Publisher")]
    [RequirePublisherGrant]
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
    /// GET /api/publisher/revenue?workspaceId&amp;search&amp;language
    /// Dashboard BR-32: Doanh thu &amp; lượt đọc theo bộ truyện (Publisher &amp; Admin chỉ đọc).
    /// GAP-06: <c>language</c> lọc theo ấn bản ngôn ngữ; luôn trả <c>byLanguage</c>.
    /// </summary>
    [HttpGet("revenue")]
    [Authorize(Roles = "Publisher,Admin")]
    [ProducesResponseType(typeof(PublisherRevenueDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetRevenue(
        [FromQuery] Guid? workspaceId,
        [FromQuery] string? search,
        [FromQuery] string? language = null,
        CancellationToken ct = default)
    {
        var (scope, denied) = await ResolvePublisherScopeAsync(workspaceId, ct);
        if (denied is not null) return denied;

        var result = await _mediator.Send(new GetPublisherRevenueQuery(workspaceId, search, language, scope), ct);
        return result.IsSuccess
            ? Ok(result.Value)
            : BadRequest(new { error = result.ErrorMessage, code = result.ErrorCode });
    }

    /// <summary>
    /// GET /api/publisher/revenue/timeseries?from&amp;to&amp;granularity&amp;workspaceId&amp;seriesId
    /// Dashboard BR-32: lượt đọc và doanh thu mở khóa chương theo ngày/tuần/tháng (Publisher &amp; Admin chỉ đọc).
    /// </summary>
    [HttpGet("revenue/timeseries")]
    [Authorize(Roles = "Publisher,Admin")]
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
    /// Danh sách Studio Workspaces cho bộ lọc Dashboard BR-32 (Publisher &amp; Admin chỉ đọc).
    /// </summary>
    [HttpGet("workspaces")]
    [Authorize(Roles = "Publisher,Admin")]
    [ProducesResponseType(typeof(IReadOnlyList<PublisherWorkspaceDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetWorkspaces(CancellationToken ct = default)
    {
        var (scope, denied) = await ResolvePublisherScopeAsync(null, ct);
        if (denied is not null) return denied;

        var result = await _mediator.Send(new GetPublisherWorkspacesQuery(scope), ct);
        return Ok(result.Value);
    }
}
