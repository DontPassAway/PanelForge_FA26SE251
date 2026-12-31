using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using PanelForge.AI.Contracts;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiAgents.Models;
using PanelForge.Application.Features.AiImages.Commands.CreateAiPageDraft;
using PanelForge.Application.Features.AiImages.Commands.ProcessNextAiImageDraft;
using PanelForge.Application.Features.AiImages.Common;
using PanelForge.Application.Features.Assets.Common;
using PanelForge.Domain.Entities.Ai;
using PanelForge.Domain.Entities.Assets;
using PanelForge.Domain.Entities.Bible;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Exports;
using PanelForge.Infrastructure.Persistence;
using PanelForge.Infrastructure.Services;
using PanelForge.UnitTests.Common;
using PanelForge.UnitTests.Integration;
using SkiaSharp;
using Xunit;

namespace PanelForge.UnitTests.Application.AiImages;

public sealed class ProcessAiPageDraftTests
{
    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    private readonly Mock<IAiClient> _client = new();
    private readonly Mock<IAssetStorage> _storage = new();
    private readonly AiAgentSettings _settings = new();
    private readonly List<ImageGenRequest> _sent = [];
    private byte[]? _stored;
    private Func<ImageGenRequest, ImageGenResponse> _generate = _ => Response(Png());

    public ProcessAiPageDraftTests()
    {
        _client.Setup(c => c.GenerateImageAsync(It.IsAny<ImageGenRequest>(), It.IsAny<CancellationToken>()))
            .Returns((ImageGenRequest request, CancellationToken _) =>
            {
                _sent.Add(request);
                return Task.FromResult(_generate(request));
            });
        _storage.Setup(s => s.SaveAsync(It.IsAny<string>(), It.IsAny<byte[]>(), It.IsAny<AssetObjectInfo?>(), It.IsAny<CancellationToken>()))
            .Callback((string _, byte[] data, AssetObjectInfo? _, CancellationToken _) => _stored = data).Returns(Task.CompletedTask);
    }

