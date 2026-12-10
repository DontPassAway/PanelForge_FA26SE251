using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;

namespace PanelForge.UnitTests.Integration.Http;

/// <summary>
/// Test qua HTTP thật (TestServer + Postgres): những gì unit test handler không chạm tới — route, model validation,
/// cookie đăng nhập, chống CSRF, phân quyền Workspace, Swagger sinh được.
/// Rate limit "auth" là 10 request/phút cho cả lớp (TestServer không có IP): giữ tổng số lần login dưới mức đó.
/// </summary>
public class HttpPipelineTests(PanelForgeApiFactory factory) : IClassFixture<PanelForgeApiFactory>
{
    [Fact]
    public async Task SwaggerJson_IsGenerated_AndListsAuthRoutes()
    {
        var response = await factory.CreateClient().GetAsync("/swagger/v1/swagger.json");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).Should().ContainEquivalentOf("/api/Auth/login");
    }

    [Fact]
    public async Task ProtectedEndpoint_WithoutCredentials_Returns401()
    {
        var response = await factory.CreateClient().GetAsync("/api/account/me");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Login_WithInvalidBody_Returns400ValidationProblem()
    {
        var response = await factory.CreateClient().PostAsJsonAsync("/api/auth/login", new { email = "not-an-email", password = "" });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var body = await response.Content.ReadAsStringAsync();
        body.Should().Contain("errors").And.Contain("Email").And.Contain("Password");
    }

    [Fact]
    public async Task Login_SetsHttpOnlyCookies_WithoutTokenInBody_AndCookieAuthenticatesGet()
    {
        var user = await factory.SeedUserAsync();
        var client = factory.CreateClient(new() { HandleCookies = false });

        var login = await client.PostAsJsonAsync("/api/auth/login", new { email = user.Email, password = PanelForgeApiFactory.Password });

        login.StatusCode.Should().Be(HttpStatusCode.OK);
        var cookies = login.Headers.GetValues("Set-Cookie").ToList();
        var access = cookies.Should().ContainSingle(c => c.StartsWith("pf_access=")).Subject;
        access.Should().ContainEquivalentOf("httponly");
        cookies.Should().Contain(c => c.StartsWith("pf_refresh="));
        var accessToken = access.Split(';')[0]["pf_access=".Length..];
        (await login.Content.ReadAsStringAsync()).Should().NotContain(accessToken, "JWT chỉ nằm trong cookie HttpOnly");

        var me = new HttpRequestMessage(HttpMethod.Get, "/api/auth/me");
        me.Headers.Add("Cookie", $"pf_access={accessToken}");
        var meResponse = await client.SendAsync(me);

        meResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        (await meResponse.Content.ReadAsStringAsync()).Should().Contain(user.Email);
    }

    [Fact]
    public async Task CookieAuth_MutatingRequest_RequiresCsrfHeader_AndLogoutRevokesOldJwt()
    {
        var client = await factory.LoginAsync(await factory.SeedUserAsync());
        var oldAccess = factory.Server.CreateClient(); // client không cookie, gửi lại JWT cũ bằng tay
        var accessToken = (await client.GetAsync("/api/auth/me")).RequestMessage!.Headers.GetValues("Cookie")
            .SelectMany(h => h.Split("; ")).Single(c => c.StartsWith("pf_access="))["pf_access=".Length..];
        HttpRequestMessage Replay()
        {
            var request = new HttpRequestMessage(HttpMethod.Get, "/api/auth/me");
            request.Headers.Add("Cookie", $"pf_access={accessToken}");
            return request;
        }
        (await oldAccess.SendAsync(Replay())).StatusCode.Should().Be(HttpStatusCode.OK, "trước khi đăng xuất JWT còn dùng được");

        var withoutHeader = await client.PostAsync("/api/auth/logout", null);
        withoutHeader.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        var withHeader = new HttpRequestMessage(HttpMethod.Post, "/api/auth/logout");
        withHeader.Headers.Add("X-Requested-With", "XMLHttpRequest");
        (await client.SendAsync(withHeader)).StatusCode.Should().Be(HttpStatusCode.OK);

        // JWT chưa hết hạn nhưng phiên đã thu hồi → AccessTokenGuard phải chặn ngay.
        (await oldAccess.SendAsync(Replay())).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Workspace_IsVisibleToMember_AndForbiddenToOutsider()
    {
        var workspaceId = Guid.Empty;
        var owner = await factory.SeedUserAsync((db, user) =>
        {
            var studio = StudioWorkspace.Create($"Studio HTTP {Guid.NewGuid():N}", user.Id);
            workspaceId = studio.Id;
            db.AddRange(studio, WorkspaceMember.Create(studio.Id, user.Id, WorkspaceRole.Producer));
            return Task.CompletedTask;
        });
        var outsider = await factory.SeedUserAsync();

        var ownerResponse = await (await factory.LoginAsync(owner)).GetAsync($"/api/workspaces/{workspaceId}");
        var outsiderResponse = await (await factory.LoginAsync(outsider)).GetAsync($"/api/workspaces/{workspaceId}");

        ownerResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        (await ownerResponse.Content.ReadAsStringAsync()).Should().Contain("Studio HTTP");
        outsiderResponse.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Theory]
    [InlineData("/api/catalog/series")]
    [InlineData("/api/catalog/studio-plans")]
    [InlineData("/api/languages")]
    public async Task PublicCatalog_IsReadable_ByGuest_EvenWithStaleSessionCookie(string url)
    {
        // Khách vừa hết phiên vẫn mang cookie cũ: JWT hỏng không được biến trang công khai thành 401 (BR-24).
        var stale = new HttpRequestMessage(HttpMethod.Get, url);
        stale.Headers.Add("Cookie", "pf_access=expired.or.revoked.token");

        (await factory.CreateClient().GetAsync(url)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await factory.CreateClient(new() { HandleCookies = false }).SendAsync(stale)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData("/api/wallet/me")]
    [InlineData("/api/users/me/library")]
    [InlineData("/api/workspaces")]
    public async Task ReaderPrivateEndpoint_WithoutCredentials_Returns401(string url)
    {
        (await factory.CreateClient().GetAsync(url)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }
}
