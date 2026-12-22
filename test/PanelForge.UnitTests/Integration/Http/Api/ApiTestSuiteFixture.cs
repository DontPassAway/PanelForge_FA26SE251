using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using PanelForge.Application.Common.Interfaces.Authentication;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Identity;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;

namespace PanelForge.UnitTests.Integration.Http.Api;

[CollectionDefinition(Name)]
public sealed class ApiTestCollection : ICollectionFixture<ApiTestSuiteFixture>
{
    public const string Name = "Integration.Http.Api";
}

/// <summary>
/// Dùng chung một <see cref="PanelForgeApiFactory"/> (TestServer + Postgres riêng) cho nhóm Integration.Http.Api
/// và đăng nhập mỗi vai trò một lần qua cookie (<c>/api/auth/login</c> + <c>X-Requested-With</c>),
/// giữ tổng số lần gọi auth ở mức 9 (dưới giới hạn 10 lần/phút của rate limit "auth").
/// </summary>
public sealed class ApiTestSuiteFixture : IAsyncLifetime
{
    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    /// <summary>Ảnh PNG 1x1 hợp lệ dùng cho kiểm thử upload asset/bible (không dùng màu làm nội dung nghiệp vụ).</summary>
    public static readonly byte[] MinimalPngBytes = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");

    public PanelForgeApiFactory Factory { get; } = new();

    public User Producer { get; private set; } = null!;
    public User Writer { get; private set; } = null!;
    public User Artist { get; private set; } = null!;
    public User Artist2 { get; private set; } = null!;
    public User Letterer { get; private set; } = null!;
    public User Editor { get; private set; } = null!;
    public User Publisher { get; private set; } = null!;
    public User Admin { get; private set; } = null!;
    public User Outsider { get; private set; } = null!;

    public HttpClient ProducerClient { get; private set; } = null!;
    public HttpClient WriterClient { get; private set; } = null!;
    public HttpClient ArtistClient { get; private set; } = null!;
    public HttpClient Artist2Client { get; private set; } = null!;
    public HttpClient LettererClient { get; private set; } = null!;
    public HttpClient EditorClient { get; private set; } = null!;
    public HttpClient PublisherClient { get; private set; } = null!;
    public HttpClient AdminClient { get; private set; } = null!;
    public HttpClient OutsiderClient { get; private set; } = null!;
    public HttpClient AnonymousClient { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        await Factory.InitializeAsync();

        Producer = await SeedNamedUserAsync("Producer Test");
        Writer = await SeedNamedUserAsync("Writer Test");
        Artist = await SeedNamedUserAsync("Artist Test");
        Artist2 = await SeedNamedUserAsync("Artist Two Test");
        Letterer = await SeedNamedUserAsync("Letterer Test");
        Editor = await SeedNamedUserAsync("Editor Test");
        Publisher = await SeedNamedUserAsync("Publisher Test");
        Admin = await SeedNamedUserAsync("Platform Admin", SystemRole.Admin);
        Outsider = await SeedNamedUserAsync("Outsider Test");

        ProducerClient = await LoginWithCsrfAsync(Producer);
        WriterClient = await LoginWithCsrfAsync(Writer);
        ArtistClient = await LoginWithCsrfAsync(Artist);
        Artist2Client = await LoginWithCsrfAsync(Artist2);
        LettererClient = await LoginWithCsrfAsync(Letterer);
        EditorClient = await LoginWithCsrfAsync(Editor);
        PublisherClient = await LoginWithCsrfAsync(Publisher);
        AdminClient = await LoginWithCsrfAsync(Admin);
        OutsiderClient = await LoginWithCsrfAsync(Outsider);
        AnonymousClient = Factory.CreateClient();
    }

    public async Task DisposeAsync()
    {
        foreach (var client in new[]
                 {
                     ProducerClient, WriterClient, ArtistClient, Artist2Client, LettererClient,
                     EditorClient, PublisherClient, AdminClient, OutsiderClient, AnonymousClient
                 })
        {
            client?.Dispose();
        }

        await ((IAsyncLifetime)Factory).DisposeAsync();
    }

    private async Task<User> SeedNamedUserAsync(string displayName, SystemRole role = SystemRole.User)
    {
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PanelForgeDbContext>();
        var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();
        var user = User.Create($"api-{Guid.NewGuid():N}@panelforge.test", displayName, hasher.HashPassword(PanelForgeApiFactory.Password), role: role);
        user.ConfirmEmail();
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return user;
    }

    private async Task<HttpClient> LoginWithCsrfAsync(User user)
    {
        var client = await Factory.LoginAsync(user);
        client.DefaultRequestHeaders.Add("X-Requested-With", "XMLHttpRequest");
        return client;
    }

