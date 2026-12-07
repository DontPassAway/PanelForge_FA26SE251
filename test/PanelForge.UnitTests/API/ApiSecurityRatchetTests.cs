using System.Reflection;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.SignalR;
using PanelForge.API.Common.Attributes;
using Xunit;

namespace PanelForge.UnitTests.API;

/// <summary>
/// Luồng kiểm tra bảo mật API (chạy trong CI cùng bộ xUnit). Bổ sung cho <see cref="ControllerAuthorizationCoverageTests"/>:
/// - Endpoint công khai phải nằm trong danh sách đã duyệt: thêm [AllowAnonymous] mới làm test đỏ cho tới khi người review thêm vào đây.
/// - Endpoint nhận ID tài nguyên (workspace, series, chương, trang...) mà chỉ có [Authorize] (không có bộ lọc vai trò Workspace)
///   phải nằm trong danh sách đã duyệt, vì handler phải tự kiểm phạm vi; endpoint mới loại này phải được review chống IDOR.
/// - Controller quản trị chỉ cho vai trò Admin; mọi SignalR hub phải [Authorize].
/// Danh sách là "chốt chặn một chiều": thêm mới phải review; gỡ bớt thì xoá dòng tương ứng.
/// </summary>
public class ApiSecurityRatchetTests
{
    private static readonly Assembly Api = typeof(RequireWorkspaceRoleAttribute).Assembly;

    // Endpoint công khai đã duyệt. Mỗi dòng: "Controller.Action".
    private static readonly HashSet<string> ReviewedAnonymousEndpoints =
    [
        // Đăng nhập/đăng ký: người dùng chưa có token
        "AuthController.CheckEmail", "AuthController.ExternalLogin", "AuthController.ForgetDevice", "AuthController.ForgotPassword",
        "AuthController.Login", "AuthController.Refresh", "AuthController.Register", "AuthController.ResendVerification",
        "AuthController.ResetPassword", "AuthController.VerifyEmail", "AuthController.VerifyTwoFactor",
        // Catalog công khai: chỉ chương đã phát hành; trang khoá trả 403 (ChapterReadAccess)
        "CatalogController.GetChapterCover", "CatalogController.GetPageImage", "CatalogController.GetSeries",
        "CatalogController.GetSeriesCover", "CatalogController.GetSeriesDetail", "CatalogController.GetStudioPlans",
        "CatalogController.ReadChapter", "CatalogController.ReadHeartbeat", "CatalogController.RecordChapterView",
        "ChapterRatingsController.Get", "UsersController.GetAvatar", "AppConfigController.GetMobileConfig",
        "LanguagesController.Get", // danh mục ngôn ngữ nội dung (Q49), không có dữ liệu riêng
        // Bảo vệ bằng token ký trong URL thay cho JWT
        "AssetsController.Download", "PreviewLinksController.Image", "PreviewLinksController.Open", "PreviewLinksController.SubmitFeedback",
        // Dịch vụ-với-dịch vụ: X-Service-Key + loopback ([ServiceKeyAuth]) và khoá webhook SePay
        "InternalAiController.GetContext", "InternalAiController.RecordStep", "SePayWebhookController.Receive",
    ];

    // Endpoint theo ID tài nguyên chỉ có [Authorize]; handler tự kiểm thành viên/chủ sở hữu. Mỗi dòng: "Controller.Action".
    private static readonly HashSet<string> ReviewedResourceEndpointsWithoutWorkspaceRole =
    [
        // Rà 2026-12-07: handler kiểm AiSeriesAccess.CanView/LoadForEditor hoặc IsOwnerOrProducer, và BR-06 (không tự duyệt)
        "AiImageDraftsController.AiSubmission", "AiImageDraftsController.ApproveAllAiPages", "AiImageDraftsController.ChapterAiReview",
        "AiImageDraftsController.ReopenAiChapter", "AiImageDraftsController.ReviewAiPage", "AiImageDraftsController.SeriesAiProgress",
        "AiImageDraftsController.SubmitAiChapter",
        // Đọc: IsSeriesMember; sửa: IsOwnerOrProducer
        "SeriesMembersController.AddSeriesMember", "SeriesMembersController.GetSeriesCandidates", "SeriesMembersController.GetSeriesMembers",
        "SeriesMembersController.RemoveSeriesMember", "SeriesMembersController.UpdateSeriesMemberRole",
        // Hành động của người đọc trên truyện đã phát hành (handler trả 404 nếu chưa phát hành)
        "ChapterRatingsController.Rate", "SeriesRatingsController.Rate", "ReaderLibraryController.Add", "ReaderLibraryController.Remove",
    ];

    // Tham số route trỏ tới tài nguyên thuộc một studio (dễ bị IDOR nếu chỉ kiểm đăng nhập).
    private static readonly string[] ScopedRouteParams =
    [
        "workspaceId", "seriesId", "chapterId", "pageId", "panelId", "editionId", "assignmentId", "taskId",
        "sceneId", "lineId", "commentId", "elementId", "assetId", "exportId", "entityId", "bibleId", "memberId",
    ];

