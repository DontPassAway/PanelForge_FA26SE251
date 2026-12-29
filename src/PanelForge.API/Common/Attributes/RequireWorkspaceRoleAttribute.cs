using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Assignments.Common;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Domain.Enums;

namespace PanelForge.API.Common.Attributes;

[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class, AllowMultiple = false)]
public class RequireWorkspaceRoleAttribute : TypeFilterAttribute
{
    public bool PageContentWrite { get; set; }

    /// <summary>
    /// SWS-D12: thao tác ghi mà người đã hết việc ở Series vẫn được làm (góp ý, trả lời góp ý). Vai Series được tính theo mọi khe
    /// từng có, như GET/HEAD. Mặc định false: thao tác ghi đòi việc đang giữ.
    /// </summary>
    public bool AllowStudioReaders { get; set; }

    public RequireWorkspaceRoleAttribute(params WorkspaceRole[] allowedRoles) 
        : base(typeof(RequireWorkspaceRoleFilter))
    {
        Arguments = new object[] { allowedRoles };
    }
}

/// <summary>
/// BR-32: đánh dấu endpoint GET dùng <see cref="RequireWorkspaceRoleAttribute"/> không khai báo vai trò
/// mà Publisher Portal được đọc (vd. danh sách ấn bản, lịch sử duyệt). Chỉ có tác dụng với GET/HEAD.
/// Endpoint không có marker này và không khai báo <see cref="WorkspaceRole.Publisher"/> sẽ trả 403 cho Publisher.
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
public sealed class AllowPublisherReadAttribute : Attribute
{
}

public class RequireWorkspaceRoleFilter : IAsyncActionFilter
{
    private readonly WorkspaceRole[] _allowedRoles;
    private readonly IWorkspaceAuthorizationService _authorizationService;

    public RequireWorkspaceRoleFilter(
        WorkspaceRole[] allowedRoles,
        IWorkspaceAuthorizationService authorizationService)
    {
        _allowedRoles = allowedRoles;
        _authorizationService = authorizationService;
    }

    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var user = context.HttpContext.User;
        var userIdStr = user.FindFirstValue(ClaimTypes.NameIdentifier) ?? user.FindFirstValue("sub");

        if (!Guid.TryParse(userIdStr, out var userId))
        {
            context.Result = new UnauthorizedObjectResult(new { message = "Chưa xác thực danh tính người dùng." });
            return;
        }

        // Tìm workspaceId và seriesId (nếu có) từ RouteData
        Guid workspaceId = Guid.Empty;
        Guid? resolvedSeriesId = null;

        if (context.RouteData.Values.TryGetValue("workspaceId", out var wsVal) && wsVal is string wsStr && Guid.TryParse(wsStr, out var parsedWsId))
        {
            workspaceId = parsedWsId;
        }
        else if (context.RouteData.Values.TryGetValue("id", out var idVal) && idVal is string idStr && Guid.TryParse(idStr, out var parsedId))
        {
            workspaceId = parsedId;
        }
        else if (context.RouteData.Values.TryGetValue("seriesId", out var seriesVal) && seriesVal is string seriesStr && Guid.TryParse(seriesStr, out var parsedSeriesId))
        {
            resolvedSeriesId = parsedSeriesId;
            var seriesWsId = await _authorizationService.GetWorkspaceIdOfSeriesAsync(
                parsedSeriesId, context.HttpContext.RequestAborted);

            if (seriesWsId == null)
            {
                context.Result = new NotFoundObjectResult(new { message = "Không tìm thấy Series này. Có thể Series đã bị xoá." });
                return;
            }

            workspaceId = seriesWsId.Value;
        }
        else if (context.RouteData.Values.TryGetValue("chapterId", out var chapterVal) && chapterVal is string chapterStr && Guid.TryParse(chapterStr, out var parsedChapterId))
        {
            resolvedSeriesId = await _authorizationService.GetSeriesIdOfChapterAsync(
                parsedChapterId, context.HttpContext.RequestAborted);

            var chapterWsId = await _authorizationService.GetWorkspaceIdOfChapterAsync(
                parsedChapterId, context.HttpContext.RequestAborted);

            if (chapterWsId == null)
            {
                context.Result = new NotFoundObjectResult(new { message = "Không tìm thấy chương này. Có thể chương đã bị xoá." });
                return;
            }

            workspaceId = chapterWsId.Value;
        }
        else if (context.RouteData.Values.TryGetValue("pageId", out var pageVal) && pageVal is string pageStr && Guid.TryParse(pageStr, out var parsedPageId))
        {
            resolvedSeriesId = await _authorizationService.GetSeriesIdOfPageAsync(
                parsedPageId, context.HttpContext.RequestAborted);

            var pageWsId = await _authorizationService.GetWorkspaceIdOfPageAsync(
                parsedPageId, context.HttpContext.RequestAborted);

            if (pageWsId == null)
            {
                context.Result = new NotFoundObjectResult(new { message = "Không tìm thấy trang này. Có thể trang đã bị xoá." });
                return;
            }

            workspaceId = pageWsId.Value;
        }
        else if (context.RouteData.Values.TryGetValue("panelId", out var panelVal) && panelVal is string panelStr && Guid.TryParse(panelStr, out var parsedPanelId))
        {
            resolvedSeriesId = await _authorizationService.GetSeriesIdOfPanelAsync(
                parsedPanelId, context.HttpContext.RequestAborted);

            var panelWsId = await _authorizationService.GetWorkspaceIdOfPanelAsync(
                parsedPanelId, context.HttpContext.RequestAborted);

            if (panelWsId == null)
            {
                context.Result = new NotFoundObjectResult(new { message = "Không tìm thấy khung tranh này. Có thể khung đã bị xoá." });
                return;
            }

            workspaceId = panelWsId.Value;
        }

