using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Npgsql;
using PanelForge.AI.Contracts;
using PanelForge.AI.Gateway;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Bible.Commands.ExtractNextVisualDna;
using PanelForge.Domain.Entities.Ai;
using PanelForge.Domain.Entities.Bible;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.Infrastructure.Services;
using Xunit;

namespace PanelForge.UnitTests.Integration;

/// <summary>TASK-452: nhận việc bằng xmin, nên một ảnh Concept chỉ gọi AI một lần và không ghi đè thao tác của Editor.</summary>
[Collection(PostgresCollection.Name)]
public sealed class VisualDnaPostgresTests
{
    private const string Dna = "Face: round";

    [Fact]
    public async Task TwoWorkers_CallAiOnce_AndEditorLockDuringCallIsKept()
    {
        var name = $"pf_dna_{Guid.NewGuid():N}";
        await using var admin = new NpgsqlConnection(PostgresTestConnection.Admin);
        await admin.OpenAsync();
        await using (var create = new NpgsqlCommand($"CREATE DATABASE {name}", admin)) await create.ExecuteNonQueryAsync();
        try
        {
            var connection = new NpgsqlConnectionStringBuilder(PostgresTestConnection.ForDatabase(name)) { Pooling = false }.ConnectionString;
            PanelForgeDbContext NewDb() => new(new DbContextOptionsBuilder<PanelForgeDbContext>().UseNpgsql(connection).Options);
            await using var db = NewDb();
            await db.Database.MigrateAsync();
            var seed = await PageSeed.CreateAsync(db);
            db.Add(AiRoute.Create(AiCapability.Text, (await db.AiProviderCredentials.SingleAsync(c => c.Name == "IT")).Id, null, null, DateTime.UtcNow));
            var bible = SeriesBible.Create(seed.Series.Id, seed.Series.WorkspaceId, "Bible");
            var mai = BibleEntry.Create(bible.Id, BibleEntryCategory.Character, "MAI", "Mai", "mô tả");
            var revision = mai.AddRevision("Bản đầu", "{}", "hash", isInitialVersion: true);
            db.AddRange(bible, mai, revision);
            await db.SaveChangesAsync();
            revision.SubmitConcept(seed.Artist, "data:image/png;base64," + Convert.ToBase64String(MockImageGenerator.Png1x1), null);
            db.Add(revision.Events.Last());
            await db.SaveChangesAsync();

            var calls = 0;
            var ai = new Mock<IAiClient>();
            ai.Setup(c => c.ExtractVisualDnaAsync(It.IsAny<VisualDnaRequest>(), It.IsAny<CancellationToken>()))
                .Returns(async () =>
                {
                    Interlocked.Increment(ref calls);
                    // Editor khoá Canon trong lúc worker đang chờ AI: không bị chặn, không bị worker ghi đè
                    await using var editorDb = NewDb();
                    var editing = await editorDb.BibleEntryRevisions.SingleAsync(r => r.Id == revision.Id);
                    editing.Lock(seed.Producer);
                    editorDb.AddRange(editing.Events);
                    await editorDb.SaveChangesAsync();
                    return new VisualDnaResponse(true, Dna, "text", 10, 5, DateTime.UtcNow, DateTime.UtcNow, null, null);
                });
            async Task<bool> Work()
            {
                await using var workerDb = NewDb();
                return await new ExtractNextVisualDnaCommandHandler(workerDb, Mock.Of<IAssetStorage>(), PageSeed.Keys(),
                    new AiUsageService(workerDb, Mock.Of<ICurrentUserService>()), ai.Object,
                    new PanelForge.Application.Features.AiAgents.Models.AiAgentSettings(), NullLogger<ExtractNextVisualDnaCommandHandler>.Instance).Handle(new(), default);
            }

            await Task.WhenAll(Enumerable.Range(0, 8).Select(i => Task.Run(async () => { await Task.Delay(i * 5); await Work(); })));
            Assert.False(await Work());

            Assert.Equal(1, calls);
            await using var check = NewDb();
            var saved = await check.BibleEntryRevisions.AsNoTracking().SingleAsync(r => r.Id == revision.Id);
            Assert.Equal(Dna, saved.VisualDna);
            Assert.True(saved.IsLocked);
            var usage = await check.AiUsageRecords.AsNoTracking().SingleAsync();
            Assert.Equal(15, usage.TotalTokens);
        }
        finally
        {
            await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS {name} WITH (FORCE)", admin);
            await drop.ExecuteNonQueryAsync();
        }
    }
}
