using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;

namespace PanelForge.API.Common.Attributes;

/// <summary>
/// IMP-0.4: endpoint của Publisher Portal gắn với một Studio (qua <c>workspaceId</c>, <c>seriesId</c>, <c>chapterId</c>
/// hoặc <c>editionId</c> trên đường dẫn). Publisher chỉ qua khi Studio đó đang cấp quyền phát hành cho mình.
/// Admin không bị lọc ở đây: vai trò được phép vẫn do <c>[Authorize(Roles = ...)]</c> quyết định.
/// </summary>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class, AllowMultiple = false)]
public sealed class RequirePublisherGrantAttribute : TypeFilterAttribute
{
    public RequirePublisherGrantAttribute() : base(typeof(RequirePublisherGrantFilter)) { }
}

public sealed class RequirePublisherGrantFilter : IAsyncActionFilter
{
    private readonly IWorkspaceAuthorizationService _authorization;
    private readonly IPanelForgeDbContext _db;

    public RequirePublisherGrantFilter(IWorkspaceAuthorizationService authorization, IPanelForgeDbContext db)
    {
        _authorization = authorization;
        _db = db;
    }

    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var user = context.HttpContext.User;
        if (!user.IsInRole("Publisher"))
        {
            await next();
            return;
        }

        if (!Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier) ?? user.FindFirstValue("sub"), out var userId))
        {
            context.Result = new UnauthorizedObjectResult(new { message = "Chưa xác thực danh tính người dùng." });
            return;
        }

        var ct = context.HttpContext.RequestAborted;
        var workspaceId = await ResolveWorkspaceIdAsync(context, ct);
        if (workspaceId is null)
        {
            context.Result = new NotFoundObjectResult(new { message = "Không tìm thấy Studio của tài nguyên này." });
            return;
        }

        if (!await _authorization.HasPublisherGrantAsync(userId, workspaceId.Value, ct))
        {
            context.Result = new ObjectResult(new { message = "Studio này chưa cấp quyền phát hành cho tài khoản Publisher của bạn." })
            {
                StatusCode = StatusCodes.Status403Forbidden
            };
            return;
        }

        await next();
    }

    private async Task<Guid?> ResolveWorkspaceIdAsync(ActionExecutingContext context, CancellationToken ct)
    {
        var route = context.RouteData.Values;
        if (TryGetGuid(route, "workspaceId", out var workspaceId)) return workspaceId;
        if (TryGetGuid(route, "seriesId", out var seriesId)) return await _authorization.GetWorkspaceIdOfSeriesAsync(seriesId, ct);
        if (TryGetGuid(route, "chapterId", out var chapterId)) return await _authorization.GetWorkspaceIdOfChapterAsync(chapterId, ct);
        if (TryGetGuid(route, "editionId", out var editionId))
        {
            var editionChapterId = await _db.ChapterEditions.AsNoTracking()
                .Where(e => e.Id == editionId)
                .Select(e => (Guid?)e.ChapterId)
                .FirstOrDefaultAsync(ct);
            return editionChapterId is { } cid ? await _authorization.GetWorkspaceIdOfChapterAsync(cid, ct) : null;
        }

        return null;
    }

    private static bool TryGetGuid(Microsoft.AspNetCore.Routing.RouteValueDictionary route, string key, out Guid value)
    {
        value = Guid.Empty;
        return route.TryGetValue(key, out var raw) && raw is string s && Guid.TryParse(s, out value);
    }
}
