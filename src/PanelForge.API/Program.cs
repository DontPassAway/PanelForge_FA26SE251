using PanelForge.API.Authentication;
using System.IO;
using FirebaseAdmin;
using Google.Apis.Auth.OAuth2;

using System.Text;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi.Models;
using PanelForge.Application;
using PanelForge.Infrastructure;
using PanelForge.API.Hubs;
using PanelForge.API.Services;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Infrastructure.Persistence;
using PanelForge.Application.Common.Interfaces.Authentication;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Infrastructure.Persistence.Seeders;
using PanelForge.API.Common;
using PanelForge.Application.Common.Models;
using PanelForge.Application.Features.Payments.Models;

var builder = WebApplication.CreateBuilder(args);

// ── Công cụ: chép ảnh từ đĩa lên R2 rồi thoát (không khởi động web, không chạm DB) ──
//   dotnet run -- migrate-assets-to-r2 [--dry-run] [--source <thư mục>]
if (args.Length > 0 && args[0] == "migrate-assets-to-r2")
{
    var sourceIndex = Array.IndexOf(args, "--source");
    var source = sourceIndex >= 0 && sourceIndex + 1 < args.Length
        ? args[sourceIndex + 1]
        : builder.Configuration["AssetStorage:RootPath"] is { Length: > 0 } configured
            ? configured
            : Path.Combine(AppContext.BaseDirectory, "App_Data", "assets");
    var dryRun = args.Contains("--dry-run");

    if (!Directory.Exists(source))
    {
        Console.Error.WriteLine($"Không thấy thư mục ảnh: {source}");
        Environment.ExitCode = 1;
        return;
    }

    Console.WriteLine($"Nguồn: {Path.GetFullPath(source)}{(dryRun ? "  (chạy thử, không chép)" : "")}");
    var summary = await PanelForge.Infrastructure.Services.AssetStorageMigrator.RunAsync(
        source, dryRun ? null : PanelForge.Infrastructure.Services.R2AssetStorage.FromConfiguration(builder.Configuration),
        Console.Out);
    Console.WriteLine($"Xong: {summary.Copied} {(dryRun ? "sẽ chép" : "đã chép")}, {summary.Invalid} sai hash, {summary.Failed} lỗi.");
    Environment.ExitCode = summary.Invalid + summary.Failed == 0 ? 0 : 1;
    return;
}

// ── Application layer (MediatR + Command/Query handlers) ─────────────────────
builder.Services.AddApplication();

// ── Infrastructure (EF Core + Marten + Auth + Repositories) ─────────────────
builder.Services.AddInfrastructure(builder.Configuration);

var jwtSecret = builder.Configuration["JwtSettings:Secret"]
    ?? throw new InvalidOperationException("JwtSettings:Secret is not configured.");
var jwtIssuer = builder.Configuration["JwtSettings:Issuer"];
var jwtAudience = builder.Configuration["JwtSettings:Audience"];

