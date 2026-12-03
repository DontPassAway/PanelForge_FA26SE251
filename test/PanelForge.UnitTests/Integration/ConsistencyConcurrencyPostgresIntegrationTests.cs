using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using PanelForge.Application.Features.Consistency.Commands;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Identity;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using Xunit;

namespace PanelForge.UnitTests.Integration;

/// <summary>
/// TASK-403 (BR-11, BR-21): khoá chương (SELECT ... FOR UPDATE) và token xmin của ConsistencyFinding chỉ có tác dụng trên
/// Postgres thật, InMemory bỏ qua cả hai. Mỗi test dùng một database tạm riêng rồi xoá.
/// Chạy local: đặt PANELFORGE_TEST_POSTGRES (xem PostgresTestConnection).
/// </summary>
public class ConsistencyConcurrencyPostgresIntegrationTests
{
    [Fact]
    public async Task StaleTriage_LosesToConcurrentTriage_InsteadOfOverwritingIt()
    {
        await WithDatabaseAsync(async (options, seed) =>
        {
            Guid findingId;
            await using (var db = new PanelForgeDbContext(options))
            {
                var finding = ConsistencyFinding.Create(seed.ChapterId, "AI_CONTINUITY_CHARACTER",
                    ConsistencyFindingSeverity.Blocking, "Tóc đổi màu giữa hai cảnh", "fp-it-xmin");
                db.ConsistencyFindings.Add(finding);
                await db.SaveChangesAsync();
                findingId = finding.Id;
            }

            // B đọc finding trước, A triage xong, rồi B mới lưu quyết định dựa trên bản đã cũ
            await using var dbB = new PanelForgeDbContext(options);
            var staleB = await dbB.ConsistencyFindings.FirstAsync(f => f.Id == findingId);

            await using (var dbA = new PanelForgeDbContext(options))
            {
                var a = await new TriageConsistencyFindingCommandHandler(dbA).Handle(
                    new TriageConsistencyFindingCommand(seed.ChapterId, findingId, seed.EditorId,
                        ConsistencyFindingStatus.Confirmed, "Đúng là lệch"), default);
                a.IsSuccess.Should().BeTrue(a.ErrorMessage);
            }

            staleB.Triage(ConsistencyFindingStatus.Rejected, "Không lệch", seed.EditorId);
            var act = () => dbB.SaveChangesAsync();
            await act.Should().ThrowAsync<DbUpdateConcurrencyException>("xmin đã đổi sau khi B đọc (BR-11)");

            await using var check = new PanelForgeDbContext(options);
            var stored = await check.ConsistencyFindings.Include(f => f.Events).FirstAsync(f => f.Id == findingId);
            stored.Status.Should().Be(ConsistencyFindingStatus.Confirmed, "quyết định của A không bị ghi đè");
            stored.Events.Should().ContainSingle(e => e.ToStatus == ConsistencyFindingStatus.Confirmed);
        });
    }

    [Fact]
    public async Task ConcurrentChecks_OnSameChapter_WaitForLock_AndCreateNoDuplicates()
    {
        await WithDatabaseAsync(async (options, seed) =>
        {
            var cmd = new RunConsistencyCheckCommand(seed.ChapterId, seed.EditorId);

            await using var dbA = new PanelForgeDbContext(options);
            await using var txA = await dbA.Database.BeginTransactionAsync();
            (await RunConsistencyCheckCommandHandler.RunAsync(dbA, cmd, default)).IsSuccess.Should().BeTrue();

            var runB = Task.Run(async () =>
            {
                await using var dbB = new PanelForgeDbContext(options);
                await using var txB = await dbB.Database.BeginTransactionAsync();
                var r = await RunConsistencyCheckCommandHandler.RunAsync(dbB, cmd, default);
                await txB.CommitAsync();
                return r;
            });

            // A còn giữ khoá chương: B phải đứng chờ chứ không chạy song song
            (await Task.WhenAny(runB, Task.Delay(1500))).Should().NotBeSameAs(runB, "lượt kiểm thứ hai chờ khoá chương");

            await txA.CommitAsync();
            var b = await runB.WaitAsync(TimeSpan.FromSeconds(30));
            b.IsSuccess.Should().BeTrue(b.ErrorMessage);

            await using var check = new PanelForgeDbContext(options);
            var fingerprints = await check.ConsistencyFindings.Where(f => f.ChapterId == seed.ChapterId)
                .Select(f => f.Fingerprint).ToListAsync();
            fingerprints.Should().NotBeEmpty("dòng thoại không có người nói tạo finding");
            fingerprints.Should().OnlyHaveUniqueItems("lượt sau dùng lại finding của lượt trước, không tạo trùng");
        });
    }

    private sealed record Seed(Guid ChapterId, Guid EditorId);

    private static async Task WithDatabaseAsync(Func<DbContextOptions<PanelForgeDbContext>, Seed, Task> body)
    {
        var dbName = $"panelforge_it_{Guid.NewGuid():N}";
        await AdminSqlAsync($"CREATE DATABASE \"{dbName}\";");
        try
        {
            var options = new DbContextOptionsBuilder<PanelForgeDbContext>()
                .UseNpgsql(PostgresTestConnection.ForDatabase(dbName)).Options;

            Seed seed;
            await using (var db = new PanelForgeDbContext(options))
            {
                await db.Database.MigrateAsync();
                var editor = User.Create("editor.it@panelforge.local", "Editor IT");
                var workspace = StudioWorkspace.Create("IT Studio", editor.Id);
                var series = Series.Create(workspace.Id, "IT Manga", ReadingDirection.RightToLeft);
                var chapter = Chapter.Create(series.Id, 1m, "Chương 1");
                var scene = Scene.CreateDefault(chapter.Id);
                db.Users.Add(editor);
                db.StudioWorkspaces.Add(workspace);
                db.Series.Add(series);
                db.Chapters.Add(chapter);
                db.Scenes.Add(scene);
                db.ScriptLines.Add(ScriptLine.Create(scene.Id, 1, dialogueText: "Ai ở đó?"));
                db.ScriptLines.Add(ScriptLine.Create(scene.Id, 2, dialogueText: "Là tôi đây."));
                await db.SaveChangesAsync();
                seed = new Seed(chapter.Id, editor.Id);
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
