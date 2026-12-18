using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Npgsql;
using PanelForge.AI.Contracts;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiAgents.Models;
using PanelForge.Application.Features.AiImages.Commands.CreateAiPageDraft;
using PanelForge.Application.Features.AiImages.Commands.ProcessNextAiImageDraft;
using PanelForge.Domain.Entities.Ai;
using PanelForge.Domain.Entities.Bible;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Exports;
using PanelForge.Infrastructure.Persistence;
using PanelForge.Infrastructure.Services;
using SkiaSharp;
using Xunit;

namespace PanelForge.UnitTests.Integration;

public sealed class AiImageSettlementPostgresTests
{
    // Tạm dừng ngay sau TakeReservation, trước UPDATE. Không khoá dòng thì vòng quét lấy được cùng khoản giữ.
    private sealed class PauseSettlement : SaveChangesInterceptor
    {
        public readonly TaskCompletionSource Taken = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Swept = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData data,
            InterceptionResult<int> result, CancellationToken ct = default)
        {
            if (data.Context!.ChangeTracker.Entries<AiImageDraft>().Any(e => e.Entity.ReservedTokens > 0
                    && e.Entity.ReservationSettled && e.Property(x => x.ReservationSettled).IsModified))
            {
                Taken.TrySetResult();
                await Task.WhenAny(Swept.Task, Task.Delay(TimeSpan.FromSeconds(2), ct));
            }
            return result;
        }
    }

    private sealed class HookSaveChanges(Func<DbContext, CancellationToken, ValueTask> onSaving) : SaveChangesInterceptor
    {
        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData data,
            InterceptionResult<int> result, CancellationToken ct = default)
        {
            await onSaving(data.Context!, ct);
            return result;
        }
    }

    private static ProcessNextAiImageDraftCommandHandler Worker(PanelForgeDbContext db, IAiClient client) =>
        new(db, new AiUsageService(db, Mock.Of<ICurrentUserService>()), PageSeed.Keys(), client, Mock.Of<IAssetStorage>(),
            new AiAgentSettings(), new UnitOfWork(db), new WorkspaceAuthorizationService(db),
            new SkiaPageFrameRenderer(), new SkiaPageLetteringCompositor(), NullLogger<ProcessNextAiImageDraftCommandHandler>.Instance);

    private static async Task WithDatabaseAsync(Func<string, PanelForgeDbContext, PageSeed, Task> body, bool fallback = false)
    {
        var name = $"pf_settle_{Guid.NewGuid():N}";
        await using var admin = new NpgsqlConnection(PostgresTestConnection.Admin);
        await admin.OpenAsync();
        await using var create = new NpgsqlCommand($"CREATE DATABASE {name}", admin);
        await create.ExecuteNonQueryAsync();
        try
        {
            var connection = new NpgsqlConnectionStringBuilder(PostgresTestConnection.ForDatabase(name)) { Pooling = false }.ConnectionString;
            var options = new DbContextOptionsBuilder<PanelForgeDbContext>().UseNpgsql(connection).Options;
            await using var seedDb = new PanelForgeDbContext(options);
            await seedDb.Database.EnsureCreatedAsync();
            var seed = await PageSeed.CreateAsync(seedDb);
            seed.Config.UseSharedTokenPool();
            seed.Config.RecordUsage(6000);
            var pool = StudioResourcePool.Create(seed.Producer, 0, 100_000);
            pool.TryReserveTokens(6000);
            seedDb.Add(pool);
            if (fallback)
            {
                var cred = await seedDb.AiProviderCredentials.SingleAsync();
                cred.Update("IT", null, null, "text", "gemini-2.5-flash-image", true, "second");
            }
            await seedDb.SaveChangesAsync();
            await body(connection, seedDb, seed);
        }
        finally
        {
            await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS {name} WITH (FORCE)", admin);
            await drop.ExecuteNonQueryAsync();
        }
    }

    private static async Task<AiImageDraft> QueuePageAsync(PanelForgeDbContext db, PageSeed seed)
    {
        var result = await new CreateAiPageDraftCommandHandler(db, new WorkspaceAuthorizationService(db),
            PageSeed.Keys(), new AiAgentSettings(), Mock.Of<IAssetStorage>()).Handle(seed.Command, default);
        Assert.True(result.IsSuccess, result.ErrorMessage);
        return await db.AiImageDrafts.AsNoTracking().SingleAsync(d => d.Id == result.Value!.Id);
    }

    private static byte[] ValidPagePng()
    {
        using var bitmap = new SKBitmap(400, 600);
        bitmap.Erase(SKColors.White);
        bitmap.Erase(SKColors.Black, new SKRectI(0, 80, 400, 110));
        using var encoded = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return encoded.ToArray();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task SweepAndWorker_SettleOneReservation(bool sweepFirst) => WithDatabaseAsync(async (connection, seedDb, seed) =>
    {
        var options = new DbContextOptionsBuilder<PanelForgeDbContext>().UseNpgsql(connection).Options;
        await QueuePageAsync(seedDb, seed);

        var pause = new PauseSettlement();
        await using var workerDb = new PanelForgeDbContext(new DbContextOptionsBuilder<PanelForgeDbContext>()
            .UseNpgsql(connection).AddInterceptors(pause).Options);
        await using var sweepDb = new PanelForgeDbContext(options);
        var client = new Mock<IAiClient>();
        var sweeper = Worker(sweepDb, Mock.Of<IAiClient>());
        var arrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.Setup(c => c.GenerateImageAsync(It.IsAny<ImageGenRequest>(), It.IsAny<CancellationToken>()))
            .Returns(async () =>
            {
                // Kết nối khác thấy cả khoản giữ và nháp trước khi gửi yêu cầu ra ngoài.
                var held = await seedDb.AiImageDrafts.AsNoTracking().SingleAsync();
                Assert.False(held.ReservationSettled);
                Assert.Equal(4500, held.ReservedTokens);
                Assert.Equal(10500, (await seedDb.StudioResourcePools.AsNoTracking().SingleAsync()).UsedTokens);
                Assert.Equal(10500, (await seedDb.WorkspaceAiConfigs.AsNoTracking().SingleAsync()).UsedTokensCurrentMonth);
                await seedDb.AiImageDrafts.ExecuteUpdateAsync(u => u.SetProperty(d => d.StartedAt, DateTime.UtcNow.AddHours(-1)));
                arrived.SetResult();
                if (sweepFirst) await pause.Swept.Task.WaitAsync(TimeSpan.FromSeconds(10));
                using var bitmap = new SKBitmap(40, 40);
                bitmap.Erase(SKColors.Red);
                using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
                return new ImageGenResponse(true, Convert.ToBase64String(png.ToArray()), "image/png", false,
                    20, 30, DateTime.UtcNow, DateTime.UtcNow, null, null);
            });
        var worker = Worker(workerDb, client.Object).Handle(new(), default);
        await (sweepFirst ? arrived.Task : pause.Taken.Task).WaitAsync(TimeSpan.FromSeconds(15));
        try { Assert.False(await sweeper.Handle(new(), default)); }
        finally { pause.Swept.TrySetResult(); }
        Assert.True(await worker);

        var final = await seedDb.AiImageDrafts.AsNoTracking().SingleAsync();
        Assert.Equal(sweepFirst ? AiImageDraftStatus.Failed : AiImageDraftStatus.Ready, final.Status);
        Assert.Equal(!sweepFirst, final.CountsTowardTryLimit);
        Assert.True(final.ReservationSettled);
        Assert.Equal(0, final.TakeReservation());
        Assert.Equal(6050, (await seedDb.StudioResourcePools.AsNoTracking().SingleAsync()).UsedTokens);
        Assert.Equal(6050, (await seedDb.WorkspaceAiConfigs.AsNoTracking().SingleAsync()).UsedTokensCurrentMonth);
        Assert.Equal(50, (await seedDb.AiUsageRecords.SingleAsync()).TotalTokens);
        Assert.Equal(sweepFirst ? 0 : 1, await seedDb.Assets.CountAsync());
        if (sweepFirst) Assert.Equal("AI_INTERRUPTED", final.ErrorCode);
    });

    [Fact]
    public Task StartAsync_CanceledDuringTryStartSave_LeavesQueuedAndOriginalBalances() => WithDatabaseAsync(async (connection, seedDb, seed) =>
    {
        await QueuePageAsync(seedDb, seed);
        using var cts = new CancellationTokenSource();
        var thrown = 0;
        var hook = new HookSaveChanges((ctx, _) =>
        {
            if (ctx.ChangeTracker.Entries<WorkspaceAiConfig>().Any(e => e.State == EntityState.Modified && e.Entity.UsedTokensCurrentMonth == 10500)
                && Interlocked.CompareExchange(ref thrown, 1, 0) == 0)
            {
                cts.Cancel();
                throw new OperationCanceledException(cts.Token);
            }
            return ValueTask.CompletedTask;
        });

        await using var workerDb = new PanelForgeDbContext(new DbContextOptionsBuilder<PanelForgeDbContext>()
            .UseNpgsql(connection).AddInterceptors(hook).Options);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Worker(workerDb, Mock.Of<IAiClient>()).Handle(new(), cts.Token));
        Assert.Equal(1, thrown);

        var draft = await seedDb.AiImageDrafts.AsNoTracking().SingleAsync();
        Assert.Equal(AiImageDraftStatus.Queued, draft.Status);
        Assert.True(draft.CountsTowardTryLimit);
        Assert.Equal(0, draft.ReservedTokens);
        Assert.True(draft.ReservationSettled);
        Assert.Equal(6000, (await seedDb.WorkspaceAiConfigs.AsNoTracking().SingleAsync()).UsedTokensCurrentMonth);
        Assert.Equal(6000, (await seedDb.StudioResourcePools.AsNoTracking().SingleAsync()).UsedTokens);
        Assert.Empty(await seedDb.AiWorkflowRuns.AsNoTracking().ToListAsync());
        Assert.Empty(await seedDb.AiUsageRecords.AsNoTracking().ToListAsync());
    });

    [Theory]
    [InlineData("runSave")]
    [InlineData("reserveSave")]
    public Task StartAsync_ErrorDuringStartSave_FinishDoesNotLeakDirtyTokensOrOrphanRun(string mode) => WithDatabaseAsync(async (connection, seedDb, seed) =>
    {
        await QueuePageAsync(seedDb, seed);
        var thrown = 0;
        var hook = new HookSaveChanges((ctx, _) =>
        {
            var match = mode == "runSave"
                ? ctx.ChangeTracker.Entries<AiWorkflowRun>().Any(e => e.State == EntityState.Added)
                : ctx.ChangeTracker.Entries<WorkspaceAiConfig>().Any(e => e.State == EntityState.Modified && e.Entity.UsedTokensCurrentMonth == 10500);
            if (match && Interlocked.CompareExchange(ref thrown, 1, 0) == 0)
                throw new InvalidOperationException($"simulated {mode} error");
            return ValueTask.CompletedTask;
        });

        await using var workerDb = new PanelForgeDbContext(new DbContextOptionsBuilder<PanelForgeDbContext>()
            .UseNpgsql(connection).AddInterceptors(hook).Options);
        Assert.True(await Worker(workerDb, Mock.Of<IAiClient>()).Handle(new(), default));
        Assert.Equal(1, thrown);

        var draft = await seedDb.AiImageDrafts.AsNoTracking().SingleAsync();
        Assert.Equal(AiImageDraftStatus.Failed, draft.Status);
        Assert.False(draft.CountsTowardTryLimit);
        Assert.Equal(0, draft.ReservedTokens);
        Assert.True(draft.ReservationSettled);
        Assert.Equal(6000, (await seedDb.WorkspaceAiConfigs.AsNoTracking().SingleAsync()).UsedTokensCurrentMonth);
        Assert.Equal(6000, (await seedDb.StudioResourcePools.AsNoTracking().SingleAsync()).UsedTokens);
        Assert.Empty(await seedDb.AiWorkflowRuns.AsNoTracking().ToListAsync());
        Assert.Empty(await seedDb.AiUsageRecords.AsNoTracking().ToListAsync());
    });

    [Theory]
    [InlineData("start")]
    [InlineData("finish")]
    public Task TransientErrorOnBalanceSave_WithRetryEnabled_HoldsAndSettlesOnce(string phase) => WithDatabaseAsync(async (connection, seedDb, seed) =>
    {
        await QueuePageAsync(seedDb, seed);
        var targetTokens = phase == "start" ? 10500L : 6050L;
        var thrown = 0;
        var hook = new HookSaveChanges((ctx, _) =>
        {
            if (ctx.ChangeTracker.Entries<WorkspaceAiConfig>().Any(e => e.State == EntityState.Modified && e.Entity.UsedTokensCurrentMonth == targetTokens)
                && Interlocked.CompareExchange(ref thrown, 1, 0) == 0)
            {
                var ex = new PostgresException("serialization failure", "ERROR", "ERROR", PostgresErrorCodes.SerializationFailure);
                Assert.True(ex.IsTransient);
                throw ex;
            }
            return ValueTask.CompletedTask;
        });

        await using var workerDb = new PanelForgeDbContext(new DbContextOptionsBuilder<PanelForgeDbContext>()
            .UseNpgsql(connection, o => o.EnableRetryOnFailure(maxRetryCount: 5)).AddInterceptors(hook).Options);
        var client = new Mock<IAiClient>();
        var png = ValidPagePng();
        client.Setup(c => c.GenerateImageAsync(It.IsAny<ImageGenRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ImageGenResponse(true, Convert.ToBase64String(png), "image/png", false,
                20, 30, DateTime.UtcNow, DateTime.UtcNow, null, null));

        Assert.True(await Worker(workerDb, client.Object).Handle(new(), default));
        Assert.Equal(1, thrown);

        var draft = await seedDb.AiImageDrafts.AsNoTracking().SingleAsync();
        Assert.Equal(AiImageDraftStatus.Ready, draft.Status);
        Assert.True(draft.CountsTowardTryLimit);
        Assert.Equal(4500, draft.ReservedTokens);
        Assert.True(draft.ReservationSettled);
        Assert.Equal(6050, (await seedDb.WorkspaceAiConfigs.AsNoTracking().SingleAsync()).UsedTokensCurrentMonth);
        Assert.Equal(6050, (await seedDb.StudioResourcePools.AsNoTracking().SingleAsync()).UsedTokens);
        Assert.Equal(50, (await seedDb.AiUsageRecords.AsNoTracking().SingleAsync()).TotalTokens);
        Assert.Equal(AiRunStatus.Completed, (await seedDb.AiWorkflowRuns.AsNoTracking().SingleAsync()).Status);
        Assert.Equal(1, await seedDb.AiAgentSteps.AsNoTracking().CountAsync());
        Assert.Equal(1, await seedDb.Assets.AsNoTracking().CountAsync());
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task IntermediateRecordAsyncFailure_RecordsStepOnceAndDoesNotStickRunning(bool isBible) => WithDatabaseAsync(async (connection, seedDb, seed) =>
    {
        if (!isBible)
        {
            await QueuePageAsync(seedDb, seed);
        }
        else
        {
            var bible = SeriesBible.Create(seed.Series.Id, seed.Series.WorkspaceId, "Bible");
            var entry = BibleEntry.Create(bible.Id, BibleEntryCategory.Character, "MAI", "Mai", "Mai");
            var revision = entry.AddRevision("Initial", "{}", "rev", isInitialVersion: true);
            var draft = AiImageDraft.CreateForBibleEntry(seed.Series.WorkspaceId, seed.Series.Id, entry.Id, seed.Artist,
                null, "sketch", "bible", JsonSerializer.Serialize(new[] { revision.Id }), "[]", null, "Gemini", "gemini-2.5-flash-image");
            seedDb.AddRange(bible, entry, revision, draft);
            await seedDb.SaveChangesAsync();
        }

        var thrown = 0;
        var hook = new HookSaveChanges((ctx, _) =>
        {
            if (ctx.ChangeTracker.Entries<AiUsageRecord>().Any(e => e.State == EntityState.Added)
                && Interlocked.CompareExchange(ref thrown, 1, 0) == 0)
                throw new InvalidOperationException("intermediate record failed");
            return ValueTask.CompletedTask;
        });

        await using var workerDb = new PanelForgeDbContext(new DbContextOptionsBuilder<PanelForgeDbContext>()
            .UseNpgsql(connection).AddInterceptors(hook).Options);
        var client = new Mock<IAiClient>();
        client.Setup(c => c.GenerateImageAsync(It.IsAny<ImageGenRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ImageGenResponse(true, Convert.ToBase64String(new byte[] { 1, 2, 3 }), "image/png", false,
                20, 30, DateTime.UtcNow, DateTime.UtcNow, null, null));

        Assert.True(await Worker(workerDb, client.Object).Handle(new(), default));
        Assert.Equal(1, thrown);

        var final = await seedDb.AiImageDrafts.AsNoTracking().SingleAsync();
        Assert.Equal(AiImageDraftStatus.Failed, final.Status);
        Assert.True(final.ReservationSettled);
        Assert.True(final.CountsTowardTryLimit);
        Assert.Equal(6050, (await seedDb.WorkspaceAiConfigs.AsNoTracking().SingleAsync()).UsedTokensCurrentMonth);
        Assert.Equal(6050, (await seedDb.StudioResourcePools.AsNoTracking().SingleAsync()).UsedTokens);
        Assert.Equal(50, (await seedDb.AiUsageRecords.AsNoTracking().SingleAsync()).TotalTokens);
        Assert.Equal(isBible ? 0 : 1, await seedDb.AiAgentSteps.AsNoTracking().CountAsync());
    }, fallback: true);

    [Fact]
    public Task LockWorkspaceAsync_UsesNoKeyUpdate_DoesNotBlockForeignKeyInsert() => WithDatabaseAsync(async (connection, _, seed) =>
    {
        var options = new DbContextOptionsBuilder<PanelForgeDbContext>().UseNpgsql(connection).Options;
        await using var db1 = new PanelForgeDbContext(options);
        await using var tx1 = await db1.Database.BeginTransactionAsync();
        await db1.LockWorkspaceAsync(seed.Series.WorkspaceId);

        await using var db2 = new PanelForgeDbContext(options);
        await using var tx2 = await db2.Database.BeginTransactionAsync();
        await db2.Database.ExecuteSqlRawAsync("SET LOCAL lock_timeout = '1s'");
        db2.AiUsageRecords.Add(AiUsageRecord.Create(seed.Series.WorkspaceId, "LockTest", "Gemini", AiUsageStatus.Succeeded));
        await db2.SaveChangesAsync();
        await tx2.CommitAsync();
        await tx1.RollbackAsync();
    });
}