    private sealed record Endpoint(string Name, string Route, bool Anonymous, bool HasAuthorize, bool HasWorkspaceRole, string[] Roles);

    private static IEnumerable<Endpoint> Endpoints()
    {
        foreach (var controller in Api.GetTypes().Where(t => typeof(ControllerBase).IsAssignableFrom(t) && !t.IsAbstract))
        {
            var classRoute = controller.GetCustomAttribute<RouteAttribute>(true)?.Template ?? "";
            var classAuth = controller.GetCustomAttributes<AuthorizeAttribute>(true).ToArray();
            var classAnon = controller.GetCustomAttributes<AllowAnonymousAttribute>(true).Any();
            var classWs = controller.GetCustomAttributes<RequireWorkspaceRoleAttribute>(true).Any()
                          || controller.GetCustomAttributes<RequireStudioPublisherAttribute>(true).Any();

            foreach (var action in controller.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            {
                var http = action.GetCustomAttributes<HttpMethodAttribute>(true).ToArray();
                if (http.Length == 0) continue;
                var actionAuth = action.GetCustomAttributes<AuthorizeAttribute>(true).ToArray();
                var routes = http.Select(h => h.Template ?? "")
                    .Select(t => t.StartsWith("~/") ? t[2..]
                        : t.StartsWith('/') || t.StartsWith("api/") || classRoute.Length == 0 ? t : $"{classRoute}/{t}");
                yield return new Endpoint(
                    $"{controller.Name}.{action.Name}",
                    string.Join(" | ", routes),
                    classAnon || action.GetCustomAttributes<AllowAnonymousAttribute>(true).Any(),
                    classAuth.Length + actionAuth.Length > 0,
                    classWs || action.GetCustomAttributes<RequireWorkspaceRoleAttribute>(true).Any()
                            || action.GetCustomAttributes<RequireStudioPublisherAttribute>(true).Any(),
                    classAuth.Concat(actionAuth).Select(a => a.Roles).Where(r => !string.IsNullOrEmpty(r)).Cast<string>().ToArray());
            }
        }
    }

    private static string Diff(IEnumerable<string> actual, IReadOnlySet<string> reviewed)
    {
        var a = actual.ToHashSet();
        var added = a.Except(reviewed).OrderBy(x => x).ToList();
        var stale = reviewed.Except(a).OrderBy(x => x).ToList();
        if (added.Count == 0 && stale.Count == 0) return "";
        return "\nMới, cần review rồi thêm vào danh sách:\n  \"" + string.Join("\",\n  \"", added) + "\","
               + "\nKhông còn, xoá khỏi danh sách:\n  " + string.Join("\n  ", stale);
    }

    [Fact]
    public void AnonymousEndpoints_AreReviewed()
    {
        var anonymous = Endpoints().Where(e => e.Anonymous || (!e.HasAuthorize && !e.HasWorkspaceRole)).Select(e => e.Name);
        Diff(anonymous, ReviewedAnonymousEndpoints).Should().BeEmpty(
            "endpoint công khai mở dữ liệu cho người chưa đăng nhập; mỗi endpoint phải được review (rate limit, không lộ dữ liệu riêng)");
    }

    [Fact]
    public void ResourceEndpointsWithoutWorkspaceRole_AreReviewed()
    {
        var risky = Endpoints()
            .Where(e => !e.Anonymous && !e.HasWorkspaceRole && e.Roles.Length == 0)
            .Where(e => ScopedRouteParams.Any(p => e.Route.Contains("{" + p, StringComparison.OrdinalIgnoreCase)))
            .Select(e => e.Name);
        Diff(risky, ReviewedResourceEndpointsWithoutWorkspaceRole).Should().BeEmpty(
            "endpoint theo ID tài nguyên chỉ kiểm đăng nhập; handler phải tự kiểm người gọi thuộc studio/series đó (chống IDOR), "
            + "hoặc dùng [RequireWorkspaceRole]");
    }

    [Fact]
    public void AdminEndpoints_RequireAdminRole()
    {
        var notAdmin = Endpoints()
            .Where(e => e.Name.StartsWith("Admin", StringComparison.Ordinal) || e.Route.StartsWith("api/admin", StringComparison.OrdinalIgnoreCase))
            .Where(e => e.Anonymous || !e.Roles.Any(r => r.Split(',').Select(x => x.Trim()).Contains("Admin")))
            .Select(e => $"{e.Name} ({e.Route})");
        notAdmin.Should().BeEmpty("endpoint quản trị chỉ dành cho vai trò Admin");
    }

    [Fact]
    public void EveryHub_RequiresAuthentication()
    {
        var hubs = Api.GetTypes().Where(t => typeof(Hub).IsAssignableFrom(t) && !t.IsAbstract);
        hubs.Where(h => !h.GetCustomAttributes<AuthorizeAttribute>(true).Any()).Select(h => h.Name)
            .Should().BeEmpty("SignalR hub không [Authorize] cho phép kết nối ẩn danh");
    }
}
