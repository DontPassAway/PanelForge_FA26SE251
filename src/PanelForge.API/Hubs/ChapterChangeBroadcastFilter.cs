using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.SignalR;

namespace PanelForge.API.Hubs;

/// <summary>
/// ASG-05: sau mỗi request ghi thành công (POST/PUT/PATCH/DELETE, mã 2xx) có <c>chapterId</c> trong route, báo
/// <c>ChapterChanged</c> cho group của chương. Gắn toàn cục nên mọi luồng sản xuất (giao việc, nộp, duyệt, trả sửa,
/// tải ảnh, bóng thoại) đều được báo mà không phải sửa từng handler. Lỗi phát sóng không làm hỏng request.
/// </summary>
public sealed class ChapterChangeBroadcastFilter : IAsyncResultFilter
{
    private readonly IHubContext<ProductionHub> _hub;
    private readonly ILogger<ChapterChangeBroadcastFilter> _logger;

    public ChapterChangeBroadcastFilter(IHubContext<ProductionHub> hub, ILogger<ChapterChangeBroadcastFilter> logger)
    {
        _hub = hub;
        _logger = logger;
    }

    public async Task OnResultExecutionAsync(ResultExecutingContext context, ResultExecutionDelegate next)
    {
        await next();

        var http = context.HttpContext;
        if (HttpMethods.IsGet(http.Request.Method) || HttpMethods.IsHead(http.Request.Method) || HttpMethods.IsOptions(http.Request.Method))
            return;
        if (http.Response.StatusCode is < 200 or >= 300)
            return;
        if (!context.RouteData.Values.TryGetValue("chapterId", out var raw) || !Guid.TryParse(raw?.ToString(), out var chapterId))
            return;

        try
        {
            var kind = context.ActionDescriptor.RouteValues.TryGetValue("controller", out var c) ? c : null;
            await _hub.Clients.Group(ProductionHub.ChapterGroup(chapterId))
                .SendAsync("ChapterChanged", new { chapterId, kind }, http.RequestAborted);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Không phát được ChapterChanged cho chương {ChapterId}", chapterId);
        }
    }
}
