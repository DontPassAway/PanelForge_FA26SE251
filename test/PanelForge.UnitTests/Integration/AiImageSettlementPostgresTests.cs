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

    private static ProcessNextAiImageDraftCommandHandler Worker(PanelForgeDbContext db, IAiClient client) =>
        new(db, new AiUsageService(db, Mock.Of<ICurrentUserService>()), PageSeed.Keys(), client, Mock.Of<IAssetStorage>(),
            new AiAgentSettings(), new UnitOfWork(db), new WorkspaceAuthorizationService(db),
            new SkiaPageFrameRenderer(), new SkiaPageLetteringCompositor(), NullLogger<ProcessNextAiImageDraftCommandHandler>.Instance);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SweepAndWorker_SettleOneReservation(bool sweepFirst)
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
            await seedDb.SaveChangesAsync();
            var result = await new CreateAiPageDraftCommandHandler(seedDb, new WorkspaceAuthorizationService(seedDb),
                PageSeed.Keys(), new AiAgentSettings(), Mock.Of<IAssetStorage>()).Handle(seed.Command, default);
            Assert.True(result.IsSuccess, result.ErrorMessage);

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
        }
        finally
        {
            await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS {name} WITH (FORCE)", admin);
            await drop.ExecuteNonQueryAsync();
        }
    }
}
