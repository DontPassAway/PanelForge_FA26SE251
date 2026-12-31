using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MediatR;
using Moq;
using Npgsql;
using PanelForge.AI.Contracts;
using PanelForge.AI.Gateway;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiAgents.Models;
using PanelForge.Application.Features.AiImages.Commands.CheckNextAiImageDraft;
using PanelForge.Application.Features.Consistency.Models;
using PanelForge.Domain.Entities.Ai;
using PanelForge.Domain.Entities.Assets;
using PanelForge.Domain.Entities.Bible;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Exports;
using PanelForge.Infrastructure.Persistence;
using PanelForge.Infrastructure.Services;
using PanelForge.UnitTests.Common;
using Xunit;

namespace PanelForge.UnitTests.Integration;

/// <summary>TASK-453: tự kiểm nháp cả trang bằng Vision, lệch thì tự vẽ lại đúng một lượt.</summary>
[Collection(PostgresCollection.Name)]
public sealed class AiDraftSelfCheckTests
{
    private readonly Mock<IImageConsistencyService> _vision = new();
    private readonly AiAgentSettings _settings = new();
    private readonly List<ImageConsistencyInput> _seen = [];
    private Func<ImageConsistencyInput, Task<ImageConsistencyResultDto>> _judge = i => Task.FromResult(Verdict(i, 0.95m));

    private static ImageConsistencyResultDto Verdict(ImageConsistencyInput i, decimal score, string? deviation = null,
        bool skipped = false, params string[] flags) =>
        new(i.PanelId, i.CharacterId, i.CharacterName, 1, score, 0.75m, score >= 0.75m, "tóm tắt",
            deviation is null ? [] : [new("hair", deviation)], Skipped: skipped, Flags: flags);

    private ServiceProvider Services(Action<DbContextOptionsBuilder> database, bool postgres)
    {
        _vision.Setup(v => v.CompareImagesAsync(It.IsAny<ImageConsistencyInput>(), It.IsAny<CancellationToken>()))
            .Returns((ImageConsistencyInput i, CancellationToken _) => { _seen.Add(i); return _judge(i); });
        var storage = new Mock<IAssetStorage>();
        storage.Setup(s => s.OpenReadAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new MemoryStream(MockImageGenerator.Png1x1));
        var services = new ServiceCollection();
        services.AddDbContext<PanelForgeDbContext>(database);
        services.AddScoped<IPanelForgeDbContext>(s => s.GetRequiredService<PanelForgeDbContext>());
        if (postgres) services.AddScoped<IUnitOfWork, UnitOfWork>();
        else services.AddSingleton<IUnitOfWork, PassThroughUnitOfWork>();
        services.AddScoped<IWorkspaceAuthorizationService, WorkspaceAuthorizationService>();
        services.AddSingleton(PageSeed.Keys());
        services.AddSingleton(_settings);
        services.AddSingleton(storage.Object);
        services.AddSingleton(_vision.Object);
        services.AddSingleton<IPageFrameRenderer, SkiaPageFrameRenderer>();
        services.AddLogging();
        services.AddMediatR(cfg =>
        {
            cfg.RegisterServicesFromAssemblyContaining<CheckNextAiImageDraftCommand>();
            cfg.AddOpenBehavior(typeof(TransactionBehavior<,>));
        });
        return services.BuildServiceProvider();
    }

    private static ServiceProvider InMemory(AiDraftSelfCheckTests t)
    {
        var name = Guid.NewGuid().ToString();
        return t.Services(o => o.UseInMemoryDatabase(name), postgres: false);
    }

    private static async Task<T> In<T>(IServiceProvider root, Func<PanelForgeDbContext, ISender, Task<T>> work)
    {
        await using var scope = root.CreateAsyncScope();
        return await work(scope.ServiceProvider.GetRequiredService<PanelForgeDbContext>(), scope.ServiceProvider.GetRequiredService<ISender>());
    }

    private static Task<bool> Tick(IServiceProvider root) => In(root, (_, sender) => sender.Send(new CheckNextAiImageDraftCommand()));

