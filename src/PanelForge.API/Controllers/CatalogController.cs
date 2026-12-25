using System.Text.Json;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using PanelForge.API.Common;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Models;
using PanelForge.Application.Features.Catalog;
using PanelForge.Application.Features.Catalog.Rankings;
using PanelForge.Application.Features.Readership;
using PanelForge.Application.Features.StudioPlans.Models;
using PanelForge.Application.Features.StudioPlans.Queries.GetStudioPlans;

namespace PanelForge.API.Controllers;

/// <summary>
/// BR-23 / BR-24: public catalog of Published Series. Không cần đăng nhập và không phụ thuộc workspace membership,
/// là đích của landing "PublicCatalog" (landing-context) và của app Mobile cho Reader.
/// </summary>
[ApiController]
[Route("api/catalog")]
[AllowAnonymous]
public class CatalogController : ControllerBase
{
    private readonly IMediator _mediator;

    public CatalogController(IMediator mediator) => _mediator = mediator;

    /// <summary>GET /api/catalog/studio-plans — các gói Studio đang bán (D13), cho trang Pricing; rỗng khi chưa bán gói nào.</summary>
    [HttpGet("studio-plans")]
    [ProducesResponseType(typeof(IReadOnlyList<StudioPlanDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetStudioPlans(CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new GetStudioPlansQuery(), cancellationToken);
        return Ok(result.Value);
    }

    /// <summary>
    /// GET /api/catalog/series — danh sách Series có ít nhất một chương Published. <c>?lang=</c> (GAP-05) chỉ giữ Series
    /// đã có chương lên Catalog ở ngôn ngữ đó; mỗi Series trả <c>availableLanguages</c> và <c>originalLanguage</c>.
    /// <c>?status=all|ongoing|completed</c> lọc trạng thái; <c>?sort=updated|views|newest</c> chọn thứ tự (mặc định updated).
    /// </summary>
    [HttpGet("series")]
    [ProducesResponseType(typeof(PagedResult<PublicSeriesDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetSeries(
        [FromQuery] string? search,
        [FromQuery] string? genre,
        [FromQuery] int pageIndex = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] string? lang = null,
        [FromQuery] string? status = null,
        [FromQuery] string? sort = null,
        CancellationToken cancellationToken = default)
    {
        var result = await _mediator.Send(
            new GetPublicCatalogQuery(search, genre, pageIndex, pageSize, lang, status, sort), cancellationToken);
        return result.IsSuccess
            ? Ok(result.Value)
            : BadRequest(new { error = result.ErrorMessage, code = result.ErrorCode });
    }

    /// <summary>GET /api/catalog/series/{seriesId} — thông tin Series và các chương Published (404 nếu chưa có chương nào).</summary>
    [HttpGet("series/{seriesId:guid}")]
    [ProducesResponseType(typeof(PublicSeriesDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetSeriesDetail(
        [FromRoute] Guid seriesId, [FromQuery] string? lang, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new GetPublicSeriesDetailQuery(seriesId, lang), cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : NotFound(new { error = result.ErrorMessage });
    }

    /// <summary>
    /// GET /api/catalog/chapters/{chapterId} — nội dung để Reader đọc: hướng đọc và danh sách trang (404 nếu chưa đến giờ phát hành).
    /// Chương trả phí: 403 + code CHAPTER_LOCKED nếu chưa đăng nhập / chưa mở khóa (không trả danh sách trang).
    /// </summary>
    [HttpGet("chapters/{chapterId:guid}")]
    [ProducesResponseType(typeof(PublicChapterReadDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ReadChapter(
        [FromRoute] Guid chapterId, [FromQuery] string? lang, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new GetPublicChapterQuery(chapterId, lang), cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : Failure(result.ErrorCode, result.ErrorMessage);
    }

    /// <summary>GET /api/catalog/series/{seriesId}/cover — ảnh bìa bộ truyện đã phát hành (404 nếu chưa có bìa).</summary>
    [HttpGet("series/{seriesId:guid}/cover")]
    [ProducesResponseType(typeof(FileResult), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetSeriesCover(
        [FromRoute] Guid seriesId, [FromQuery] string? lang, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new GetPublicSeriesCoverQuery(seriesId, lang), cancellationToken);
        if (!result.IsSuccess) return NotFound(new { error = result.ErrorMessage });

        Response.Headers.CacheControl = "public, max-age=86400";
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        return File(result.Value!.Content, result.Value.ContentType);
    }

    /// <summary>
    /// POST /api/catalog/chapters/{chapterId}/views — Reader mở xong chương thì ghi một lượt đọc (lượt xem thật, Top Ngày/Tuần/Tháng).
    /// 204 kể cả khi lượt bị gộp vì đọc lại trong 30 phút; 403 nếu chương trả phí chưa mở khóa; 404 nếu chưa phát hành.
    /// </summary>
    [HttpPost("chapters/{chapterId:guid}/views")]
    [EnableRateLimiting(ChapterViewRateLimit.Policy)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> RecordChapterView(
        [FromRoute] Guid chapterId, [FromQuery] string? lang, CancellationToken cancellationToken)
    {
        var ip = HttpContext.Connection.RemoteIpAddress?.ToString();
        var result = await _mediator.Send(new RecordChapterViewCommand(chapterId, ip, lang), cancellationToken);
        return result.IsSuccess ? NoContent() : Failure(result.ErrorCode, result.ErrorMessage);
    }

    /// <summary>
    /// POST /api/catalog/chapters/{chapterId}/read-heartbeat — beacon đọc (RDR-02, BR-32): trang đang xem, thời gian đọc
    /// lũy kế của phiên, đã tới trang cuối, nền tảng, ngôn ngữ. Chỉ xếp vào bộ đệm, ghi DB theo lô; 202 kể cả khi bị bỏ.
    /// Web gửi bằng <c>navigator.sendBeacon</c> nên chấp nhận cả text/plain chứa JSON.
    /// </summary>
    [HttpPost("chapters/{chapterId:guid}/read-heartbeat")]
    [EnableRateLimiting(ReadHeartbeatRateLimit.Policy)]
    [Consumes("application/json", "text/plain")]
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> ReadHeartbeat([FromRoute] Guid chapterId, CancellationToken cancellationToken)
    {
        ReadHeartbeatRequest? request;
        try
        {
            request = await JsonSerializer.DeserializeAsync<ReadHeartbeatRequest>(
                Request.Body, JsonSerializerOptions.Web, cancellationToken);
        }
        catch (JsonException)
        {
            return BadRequest(new { error = "Beacon không phải JSON hợp lệ." });
        }
        if (request is null) return BadRequest(new { error = "Thiếu nội dung beacon." });

        var ip = HttpContext.Connection.RemoteIpAddress?.ToString();
        var result = await _mediator.Send(new RecordReadHeartbeatCommand(chapterId, request, ip), cancellationToken);
        return result.IsSuccess ? Accepted() : BadRequest(new { error = result.ErrorMessage });
    }

    /// <summary>GET /api/catalog/chapters/{chapterId}/cover — ảnh bìa chương đã phát hành (404 nếu chưa có bìa hoặc chưa phát hành).</summary>
    [HttpGet("chapters/{chapterId:guid}/cover")]
    [ProducesResponseType(typeof(FileResult), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetChapterCover([FromRoute] Guid chapterId, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new GetPublicChapterCoverQuery(chapterId), cancellationToken);
        if (!result.IsSuccess) return NotFound(new { error = result.ErrorMessage });

        // URL có ?v= theo nội dung nên cache dài được
        Response.Headers.CacheControl = "public, max-age=86400";
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        return File(result.Value!.Content, result.Value.ContentType);
    }

    /// <summary>GET /api/catalog/chapters/{chapterId}/pages/{pageId}/image — ảnh trang (artwork ở stage cuối, bản mới nhất).</summary>
    [HttpGet("chapters/{chapterId:guid}/pages/{pageId:guid}/image")]
    [ProducesResponseType(typeof(FileResult), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetPageImage(
        [FromRoute] Guid chapterId, [FromRoute] Guid pageId, [FromQuery] string? lang, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new GetPublicPageImageQuery(chapterId, pageId, lang), cancellationToken);
        if (!result.IsSuccess) return Failure(result.ErrorCode, result.ErrorMessage);

        // Cache ngắn và chỉ ở trình duyệt người xem (private): trang/chương trả phí không được proxy dùng lại cho người khác.
        Response.Headers.CacheControl = "private, max-age=300";
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        return File(result.Value!.Content, result.Value.ContentType);
    }

    // ─── Bảng xếp hạng (TASK-35) — chỉ tính từ lượt đọc thật trong chapter_views ───────────────────────────────

    /// <summary>
    /// GET /api/catalog/rankings — bảng xếp hạng phân trang. <c>rankingType</c> = series (mặc định) | chapter;
    /// <c>period</c> = day | week (mặc định) | month | all; <c>metric</c> = views; <c>genre</c> (hoặc <c>genreId</c>) lọc trước khi xếp hạng.
    /// 400 VALIDATION_FAILED khi tham số sai, 400 METRIC_UNSUPPORTED khi hỏi likes/follows/ratings.
    /// </summary>
    [HttpGet("rankings")]
    [ProducesResponseType(typeof(RankingPageDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> GetRankings(
        [FromQuery] string? rankingType,
        [FromQuery] string? period,
        [FromQuery] string? metric,
        [FromQuery] string? genre,
        [FromQuery] string? genreId,
        [FromQuery] int? pageIndex,
        [FromQuery] int? page,
        [FromQuery] int pageSize = RankingLimits.DefaultPageSize,
        CancellationToken cancellationToken = default)
    {
        var result = await _mediator.Send(new GetCatalogRankingsQuery(
            rankingType, period, metric, genre ?? genreId, pageIndex ?? page ?? 1, pageSize), cancellationToken);
        return Ranking(result);
    }

    /// <summary>GET /api/catalog/rankings/top — Top N (mặc định 3, tối đa 10) bằng đúng logic/giá trị của danh sách (trang 1).</summary>
    [HttpGet("rankings/top")]
    [ProducesResponseType(typeof(RankingPageDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> GetRankingTop(
        [FromQuery] string? rankingType,
        [FromQuery] string? period,
        [FromQuery] string? metric,
        [FromQuery] string? genre,
        [FromQuery] string? genreId,
        [FromQuery] int limit = RankingLimits.DefaultTopLimit,
        CancellationToken cancellationToken = default)
    {
        var result = await _mediator.Send(new GetCatalogRankingsQuery(
            rankingType, period, metric, genre ?? genreId, 1, limit, RankingLimits.MaxTopLimit, "limit"), cancellationToken);
        return Ranking(result);
    }

    /// <summary>GET /api/catalog/rankings/overview — số liệu tổng của toàn phạm vi lọc (không phải của trang hiện tại).</summary>
    [HttpGet("rankings/overview")]
    [ProducesResponseType(typeof(RankingOverviewDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> GetRankingOverview(
        [FromQuery] string? period, [FromQuery] string? metric, [FromQuery] string? genre, [FromQuery] string? genreId,
        CancellationToken cancellationToken = default)
    {
        var result = await _mediator.Send(new GetCatalogRankingOverviewQuery(period, metric, genre ?? genreId), cancellationToken);
        return Ranking(result);
    }

    /// <summary>GET /api/catalog/rankings/trending — Series tăng lượt đọc mạnh nhất: 7 ngày gần nhất so với 7 ngày trước đó.</summary>
    [HttpGet("rankings/trending")]
    [ProducesResponseType(typeof(TrendingResponseDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> GetTrending(
        [FromQuery] string? genre, [FromQuery] string? genreId,
        [FromQuery] int limit = RankingLimits.DefaultTrendingLimit,
        CancellationToken cancellationToken = default)
    {
        var result = await _mediator.Send(new GetTrendingSeriesQuery(limit, genre ?? genreId), cancellationToken);
        return Ranking(result);
    }

    /// <summary>GET /api/catalog/rankings/capabilities — metric/kỳ được hỗ trợ, múi giờ, giới hạn, mốc bắt đầu có lịch sử.</summary>
    [HttpGet("rankings/capabilities")]
    [ProducesResponseType(typeof(RankingCapabilitiesDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetRankingCapabilities(CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new GetRankingCapabilitiesQuery(), cancellationToken);
        return Ranking(result);
    }

    /// <summary>GET /api/catalog/recently-released — mỗi Series một dòng với chương công khai mới nhất, mới nhất trước.</summary>
    [HttpGet("recently-released")]
    [ProducesResponseType(typeof(IReadOnlyList<RecentlyReleasedSeriesDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> GetRecentlyReleased(
        [FromQuery] string? genre, [FromQuery] string? genreId,
        [FromQuery] int limit = RankingLimits.DefaultListLimit,
        CancellationToken cancellationToken = default)
    {
        var result = await _mediator.Send(new GetRecentlyReleasedQuery(limit, genre ?? genreId), cancellationToken);
        return Ranking(result);
    }

    /// <summary>GET /api/catalog/genres — thể loại đang có Series công khai, kèm số Series.</summary>
    [HttpGet("genres")]
    [ProducesResponseType(typeof(IReadOnlyList<CatalogGenreDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetGenres(CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new GetCatalogGenresQuery(), cancellationToken);
        return Ranking(result);
    }

    /// <summary>Lỗi tham số → 400 với cùng dạng <c>{ error, code }</c> như GET /series.</summary>
    private IActionResult Ranking<T>(Result<T> result) =>
        result.IsSuccess ? Ok(result.Value) : BadRequest(new { error = result.ErrorMessage, code = result.ErrorCode });

    /// <summary>Chương khóa → 403 (CHAPTER_LOCKED); ấn bản chưa phát hành → 404 (EDITION_NOT_PUBLISHED); còn lại 404.</summary>
    private IActionResult Failure(string? errorCode, string? message) =>
        errorCode switch
        {
            ResultErrorCodes.Forbidden =>
                StatusCode(StatusCodes.Status403Forbidden, new { error = message, code = "CHAPTER_LOCKED" }),
            ResultErrorCodes.EditionNotPublished =>
                NotFound(new { error = message, code = ResultErrorCodes.EditionNotPublished }),
            _ => NotFound(new { error = message })
        };
}