    public async Task WithDbAsync(Func<PanelForgeDbContext, Task> action)
    {
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PanelForgeDbContext>();
        await action(db);
    }

    public async Task<T> WithDbAsync<T>(Func<PanelForgeDbContext, Task<T>> action)
    {
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PanelForgeDbContext>();
        return await action(db);
    }

    /// <summary>Tạo Studio mới với Producer làm chủ và các thành viên tiêu chuẩn (không thêm Publisher trừ khi yêu cầu).</summary>
    public async Task<StudioWorkspace> SeedStudioAsync(
        bool includePublisher = false,
        bool includeArtist2 = false,
        Action<PanelForgeDbContext, StudioWorkspace>? extra = null)
    {
        return await WithDbAsync(async db =>
        {
            var studio = StudioWorkspace.Create($"Studio API {Guid.NewGuid():N}", Producer.Id);
            db.StudioWorkspaces.Add(studio);
            db.WorkspaceMembers.AddRange(
                WorkspaceMember.Create(studio.Id, Producer.Id, WorkspaceRole.Producer),
                WorkspaceMember.Create(studio.Id, Writer.Id, WorkspaceRole.Writer),
                WorkspaceMember.Create(studio.Id, Artist.Id, WorkspaceRole.Artist),
                WorkspaceMember.Create(studio.Id, Letterer.Id, WorkspaceRole.Letterer),
                WorkspaceMember.Create(studio.Id, Editor.Id, WorkspaceRole.Editor));
            if (includeArtist2)
                db.WorkspaceMembers.Add(WorkspaceMember.Create(studio.Id, Artist2.Id, WorkspaceRole.Artist));
            if (includePublisher)
                db.WorkspaceMembers.Add(WorkspaceMember.Create(studio.Id, Publisher.Id, WorkspaceRole.Publisher));

            extra?.Invoke(db, studio);
            await db.SaveChangesAsync();
            return studio;
        });
    }

    /// <summary>Tạo Studio + Series + SeriesMembers cho đủ vai trò sản xuất.</summary>
    public async Task<(StudioWorkspace Studio, Series Series)> SeedStudioAndSeriesAsync(
        bool includePublisher = false,
        bool includeArtist2 = false,
        Action<PanelForgeDbContext, StudioWorkspace, Series>? extra = null)
    {
        return await WithDbAsync(async db =>
        {
            var studio = StudioWorkspace.Create($"Studio API {Guid.NewGuid():N}", Producer.Id);
            var series = Series.Create(studio.Id, $"Series {Guid.NewGuid():N}", ReadingDirection.RightToLeft);

            db.StudioWorkspaces.Add(studio);
            db.Series.Add(series);
            db.WorkspaceMembers.AddRange(
                WorkspaceMember.Create(studio.Id, Producer.Id, WorkspaceRole.Producer),
                WorkspaceMember.Create(studio.Id, Writer.Id, WorkspaceRole.Writer),
                WorkspaceMember.Create(studio.Id, Artist.Id, WorkspaceRole.Artist),
                WorkspaceMember.Create(studio.Id, Letterer.Id, WorkspaceRole.Letterer),
                WorkspaceMember.Create(studio.Id, Editor.Id, WorkspaceRole.Editor));
            db.SeriesMembers.AddRange(
                SeriesMember.Create(series.Id, Producer.Id, WorkspaceRole.Producer),
                SeriesMember.Create(series.Id, Writer.Id, WorkspaceRole.Writer),
                SeriesMember.Create(series.Id, Artist.Id, WorkspaceRole.Artist),
                SeriesMember.Create(series.Id, Letterer.Id, WorkspaceRole.Letterer),
                SeriesMember.Create(series.Id, Editor.Id, WorkspaceRole.Editor));

            if (includeArtist2)
            {
                db.WorkspaceMembers.Add(WorkspaceMember.Create(studio.Id, Artist2.Id, WorkspaceRole.Artist));
                db.SeriesMembers.Add(SeriesMember.Create(series.Id, Artist2.Id, WorkspaceRole.Artist));
            }

            if (includePublisher)
                db.WorkspaceMembers.Add(WorkspaceMember.Create(studio.Id, Publisher.Id, WorkspaceRole.Publisher));

            extra?.Invoke(db, studio, series);
            await db.SaveChangesAsync();
            return (studio, series);
        });
    }

    public static Task<HttpResponseMessage> PostJsonAsync<T>(HttpClient client, string url, T body)
        => client.PostAsJsonAsync(url, body, JsonOptions);

    public static Task<HttpResponseMessage> PutJsonAsync<T>(HttpClient client, string url, T body)
        => client.PutAsJsonAsync(url, body, JsonOptions);

    public static async Task<T?> ReadJsonAsync<T>(HttpResponseMessage response)
        => await response.Content.ReadFromJsonAsync<T>(JsonOptions);
}