    // Artist tạo nháp cả trang có Mai (đã khoá Canon); worker sinh xong, chờ tự kiểm
    private static async Task<(PageSeed Seed, Guid DraftId)> ReadyDraft(IServiceProvider root) => await In(root, async (db, sender) =>
    {
        var seed = await PageSeed.CreateAsync(db);
        var bible = SeriesBible.Create(seed.Series.Id, seed.Series.WorkspaceId, "Bible");
        var url = "data:image/png;base64," + Convert.ToBase64String(MockImageGenerator.Png1x1);
        var mai = BibleEntry.Create(bible.Id, BibleEntryCategory.Character, "MAI", "Mai", "Mai", referenceImageUrl: url);
        var revision = mai.AddRevision("Initial", "{}", "rev", isInitialVersion: true);
        var line = ScriptLine.Create(seed.Chapter.Id, 1, stageDirection: "Rain", kind: ScriptLineKind.Action);
        line.AssignToPanel(seed.Panel.Id);
        // Bảng sự kiện và con trỏ tới sự kiện hiện tại tham chiếu vòng nhau nên lưu hai bước
        db.AddRange(bible, mai, revision, line, ScriptLineBibleLink.Create(line.Id, mai.Id));
        await db.SaveChangesAsync();
        revision.SubmitConcept(seed.Artist, url, null);
        revision.Lock(seed.Producer);
        foreach (var e in revision.Events.Where(e => db.Entry(e).State != EntityState.Unchanged)) db.Entry(e).State = EntityState.Added;
        await db.SaveChangesAsync();
        var created = await sender.Send(seed.Command with { Instruction = "Trời tối" });
        Assert.True(created.IsSuccess, created.ErrorMessage);
        await FinishAsync(db, created.Value!.Id);
        return (seed, created.Value.Id);
    });

