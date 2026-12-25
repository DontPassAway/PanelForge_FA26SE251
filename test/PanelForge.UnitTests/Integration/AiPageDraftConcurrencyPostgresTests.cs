using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Npgsql;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiAgents.Models;
using PanelForge.Application.Features.AiImages.Commands.CreateAiPageDraft;
using PanelForge.Application.Features.AiImages.Commands.CreateAiPatchDraft;
using PanelForge.Domain.Entities.Ai;
using PanelForge.Domain.Entities.Assets;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Identity;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.Infrastructure.Services;
using Xunit;
using SeriesEntity = PanelForge.Domain.Entities.Content.Series;

namespace PanelForge.UnitTests.Integration;

internal sealed record PageSeed(SeriesEntity Series, Chapter Chapter, Page Page, Panel Panel, PipelineStage Stage,
    StageTask Cell, Guid Artist, Guid Producer, WorkspaceAiConfig Config)
{
    public CreateAiPageDraftCommand Command => new(Chapter.Id, Page.Id, Stage.Id, Artist);
    public static IAiKeyProtector Keys()
    {
        var keys = new Mock<IAiKeyProtector>();
        keys.Setup(k => k.Unprotect(It.IsAny<string>())).Returns("mock");
        return keys.Object;
    }

    public static async Task<PageSeed> CreateAsync(PanelForgeDbContext db, string slug = "pencil")
    {
        var producer = User.Create("producer@panelforge.local", "Producer IT");
        var artist = User.Create("artist@panelforge.local", "Artist IT");
        var workspace = StudioWorkspace.Create("IT Studio", producer.Id);
        var series = SeriesEntity.Create(workspace.Id, "IT Manga", ReadingDirection.RightToLeft);
        series.SetAiImageLevel(AiImageLevel.DraftPerStep);
        var chapter = Chapter.Create(series.Id, 1m, "Chương 1");
        chapter.SubmitScript(producer.Id);
        chapter.StartProduction(producer.Id, null);
        var page = Page.CreateNew(chapter.Id, 1, default, 1200, 1800, 300);
        var panel = Panel.Create(page.Id, 1, 1, """{"unit":"px","x":50,"y":50,"width":900,"height":600}""", "Rain");
        var pipeline = PipelineDefinition.CreateDefaultMangaPipeline(workspace.Id, series.Id);
        var stage = pipeline.Stages.Single(s => s.Slug == slug);
        var lot = StageTaskLot.Create(series.Id, chapter.Id, stage.Id, artist.Id, WorkspaceRole.Artist, producer.Id, null, null);
        var cell = StageTask.Create(series.Id, chapter.Id, stage.Id, page.Id);
        cell.AssignTo(lot.Id, true);
        cell.Start(true);
        var config = WorkspaceAiConfig.Create(workspace.Id, 100_000);
        var cred = AiProviderCredential.Create("IT", AiProviderCredential.Gemini, null, "mock", "text", "gemini-2.5-flash-image");
        db.AddRange(producer, artist, workspace, series, chapter, page, panel, pipeline, lot, cell, config, cred,
            WorkspaceMember.Create(workspace.Id, artist.Id, WorkspaceRole.Artist),
            SeriesMember.Create(series.Id, artist.Id, WorkspaceRole.Artist),
            AiRoute.Create(AiCapability.Image, cred.Id, null, null, DateTime.UtcNow));
        await db.SaveChangesAsync();
        return new(series, chapter, page, panel, stage, cell, artist.Id, producer.Id, config);
    }
}

