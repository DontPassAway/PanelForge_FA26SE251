using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using PanelForge.Application.Common.Interfaces.Authentication;
using PanelForge.Domain.Entities.Identity;
using PanelForge.Infrastructure.Persistence;
using System.Net.Http.Json;

namespace PanelForge.UnitTests.Integration.Http;

/// <summary>
/// Chạy cả API (Program.cs thật: routing, model binding, JSON, auth cookie, filter, rate limit) trên TestServer
/// với một database Postgres riêng <c>panelforge_it_&lt;guid&gt;</c>, tạo trước khi khởi động và xoá khi xong.
/// Cấu hình đều truyền bằng UseSetting vì appsettings*.json bị gitignore (CI không có).
/// </summary>
public sealed class PanelForgeApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    public const string Password = "Http-Test-Pass1!";

    private readonly string _dbName = $"panelforge_it_{Guid.NewGuid():N}";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        // Không phải Development → bỏ qua DevUserSeeder / DemoComicSeeder, chỉ migrate + master data.
        builder.UseEnvironment("Testing");
        builder.UseSetting("Database:Target", "Local");
        builder.UseSetting("ConnectionStrings:PostgreSQL", PostgresTestConnection.ForDatabase(_dbName));
        builder.UseSetting("JwtSettings:Secret", "panelforge-http-test-secret-0123456789abcdef");
        builder.UseSetting("JwtSettings:Issuer", "PanelForge.HttpTests");
        builder.UseSetting("JwtSettings:Audience", "PanelForge.HttpTests");
        builder.UseSetting("JwtSettings:ExpiryMinutes", "30");
        builder.UseSetting("Firebase:ProjectId", ""); // không khởi tạo Firebase thật dù máy dev có appsettings
        builder.UseSetting("Seed:Demo", "false");
        builder.UseSetting("Swagger:Enabled", "true"); // ngoài Development Swagger tắt mặc định; test cần swagger.json

        // Worker nền (export, nhắc hạn, AI sweeper...) poll DB liên tục: tắt để test ổn định.
        builder.ConfigureTestServices(services =>
        {
            foreach (var d in services.Where(d => d.ServiceType == typeof(IHostedService)
                         && d.ImplementationType?.Namespace?.StartsWith("PanelForge", StringComparison.Ordinal) == true).ToList())
                services.Remove(d);
        });
    }

    public async Task InitializeAsync() => await ExecuteAdminAsync($"CREATE DATABASE \"{_dbName}\";");

    async Task IAsyncLifetime.DisposeAsync()
    {
        await DisposeAsync();
        NpgsqlConnection.ClearAllPools();
        await ExecuteAdminAsync($"DROP DATABASE IF EXISTS \"{_dbName}\" WITH (FORCE);");
    }

    /// <summary>Tạo user đã xác thực email, mật khẩu <see cref="Password"/>.</summary>
    public async Task<User> SeedUserAsync(Func<PanelForgeDbContext, User, Task>? extra = null)
    {
        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PanelForgeDbContext>();
        var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();
        var user = User.Create($"http-{Guid.NewGuid():N}@panelforge.test", "HTTP Test", hasher.HashPassword(Password));
        user.ConfirmEmail();
        db.Users.Add(user);
        if (extra is not null) await extra(db, user);
        await db.SaveChangesAsync();
        return user;
    }

    /// <summary>Client có cookie riêng, đã đăng nhập qua POST /api/auth/login (đúng đường FE dùng).</summary>
    public async Task<HttpClient> LoginAsync(User user)
    {
        var client = CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        var response = await client.PostAsJsonAsync("/api/auth/login", new { email = user.Email, password = Password });
        response.EnsureSuccessStatusCode();
        return client;
    }

    private static async Task ExecuteAdminAsync(string sql)
    {
        await using var conn = new NpgsqlConnection(PostgresTestConnection.Admin);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        await cmd.ExecuteNonQueryAsync();
    }
}