    private static async Task FinishAsync(PanelForgeDbContext db, Guid draftId)
    {
        var draft = await db.AiImageDrafts.SingleAsync(d => d.Id == draftId);
        var asset = Asset.Create(draft.WorkspaceId, Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N"), 10, "image/png");
        db.Add(asset);
        await db.SaveChangesAsync();
        draft.Start(null);
        draft.MarkReady(asset.Id, asset.Sha256, draft.Provider, draft.Model, new([], [new("SLOT_DIVIDER_LINE", "cũ")]));
        Assert.Equal(AiImageSelfCheckStatus.Pending, draft.SelfCheckStatus);
        await db.SaveChangesAsync();
    }

    private static Task<List<AiImageDraft>> Drafts(IServiceProvider root) =>
        In(root, (db, _) => db.AiImageDrafts.AsNoTracking().OrderBy(d => d.CreatedAt).ToListAsync());

    [Theory]
    [InlineData("passed", AiImageSelfCheckStatus.Passed, 1)]
    [InlineData("lowScore", AiImageSelfCheckStatus.Failed, 2)]
    [InlineData("flagOnly", AiImageSelfCheckStatus.Failed, 2)]
    [InlineData("notComparable", AiImageSelfCheckStatus.Skipped, 1)]
    [InlineData("aiError", AiImageSelfCheckStatus.Unavailable, 1)]
    [InlineData("noAutoFix", AiImageSelfCheckStatus.Failed, 1)]
    [InlineData("triesExhausted", AiImageSelfCheckStatus.Failed, 1)]
    [InlineData("discardedMeanwhile", AiImageSelfCheckStatus.Failed, 1)]
    public async Task Verdict_sets_status_and_creates_at_most_one_fix(string mode, AiImageSelfCheckStatus expected, int drafts)
    {
        await using var root = InMemory(this);
        var (seed, id) = await ReadyDraft(root);
        _settings.AutoFixImageDrafts = mode != "noAutoFix";
        if (mode == "triesExhausted")
            await In(root, async (db, _) =>
            {
                (await db.Series.SingleAsync()).SetAiTriesPerPageStage(1);
                return await db.SaveChangesAsync();
            });
        _judge = async i =>
        {
            if (mode == "discardedMeanwhile")
                await In(root, async (db, _) =>
                {
                    (await db.AiImageDrafts.SingleAsync()).Discard(seed.Artist);
                    return await db.SaveChangesAsync();
                });
            return mode switch
            {
                "passed" => Verdict(i, 0.75m),
                "flagOnly" => Verdict(i, 0.9m, null, false, VisionFlags.ExtraCharacter),
                "notComparable" => Verdict(i, 0m, skipped: true),
                "aiError" => throw new AiCallException(ResultErrorCodes.AiUnavailable, "429"),
                _ => Verdict(i, 0.4m, "tóc ngắn thay vì hai bím")
            };
        };

        Assert.True(await Tick(root));
        Assert.False(await Tick(root));   // không thử lại, kể cả khi AI lỗi

        var input = Assert.Single(_seen);
        Assert.True(input is { WholePage: true, Monochrome: true, RecordFinding: false });
        var all = await Drafts(root);
        Assert.Equal(drafts, all.Count);
        var parent = all.Single(d => d.Id == id);
        Assert.Equal(expected, parent.SelfCheckStatus);
        Assert.Equal(mode == "discardedMeanwhile" ? AiImageDraftStatus.Discarded : AiImageDraftStatus.Ready, parent.Status);
        Assert.Contains(parent.CheckResult!.Warnings, w => w.Code == "SLOT_DIVIDER_LINE");
        Assert.Equal(expected == AiImageSelfCheckStatus.Failed ? 1 : 0,
            parent.CheckResult.Warnings.Count(w => w.Code == CheckNextAiImageDraftCommandHandler.MismatchCode));
    }

    [Fact]
    public async Task Draft_used_or_discarded_before_its_turn_is_not_checked()
    {
        await using var root = InMemory(this);
        var (seed, _) = await ReadyDraft(root);
        await In(root, async (db, _) =>
        {
            (await db.AiImageDrafts.SingleAsync()).Discard(seed.Artist);
            return await db.SaveChangesAsync();
        });
        Assert.False(await Tick(root));
        Assert.Empty(_seen);
        Assert.Equal(AiImageSelfCheckStatus.Skipped, (await Drafts(root)).Single().SelfCheckStatus);
    }

    [Fact]
    public void Fix_instruction_keeps_the_artist_request_and_the_length_limit()
    {
        var bad = new ImageConsistencyResultDto(Guid.Empty, null, "Mai", 1, 0.4m, 0.75m, false, null, [new("hair", new string('x', 900))]);
        var text = CheckNextAiImageDraftCommandHandler.FixInstruction("Trời tối", [bad], hasPreviousVersion: true);
        Assert.StartsWith("Trời tối\nONLY CHANGE", text);
        Assert.EndsWith("all correct details.", text);
        Assert.Equal(CopilotRules.MaxInstructionLength, text.Length);
        var twice = bad with { CharacterName = "Ken", Score = 1m, SummaryReason = "Khớp hoàn toàn", Deviations = [], Flags = [VisionFlags.ExtraCharacter] };
        var fix = CheckNextAiImageDraftCommandHandler.FixInstruction(null, [bad, twice], hasPreviousVersion: true);
        Assert.StartsWith("ONLY CHANGE, to match the reference sheets: Ken: draw this character only once", fix);
        Assert.DoesNotContain("Khớp", fix);

        // Yêu cầu gốc dài kịch trần vẫn phải chừa chỗ cho phần sửa
        var full = CheckNextAiImageDraftCommandHandler.FixInstruction(new string('a', CopilotRules.MaxInstructionLength), [twice], hasPreviousVersion: true);
        Assert.Contains("remove the duplicates", full);
        Assert.Equal(CopilotRules.MaxInstructionLength, full.Length);

        // Nháp cả trang không gửi kèm ảnh cũ
        var page = CheckNextAiImageDraftCommandHandler.FixInstruction(null, [twice], hasPreviousVersion: false);
        Assert.DoesNotContain("previous version", page);
    }

    [Fact]
    public async Task Postgres_mismatch_repaints_once_then_leaves_both_to_people()
    {
        var name = $"pf_check_{Guid.NewGuid():N}";
        await using var admin = new NpgsqlConnection(PostgresTestConnection.Admin);
        await admin.OpenAsync();
        await using (var create = new NpgsqlCommand($"CREATE DATABASE {name}", admin)) await create.ExecuteNonQueryAsync();
        try
        {
            var connection = new NpgsqlConnectionStringBuilder(PostgresTestConnection.ForDatabase(name)) { Pooling = false }.ConnectionString;
            await using var root = Services(o => o.UseNpgsql(connection), postgres: true);
            await In(root, async (db, _) => { await db.Database.MigrateAsync(); return 0; });
            var (_, id) = await ReadyDraft(root);
            _judge = async i => { await Task.Delay(300); return Verdict(i, 0.4m, "tóc ngắn thay vì hai bím"); };

            // Hai worker cùng lúc: xmin chỉ cho một bên nhận việc
            await Task.WhenAll(Tick(root), Tick(root));
            Assert.Single(_seen);
            var child = Assert.Single(await Drafts(root), d => d.Id != id);
            Assert.True(child is { IsAutoFix: true, Status: AiImageDraftStatus.Queued, CountsTowardTryLimit: true });
            Assert.Equal(id, child.ParentDraftId);
            Assert.Contains("tóc ngắn", child.Prompt);
            Assert.StartsWith("Trời tối", child.Instruction);

            await In(root, async (db, _) => { await FinishAsync(db, child.Id); return 0; });
            Assert.True(await Tick(root));
            Assert.False(await Tick(root));
            var all = await Drafts(root);
            Assert.Equal(2, all.Count);
            Assert.All(all, d => Assert.True(d is { Status: AiImageDraftStatus.Ready, SelfCheckStatus: AiImageSelfCheckStatus.Failed }));
        }
        finally
        {
            await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS {name} WITH (FORCE)", admin);
            await drop.ExecuteNonQueryAsync();
        }
    }
}
