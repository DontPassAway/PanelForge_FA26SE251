using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Npgsql;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiImages.Commands.UseAiImageDraft;
using PanelForge.Application.Features.AiImages.Common;
using PanelForge.Application.Features.Assets.Common;
using PanelForge.Domain.Entities.Ai;
using PanelForge.Domain.Entities.Assets;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Exports;
using PanelForge.Infrastructure.Persistence;
using PanelForge.Infrastructure.Services;
using SkiaSharp;
using Xunit;

namespace PanelForge.UnitTests.Integration;

public sealed class AiPageDraftUseConcurrencyPostgresTests
{
    private sealed class SaveBarrier : SaveChangesInterceptor
    {
        private readonly TaskCompletionSource _both = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _count;

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData data,
            InterceptionResult<int> result, CancellationToken ct = default)
        {
            if (Interlocked.Increment(ref _count) == 2) _both.TrySetResult();
            await Task.WhenAny(_both.Task, Task.Delay(TimeSpan.FromMilliseconds(500), ct));
            return result;
        }
    }

    private static byte[] MonochromePng(byte salt)
    {
        using var bmp = new SKBitmap(200, 300);
        bmp.Erase(SKColors.White);
        bmp.Erase(SKColors.Black, new SKRectI(10, 10, 70, 70));
        using var data = bmp.Encode(SKEncodedImageFormat.Png, 100);
        var bytes = data.ToArray();
        var padded = new byte[bytes.Length + 1];
        bytes.CopyTo(padded, 0);
        padded[^1] = salt;
        return padded;
    }

    private static async Task RunWithDatabaseAsync(
        Func<PanelForgeDbContext, PageSeed, IAssetStorage, Task<Guid[]>> seedFn,
        Func<ServiceProvider, PageSeed, Guid[], Task> assertFn)
    {
        var name = $"pf_use_{Guid.NewGuid():N}";
        await using var admin = new NpgsqlConnection(PostgresTestConnection.Admin);
        await admin.OpenAsync();
        await using (var create = new NpgsqlCommand($"CREATE DATABASE {name}", admin))
            await create.ExecuteNonQueryAsync();
        try
        {
            var connection = new NpgsqlConnectionStringBuilder(PostgresTestConnection.ForDatabase(name)) { Pooling = false }.ConnectionString;
            await using var seedDb = new PanelForgeDbContext(new DbContextOptionsBuilder<PanelForgeDbContext>().UseNpgsql(connection).Options);
            await seedDb.Database.EnsureCreatedAsync();
            var seed = await PageSeed.CreateAsync(seedDb);

            var blobs = new Dictionary<string, byte[]>();
            var storage = new Mock<IAssetStorage>();
            storage.Setup(s => s.OpenReadAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string key, CancellationToken _) => blobs.TryGetValue(key, out var b) ? new MemoryStream(b) : null);
            storage.Setup(s => s.SaveAsync(It.IsAny<string>(), It.IsAny<byte[]>(), It.IsAny<AssetObjectInfo?>(), It.IsAny<CancellationToken>()))
                .Callback((string key, byte[] b, AssetObjectInfo? _, CancellationToken _) => blobs[key] = b)
                .Returns(Task.CompletedTask);

            var ids = await seedFn(seedDb, seed, storage.Object);

            var services = new ServiceCollection();
            services.AddDbContext<PanelForgeDbContext>(o => o.UseNpgsql(connection).AddInterceptors(new SaveBarrier()));
            services.AddScoped<IPanelForgeDbContext>(s => s.GetRequiredService<PanelForgeDbContext>());
            services.AddScoped<IUnitOfWork, UnitOfWork>();
            services.AddScoped<IWorkspaceAuthorizationService, WorkspaceAuthorizationService>();
            services.AddSingleton(storage.Object);
            services.AddSingleton<IImageThumbnailer, SkiaImageThumbnailer>();
            services.AddSingleton(Mock.Of<IPageRepository>());
            services.AddLogging();
            services.AddMediatR(cfg =>
            {
                cfg.RegisterServicesFromAssemblyContaining<UseAiImageDraftCommand>();
                cfg.AddOpenBehavior(typeof(TransactionBehavior<,>));
            });

            await using var provider = services.BuildServiceProvider();
            await assertFn(provider, seed, ids);
        }
        finally
        {
            await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS {name} WITH (FORCE)", admin);
            await drop.ExecuteNonQueryAsync();
        }
    }

    private static async Task<AiImageDraft> SeedReadyPageDraftAsync(PanelForgeDbContext db, PageSeed seed, IAssetStorage storage, byte salt)
    {
        var bytes = MonochromePng(salt);
        var asset = Asset.Create(seed.Series.WorkspaceId, AssetRules.ComputeSha256(bytes), bytes.Length, "image/png");
        await storage.SaveAsync(asset.StorageKey, bytes, null, default);

        var geom = PageGeometry.Read(seed.Page.WidthPx, seed.Page.HeightPx, [seed.Panel], [new PageCanvas(800, 1200)]).Value!;
        var draft = AiImageDraft.CreateForPage(seed.Series.WorkspaceId, seed.Series.Id, seed.Chapter.Id, seed.Page.Id,
            seed.Stage.Id, PanelForge.Domain.Enums.AiImageTool.TextToImage, seed.Artist, null, "prompt",
            AiPageContent.TemplateFor(PanelForge.Domain.Enums.AiImageTool.TextToImage), "[]", "[]", null, null,
            "Gemini", "gemini-2.5-flash-image", new PageDraftSnapshot(geom, []).Write(), PageGeometry.Hash(geom));
        draft.Start(Guid.NewGuid());
        draft.MarkReady(asset.Id, asset.Sha256, draft.Provider, draft.Model);
        db.AddRange(asset, draft);
        await db.SaveChangesAsync();
        return draft;
    }

    [Fact]
    public Task ConcurrentUse_TwoDifferentPageDrafts_SameCell_DistinctVersionsOrConflict_No500() =>
        RunWithDatabaseAsync(
            async (db, seed, storage) =>
            {
                var d1 = await SeedReadyPageDraftAsync(db, seed, storage, 1);
                var d2 = await SeedReadyPageDraftAsync(db, seed, storage, 2);
                return [d1.Id, d2.Id];
            },
            async (provider, seed, ids) =>
            {
                await using var a = provider.CreateAsyncScope();
                await using var b = provider.CreateAsyncScope();
                var results = await Task.WhenAll(
                    a.ServiceProvider.GetRequiredService<ISender>().Send(new UseAiImageDraftCommand(seed.Series.Id, ids[0], seed.Artist)),
                    b.ServiceProvider.GetRequiredService<ISender>().Send(new UseAiImageDraftCommand(seed.Series.Id, ids[1], seed.Artist)));

                var ok = results.Where(r => r.IsSuccess).ToList();
                var failed = results.Where(r => !r.IsSuccess).ToList();
                Assert.NotEmpty(ok);
                Assert.All(failed, f => Assert.Equal(ResultErrorCodes.Conflict, f.ErrorCode));
                Assert.Equal(ok.Count, ok.Select(r => r.Value!.VersionNumber).Distinct().Count());

                await using var verifyScope = provider.CreateAsyncScope();
                var refs = await verifyScope.ServiceProvider.GetRequiredService<PanelForgeDbContext>().AssetReferences
                    .AsNoTracking().OrderBy(r => r.VersionNumber).ToListAsync();
                Assert.Equal(ok.Count, refs.Count);
                Assert.Equal(Enumerable.Range(1, ok.Count), refs.Select(r => r.VersionNumber));
            });

    [Fact]
    public Task ConcurrentUse_SamePageDraft_OnlyOneSucceeds_OtherConflicts() =>
        RunWithDatabaseAsync(
            async (db, seed, storage) => [(await SeedReadyPageDraftAsync(db, seed, storage, 3)).Id],
            async (provider, seed, ids) =>
            {
                await using var a = provider.CreateAsyncScope();
                await using var b = provider.CreateAsyncScope();
                var cmd = new UseAiImageDraftCommand(seed.Series.Id, ids[0], seed.Artist);
                var results = await Task.WhenAll(
                    a.ServiceProvider.GetRequiredService<ISender>().Send(cmd),
                    b.ServiceProvider.GetRequiredService<ISender>().Send(cmd));

                Assert.Equal(1, results.Count(r => r.IsSuccess));
                Assert.Equal(ResultErrorCodes.Conflict, results.Single(r => !r.IsSuccess).ErrorCode);

                await using var verifyScope = provider.CreateAsyncScope();
                Assert.Equal(1, await verifyScope.ServiceProvider.GetRequiredService<PanelForgeDbContext>().AssetReferences.CountAsync());
            });

    [Fact]
    public Task ConcurrentUse_TwoPatchDraftsOnSameBase_OnlyOneSucceeds_OtherConflicts() =>
        RunWithDatabaseAsync(
            async (db, seed, storage) =>
            {
                var baseBytes = MonochromePng(4);
                var baseAsset = Asset.Create(seed.Series.WorkspaceId, AssetRules.ComputeSha256(baseBytes), baseBytes.Length, "image/png");
                await storage.SaveAsync(baseAsset.StorageKey, baseBytes, null, default);
                var baseRef = AssetReference.Create(baseAsset.Id, seed.Series.WorkspaceId, seed.Chapter.Id, seed.Page.Id,
                    seed.Stage.Id, 1, null, "v1.png", seed.Artist);
                db.AddRange(baseAsset, baseRef);

                var geom = PageGeometry.Read(seed.Page.WidthPx, seed.Page.HeightPx, [seed.Panel], [new PageCanvas(800, 1200)]).Value!;
                var snap = new PageDraftSnapshot(geom, []).Write();
                var hash = PageGeometry.Hash(geom);

                async Task<Guid> AddPatch(byte salt)
                {
                    var bytes = MonochromePng(salt);
                    var asset = Asset.Create(seed.Series.WorkspaceId, AssetRules.ComputeSha256(bytes), bytes.Length, "image/png");
                    await storage.SaveAsync(asset.StorageKey, bytes, null, default);
                    var patch = AiImageDraft.CreateForPatch(seed.Series.WorkspaceId, seed.Series.Id, seed.Chapter.Id, seed.Page.Id,
                        seed.Stage.Id, baseRef.Id, seed.Panel.Id, PanelForge.Domain.Enums.AiImageTool.TextToImage, seed.Artist,
                        null, "patch", "patch-text-to-image@1", "[]", "[]", null, null, "Gemini", "gemini-2.5-flash-image", snap, hash);
                    patch.Start(Guid.NewGuid());
                    patch.MarkReady(asset.Id, asset.Sha256, patch.Provider, patch.Model);
                    db.AddRange(asset, patch);
                    return patch.Id;
                }

                var p1 = await AddPatch(5);
                var p2 = await AddPatch(6);
                await db.SaveChangesAsync();
                return [p1, p2];
            },
            async (provider, seed, ids) =>
            {
                await using var a = provider.CreateAsyncScope();
                await using var b = provider.CreateAsyncScope();
                var results = await Task.WhenAll(
                    a.ServiceProvider.GetRequiredService<ISender>().Send(new UseAiImageDraftCommand(seed.Series.Id, ids[0], seed.Artist)),
                    b.ServiceProvider.GetRequiredService<ISender>().Send(new UseAiImageDraftCommand(seed.Series.Id, ids[1], seed.Artist)));

                Assert.Equal(1, results.Count(r => r.IsSuccess));
                Assert.Equal(ResultErrorCodes.Conflict, results.Single(r => !r.IsSuccess).ErrorCode);

                await using var verifyScope = provider.CreateAsyncScope();
                var refs = await verifyScope.ServiceProvider.GetRequiredService<PanelForgeDbContext>().AssetReferences
                    .AsNoTracking().OrderBy(r => r.VersionNumber).ToListAsync();
                Assert.Equal([1, 2], refs.Select(r => r.VersionNumber));
            });
}