builder.Services.AddAuthentication(options =>
{
    options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
    options.DefaultChallengeScheme    = JwtBearerDefaults.AuthenticationScheme;
})
.AddJwtBearer(options =>
{
    options.RequireHttpsMetadata = false;
    options.SaveToken = true;

    var signingKeys = new List<SecurityKey>();
    if (!string.IsNullOrEmpty(jwtSecret))
    {
        signingKeys.Add(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtSecret)));
    }

    options.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuerSigningKey = true,
        IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtSecret)),
        ValidateIssuer = !string.IsNullOrEmpty(jwtIssuer),
        ValidIssuer = jwtIssuer,
        ValidateAudience = !string.IsNullOrEmpty(jwtAudience),
        ValidAudience = jwtAudience,
        ValidateLifetime = true,
        ClockSkew = TimeSpan.Zero
    };

    // User bị khoá / xoá mềm mất quyền ngay, không phải đợi JWT hết hạn.
    options.Events = new JwtBearerEvents
    {
        // Không có header Bearer → đọc JWT từ cookie HttpOnly pf_access.
        // Chống CSRF: request đổi dữ liệu dùng cookie phải có header X-Requested-With (trang khác không tự gắn được).
        OnMessageReceived = context =>
        {
            var request = context.HttpContext.Request;
            var accessToken = request.Query["access_token"];
            var path = request.Path;
            if (!string.IsNullOrEmpty(accessToken) && path.StartsWithSegments("/api/hubs"))
            {
                context.Token = accessToken;
                return Task.CompletedTask;
            }

            if (string.IsNullOrEmpty(context.Token)
                && !request.Headers.ContainsKey("Authorization")
                && request.Cookies.TryGetValue(AuthCookies.Access, out var cookieToken)
                && (HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method) || HttpMethods.IsOptions(request.Method)
                    || AuthCookies.HasCsrfHeader(request)))
            {
                context.Token = cookieToken;
            }
            return Task.CompletedTask;
        },
        OnTokenValidated = async context =>
        {
            var sub = context.Principal?.FindFirst(System.IdentityModel.Tokens.Jwt.JwtRegisteredClaimNames.Sub)?.Value
                      ?? context.Principal?.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
            var db = context.HttpContext.RequestServices.GetRequiredService<IPanelForgeDbContext>();
            Guid? sessionId = Guid.TryParse(context.Principal?.FindFirst("session_id")?.Value, out var sid) ? sid : null;
            if (!Guid.TryParse(sub, out var userId)
                || !await AccessTokenGuard.IsValidAsync(db, userId, sessionId, DateTime.UtcNow, context.HttpContext.RequestAborted))
                context.Fail("Tài khoản không tồn tại, đã bị vô hiệu hóa hoặc phiên đăng nhập đã kết thúc.");
            // Spec Q44: Publisher là vai cấp Studio. Thêm vai "Publisher" khi người dùng là Publisher ở ít nhất một
            // Studio, để [Authorize(Roles = "Publisher")] chạy theo dữ liệu hiện tại; phạm vi Studio do filter kiểm tra.
            else if (await db.WorkspaceMembers.AnyAsync(m => m.UserId == userId
                         && m.Role == PanelForge.Domain.Enums.WorkspaceRole.Publisher
                         && m.Status == PanelForge.Domain.Enums.WorkspaceMemberStatus.Active, context.HttpContext.RequestAborted))
                context.Principal!.AddIdentity(new System.Security.Claims.ClaimsIdentity(
                    [new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.Role, "Publisher")]));
        }
    };
});

builder.Services.AddAuthorization();

// ── AI Multi-Agent: đánh dấu run dở (AI service chết/restart) là Interrupted ──────────
builder.Services.AddHostedService<AiRunSweeper>();

// ── UC-14: nhắc người nhận việc sắp đến hạn / quá hạn ─────────────────────────────────
builder.Services.AddHostedService<AttentionScanWorker>();
// TASK-43: Tập mới cho người theo dõi, đơn nạp quá hạn, push cho độc giả.
builder.Services.AddHostedService<PanelForge.API.Common.ReaderNotificationWorker>();

// ── UC-12 / UC-14: chạy bản xuất chương (CBZ, PDF, ảnh trang, webtoon) ────────────────
builder.Services.AddHostedService<ExportWorker>();
builder.Services.AddHostedService<PanelForge.API.Common.ReadHeartbeatFlushWorker>();

// ── TASK-425.11: chạy nền job nháp ảnh AI (hàng đợi công bằng) ───────────────────────
builder.Services.AddHostedService<AiImageDraftWorker>();

// ── Swagger ───────────────────────────────────────────────────────────────────
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    // ... (Code cấu hình Swagger giữ nguyên)
    options.SwaggerDoc("v1", new OpenApiInfo
    {
        Title       = "PanelForge API",
        Version     = "v1",
        Description = "AI-Assisted Manga Production Management Platform"
    });

    options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Name        = "Authorization",
        Type        = SecuritySchemeType.Http,
        Scheme      = "Bearer",
        BearerFormat = "JWT",
        In          = ParameterLocation.Header,
        Description = "Enter JWT Bearer token"
    });

    options.AddSecurityRequirement(new OpenApiSecurityRequirement
    {
        {
            new OpenApiSecurityScheme
            {
                Reference = new OpenApiReference
                {
                    Type = ReferenceType.SecurityScheme,
                    Id = "Bearer"
                }
            },
            Array.Empty<string>()
        }
    });
});

builder.Services.AddSingleton<IChapterChangePublisher, ChapterChangePublisher>();

builder.Services.AddControllers(options =>
{
    options.Filters.Add<PanelForge.API.Common.ConcurrencyConflictFilter>();
})
    .AddJsonOptions(options =>
    {
        options.JsonSerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter());
    });

// [THÊM MỚI] 1. Cấu hình chính sách CORS cấp quyền cho Frontend (hỗ trợ cả config động qua appsettings/env)
var configuredOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>()
    ?? ["http://localhost:3000", "http://localhost:5173", "http://localhost:5174"];

