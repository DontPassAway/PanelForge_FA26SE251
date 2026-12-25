// Seed dữ liệu demo cho các dashboard (plan 29 `DSD`, panelforge-hub/docs/note/plans/29_DEMO_DASHBOARD_SEED_PLAN.md).
// Dùng các bộ truyện đã phát hành có sẵn trong DB đích: lượt đọc, phiên đọc, đánh giá, Ví và lượt mua của độc giả demo,
// lượt mua gói Studio của người sáng tác demo;
// lùi ngày phát hành của bộ vừa nhập để có lịch sử; tuỳ chọn thêm Studio demo đang sản xuất (--studio).
// Mặc định chỉ in kế hoạch; ghi khi có --apply. Chạy lại chỉ bổ sung phần còn thiếu.
//   dotnet PanelForge.DemoSeed.dll [--apply] [--config <appsettings.json>] [--login-accounts] [--studio] [--days 60]
// Trong container API, cấu hình DB và AssetStorage lấy từ biến môi trường của container (không cần --config).
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using PanelForge.Application;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.DemoSeed;
using PanelForge.Infrastructure;
using PanelForge.Infrastructure.Persistence;

string? Arg(string name) => Array.IndexOf(args, name) is var i and >= 0 && i + 1 < args.Length ? args[i + 1] : null;

var options = new SeedOptions(
    Apply: args.Contains("--apply"),
    LoginAccounts: args.Contains("--login-accounts"),
    Studio: args.Contains("--studio"),
    Days: int.TryParse(Arg("--days"), out var d) ? d : 60,
    Now: DateTime.UtcNow);

var builder = Host.CreateApplicationBuilder();
if (Arg("--config") is { } config)
    builder.Configuration.AddJsonFile(Path.GetFullPath(config), optional: false);
builder.Services.AddApplication();
builder.Services.AddInfrastructure(builder.Configuration);
builder.Services.AddSingleton<SeedActor>();
builder.Services.Replace(ServiceDescriptor.Singleton<ICurrentUserService>(sp => sp.GetRequiredService<SeedActor>()));
builder.Services.Replace(ServiceDescriptor.Scoped<IEmailService, NoEmailService>());

using var host = builder.Build();
using var scope = host.Services.CreateScope();
var sp = scope.ServiceProvider;
var ctx = new SeedContext(
    sp.GetRequiredService<PanelForgeDbContext>(), sp.GetRequiredService<ISender>(), sp.GetRequiredService<SeedActor>(), options, sp);

// Công cụ build từ nhánh khác với API đang chạy: lược đồ DB phải khớp đúng bộ migration của công cụ.
var applied = (await ctx.Db.Database.GetAppliedMigrationsAsync()).ToHashSet();
var known = ctx.Db.Database.GetMigrations().ToHashSet();
if (!applied.SetEquals(known))
{
    Console.Error.WriteLine($"Lược đồ DB không khớp công cụ: DB thiếu {known.Except(applied).Count()}, công cụ thiếu {applied.Except(known).Count()} migration.");
    return 2;
}

Console.WriteLine($"DemoSeed {(options.Apply ? "APPLY" : "DRY-RUN")} · db={ctx.Db.Database.GetDbConnection().Database} · now={options.Now:u} · days={options.Days}");
await Accounts.RunAsync(ctx);
await Releases.RunAsync(ctx);
await Readership.RunAsync(ctx);
await Ratings.RunAsync(ctx);
await Wallets.RunAsync(ctx);
await StudioPlanSales.RunAsync(ctx);
if (options.Studio) await DemoStudio.RunAsync(ctx);
if (options.Apply) await Wallets.CheckLedgerAsync(ctx);
Console.WriteLine("Xong.");
return 0;
