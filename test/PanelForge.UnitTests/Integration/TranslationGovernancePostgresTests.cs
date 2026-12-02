using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;
using Npgsql;
using PanelForge.Application.Common;
using PanelForge.Application.Features.Quotas.Commands.UpdateWorkspaceResources;
using PanelForge.Application.Features.Quotas.Common;
using PanelForge.Application.Features.Quotas.Models;
using PanelForge.Application.Features.Quotas.Queries.GetAdminResources;
using PanelForge.Application.Features.Series.TranslationConfig;
using PanelForge.Application.Features.Translation;
using PanelForge.Application.Features.Workspaces.Models;
using PanelForge.Application.Features.Workspaces.Queries.GetWorkspaceUsage;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Identity;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using Xunit;

namespace PanelForge.UnitTests.Integration;

public sealed class TranslationGovernancePostgresTests
{
    [Fact]
    public async Task QuotaAndSettings_AreAtomicAndVersioned_OnPostgres()
    {
        var dbName = $"panelforge_it_trn_{Guid.NewGuid():N}";
        await AdminSqlAsync($"CREATE DATABASE \"{dbName}\";");
        try
        {
            var options = new DbContextOptionsBuilder<PanelForgeDbContext>()
                .UseNpgsql(PostgresTestConnection.ForDatabase(dbName)).Options;
            await using var db = new PanelForgeDbContext(options);
            await db.Database.MigrateAsync();
            db.Database.HasPendingModelChanges().Should().BeFalse();
            var owner = User.Create("trn-it@panelforge.local", "Owner");
            var workspace = StudioWorkspace.Create("Translation", owner.Id);
            var series = Series.Create(workspace.Id, "Original", ReadingDirection.RightToLeft);
            var chapter = Chapter.Create(series.Id, 1, "Chapter");
            db.AddRange(owner, workspace, series, chapter);
            await db.SaveChangesAsync();

            var clock = new TestClock(DateTimeOffset.UtcNow);
            var ledger = new TranslationUsageLedger(db, new UnitOfWork(db), clock);
            var allocation = new UpdateWorkspaceResourcesCommandHandler(db, new WorkspaceDefaultsSettings());
            var quotas = new UpdateWorkspaceResourcesCommand(workspace.Id, owner.Id, null, null, null, null,
                "Test translation quotas", MonthlyTranslationCharacterQuota: 100, MonthlyTranslationTokenQuota: 25);
            var first = new TranslationReservation(workspace.Id, series.Id, chapter.Id, Guid.NewGuid(), 1,
                TranslationProvider.Azure, QuotaResourceType.TranslationCharacters, 70, TimeSpan.FromMinutes(1));
            (await ledger.ReserveAsync(first)).Should().Be(TranslationReservationResult.Exhausted);
            var configured = await new UnitOfWork(db).ExecuteInTransactionAsync(ct => allocation.Handle(quotas, ct));
            configured.IsSuccess.Should().BeTrue(configured.ErrorMessage);
            configured.Value!.TranslationCharacters!.Quota.Should().Be(100);
            configured.Value.TranslationTokens!.Quota.Should().Be(25);

            var second = first with { RequestId = Guid.NewGuid() };
            await using var parallelDb = new PanelForgeDbContext(options);
            var parallelLedger = new TranslationUsageLedger(parallelDb, new UnitOfWork(parallelDb), clock);
            var results = await Task.WhenAll(ledger.ReserveAsync(first), parallelLedger.ReserveAsync(second));
            results.Should().BeEquivalentTo(new[] { TranslationReservationResult.Acquired, TranslationReservationResult.Exhausted });
            var accepted = results[0] == TranslationReservationResult.Acquired ? first : second;
            (await ledger.CompleteAsync(workspace.Id, accepted.RequestId, 1, TranslationUsageStatus.Settled, 65, 8, 30))
                .Should().BeTrue();
            (await parallelLedger.CompleteAsync(workspace.Id, accepted.RequestId, 1, TranslationUsageStatus.Settled, 65, 8, 30))
                .Should().BeTrue();
            (await ledger.ReserveAsync(accepted with { Attempt = 2 })).Should().Be(TranslationReservationResult.Duplicate);
            var log = await db.TranslationUsageEntries.AsNoTracking().SingleAsync();
            log.Characters.Should().Be(65);
            log.Tokens.Should().Be(8);
            log.ChargedUnits.Should().Be(65);

            var reduced = await new UnitOfWork(db).ExecuteInTransactionAsync(ct =>
                allocation.Handle(quotas with { MonthlyTranslationCharacterQuota = 20 }, ct));
            reduced.Value!.TranslationCharacters!.Used.Should().Be(65);
            reduced.Value.TranslationCharacters.Remaining.Should().Be(0);
            reduced.Value.TranslationCharacters.Exhausted.Should().BeTrue();

            var gemini = first with
            {
                RequestId = Guid.NewGuid(), Provider = TranslationProvider.Gemini,
                Meter = QuotaResourceType.TranslationTokens, Units = 10, Lease = TimeSpan.FromMinutes(5)
            };
            var openAi = gemini with { RequestId = Guid.NewGuid(), Provider = TranslationProvider.OpenAI, Units = 8 };
            (await ledger.ReserveAsync(gemini)).Should().Be(TranslationReservationResult.Acquired);
            (await ledger.CompleteAsync(workspace.Id, gemini.RequestId, 1, TranslationUsageStatus.Settled, 30, 9, 15))
                .Should().BeTrue();
            (await ledger.ReserveAsync(openAi)).Should().Be(TranslationReservationResult.Acquired);
            (await ledger.ReserveAsync(gemini with { RequestId = Guid.NewGuid(), Units = 9 }))
                .Should().Be(TranslationReservationResult.Exhausted);

            var overview = await new GetAdminResourcesQueryHandler(db, new WorkspaceDefaultsSettings())
                .Handle(new GetAdminResourcesQuery(), default);
            var resources = overview.Value!.Studios.Single(s => s.WorkspaceId == workspace.Id);
            resources.TranslationProviderUsage.Should().BeEquivalentTo(new[]
            {
                new TranslationProviderUsageDto(TranslationProvider.Azure, QuotaResourceType.TranslationCharacters, 65, 0),
                new TranslationProviderUsageDto(TranslationProvider.Gemini, QuotaResourceType.TranslationTokens, 9, 0),
                new TranslationProviderUsageDto(TranslationProvider.OpenAI, QuotaResourceType.TranslationTokens, 0, 8)
            });
            resources.TranslationTokens.Should().Be(new TranslationMeterDto(9, 8, 25, 8, false));
            var producerUsage = (await new GetWorkspaceUsageQueryHandler(db).Handle(new(workspace.Id), default)).Value!;
            producerUsage.TranslationTokens.Should().Be(resources.TranslationTokens);
            producerUsage.TranslationCharacters.Should().Be(resources.TranslationCharacters);
            producerUsage.TranslationProviderUsage.Should().BeEquivalentTo(resources.TranslationProviderUsage!);
            var adminUsage = System.Text.Json.JsonSerializer.Serialize(resources.TranslationProviderUsage);
            adminUsage.Should().NotContain("Text").And.NotContain("ApiKey");

            var provider = new Mock<ITranslationProvider>();
            provider.SetupGet(p => p.Provider).Returns(TranslationProvider.Azure);
            provider.SetupGet(p => p.IsConfigured).Returns(true);
            provider.SetupGet(p => p.HasSecret).Returns(true);
            provider.SetupGet(p => p.Meter).Returns(QuotaResourceType.TranslationCharacters);
            var availability = new TranslationProviderAvailability(db, [provider.Object]);
            (await availability.ListAsync(default)).Single().Available.Should().BeFalse();
            (await availability.SetEnabledAsync(TranslationProvider.Azure, true, default)).Value!.Available.Should().BeTrue();
            var reloaded = new TranslationProviderAvailability(parallelDb, [provider.Object]);
            (await reloaded.ListAsync(default)).Single().Available.Should().BeTrue();
            (await reloaded.SetEnabledAsync(TranslationProvider.Azure, false, default)).Value!.Available.Should().BeFalse();

            var held = first with { RequestId = Guid.NewGuid(), Units = 20, Lease = TimeSpan.FromMinutes(5) };
            (await ledger.ReserveAsync(held)).Should().Be(TranslationReservationResult.Exhausted);
            (await new UnitOfWork(db).ExecuteInTransactionAsync(ct => allocation.Handle(quotas, ct))).IsSuccess.Should().BeTrue();
            (await ledger.ReserveAsync(held)).Should().Be(TranslationReservationResult.Acquired);
            (await new UnitOfWork(db).ExecuteInTransactionAsync(ct =>
                allocation.Handle(quotas with { MonthlyTranslationCharacterQuota = 20 }, ct))).IsSuccess.Should().BeTrue();
            (await ledger.CompleteAsync(workspace.Id, held.RequestId, 1, TranslationUsageStatus.Settled, 17, 5, 15))
                .Should().BeTrue();
            var afterSettle = (await new GetWorkspaceUsageQueryHandler(db).Handle(new(workspace.Id), default)).Value!;
            afterSettle.TranslationCharacters.Should().Be(new TranslationMeterDto(82, 0, 20, 0, true));
            afterSettle.TranslationTokens.Should().Be(resources.TranslationTokens);

            clock.Now = new DateTimeOffset(TranslationPeriod.Next(clock.Now.UtcDateTime));
            var nextMonth = first with { RequestId = Guid.NewGuid(), Units = 20 };
            (await ledger.ReserveAsync(nextMonth)).Should().Be(TranslationReservationResult.Acquired);
            (await ledger.CompleteAsync(workspace.Id, nextMonth.RequestId, 1, TranslationUsageStatus.Failed, 10, 0, 15))
                .Should().BeTrue();
            (await ledger.ReserveAsync(nextMonth with { Attempt = 2, Provider = TranslationProvider.Gemini,
                Meter = QuotaResourceType.TranslationTokens })).Should().Be(TranslationReservationResult.Acquired);

            var read = new GetSeriesTranslationSettingsHandler(db);
            var defaults = await read.Handle(new(series.Id), default);
            defaults.Value!.Version.Should().BeNull();
            var command = new UpdateSeriesTranslationSettingsCommand(series.Id,
                new(TranslationStrategy.Machine, TranslationProvider.Azure, TranslationProvider.Gemini, AutoFallback: true), null);
            var saved = await new UnitOfWork(db).ExecuteInTransactionAsync(ct =>
                new UpdateSeriesTranslationSettingsHandler(db).Handle(command, ct));
            saved.Value!.Version.Should().NotBeNull();
            (await read.Handle(new(series.Id), default)).Value!.Settings.Should().Be(command.Settings);
            var updated = await new UnitOfWork(db).ExecuteInTransactionAsync(ct =>
                new UpdateSeriesTranslationSettingsHandler(db).Handle(command with
                {
                    ExpectedVersion = saved.Value.Version,
                    Settings = command.Settings with { TimeoutSeconds = 40 }
                }, ct));
            updated.Value!.Version.Should().NotBe(saved.Value.Version);
            var stale = await new UnitOfWork(parallelDb).ExecuteInTransactionAsync(ct =>
                new UpdateSeriesTranslationSettingsHandler(parallelDb).Handle(command with
                {
                    ExpectedVersion = saved.Value.Version
                }, ct));
            stale.ErrorCode.Should().Be(ResultErrorCodes.Conflict);

            var azure = new Mock<ITranslationProvider>();
            azure.SetupGet(p => p.Provider).Returns(TranslationProvider.Azure);
            azure.SetupGet(p => p.Meter).Returns(QuotaResourceType.TranslationCharacters);
            azure.SetupGet(p => p.IsEnabled).Returns(true);
            azure.Setup(p => p.ReserveUnits(It.IsAny<TranslationBatch>(), It.IsAny<long>()))
                .Returns((TranslationBatch _, long characters) => characters);
            azure.Setup(p => p.TranslateAsync(It.IsAny<TranslationBatch>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new TranslationProviderResult(TranslationProviderOutcome.RateLimited));
            var geminiProvider = new Mock<ITranslationProvider>();
            geminiProvider.SetupGet(p => p.Provider).Returns(TranslationProvider.Gemini);
            geminiProvider.SetupGet(p => p.Meter).Returns(QuotaResourceType.TranslationTokens);
            geminiProvider.SetupGet(p => p.IsEnabled).Returns(true);
            geminiProvider.Setup(p => p.ReserveUnits(It.IsAny<TranslationBatch>(), It.IsAny<long>())).Returns(5);
            var element = new TranslationText(Guid.NewGuid(), "Xin chào.");
            geminiProvider.Setup(p => p.TranslateAsync(It.IsAny<TranslationBatch>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new TranslationProviderResult(TranslationProviderOutcome.Success, [element with { Text = "Hello." }], 4));

            var request = new TranslateBatchRequest(workspace.Id, series.Id, chapter.Id, Guid.NewGuid(), new("vi", "en", [element]));
            var orchestrator = new TranslationOrchestrator(db, ledger, [azure.Object, geminiProvider.Object]);
            var translated = await orchestrator.TranslateAsync(request, default);
            translated.Value!.Provider.Should().Be(TranslationProvider.Gemini);
            var attempts = await parallelDb.TranslationUsageEntries.AsNoTracking()
                .Where(e => e.WorkspaceId == workspace.Id && e.RequestId == request.RequestId)
                .OrderBy(e => e.Attempt).ToListAsync();
            attempts.Select(e => (e.Attempt, e.Provider, e.Status, e.ChargedUnits)).Should().Equal(
                (1, TranslationProvider.Azure, TranslationUsageStatus.Failed, 0L),
                (2, TranslationProvider.Gemini, TranslationUsageStatus.Settled, 4L));
            (await orchestrator.TranslateAsync(request, default)).ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await AdminSqlAsync($"DROP DATABASE IF EXISTS \"{dbName}\" WITH (FORCE);");
        }
    }

    [Fact]
    public void CalendarMonth_RollsAtMidnightInVietnam()
    {
        var january = new DateTime(2026, 12, 31, 17, 0, 0, DateTimeKind.Utc);
        TranslationPeriod.Start(january).Should().Be(january);
        TranslationPeriod.Next(january.AddTicks(-1)).Should().Be(january);
    }

    private static async Task AdminSqlAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(PostgresTestConnection.Admin);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private sealed class TestClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