[Collection(PostgresCollection.Name)]
public sealed class AiPageDraftConcurrencyPostgresTests
{
    // Không có khoá: cả hai request tới SaveChanges trước khi một bên commit. Có khoá: chỉ một bên tới đây.
    private sealed class SaveBarrier : SaveChangesInterceptor
    {
        private readonly TaskCompletionSource _both = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _count;

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData data,
            InterceptionResult<int> result, CancellationToken ct = default)
        {
            if (Interlocked.Increment(ref _count) == 2) _both.TrySetResult();
            await Task.WhenAny(_both.Task, Task.Delay(TimeSpan.FromSeconds(3), ct));
            return result;
        }
    }

    [Fact]
    public async Task LastTry_ConcurrentCommands_OnlyOneEnqueued()
    {
        var name = $"pf_page_{Guid.NewGuid():N}";
        await using var admin = new NpgsqlConnection(PostgresTestConnection.Admin);
        await admin.OpenAsync();
        await using var create = new NpgsqlCommand($"CREATE DATABASE {name}", admin);
        await create.ExecuteNonQueryAsync();
        try
        {
            var connection = new NpgsqlConnectionStringBuilder(PostgresTestConnection.ForDatabase(name)) { Pooling = false }.ConnectionString;
            await using var seedDb = new PanelForgeDbContext(new DbContextOptionsBuilder<PanelForgeDbContext>().UseNpgsql(connection).Options);
            await seedDb.Database.EnsureCreatedAsync();
            var seed = await PageSeed.CreateAsync(seedDb);
            seed.Series.SetAiTriesPerPageStage(1);
            await seedDb.SaveChangesAsync();

            var services = new ServiceCollection();
            var barrier = new SaveBarrier();
            services.AddDbContext<PanelForgeDbContext>(o => o.UseNpgsql(connection).AddInterceptors(barrier));
            services.AddScoped<IPanelForgeDbContext>(s => s.GetRequiredService<PanelForgeDbContext>());
            services.AddScoped<IUnitOfWork, UnitOfWork>();
            services.AddScoped<IWorkspaceAuthorizationService, WorkspaceAuthorizationService>();
            services.AddSingleton(PageSeed.Keys());
            services.AddSingleton(new AiAgentSettings());
            services.AddSingleton(Mock.Of<IAssetStorage>());
            services.AddLogging();
            services.AddMediatR(cfg =>
            {
                cfg.RegisterServicesFromAssemblyContaining<CreateAiPageDraftCommand>();
                cfg.AddOpenBehavior(typeof(TransactionBehavior<,>));
            });
            await using var provider = services.BuildServiceProvider();
            await using var a = provider.CreateAsyncScope();
            await using var b = provider.CreateAsyncScope();
            var results = await Task.WhenAll(a.ServiceProvider.GetRequiredService<ISender>().Send(seed.Command),
                b.ServiceProvider.GetRequiredService<ISender>().Send(seed.Command));
            Assert.Equal(1, results.Count(r => r.IsSuccess));
            Assert.Equal(ResultErrorCodes.AiTriesExhausted, results.Single(r => !r.IsSuccess).ErrorCode);
            Assert.Equal(1, await seedDb.AiImageDrafts.CountAsync());
        }
        finally
        {
            await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS {name} WITH (FORCE)", admin);
            await drop.ExecuteNonQueryAsync();
        }
    }

    [Fact]
    public async Task Patch_ConcurrentCommands_OnlyOneEnqueued()
    {
        var name = $"pf_patch_{Guid.NewGuid():N}";
        await using var admin = new NpgsqlConnection(PostgresTestConnection.Admin);
        await admin.OpenAsync();
        await using var create = new NpgsqlCommand($"CREATE DATABASE {name}", admin);
        await create.ExecuteNonQueryAsync();
        try
        {
            var connection = new NpgsqlConnectionStringBuilder(PostgresTestConnection.ForDatabase(name)) { Pooling = false }.ConnectionString;
            await using var seedDb = new PanelForgeDbContext(new DbContextOptionsBuilder<PanelForgeDbContext>().UseNpgsql(connection).Options);
            await seedDb.Database.EnsureCreatedAsync();
            var seed = await PageSeed.CreateAsync(seedDb);
            var asset = Asset.Create(seed.Series.WorkspaceId, new string('b', 64), 120, "image/png");
            var baseRef = AssetReference.Create(asset.Id, seed.Series.WorkspaceId, seed.Chapter.Id, seed.Page.Id,
                seed.Stage.Id, 1, null, "base.png", seed.Artist);
            var cr = ChangeRequest.CreateForStageTask(seed.Cell.Id, seed.Chapter.Id, seed.Artist, seed.Producer,
                "Sửa tay nhân vật", null, seed.Panel.Id);
            seedDb.AddRange(asset, baseRef, cr);
            await seedDb.SaveChangesAsync();

            var services = new ServiceCollection();
            var barrier = new SaveBarrier();
            services.AddDbContext<PanelForgeDbContext>(o => o.UseNpgsql(connection).AddInterceptors(barrier));
            services.AddScoped<IPanelForgeDbContext>(s => s.GetRequiredService<PanelForgeDbContext>());
            services.AddScoped<IUnitOfWork, UnitOfWork>();
            services.AddScoped<IWorkspaceAuthorizationService, WorkspaceAuthorizationService>();
            services.AddSingleton(PageSeed.Keys());
            services.AddSingleton(new AiAgentSettings());
            services.AddSingleton(Mock.Of<IAssetStorage>());
            services.AddLogging();
            services.AddMediatR(cfg =>
            {
                cfg.RegisterServicesFromAssemblyContaining<CreateAiPatchDraftCommand>();
                cfg.AddOpenBehavior(typeof(TransactionBehavior<,>));
            });
            await using var provider = services.BuildServiceProvider();
            await using var a = provider.CreateAsyncScope();
            await using var b = provider.CreateAsyncScope();
            var cmd = new CreateAiPatchDraftCommand(seed.Chapter.Id, seed.Page.Id, cr.Id, seed.Panel.Id, seed.Artist);
            var results = await Task.WhenAll(a.ServiceProvider.GetRequiredService<ISender>().Send(cmd),
                b.ServiceProvider.GetRequiredService<ISender>().Send(cmd));

            Assert.Equal(1, results.Count(r => r.IsSuccess));
            Assert.Equal(ResultErrorCodes.Conflict, results.Single(r => !r.IsSuccess).ErrorCode);
            Assert.Equal(1, await seedDb.AiImageDrafts.CountAsync());
        }
        finally
        {
            await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS {name} WITH (FORCE)", admin);
            await drop.ExecuteNonQueryAsync();
        }
    }
}
