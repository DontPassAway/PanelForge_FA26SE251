using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;
using Npgsql;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Assets.Commands.UploadArtwork;
using PanelForge.Application.Features.Assets.Common;
using PanelForge.Application.Features.Assets.Models;
using PanelForge.Infrastructure.Persistence;
using Xunit;

namespace PanelForge.UnitTests.Integration;

/// <summary>ART-17: unique index (workspace, sha256) và xmin của quota chỉ có tác dụng trên Postgres thật.</summary>
[Collection(PostgresCollection.Name)]
public sealed class ArtworkUploadConcurrencyPostgresTests
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, .. new byte[56]];

    [Fact]
    public Task SameFile_ToPageAndPanelAtOnce_BothSucceed_ShareOneAsset_ChargeQuotaOnce() =>
        RunAsync(async (options, seed) =>
        {
            var results = await UploadTwiceAsync(options, seed, null, seed.Panel.Id);

            results.Should().OnlyContain(r => r.IsSuccess, string.Join("; ", results.Select(r => r.ErrorMessage)));
            results.Select(r => r.Value!.AssetId).Distinct().Should().ContainSingle();

            await using var db = new PanelForgeDbContext(options);
            (await db.Assets.CountAsync()).Should().Be(1);
            (await db.AssetReferences.CountAsync()).Should().Be(2);
            (await db.StudioWorkspaces.SingleAsync()).UsedStorageBytes.Should().Be(Png.Length, "file trùng không tốn quota (BR-13)");
        });

    [Fact]
    public Task SameFile_ToSamePlaceAtOnce_LoserStillGetsConflict() =>
        RunAsync(async (options, seed) =>
        {
            var results = await UploadTwiceAsync(options, seed, null, null);

            results.Count(r => r.IsSuccess).Should().Be(1);
            results.Single(r => !r.IsSuccess).ErrorCode.Should().Be(ResultErrorCodes.StaleData);
            await using var db = new PanelForgeDbContext(options);
            (await db.AssetReferences.CountAsync()).Should().Be(1);
        });

    private static async Task<Result<AssetReferenceDto>[]> UploadTwiceAsync(
        DbContextOptions<PanelForgeDbContext> options, PageSeed seed, Guid? firstPanel, Guid? secondPanel)
    {
        // Lưu kho xảy ra sau bước "Asset đã có chưa?": chờ cả hai tới đây thì chắc chắn cùng chèn một hash
        var both = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var arrived = 0;
        var storage = new Mock<IAssetStorage>();
        storage.Setup(s => s.SaveAsync(It.IsAny<string>(), It.IsAny<byte[]>(), It.IsAny<AssetObjectInfo?>(), It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                if (Interlocked.Increment(ref arrived) == 2) both.TrySetResult();
                return both.Task.WaitAsync(TimeSpan.FromSeconds(30));
            });

        async Task<Result<AssetReferenceDto>> UploadAsync(Guid? panelId)
        {
            await using var db = new PanelForgeDbContext(options);
            return await new UploadArtworkCommandHandler(db, storage.Object, Mock.Of<IPageRepository>()).Handle(
                new UploadArtworkCommand(seed.Chapter.Id, seed.Page.Id, seed.Stage.Id, seed.Artist, Png, "a.png",
                    AssetRules.ComputeSha256(Png), null, panelId), default);
        }

        return await Task.WhenAll(UploadAsync(firstPanel), UploadAsync(secondPanel));
    }

    private static async Task RunAsync(Func<DbContextOptions<PanelForgeDbContext>, PageSeed, Task> body)
    {
        var name = $"pf_upload_{Guid.NewGuid():N}";
        await using var admin = new NpgsqlConnection(PostgresTestConnection.Admin);
        await admin.OpenAsync();
        await using (var create = new NpgsqlCommand($"CREATE DATABASE {name}", admin))
            await create.ExecuteNonQueryAsync();
        try
        {
            var connection = new NpgsqlConnectionStringBuilder(PostgresTestConnection.ForDatabase(name)) { Pooling = false }.ConnectionString;
            var options = new DbContextOptionsBuilder<PanelForgeDbContext>().UseNpgsql(connection).Options;
            PageSeed seed;
            await using (var db = new PanelForgeDbContext(options))
            {
                await db.Database.EnsureCreatedAsync();
                seed = await PageSeed.CreateAsync(db);
            }
            await body(options, seed);
        }
        finally
        {
            await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS {name} WITH (FORCE)", admin);
            await drop.ExecuteNonQueryAsync();
        }
    }
}
