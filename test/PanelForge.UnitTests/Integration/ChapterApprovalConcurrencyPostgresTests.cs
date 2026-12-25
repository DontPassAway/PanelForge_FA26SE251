using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;
using Npgsql;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Chapters.Commands.ApproveChapter;
using PanelForge.Domain.Entities.Assets;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Identity;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.UnitTests.Common;
using Xunit;

namespace PanelForge.UnitTests.Integration;

/// <summary>
/// TASK-16.12: unique index artwork cấp trang (AR-07) và khoá chương khi duyệt (RV-09) chỉ có tác dụng trên Postgres thật,
/// InMemory bỏ qua cả hai. Mỗi test dùng một database tạm riêng rồi xoá.
/// Chạy local: đặt PANELFORGE_TEST_POSTGRES (xem PostgresTestConnection).
/// </summary>
[Collection(PostgresCollection.Name)]
public class ChapterApprovalConcurrencyPostgresTests
{
    [Fact]
    public async Task ParallelWholePageUploads_SameVersion_OneWins_AR07()
    {
        await WithChapterAsync(async (options, seed) =>
        {
            // Index chỉ áp cho bản tạo từ 2026-12-04 (giữ bản trùng cũ); CreatedAt do DbContext đặt = lúc lưu.
            var stageId = Guid.NewGuid();
            await using var dbA = new PanelForgeDbContext(options);
            await using var dbB = new PanelForgeDbContext(options);
            dbA.AssetReferences.Add(AssetReference.Create(seed.AssetId, seed.WorkspaceId, seed.ChapterId, seed.PageId,
                stageId, 1, null, "a.png", seed.ProducerId));
            dbB.AssetReferences.Add(AssetReference.Create(seed.AssetId, seed.WorkspaceId, seed.ChapterId, seed.PageId,
                stageId, 1, null, "b.png", seed.ProducerId));

            var outcomes = await Task.WhenAll(TrySaveAsync(dbA), TrySaveAsync(dbB));

            outcomes.Count(e => e is null).Should().Be(1, "chỉ một bản version 1 cấp trang được lưu");
            var loser = outcomes.Single(e => e is not null)!;
            loser.InnerException.Should().BeOfType<PostgresException>()
                .Which.SqlState.Should().Be(PostgresErrorCodes.UniqueViolation,
                    "UploadArtworkCommand bắt DbUpdateException này và trả 409");

            await using var check = new PanelForgeDbContext(options);
            (await check.AssetReferences.CountAsync(r => r.PageId == seed.PageId && r.PipelineStageId == stageId))
                .Should().Be(1);
        });
    }

    [Fact]
    public async Task ConcurrentApproveChapter_SecondWaitsForLock_AndGetsConflict_RV09()
    {
        await WithChapterAsync(async (options, seed) =>
        {
            var cmd = new ApproveChapterCommand(seed.ChapterId, seed.ProducerId);
            var pages = PageRepository(seed.PageId);

            // TransactionBehavior bọc lệnh ITransactionalCommand trong transaction; ở đây mở tay để giữ khoá của A
            await using var dbA = new PanelForgeDbContext(options);
            await using var txA = await dbA.Database.BeginTransactionAsync();
            var a = await new ApproveChapterCommandHandler(dbA, pages).Handle(cmd, default);
            a.IsSuccess.Should().BeTrue(a.ErrorMessage);

            var runB = Task.Run(async () =>
            {
                await using var dbB = new PanelForgeDbContext(options);
                await using var txB = await dbB.Database.BeginTransactionAsync();
                var r = await new ApproveChapterCommandHandler(dbB, pages).Handle(cmd, default);
                await txB.CommitAsync();
                return r;
            });

            (await Task.WhenAny(runB, Task.Delay(1500))).Should().NotBeSameAs(runB, "lượt duyệt thứ hai chờ khoá chương");

            await txA.CommitAsync();
            var b = await runB.WaitAsync(TimeSpan.FromSeconds(30));
            b.IsSuccess.Should().BeFalse("chương đã ChapterApproved khi B giữ được khoá");
            b.ErrorCode.Should().Be(ResultErrorCodes.Conflict);

            await using var check = new PanelForgeDbContext(options);
            var chapter = await check.Chapters.AsNoTracking().FirstAsync(c => c.Id == seed.ChapterId);
            chapter.Status.Should().Be(ChapterStatus.ChapterApproved);
            chapter.VersionVector.Should().Be(seed.VersionVector + 1, "chỉ một lần duyệt tăng VersionVector");
            (await check.ChapterSnapshots.CountAsync(s => s.ChapterId == seed.ChapterId)).Should().Be(1);
            (await check.ChapterReviews.CountAsync(r => r.ChapterId == seed.ChapterId &&
                r.Action == ChapterReviewAction.ProducerApproved)).Should().Be(1);
        });
    }

    private static IPageRepository PageRepository(Guid pageId)
    {
        var pages = new Mock<IPageRepository>();
        pages.Setup(p => p.GetStreamVersionsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, long> { [pageId] = 0 });
        return pages.Object;
    }

    private static async Task<DbUpdateException?> TrySaveAsync(PanelForgeDbContext db)
    {
        try
        {
            await db.SaveChangesAsync();
            return null;
        }
        catch (DbUpdateException ex)
        {
            return ex;
        }
    }

    private sealed record Seed(Guid WorkspaceId, Guid ChapterId, Guid PageId, Guid AssetId, Guid ProducerId, long VersionVector);

    private static async Task WithChapterAsync(Func<DbContextOptions<PanelForgeDbContext>, Seed, Task> body)
    {
        var dbName = $"panelforge_it_apv_{Guid.NewGuid():N}";
        await AdminSqlAsync($"CREATE DATABASE \"{dbName}\";");
        try
        {
            var options = new DbContextOptionsBuilder<PanelForgeDbContext>()
                .UseNpgsql(PostgresTestConnection.ForDatabase(dbName)).Options;

            Seed seed;
            await using (var db = new PanelForgeDbContext(options))
            {
                await db.Database.MigrateAsync();
                var producer = User.Create("approve.it@panelforge.local", "Producer IT");
                var workspace = StudioWorkspace.Create("IT Studio", producer.Id);
                var series = Series.Create(workspace.Id, "IT Manga", ReadingDirection.RightToLeft);
                var chapter = Chapter.Create(series.Id, 1m, "Chương 1");
                chapter.SubmitScript(producer.Id);
                chapter.StartProduction(producer.Id, null);
                // Một trang đã có ô vẽ duyệt xong: cổng duyệt chương (ChapterLockGate) không có mục Blocking
                var page = Page.CreateNew(chapter.Id, 1, default, 1200, 1800, 300);
                var asset = Asset.Create(workspace.Id, new string('a', 64), 1024, "image/png");
                db.AddRange(producer, workspace, series, chapter, page, asset);
                var pipeline = PipelineDefinition.CreateDefaultMangaPipeline(workspace.Id, series.Id);
                db.Add(pipeline);
                TestGrid.AddApprovedCell(db, chapter, page, producer.Id, pipeline.Stages.First().Id, artistId: producer.Id);
                await db.SaveChangesAsync();
                seed = new Seed(workspace.Id, chapter.Id, page.Id, asset.Id, producer.Id, chapter.VersionVector);
            }

            await body(options, seed);
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await AdminSqlAsync($"DROP DATABASE IF EXISTS \"{dbName}\" WITH (FORCE);");
        }
    }

    private static async Task AdminSqlAsync(string sql)
    {
        await using var conn = new NpgsqlConnection(PostgresTestConnection.Admin);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        await cmd.ExecuteNonQueryAsync();
    }
}