    private static byte[] Png(int width = 400, int height = 600, bool empty = false, bool color = false)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(SKColors.White);
        if (!empty)
            bitmap.Erase(color ? SKColors.Red : SKColors.Black, new SKRectI(0, 80, width, 110));
        using var encoded = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return encoded.ToArray();
    }

    private static ImageGenResponse Response(byte[]? bytes, bool blocked = false) =>
        new(bytes != null, bytes == null ? null : Convert.ToBase64String(bytes), "image/png", blocked,
            20, 30, DateTime.UtcNow, DateTime.UtcNow, bytes == null ? "PROVIDER_ERROR" : null, null);

    private Task<bool> Run(CancellationToken ct = default, IPageFrameRenderer? frames = null, IAiUsageService? usage = null) =>
        new ProcessNextAiImageDraftCommandHandler(_db, usage ?? new AiUsageService(_db, Mock.Of<ICurrentUserService>()),
            PageSeed.Keys(), _client.Object, _storage.Object, _settings, new PassThroughUnitOfWork(), new WorkspaceAuthorizationService(_db),
            frames ?? new SkiaPageFrameRenderer(), new SkiaPageLetteringCompositor(),
            NullLogger<ProcessNextAiImageDraftCommandHandler>.Instance).Handle(new(), ct);

    private async Task<PageSeed> Seed(string slug = "pencil", bool fallback = false)
    {
        var seed = await PageSeed.CreateAsync(_db, slug);
        seed.Config.UseSharedTokenPool();
        seed.Config.SetMonthlyImageQuota(1);
        seed.Config.RecordImages(1);
        _db.Add(StudioResourcePool.Create(seed.Producer, 0, 100_000));
        if (fallback)
        {
            var cred = await _db.AiProviderCredentials.SingleAsync();
            cred.Update("Image", null, null, "text", "gemini-2.5-flash-image", true, "second");
        }
        await _db.SaveChangesAsync();
        return seed;
    }

    private async Task<AiImageDraft> Queue(PageSeed seed)
    {
        var result = await new CreateAiPageDraftCommandHandler(_db, new WorkspaceAuthorizationService(_db),
            PageSeed.Keys(), _settings, _storage.Object).Handle(seed.Command, default);
        Assert.True(result.IsSuccess, result.ErrorMessage);
        return await _db.AiImageDrafts.SingleAsync(d => d.Id == result.Value!.Id);
    }

    private async Task Balance(long tokens, AiImageDraftStatus status, bool counted, bool held = true)
    {
        var draft = await _db.AiImageDrafts.AsNoTracking().SingleAsync();
        Assert.Equal(status, draft.Status);
        Assert.Equal(counted, draft.CountsTowardTryLimit);
        Assert.Equal(held ? 4500 : 0, draft.ReservedTokens);
        Assert.True(draft.ReservationSettled);
        Assert.Equal(0, draft.TakeReservation());
        Assert.Equal(tokens, (await _db.WorkspaceAiConfigs.AsNoTracking().SingleAsync()).UsedTokensCurrentMonth);
        Assert.Equal(tokens, (await _db.StudioResourcePools.AsNoTracking().SingleAsync()).UsedTokens);
    }

    [Theory]
    [InlineData("success", 1, 50, true)]
    [InlineData("fallback", 2, 50, true)]
    [InlineData("error", 2, 0, false)]
    [InlineData("timeout", 2, 0, false)]
    [InlineData("blocked", 1, 0, false)]
    [InlineData("invalid", 2, 50, false)]
    [InlineData("twoImages", 2, 100, true)]
    public async Task One_hold_for_all_attempts_charges_only_images(string mode, int attempts, long tokens, bool success)
    {
        var seed = await Seed(fallback: true);
        var draft = await Queue(seed);
        var balances = new List<(long Studio, long Pool, bool Settled)>();
        _generate = _ =>
        {
            balances.Add((seed.Config.UsedTokensCurrentMonth, _db.StudioResourcePools.Single().UsedTokens, draft.ReservationSettled));
            if (_sent.Count == 1 && mode is "invalid" or "twoImages") return Response([1, 2, 3]);
            if (mode == "timeout") throw new TimeoutException();
            if (mode == "success" || (_sent.Count == 2 && success)) return Response(Png());
            return Response(null, mode == "blocked");
        };

        Assert.True(await Run());
        Assert.Equal(attempts, _sent.Count);
        Assert.Equal((4500L, 4500L, false), balances[0]);
        if (attempts == 2) Assert.Equal(mode is "invalid" or "twoImages" ? (4550L, 4550L, false) : balances[0], balances[1]);
        await Balance(tokens, success ? AiImageDraftStatus.Ready : AiImageDraftStatus.Failed, tokens > 0);
        Assert.Equal(attempts, await _db.AiUsageRecords.CountAsync());
        Assert.All(await _db.AiUsageRecords.ToListAsync(), r => Assert.Equal(AiImageModels.Feature(draft.PromptTemplate), r.Feature));
        Assert.Equal(0, (await _db.AiWorkflowRuns.SingleAsync()).ReservedTokens);
        Assert.Equal(attempts, await _db.AiAgentSteps.CountAsync());
        Assert.Equal(success ? 2 : 1, seed.Config.UsedImagesCurrentMonth);
        if (!success) { Assert.Null(_stored); return; }
        Assert.All(_sent, r =>
        {
            Assert.True(r.StrictAspect);
            Assert.Equal(2d / 3, r.AspectRatio);
            Assert.Equal("TextToImage", r.Tool);
            Assert.Equal(ImageReference.GuideFrameLabel, Assert.Single(r.References).Label);
        });
        Assert.Empty(draft.CheckResult!.BlockingErrors);
        Assert.Contains(draft.CheckResult.Warnings, w => w.PanelId == seed.Panel.Id && w.Code == "SLOT_DIVIDER_LINE");
        Assert.Contains(draft.CheckResult.Warnings, w => w.PanelId == seed.Panel.Id && w.Code == "SLOT_FRAME_MISMATCH");
        Assert.Equal(AssetRules.ComputeSha256(_stored!), draft.Sha256);
        Assert.Equal(draft.Sha256, (await _db.Assets.SingleAsync()).Sha256);
        using var bitmap = SKBitmap.Decode(_stored);
        Assert.Equal((1200, 1800), (bitmap.Width, bitmap.Height));
        Assert.Equal(SKColors.White, bitmap.GetPixel(10, 260));
        Assert.Equal(SKColors.Black, bitmap.GetPixel(50, 50));
        Assert.NotNull(JsonSerializer.Deserialize<CanvasTransform>(draft.CanvasTransformJson!));
    }

    private async Task<StageTask> Approve(PageSeed seed, bool panel = false, bool missing = false)
    {
        var pencil = await _db.PipelineStages.SingleAsync(s => s.Slug == "pencil");
        var task = StageTask.Create(seed.Series.Id, seed.Chapter.Id, pencil.Id, seed.Page.Id);
        task.AssignTo(Guid.NewGuid(), true);
        task.Start(true);
        var asset = Asset.Create(seed.Series.WorkspaceId, new string('a', 64), 100, "image/png");
        var art = AssetReference.Create(asset.Id, seed.Series.WorkspaceId, seed.Chapter.Id, seed.Page.Id,
            pencil.Id, 1, null, "p.png", seed.Artist, panel ? seed.Panel.Id : null);
        var submission = StageTaskSubmission.Create(task.Id, seed.Chapter.Id, seed.Artist, 1, [art.Id], true);
        task.Submit(submission.Id, false);
        _db.AddRange(asset, art, task, submission);
        await _db.SaveChangesAsync();
        if (!missing)
            _storage.Setup(s => s.OpenReadAsync(asset.StorageKey, It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => new MemoryStream(Png()));
        return task;
    }

    private async Task<BibleEntryRevision> Sheet(PageSeed seed, bool locked = true)
    {
        var bible = SeriesBible.Create(seed.Series.Id, seed.Series.WorkspaceId, "Bible");
        var url = "data:image/png;base64," + Convert.ToBase64String(Png());
        var entry = BibleEntry.Create(bible.Id, BibleEntryCategory.Character, "MAI", "Mai", "Mai", referenceImageUrl: url);
        var revision = entry.AddRevision("Initial", "{}", "rev", isInitialVersion: true);
        revision.SubmitConcept(seed.Artist, url, null);
        if (locked) revision.Lock(seed.Producer);
        var line = ScriptLine.Create(seed.Chapter.Id, 1, stageDirection: "Rain", kind: ScriptLineKind.Action);
        line.AssignToPanel(seed.Panel.Id);
        _db.AddRange(bible, entry, revision, line, ScriptLineBibleLink.Create(line.Id, entry.Id));
        await _db.SaveChangesAsync();
        return revision;
    }

    [Theory]
    [InlineData("SLOT_EMPTY", false)]
    [InlineData("SLOT_HAS_COLOR", true)]
    [InlineData("IMAGE_ASPECT_MISMATCH", false)]
    public async Task Rejected_image_is_ready_but_cannot_be_used(string code, bool composed)
    {
        var seed = await Seed("ink");
        await Approve(seed, panel: composed);
        await Sheet(seed);
        var draft = await Queue(seed);
        var raw = code == "IMAGE_ASPECT_MISMATCH" ? Png(400, 400) : Png(empty: code == "SLOT_EMPTY", color: true);
        _generate = _ => Response(raw);
        await Run();

        var sent = Assert.Single(_sent);
        Assert.Equal("LineArt", sent.Tool);
        Assert.Collection(sent.References,
            r => Assert.Equal(ImageReference.InputLabel, r.Label),
            r => Assert.Equal(ImageReference.GuideFrameLabel, r.Label),
            r => Assert.Contains("Mai", r.Label));
        using var aligned = SKBitmap.Decode(Convert.FromBase64String(sent.References[0].Base64));
        Assert.Equal((832, 1248), (aligned.Width, aligned.Height));
        await Balance(50, AiImageDraftStatus.Ready, true);
        var issue = Assert.Single(draft.CheckResult!.BlockingErrors);
        Assert.Equal(code, issue.Code);
        Assert.Equal(code == "IMAGE_ASPECT_MISMATCH" ? (Guid?)null : seed.Panel.Id, issue.PanelId);
        if (code == "IMAGE_ASPECT_MISMATCH")
        {
            Assert.Equal(raw, _stored);
            Assert.Null(draft.CanvasTransformJson);
        }
        else Assert.NotNull(draft.CanvasTransformJson);
        Assert.Throws<InvalidOperationException>(() => draft.MarkUsed(Guid.NewGuid(), seed.Artist));
    }

    [Theory]
    [InlineData("layout", "IMAGE_LAYOUT_CHANGED")]
    [InlineData("assignment", "IMAGE_ASSIGNMENT_CHANGED")]
    [InlineData("input", "IMAGE_INPUT_CHANGED")]
    [InlineData("sources", "IMAGE_INPUT_CHANGED")]
    [InlineData("sheet", ResultErrorCodes.AiSheetMissing)]
    [InlineData("canvas", "IMAGE_CANVAS_UNSUPPORTED")]
    [InlineData("disabled", ResultErrorCodes.AiDisabled)]
    [InlineData("level", ResultErrorCodes.AiDisabled)]
    [InlineData("stage", "IMAGE_STAGE_CHANGED")]
    [InlineData("snapshot", "IMAGE_SNAPSHOT_INVALID")]
    [InlineData("quota", ResultErrorCodes.AiTokensExhausted)]
    public async Task Rejects_changed_conditions_before_reservation(string change, string code)
    {
        var seed = await Seed("ink");
        var prior = await Approve(seed, panel: change == "sources");
        var revision = await Sheet(seed);
        var draft = await Queue(seed);
        switch (change)
        {
            case "layout": seed.Panel.UpdateBoundingBox("{}"); break;
            case "assignment": seed.Cell.Submit(Guid.NewGuid(), true); break;
            case "input": prior.Reopen(); break;
            case "sources": _db.Entry(draft).Property(d => d.InputSourceReferenceIdsJson).CurrentValue = "[]"; break;
            case "sheet": _db.Entry(revision).Property(r => r.ReviewStatus).CurrentValue = BibleRevisionStatus.Draft; break;
            case "canvas": (await _db.AiProviderCredentials.SingleAsync()).Update("New", null, null, "text", "gemini-nano-banana-2.1", true); break;
            case "disabled": seed.Series.SetAiEnabled(false); break;
            case "level": seed.Series.SetAiImageLevel(AiImageLevel.SuggestOnly); break;
            case "stage": _db.Entry(draft).Property(d => d.Tool).CurrentValue = AiImageTool.FlatColor; break;
            case "snapshot": _db.Entry(draft).Property(d => d.GeometrySnapshotJson).CurrentValue = "{}"; break;
            case "quota": (await _db.StudioResourcePools.SingleAsync()).TryReserveTokens(99_000); break;
        }
        await _db.SaveChangesAsync();
        await Run();
        Assert.Empty(_sent);
        Assert.Equal(code, draft.ErrorCode);
        if (change == "quota")
        {
            Assert.Equal(99_000, (await _db.StudioResourcePools.SingleAsync()).UsedTokens);
            Assert.False(draft.CountsTowardTryLimit);
            Assert.Equal(0, draft.ReservedTokens);
        }
        else await Balance(0, AiImageDraftStatus.Failed, false, held: false);
    }

    [Fact]
    public async Task Asset_written_concurrently_is_reused_and_storage_is_not_double_counted()
    {
        var seed = await Seed();
        var draft = await Queue(seed);
        Asset? other = null;
        _storage.Setup(s => s.SaveAsync(It.IsAny<string>(), It.IsAny<byte[]>(), It.IsAny<AssetObjectInfo?>(), It.IsAny<CancellationToken>()))
            .Returns(async (string _, byte[] bytes, AssetObjectInfo? _, CancellationToken ct) =>
            {
                other = Asset.Create(draft.WorkspaceId, AssetRules.ComputeSha256(bytes), bytes.Length, "image/png");
                _db.Add(other);
                (await _db.StudioWorkspaces.SingleAsync(ct)).TryReserveStorage(bytes.Length);
                await _db.SaveChangesAsync(ct);
            });
        await Run();
        await Balance(50, AiImageDraftStatus.Ready, true);
        Assert.NotNull(other);
        Assert.Equal(other.Id, draft.AssetId);
        Assert.Single(_db.Assets);
        Assert.Equal(other.SizeBytes, (await _db.StudioWorkspaces.SingleAsync()).UsedStorageBytes);
    }

    [Fact]
    public async Task Missing_approved_input_releases_the_whole_reservation()
    {
        var seed = await Seed("ink");
        await Approve(seed, missing: true);
        var draft = await Queue(seed);
        await Run();
        Assert.Empty(_sent);
        Assert.Equal("IMAGE_INPUT_UNREADABLE", draft.ErrorCode);
        await Balance(0, AiImageDraftStatus.Failed, false);
    }

    [Theory]
    [InlineData("storage", 50, "IMAGE_STORAGE_FAILED")]
    [InlineData("guide", 0, "AI_IMAGE_PROCESSING_FAILED")]
    [InlineData("provider", 0, "AI_IMAGE_PROCESSING_FAILED")]
    [InlineData("renderer", 50, "AI_IMAGE_PROCESSING_FAILED")]
    [InlineData("tooLarge", 50, "IMAGE_TOO_LARGE")]
    [InlineData("shutdown", 0, "AI_INTERRUPTED")]
    [InlineData("shutdownStorage", 50, "AI_INTERRUPTED")]
    public async Task Exceptions_always_finish_the_draft(string mode, long cost, string code)
    {
        var seed = await Seed();
        var draft = await Queue(seed);
        using var cancellation = new CancellationTokenSource();
        var frames = new Mock<IPageFrameRenderer>();
        if (mode == "guide")
            frames.Setup(r => r.RenderGuide(It.IsAny<PageGeometry>(), It.IsAny<PageCanvas>())).Throws(new InvalidImageException("private diagnostic"));
        if (mode == "tooLarge")
        {
            var real = new SkiaPageFrameRenderer();
            frames.Setup(r => r.RenderGuide(It.IsAny<PageGeometry>(), It.IsAny<PageCanvas>()))
                .Returns((PageGeometry g, PageCanvas canvas) => real.RenderGuide(g, canvas));
            frames.Setup(r => r.MatchesAspect(It.IsAny<byte[]>(), It.IsAny<CanvasTransform>())).Returns(true);
            frames.Setup(r => r.Enforce(It.IsAny<byte[]>(), It.IsAny<PageGeometry>(), It.IsAny<CanvasTransform>()))
                .Returns((new byte[AssetRules.MaxArtworkBytes + 1], Array.Empty<SlotStats>()));
        }
        if (mode == "renderer") _generate = _ => Response([0xff, 0xd8, 0xff]);
        if (mode == "provider") _generate = _ => throw new InvalidOperationException("private diagnostic");
        if (mode == "shutdown") _generate = _ => { cancellation.Cancel(); throw new OperationCanceledException(); };
        if (mode is "storage" or "shutdownStorage")
            _storage.Setup(s => s.SaveAsync(It.IsAny<string>(), It.IsAny<byte[]>(), It.IsAny<AssetObjectInfo?>(), It.IsAny<CancellationToken>()))
                .Returns(() =>
                {
                    if (mode == "storage") throw new IOException("private diagnostic");
                    cancellation.Cancel();
                    return Task.FromCanceled(cancellation.Token);
                });
        if (mode.StartsWith("shutdown"))
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Run(cancellation.Token));
        else
            await Run(frames: mode is "guide" or "tooLarge" ? frames.Object : null);
        await Balance(cost, AiImageDraftStatus.Failed, cost > 0);
        Assert.Equal(code, draft.ErrorCode);
        Assert.DoesNotContain("private diagnostic", draft.ErrorMessage);
        Assert.Empty(_db.Assets);
        Assert.Equal(0, (await _db.StudioWorkspaces.SingleAsync()).UsedStorageBytes);
        if (cost > 0)
        {
            var usage = await _db.AiUsageRecords.SingleAsync();
            Assert.Equal(50, usage.TotalTokens);
            Assert.Equal(AiUsageStatus.Failed, usage.Status);
        }
    }

    [Fact]
    public async Task Panel_ignores_unlocked_sheet_even_with_entry_image()
    {
        var seed = await Seed();
        var revision = await Sheet(seed, locked: false);
        var draft = AiImageDraft.Create(seed.Series.WorkspaceId, seed.Series.Id, seed.Chapter.Id, seed.Page.Id, seed.Panel.Id,
            seed.Stage.Id, AiImageTool.TextToImage, AiImageDraftPurpose.Draft, false, seed.Artist, null, "sketch", "panel",
            JsonSerializer.Serialize(new[] { revision.Id }), JsonSerializer.Serialize(new[] { revision.BibleEntryId }),
            null, null, "Gemini", "model");
        _db.Add(draft);
        await _db.SaveChangesAsync();
        await Run();
        Assert.Empty(Assert.Single(_sent).References);
        await Balance(50, AiImageDraftStatus.Ready, true);
    }

    [Fact]
    public async Task Model_sheet_lost_canon_fails_before_reservation()
    {
        var seed = await Seed();
        var revision = await Sheet(seed, locked: false);
        var draft = AiImageDraft.CreateForBibleEntry(seed.Series.WorkspaceId, seed.Series.Id, revision.BibleEntryId, seed.Artist, null,
            "sketch", "bible", JsonSerializer.Serialize(new[] { Guid.NewGuid(), revision.Id }),
            JsonSerializer.Serialize(new[] { revision.BibleEntryId }), null, "Gemini", "model");
        _db.Add(draft);
        await _db.SaveChangesAsync();
        await Run();
        Assert.Empty(_sent);
        Assert.Equal(ResultErrorCodes.AiSheetMissing, draft.ErrorCode);
        await Balance(0, AiImageDraftStatus.Failed, false, held: false);
    }

    [Fact]
    public async Task Patch_invalid_snapshot_fails_before_provider_and_releases_existing_hold()
    {
        var seed = await Seed();
        var patch = AiImageDraft.CreateForPatch(seed.Series.WorkspaceId, seed.Series.Id, seed.Chapter.Id, seed.Page.Id,
            seed.Stage.Id, Guid.NewGuid(), seed.Panel.Id, AiImageTool.TextToImage, seed.Artist, null, "test", "patch-text-to-image@1",
            "[]", "[]", null, null, "Gemini", "model", "{}", "hash");
        _db.Add(patch);
        await Hold(patch);
        await Run();
        Assert.Empty(_sent);
        Assert.Equal("IMAGE_SNAPSHOT_INVALID", patch.ErrorCode);
        await Balance(0, AiImageDraftStatus.Failed, false);
    }

    private async Task Hold(AiImageDraft draft)
    {
        var usage = new AiUsageService(_db, Mock.Of<ICurrentUserService>());
        Assert.True((await usage.TryStartRequestAsync(draft.WorkspaceId, 4500)).IsAvailable);
        draft.HoldReservation(4500);
        await _db.SaveChangesAsync();
    }

    [Fact]
    public async Task Sweep_respects_longest_chain_and_continues_after_an_individual_failure()
    {
        var seed = await Seed();
        var jobs = new List<AiImageDraft>();
        foreach (var age in new[] { 600, 600, 300 })
        {
            var job = AiImageDraft.CreateForPage(seed.Series.WorkspaceId, seed.Series.Id, seed.Chapter.Id, seed.Page.Id,
                seed.Stage.Id, AiImageTool.TextToImage, seed.Artist, null, "test", "page", "[]", "[]", null, null,
                "Gemini", "model", "{}", "hash");
            job.Start(null);
            _db.Add(job);
            _db.Entry(job).Property(j => j.StartedAt).CurrentValue = DateTime.UtcNow.AddSeconds(-age);
            await Hold(job);
            jobs.Add(job);
        }
        var mock = new Mock<IAiUsageService>();
        var actual = new AiUsageService(_db, Mock.Of<ICurrentUserService>());
        var releases = 0;
        mock.Setup(u => u.ReleaseReservedTokensAsync(seed.Series.WorkspaceId, 4500, It.IsAny<CancellationToken>(), It.IsAny<DateTime?>()))
            .Returns((Guid ws, long tokens, CancellationToken token, DateTime? reservedAt) =>
                ++releases == 1 ? Task.FromException(new IOException()) : actual.ReleaseReservedTokensAsync(ws, tokens, token, reservedAt));
        Assert.False(await Run(usage: mock.Object));
        Assert.Equal(2, releases);
        Assert.Equal(AiImageDraftStatus.Running, jobs[2].Status);
        Assert.False(jobs[2].ReservationSettled);
        Assert.Contains(jobs, j => j.ErrorCode == "AI_INTERRUPTED" && j.ReservationSettled && !j.CountsTowardTryLimit);
        Assert.Equal(9000, (await _db.StudioResourcePools.SingleAsync()).UsedTokens);
    }

    [Fact]
    public void Input_is_aligned_to_guide_and_reduced_without_changing_original()
    {
        var renderer = new SkiaPageFrameRenderer();
        var geometry = new PageGeometry(1200, 1800, new(1024, 1024), [new(Guid.NewGuid(), 1, 0.1, 0.1, 0.8, 0.8)]);
        var (_, transform) = renderer.RenderGuide(geometry, geometry.Canvas);
        using var bmp = new SKBitmap(1600, 2400, SKColorType.Rgba8888, SKAlphaType.Opaque);
        new Random(42).NextBytes(bmp.GetPixelSpan());
        bmp.Erase(SKColors.Red, new SKRectI(0, 0, 250, 250));
        using var png = bmp.Encode(SKEncodedImageFormat.Png, 100);
        var input = png.ToArray();
        Assert.True(input.Length > 8 * 1024 * 1024);
        var hash = AssetRules.ComputeSha256(input);
        var output = renderer.AlignInput(input, transform, 1024 * 1024);
        Assert.True(output.Length <= 1024 * 1024);
        Assert.Equal(hash, AssetRules.ComputeSha256(input));
        using var result = SKBitmap.Decode(output);
        Assert.Equal(result.Width, result.Height);
        Assert.True(result.Width < 1024);
        Assert.Equal(SKColors.White, result.GetPixel(result.Width / 10, 10));
        Assert.Equal(SKColors.Red, result.GetPixel(result.Width / 5, 10));
    }

    private sealed class RecordImagesConflictInterceptor : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData data,
            InterceptionResult<int> result, CancellationToken ct = default)
        {
            if (data.Context!.ChangeTracker.Entries<WorkspaceAiConfig>()
                .Any(e => e.State == EntityState.Modified && e.Property(c => c.UsedImagesCurrentMonth).IsModified))
                throw new DbUpdateConcurrencyException("xmin conflict");
            return ValueTask.FromResult(result);
        }
    }

    [Fact]
    public async Task Shutdown_DuringPrepare_LeavesDraftQueuedAndTryCountUnchanged()
    {
        var seed = await Seed();
        var draft = await Queue(seed);
        using var cts = new CancellationTokenSource();
        var mockUsage = new Mock<IAiUsageService>();
        mockUsage.Setup(u => u.CheckAvailabilityAsync(seed.Series.WorkspaceId, It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                cts.Cancel();
                return Task.FromException<AiAvailability>(new OperationCanceledException(cts.Token));
            });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Run(cts.Token, usage: mockUsage.Object));
        var stored = await _db.AiImageDrafts.AsNoTracking().SingleAsync();
        Assert.Equal(AiImageDraftStatus.Queued, stored.Status);
        Assert.True(stored.CountsTowardTryLimit);
        Assert.Null(stored.ErrorCode);
        Assert.Equal(0, stored.ReservedTokens);
        Assert.True(stored.ReservationSettled);
        Assert.Empty(_sent);
        Assert.Empty(await _db.AiWorkflowRuns.AsNoTracking().ToListAsync());
    }

    [Fact]
    public async Task DisabledTextToImage_BlocksPageDraft_ButAllowsModelSheet()
    {
        var seed = await Seed();
        _settings.DisabledImageTools.Add(AiImageTool.TextToImage);
        var bible = SeriesBible.Create(seed.Series.Id, seed.Series.WorkspaceId, "Bible");
        var entry = BibleEntry.Create(bible.Id, BibleEntryCategory.Character, "MAI", "Mai", "Mai");
        var revision = entry.AddRevision("Initial", "{}", "rev", isInitialVersion: true);
        var bibleDraft = AiImageDraft.CreateForBibleEntry(seed.Series.WorkspaceId, seed.Series.Id, entry.Id, seed.Artist,
            null, "sketch", "bible", JsonSerializer.Serialize(new[] { revision.Id }), "[]", null, "Gemini", "gemini-2.5-flash-image");
        _db.AddRange(bible, entry, revision, bibleDraft);
        await _db.SaveChangesAsync();

        Assert.True(await Run());
        Assert.Equal(AiImageDraftStatus.Ready, (await _db.AiImageDrafts.AsNoTracking().SingleAsync(d => d.Id == bibleDraft.Id)).Status);
        Assert.Single(_sent);

        var pageDraft = AiImageDraft.CreateForPage(seed.Series.WorkspaceId, seed.Series.Id, seed.Chapter.Id, seed.Page.Id,
            seed.Stage.Id, AiImageTool.TextToImage, seed.Artist, null, "test", "page", "[]", "[]", null, null,
            "Gemini", "gemini-2.5-flash-image", "{}", "hash");
        _db.AiImageDrafts.Add(pageDraft);
        await _db.SaveChangesAsync();

        Assert.True(await Run());
        var failedPage = await _db.AiImageDrafts.AsNoTracking().SingleAsync(d => d.Id == pageDraft.Id);
        Assert.Equal(AiImageDraftStatus.Failed, failedPage.Status);
        Assert.Equal("IMAGE_TOOL_DISABLED", failedPage.ErrorCode);
        Assert.Single(_sent);
        Assert.Equal(0, failedPage.ReservedTokens);
        Assert.False(failedPage.CountsTowardTryLimit);
    }

    [Fact]
    public async Task RecordImages_ConcurrencyConflict_DoesNotFailReadyDraft()
    {
        var db = new PanelForgeDbContext(new DbContextOptionsBuilder<PanelForgeDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .AddInterceptors(new RecordImagesConflictInterceptor())
            .Options);
        var seed = await PageSeed.CreateAsync(db);
        seed.Config.UseSharedTokenPool();
        seed.Config.SetMonthlyImageQuota(10);
        db.Add(StudioResourcePool.Create(seed.Producer, 0, 100_000));
        await db.SaveChangesAsync();

        var created = await new CreateAiPageDraftCommandHandler(db, new WorkspaceAuthorizationService(db),
            PageSeed.Keys(), _settings, _storage.Object).Handle(seed.Command, default);
        Assert.True(created.IsSuccess, created.ErrorMessage);

        var ok = await new ProcessNextAiImageDraftCommandHandler(db, new AiUsageService(db, Mock.Of<ICurrentUserService>()),
            PageSeed.Keys(), _client.Object, _storage.Object, _settings, new PassThroughUnitOfWork(), new WorkspaceAuthorizationService(db),
            new SkiaPageFrameRenderer(), new SkiaPageLetteringCompositor(),
            NullLogger<ProcessNextAiImageDraftCommandHandler>.Instance).Handle(new(), default);

        Assert.True(ok);
        var draft = await db.AiImageDrafts.AsNoTracking().SingleAsync();
        Assert.Equal(AiImageDraftStatus.Ready, draft.Status);
        Assert.True(draft.CountsTowardTryLimit);
        Assert.Equal(50, (await db.WorkspaceAiConfigs.AsNoTracking().SingleAsync()).UsedTokensCurrentMonth);
        Assert.Equal(50, (await db.StudioResourcePools.AsNoTracking().SingleAsync()).UsedTokens);
        Assert.NotNull((await db.Series.AsNoTracking().SingleAsync()).AiImageModel);
    }

    [Fact]
    public async Task IntermediateStep_CanceledRightAfterRecord_PersistsUsageLinkAndRecordsOnce()
    {
        var seed = await Seed(fallback: true);
        var draft = await Queue(seed);
        using var cancellation = new CancellationTokenSource();
        var realUsage = new AiUsageService(_db, Mock.Of<ICurrentUserService>());
        var mockUsage = new Mock<IAiUsageService>();
        mockUsage.Setup(u => u.CheckAvailabilityAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Returns((Guid ws, CancellationToken ct) => realUsage.CheckAvailabilityAsync(ws, ct));
        mockUsage.Setup(u => u.TryStartRequestAsync(It.IsAny<Guid>(), It.IsAny<long>(), It.IsAny<CancellationToken>()))
            .Returns((Guid ws, long tokens, CancellationToken ct) => realUsage.TryStartRequestAsync(ws, tokens, ct));
        mockUsage.Setup(u => u.ReleaseReservedTokensAsync(It.IsAny<Guid>(), It.IsAny<long>(), It.IsAny<CancellationToken>(), It.IsAny<DateTime?>()))
            .Returns((Guid ws, long tokens, CancellationToken ct, DateTime? r) => realUsage.ReleaseReservedTokensAsync(ws, tokens, ct, r));
        mockUsage.Setup(u => u.RecordAsync(It.IsAny<AiUsageEntry>(), It.IsAny<CancellationToken>()))
            .Returns(async (AiUsageEntry entry, CancellationToken ct) =>
            {
                var record = await realUsage.RecordAsync(entry, ct);
                if (!cancellation.IsCancellationRequested) cancellation.Cancel();
                return record;
            });
        _generate = _ =>
        {
            cancellation.Token.ThrowIfCancellationRequested();
            return Response(null);
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Run(cancellation.Token, usage: mockUsage.Object));
        await Balance(0, AiImageDraftStatus.Failed, false);
        var steps = await _db.AiAgentSteps.AsNoTracking().OrderBy(s => s.StepIndex).ToListAsync();
        var step1 = Assert.Single(steps, s => s.StepIndex == 1);
        Assert.NotNull(step1.UsageRecordId);
        var records = await _db.AiUsageRecords.AsNoTracking().ToListAsync();
        Assert.Equal(steps.Count, records.Count);
        Assert.Single(records, r => r.Id == step1.UsageRecordId);
    }
}
