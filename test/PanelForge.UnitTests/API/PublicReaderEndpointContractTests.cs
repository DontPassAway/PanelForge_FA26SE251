using System.Reflection;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using PanelForge.API.Controllers;
using Xunit;

namespace PanelForge.UnitTests.API;

/// <summary>
/// Chiều ngược của <see cref="ApiSecurityRatchetTests"/>: khách chưa đăng nhập phải xem được catalog, Studio đang bán truyện
/// và bảng giá gói Studio (BR-24). Siết quyền nhầm các endpoint này làm trang công khai trắng; còn Ví, thư viện, mở khoá
/// chương và mua gói phải luôn cần đăng nhập.
/// </summary>
public class PublicReaderEndpointContractTests
{
    public static TheoryData<Type, string> GuestEndpoints => new()
    {
        { typeof(CatalogController), nameof(CatalogController.GetSeries) },
        { typeof(CatalogController), nameof(CatalogController.GetSeriesDetail) },
        { typeof(CatalogController), nameof(CatalogController.GetSeriesCover) },
        { typeof(CatalogController), nameof(CatalogController.ReadChapter) },
        { typeof(CatalogController), nameof(CatalogController.GetChapterCover) },
        { typeof(CatalogController), nameof(CatalogController.GetPageImage) },
        { typeof(CatalogController), nameof(CatalogController.GetStudioPlans) },
        { typeof(CatalogController), nameof(CatalogController.RecordChapterView) },
        { typeof(CatalogController), nameof(CatalogController.GetRankings) },
        { typeof(CatalogController), nameof(CatalogController.GetRankingTop) },
        { typeof(CatalogController), nameof(CatalogController.GetRankingOverview) },
        { typeof(CatalogController), nameof(CatalogController.GetTrending) },
        { typeof(CatalogController), nameof(CatalogController.GetRankingCapabilities) },
        { typeof(CatalogController), nameof(CatalogController.GetRecentlyReleased) },
        { typeof(CatalogController), nameof(CatalogController.GetGenres) },
        { typeof(ChapterRatingsController), nameof(ChapterRatingsController.Get) },
        { typeof(LanguagesController), nameof(LanguagesController.Get) },
        { typeof(UsersController), nameof(UsersController.GetAvatar) },
    };

    public static TheoryData<Type, string> ReaderOnlyEndpoints => new()
    {
        { typeof(WalletController), nameof(WalletController.GetMyWallet) },
        { typeof(WalletController), nameof(WalletController.CreateTopup) },
        { typeof(WalletController), nameof(WalletController.UnlockChapter) },
        { typeof(WalletController), nameof(WalletController.PurchaseStudioPlan) },
        { typeof(ReaderLibraryController), nameof(ReaderLibraryController.Get) },
        { typeof(ChapterRatingsController), nameof(ChapterRatingsController.Rate) },
        { typeof(SeriesRatingsController), nameof(SeriesRatingsController.Rate) },
    };

    [Theory]
    [MemberData(nameof(GuestEndpoints))]
    public void GuestEndpoint_StaysAnonymous(Type controller, string action)
    {
        IsAnonymous(controller, action).Should().BeTrue($"{controller.Name}.{action} được trang công khai gọi khi chưa đăng nhập");
    }

    [Theory]
    [MemberData(nameof(ReaderOnlyEndpoints))]
    public void ReaderEndpoint_RequiresSignIn(Type controller, string action)
    {
        IsAnonymous(controller, action).Should().BeFalse();
        var method = Action(controller, action);
        (controller.GetCustomAttributes<AuthorizeAttribute>(true).Any() || method.GetCustomAttributes<AuthorizeAttribute>(true).Any())
            .Should().BeTrue($"{controller.Name}.{action} dùng Ví hoặc dữ liệu riêng của Reader");
    }

    private static bool IsAnonymous(Type controller, string action) =>
        Action(controller, action).GetCustomAttributes<AllowAnonymousAttribute>(true).Any()
        || controller.GetCustomAttributes<AllowAnonymousAttribute>(true).Any();

    private static MethodInfo Action(Type controller, string action) =>
        controller.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly).Single(m => m.Name == action);
}