builder.Services.AddCors(options =>
{
    options.AddPolicy("AllowFrontend", policy =>
    {
        policy.WithOrigins(configuredOrigins)
              .AllowAnyHeader()                     // Cho phép gửi mọi Header (như Authorization chứa JWT)
              .AllowAnyMethod()                     // Cho phép mọi method (GET, POST, PUT, DELETE, OPTIONS...)
              .AllowCredentials();                  // Cần thiết nếu dùng Cookie hoặc xác thực đặc thù
    });
});

// Hỗ trợ reverse proxy headers (X-Forwarded-For, X-Forwarded-Proto) khi deploy sau Nginx/Cloudflare/ALB
builder.Services.Configure<Microsoft.AspNetCore.Builder.ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedFor
                             | Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedProto;
    options.KnownNetworks.Clear();
    options.KnownProxies.Clear();
});

// Chống dò mật khẩu / OTP: tối đa 10 request/phút/IP cho các endpoint auth ([EnableRateLimiting("auth")]).
// ponytail: giới hạn theo IP, chưa theo email; khoá tài khoản sau N lần sai OTP cần thêm cột + migration.
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("auth", httpContext => RateLimitPartition.GetFixedWindowLimiter(
        httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 10,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0
        }));
    options.AddPolicy(PanelForge.API.Common.ReadHeartbeatRateLimit.Policy, httpContext => RateLimitPartition.GetFixedWindowLimiter(
        httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = PanelForge.API.Common.ReadHeartbeatRateLimit.PermitPerMinute,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0
        }));
    options.AddPolicy(PanelForge.API.Common.ChapterViewRateLimit.Policy, httpContext => RateLimitPartition.GetFixedWindowLimiter(
        httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = PanelForge.API.Common.ChapterViewRateLimit.PermitPerMinute,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0
        }));
});

builder.Services.AddSignalR();
builder.Services.AddSingleton(typeof(AuthorizedHubSubscriptions<>));
builder.Services.AddSingleton<IAiStreamPublisher, AiStreamPublisher>();
builder.Services.AddSingleton<INotificationSignal, NotificationSignalPublisher>();
builder.Services.Insert(0, ServiceDescriptor.Singleton<Microsoft.AspNetCore.Hosting.IStartupFilter>(
    new PanelForge.API.Common.Attributes.SocketRemoteIpStartupFilter()));

var app = builder.Build();

// ── Công cụ: chạy lại bộ mẫu AI sinh ảnh (kiểm hồi quy, KE_HOACH_AI_SINH_ANH mục 17) rồi thoát; không chạm DB ──
//   dotnet run --project src/PanelForge.API -- ai-image-regression <manifest.json> [--out <thư mục>] [--model <model>] [--dry-run]
//   Key Gemini lấy từ biến môi trường PANELFORGE_REGRESSION_GEMINI_KEY (không đọc DB / file). Cần PanelForge.AI đang chạy (AiService:ServiceUrl).
//   Mẫu manifest: docs/ai/ai-image-regression.example.json
if (args.Length > 0 && args[0] == "ai-image-regression")
{
    string? Arg(string name) => Array.IndexOf(args, name) is var i and >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    if (args.Length < 2 || args[1].StartsWith("--"))
    {
        Console.Error.WriteLine("Cách dùng: ai-image-regression <manifest.json> [--out <thư mục>] [--model <model>] [--dry-run]");
        Environment.ExitCode = 1;
        return;
    }
    var aiSettings = app.Services.GetRequiredService<PanelForge.Application.Features.AiAgents.Models.AiAgentSettings>();
    Environment.ExitCode = await PanelForge.Application.Features.AiImages.Common.AiImageRegressionRunner.RunAsync(
        app.Services.GetRequiredService<IAiClient>(), aiSettings,
        new(args[1], Arg("--out") ?? Path.Combine("App_Data", "ai-image-regression"), Arg("--model") ?? aiSettings.GeminiImageModel,
            Environment.GetEnvironmentVariable("PANELFORGE_REGRESSION_GEMINI_KEY"), args.Contains("--dry-run")),
        Console.Out, CancellationToken.None);
    return;
}

