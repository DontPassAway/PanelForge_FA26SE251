using Microsoft.EntityFrameworkCore;
using Moq;
using Npgsql;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiImages.Commands.UseAiImageDraft;
using PanelForge.Application.Features.AiImages.Common;
using PanelForge.Application.Features.Assets.Common;
using PanelForge.Application.Features.AiImages.Models;
using PanelForge.Application.Features.Panels.Services;
using PanelForge.Domain.Entities.Ai;
using PanelForge.Domain.Entities.Assets;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Exports;
using PanelForge.Infrastructure.Persistence;
using PanelForge.Infrastructure.Services;
using SkiaSharp;
using Xunit;

namespace PanelForge.UnitTests.Integration;

/// <summary>
/// TASK-456.25 trên Postgres thật (InMemory không ép unique index): (2) index duy nhất (workspace, sha256) chỉ tính Asset còn sống;
/// (4) Dùng nháp vá lấy version = bản nền + 1 nên bản cả trang chen vào giữa thành xung đột unique (409), không bị che mất.
/// Chạy local: đặt PANELFORGE_TEST_POSTGRES (xem PostgresTestConnection).
/// </summary>
public sealed class Task45625PostgresTests
{
    private static async Task WithDbAsync(Func<DbContextOptions<PanelForgeDbContext>, Task> body)
    {
        var name = $"pf_t45625_{Guid.NewGuid():N}";
        await using var admin = new NpgsqlConnection(PostgresTestConnection.Admin);
        await admin.OpenAsync();
        await using (var create = new NpgsqlCommand($"CREATE DATABASE {name}", admin)) await create.ExecuteNonQueryAsync();
        try
        {
            var connection = new NpgsqlConnectionStringBuilder(PostgresTestConnection.ForDatabase(name)) { Pooling = false }.ConnectionString;
            var options = new DbContextOptionsBuilder<PanelForgeDbContext>().UseNpgsql(connection).Options;
            await using (var init = new PanelForgeDbContext(options)) await init.Database.EnsureCreatedAsync();
            await body(options);
        }
        finally
        {
            await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS {name} WITH (FORCE)", admin);
            await drop.ExecuteNonQueryAsync();
        }
    }

    [Fact]
    public async Task AssetUniqueHash_IgnoresSoftDeleted_ButStillBlocksTwoLiveAssets()
    {
        await WithDbAsync(async options =>
        {
            await using var db = new PanelForgeDbContext(options);
            var seed = await PageSeed.CreateAsync(db);
            var hash = new string('a', 64);
            var first = Asset.Create(seed.Series.WorkspaceId, hash, 10, "image/png");
            db.Assets.Add(first);
            await db.SaveChangesAsync();

            db.Assets.Remove(first); // soft-delete
            await db.SaveChangesAsync();
            var again = Asset.Create(seed.Series.WorkspaceId, hash, 10, "image/png");
            db.Assets.Add(again);
            await db.SaveChangesAsync(); // không trùng với dòng đã xoá mềm

            await using var db2 = new PanelForgeDbContext(options);
            db2.Assets.Add(Asset.Create(seed.Series.WorkspaceId, hash, 10, "image/png"));
            await Assert.ThrowsAsync<DbUpdateException>(() => db2.SaveChangesAsync());
        });
    }

    private static byte[] Png(byte salt)
    {
        using var bmp = new SKBitmap(200, 300);
        bmp.Erase(SKColors.White);
        bmp.Erase(SKColors.Black, new SKRectI(10, 10, 80, 80));
        var raw = bmp.Encode(SKEncodedImageFormat.Png, 100).ToArray();
        return [.. raw, salt];
    }

    [Fact]
    public async Task UsePatchDraft_WholePageVersionInsertedAfterBaseCheck_Returns409_DraftStaysReady()
    {
        await WithDbAsync(async options =>
        {
            await using var db = new PanelForgeDbContext(options);
            var s = await PageSeed.CreateAsync(db);
            var blobs = new Dictionary<string, byte[]>();
            Asset Store(byte salt)
            {
                var bytes = Png(salt);
                var asset = Asset.Create(s.Series.WorkspaceId, AssetRules.ComputeSha256(bytes), bytes.Length, "image/png");
                blobs[asset.StorageKey] = bytes;
                db.Assets.Add(asset);
                return asset;
            }
            var v1 = AssetReference.Create(Store(1).Id, s.Series.WorkspaceId, s.Chapter.Id, s.Page.Id, s.Stage.Id, 1, null, "v1.png", s.Artist);
            db.AssetReferences.Add(v1);
            var geom = PageGeometry.Read(s.Page.WidthPx, s.Page.HeightPx, [s.Panel], [new PageCanvas(800, 1200)]).Value!;
            var patch = AiImageDraft.CreateForPatch(s.Series.WorkspaceId, s.Series.Id, s.Chapter.Id, s.Page.Id, s.Stage.Id,
                v1.Id, s.Panel.Id, AiImageTool.TextToImage, s.Artist, null, "patch", "patch-text-to-image@1",
                "[]", "[]", null, null, "Gemini", "m", new PageDraftSnapshot(geom, []).Write(), PageGeometry.Hash(geom));
            var patchAsset = Store(2);
            patch.Start(Guid.NewGuid());
            patch.MarkReady(patchAsset.Id, patchAsset.Sha256, "Gemini", "m", new AiImageCheckResult([], []));
            db.AiImageDrafts.Add(patch);
            await db.SaveChangesAsync();

            // Bản v2 (tải lên / khôi phục, không khoá chương) được ghi đúng lúc handler đọc kho, sau khi kiểm bản nền
            var inserted = false;
            var storage = new Mock<IAssetStorage>();
            storage.Setup(x => x.OpenReadAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .Returns(async (string key, CancellationToken _) =>
                {
                    if (!inserted)
                    {
                        inserted = true;
                        await using var other = new PanelForgeDbContext(options);
                        var asset = Asset.Create(s.Series.WorkspaceId, new string('c', 64), 10, "image/png");
                        other.Assets.Add(asset);
                        other.AssetReferences.Add(AssetReference.Create(asset.Id, s.Series.WorkspaceId, s.Chapter.Id, s.Page.Id,
                            s.Stage.Id, 2, null, "v2.png", s.Artist));
                        await other.SaveChangesAsync();
                    }
                    return blobs.TryGetValue(key, out var b) ? new MemoryStream(b) : null;
                });
            var pages = new Mock<IPageRepository>();
            pages.Setup(p => p.GetStreamVersionAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync(1L);

            var result = await new UseAiImageDraftCommandHandler(db, pages.Object, storage.Object, new SkiaImageThumbnailer(),
                new WorkspaceAuthorizationService(db)).Handle(new UseAiImageDraftCommand(s.Series.Id, patch.Id, s.Artist), default);

            Assert.True(inserted);
            Assert.Equal(ResultErrorCodes.Conflict, result.ErrorCode);
            await using var check = new PanelForgeDbContext(options);
            Assert.Equal(AiImageDraftStatus.Ready, (await check.AiImageDrafts.AsNoTracking().SingleAsync(d => d.Id == patch.Id)).Status);
            Assert.Equal(new[] { 1, 2 }, await check.AssetReferences.Where(r => r.PanelId == null).OrderBy(r => r.VersionNumber)
                .Select(r => r.VersionNumber).ToArrayAsync());
        });
    }
}