        if (workspaceId == Guid.Empty)
        {
            context.Result = new BadRequestObjectResult(new { message = "Không tìm thấy tham số Workspace ID, Series ID hoặc Chapter ID hợp lệ trên đường dẫn." });
            return;
        }

        bool isAdmin = user.IsInRole("Admin") ||
            user.HasClaim(c => (c.Type == ClaimTypes.Role || c.Type == "role") && (c.Value == "Admin" || c.Value == "Administrator"));

        // BR-07: Admin nền tảng không có quyền nội dung trong Studio. Ngoại lệ duy nhất là GET có
        // [AllowAdminOversight] (vd dashboard độc giả, BR-32: Admin là người xem).
        if (isAdmin)
        {
            bool oversight = HttpMethods.IsGet(context.HttpContext.Request.Method)
                && context.ActionDescriptor.EndpointMetadata?.OfType<AllowAdminOversightAttribute>().Any() == true;
            if (oversight)
            {
                await next();
                return;
            }

            context.Result = new ObjectResult(new { message = "Administrator không thao tác trên dữ liệu sản xuất của Studio." })
            {
                StatusCode = StatusCodes.Status403Forbidden
            };
            return;
        }

        // Spec Q44 / BR-32: Publisher là thành viên Studio nhưng không có quyền sản xuất. Chỉ cho qua khi endpoint
        // khai báo rõ WorkspaceRole.Publisher, hoặc là GET/HEAD được đánh dấu [AllowPublisherRead].
        if (await _authorizationService.IsStudioPublisherAsync(userId, workspaceId, context.HttpContext.RequestAborted))
        {
            var method = context.HttpContext.Request.Method;
            bool isReadMethod = HttpMethods.IsGet(method) || HttpMethods.IsHead(method);
            bool markedReadable = context.ActionDescriptor.EndpointMetadata?
                .OfType<AllowPublisherReadAttribute>().Any() == true;

            if (_allowedRoles.Contains(WorkspaceRole.Publisher) || (isReadMethod && markedReadable))
            {
                await next();
                return;
            }

            context.Result = new ObjectResult(new { message = "Publisher không có quyền thực hiện thao tác sản xuất trong Studio." })
            {
                StatusCode = StatusCodes.Status403Forbidden
            };
            return;
        }

        bool hasPermission;
        if (resolvedSeriesId.HasValue)
        {
            if (_allowedRoles.Length == 0)
            {
                hasPermission = await _authorizationService.IsSeriesMemberAsync(userId, resolvedSeriesId.Value, context.HttpContext.RequestAborted);
            }
            else
            {
                var method = context.HttpContext.Request.Method;
                bool readAccess = HttpMethods.IsGet(method) || HttpMethods.IsHead(method)
                    || context.ActionDescriptor.EndpointMetadata?.OfType<RequireWorkspaceRoleAttribute>().Any(a => a.AllowStudioReaders) == true;
                hasPermission = readAccess
                    ? await _authorizationService.HasSeriesReadRoleAsync(userId, resolvedSeriesId.Value, _allowedRoles, context.HttpContext.RequestAborted)
                    : await _authorizationService.HasSeriesRoleAsync(userId, resolvedSeriesId.Value, _allowedRoles, context.HttpContext.RequestAborted);
            }
        }
        else
        {
            if (_allowedRoles.Length == 0)
            {
                hasPermission = await _authorizationService.IsMemberAsync(userId, workspaceId, context.HttpContext.RequestAborted);
            }
            else
            {
                hasPermission = await _authorizationService.HasWorkspaceRoleAsync(userId, workspaceId, _allowedRoles, context.HttpContext.RequestAborted);
            }
        }

        if (!hasPermission)
        {
            // A series member may see why this page is locked, even when their role cannot edit an open page.
            if (resolvedSeriesId is { } seriesId && context.ActionDescriptor.EndpointMetadata
                    .OfType<RequireWorkspaceRoleAttribute>().Any(a => a.PageContentWrite)
                && await _authorizationService.IsSeriesMemberAsync(userId, seriesId, context.HttpContext.RequestAborted))
            {
                Guid? RouteId(string name) => Guid.TryParse(context.RouteData.Values[name]?.ToString(), out var id) ? id : null;
                var db = context.HttpContext.RequestServices.GetRequiredService<IPanelForgeDbContext>();
                if (await PageReviewLock.CoversRouteAsync(db, RouteId("pageId"), RouteId("panelId"), context.HttpContext.RequestAborted))
                {
                    context.Result = new ConflictObjectResult(new { error = PageReviewLock.Message, code = ResultErrorCodes.PageAwaitingReview });
                    return;
                }
            }

            var roleMsg = resolvedSeriesId.HasValue
                ? (_allowedRoles.Length == 0
                    ? "Bạn không phải là thành viên được phân công vào Series này."
                    : $"Bạn không có quyền thực hiện thao tác này trong Series. Yêu cầu một trong các vai trò: {string.Join(", ", _allowedRoles)}.")
                : (_allowedRoles.Length == 0
                    ? "Bạn không phải là thành viên của Workspace này."
                    : $"Bạn không có quyền thực hiện thao tác này trong Workspace. Yêu cầu một trong các vai trò: {string.Join(", ", _allowedRoles)}.");

            context.Result = new ObjectResult(new { message = roleMsg })
            {
                StatusCode = StatusCodes.Status403Forbidden
            };
            return;
        }

        await next();
    }
}