// ── Migrate & Seed master data on startup ─────────────────────────────────────
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<PanelForgeDbContext>();
    await db.Database.MigrateAsync();
    await MasterDataSeeder.SeedAsync(db);

    // QR của Studio chưa khai ngân hàng sẽ trỏ tới tài khoản này: tài khoản giả ở môi trường thật = độc giả chuyển nhầm tiền.
    if (!app.Environment.IsDevelopment() && app.Services.GetRequiredService<DefaultBankSettings>().IsPlaceholder)
        app.Logger.LogWarning("SePay:DefaultBank vẫn là tài khoản giả {AccountNo}. Cấu hình SePay__DefaultBank__* bằng tài khoản thật đã liên kết SePay.",
            DefaultBankSettings.PlaceholderAccountNo);

    // Seed:Demo=true bật dữ liệu mẫu ở bản test trên server (chạy Staging); bản chính thức không bật.
    if (app.Environment.IsDevelopment() || app.Configuration.GetValue<bool>("Seed:Demo"))
    {
        var adminSeedPassword = app.Configuration["Seed:AdminPassword"];
        await DevUserSeeder.SeedAsync(
            db,
            scope.ServiceProvider.GetRequiredService<IPasswordHasher>(),
            adminSeedPassword);
        var paymentSeeded = await PaymentDemoSeeder.SeedAsync(db);
        if (paymentSeeded)
            app.Logger.LogInformation("PaymentDemoSeeder: đã seed KomaForge Studio và giao dịch VietQR mẫu.");

        await DemoPipelineSeeder.EnsureAsync(db);
        var comics = await DemoComicSeeder.SeedAsync(db, scope.ServiceProvider.GetRequiredService<IPageRepository>(),
            scope.ServiceProvider.GetRequiredService<IAssetStorage>());
        if (comics > 0)
            app.Logger.LogInformation("DemoComicSeeder: đã seed {Count} bộ truyện hoàn thành.", comics);
        var showcase = await DemoComicSeeder.SeedShowcaseAsync(db, scope.ServiceProvider.GetRequiredService<IPageRepository>(),
            scope.ServiceProvider.GetRequiredService<IAssetStorage>());
        if (showcase > 0)
            app.Logger.LogInformation("DemoComicSeeder: đã seed Studio Bình Minh với {Count} bộ truyện.", showcase);
        var writerStories = await DemoWriterStorySeeder.SeedAsync(db);
        if (writerStories > 0)
            app.Logger.LogInformation("DemoWriterStorySeeder: đã seed {Count} bộ truyện trong không gian viết riêng.", writerStories);
        if (await BibleScaleDemoSeeder.SeedAsync(db, scope.ServiceProvider.GetRequiredService<MediatR.ISender>(),
                scope.ServiceProvider.GetRequiredService<IPasswordHasher>()))
            app.Logger.LogInformation("BibleScaleDemoSeeder: đã seed Series Cổng Muối (plan 42).");
    }

    // Sau DevUserSeeder để DB dev mới có Admin seed làm người tạo gói.
    var studioPlans = await StudioPlanCatalogSeeder.SeedAsync(db);
    if (studioPlans > 0)
        app.Logger.LogInformation("StudioPlanCatalogSeeder: đã thêm {Count} gói Studio mặc định.", studioPlans);
}

var swaggerEnabled = app.Environment.IsDevelopment() || app.Configuration.GetValue<bool>("Swagger:Enabled");
if (swaggerEnabled)
{
    app.UseSwagger();
    app.UseSwaggerUI(options =>
    {
        options.SwaggerEndpoint("/swagger/v1/swagger.json", "PanelForge API v1");
        options.RoutePrefix = "swagger";
    });
}

// Nhận diện HTTPS/IP thực từ reverse proxy (Nginx, Traefik, Cloudflare, ALB) trước HSTS/HTTPS redirect.
app.UseForwardedHeaders();

if (!app.Environment.IsDevelopment())
{
    app.UseHsts();
    if (!app.Configuration.GetValue<bool>("HttpSecurity:DisableHttpsRedirection"))
        app.UseHttpsRedirection();
}

// [THÊM MỚI] 2. Kích hoạt middleware CORS (Phải đặt TRƯỚC UseAuthentication)
app.UseMiddleware<HubOriginMiddleware>();
app.UseCors("AllowFrontend");

app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

app.MapGet("/", () => swaggerEnabled ? Results.Redirect("/swagger") : Results.Ok(new { status = "ok" }));
app.MapControllers();
app.MapPanelForgeHubs();

app.Run();

// Cho test HTTP (WebApplicationFactory<Program>) thấy được lớp Program sinh từ top-level statements.
public partial class Program;
