using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using PanelForge.API.Common;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Identity;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using Xunit;

namespace PanelForge.UnitTests.Integration;

/// <summary>
/// TASK-16.12 / IMP-2.3 (BR-11): token xmin của ChapterEdition chỉ có tác dụng trên Postgres thật. Duyệt và trả sửa cùng
/// một ấn bản (hoặc phát hành và mở lại, HP-07) đồng thời: đúng một lần lưu thắng, lần còn lại nhận DbUpdateConcurrencyException → 409.
/// Chạy local: đặt PANELFORGE_TEST_POSTGRES (xem PostgresTestConnection).
/// </summary>
[Collection(PostgresCollection.Name)]
public class ChapterEditionConcurrencyPostgresTests
{
    [Fact]
    public async Task StaleReject_LosesToApproval_InsteadOfOverwritingIt()
    {
        await WithEditionAsync(async (options, editionId) =>
        {
            // Editor B mở ấn bản trước, Editor A duyệt xong, rồi B mới trả sửa dựa trên bản đã cũ
            await using var dbB = new PanelForgeDbContext(options);
            var staleB = await dbB.ChapterEditions.FirstAsync(e => e.Id == editionId);

            await using (var dbA = new PanelForgeDbContext(options))
            {
                var a = await dbA.ChapterEditions.FirstAsync(e => e.Id == editionId);
                a.ReviewApprove();
                await dbA.SaveChangesAsync();
            }

            staleB.ReviewReject("Sai thuật ngữ");
            var act = () => dbB.SaveChangesAsync();
            var thrown = await act.Should().ThrowAsync<DbUpdateConcurrencyException>("xmin đã đổi sau khi B đọc");
            MapToHttp(thrown.Which).Should().Be(StatusCodes.Status409Conflict);

            await using var check = new PanelForgeDbContext(options);
            var stored = await check.ChapterEditions.AsNoTracking().FirstAsync(e => e.Id == editionId);
            stored.Status.Should().Be(EditionStatus.EditorApproved, "quyết định duyệt của A không bị ghi đè");
            stored.LastReviewComment.Should().BeNull();
        });
    }

    [Fact]
    public async Task ParallelApproveAndReject_ExactlyOneWins()
    {
        await WithEditionAsync(async (options, editionId) =>
        {
            await using var dbA = new PanelForgeDbContext(options);
            await using var dbB = new PanelForgeDbContext(options);
            var a = await dbA.ChapterEditions.FirstAsync(e => e.Id == editionId);
            var b = await dbB.ChapterEditions.FirstAsync(e => e.Id == editionId);
            a.ReviewApprove();
            b.ReviewReject("Cần sửa bóng 3");

            var outcomes = await Task.WhenAll(TrySaveAsync(dbA), TrySaveAsync(dbB));

            outcomes.Count(ok => ok).Should().Be(1, "chỉ một lần lưu được nhận, lần kia nhận 409");
            await using var check = new PanelForgeDbContext(options);
            var stored = await check.ChapterEditions.AsNoTracking().FirstAsync(e => e.Id == editionId);
            stored.Status.Should().Be(outcomes[0] ? EditionStatus.EditorApproved : EditionStatus.Draft);
            stored.Version.Should().Be(1, "chỉ một lần chuyển trạng thái được ghi");
        });
    }

    [Fact]
    public async Task ParallelPublishAndReopen_ExactlyOneWins_HP07()
    {
        await WithEditionAsync(async (options, editionId) =>
        {
            await using var dbA = new PanelForgeDbContext(options);
            await using var dbB = new PanelForgeDbContext(options);
            var a = await dbA.ChapterEditions.FirstAsync(e => e.Id == editionId);
            var b = await dbB.ChapterEditions.FirstAsync(e => e.Id == editionId);
            a.Publish();
            b.Reopen();

            var outcomes = await Task.WhenAll(TrySaveAsync(dbA), TrySaveAsync(dbB));

            outcomes.Count(ok => ok).Should().Be(1, "không thể vừa phát hành vừa mở lại cùng một ấn bản");
            await using var check = new PanelForgeDbContext(options);
            var stored = await check.ChapterEditions.AsNoTracking().FirstAsync(e => e.Id == editionId);
            if (outcomes[0])
            {
                stored.Status.Should().Be(EditionStatus.Published);
                stored.PublishedAt.Should().NotBeNull();
            }
            else
            {
                stored.Status.Should().Be(EditionStatus.Draft);
                stored.PublishedAt.Should().BeNull();
            }
        }, EditionStatus.Approved);
    }

    private static async Task<bool> TrySaveAsync(PanelForgeDbContext db)
    {
        try
        {
            await db.SaveChangesAsync();
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            return false;
        }
    }

    private static int? MapToHttp(Exception ex)
    {
        var context = new ExceptionContext(
            new ActionContext(new DefaultHttpContext(), new RouteData(), new ActionDescriptor()), [])
        {
            Exception = ex
        };
        new ConcurrencyConflictFilter().OnException(context);
        return (context.Result as ObjectResult)?.StatusCode;
    }

    private static async Task WithEditionAsync(
        Func<DbContextOptions<PanelForgeDbContext>, Guid, Task> body, EditionStatus status = EditionStatus.InReview)
    {
        var dbName = $"panelforge_it_ed_{Guid.NewGuid():N}";
        await AdminSqlAsync($"CREATE DATABASE \"{dbName}\";");
        try
        {
            var options = new DbContextOptionsBuilder<PanelForgeDbContext>()
                .UseNpgsql(PostgresTestConnection.ForDatabase(dbName)).Options;

            Guid editionId;
            await using (var db = new PanelForgeDbContext(options))
            {
                await db.Database.MigrateAsync();
                db.Database.HasPendingModelChanges().Should().BeFalse();
                var owner = User.Create("edition.it@panelforge.local", "Producer IT");
                var workspace = StudioWorkspace.Create("IT Studio", owner.Id);
                var series = Series.Create(workspace.Id, "IT Manga", ReadingDirection.RightToLeft);
                var chapter = Chapter.Create(series.Id, 1m, "Chương 1");
                var edition = ChapterEdition.Create(chapter.Id, "en", status);
                db.AddRange(owner, workspace, series, chapter, edition);
                await db.SaveChangesAsync();
                editionId = edition.Id;
            }

            await body(options, editionId);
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
