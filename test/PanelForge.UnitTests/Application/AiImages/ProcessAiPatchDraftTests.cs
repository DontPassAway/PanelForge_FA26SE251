using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using PanelForge.AI.Contracts;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiAgents.Models;
using PanelForge.Application.Features.AiImages.Commands.CreateAiPatchDraft;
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

public sealed class ProcessAiPatchDraftTests
{
    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    private readonly Mock<IAiClient> _client = new();
    private readonly Mock<IAssetStorage> _storage = new();
    private readonly AiAgentSettings _settings = new();
    private readonly List<ImageGenRequest> _sent = [];
    private byte[]? _stored;
    private Func<ImageGenRequest, ImageGenResponse> _generate = _ => Response(Png(1184, 864));

    public ProcessAiPatchDraftTests()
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

    private static byte[] Png(int width, int height, bool empty = false, bool color = false)
    {
        using var bmp = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        bmp.Erase(SKColors.White);
        if (!empty)
            bmp.Erase(color ? SKColors.Red : SKColors.Black, new SKRectI(0, height / 3, width, height / 2));
        using var pixels = bmp.PeekPixels();
        using var encoded = pixels.Encode(SKEncodedImageFormat.Png, 100);
        return encoded.ToArray();
    }

    private static byte[] BaseTwoPanelPagePng()
    {
        using var bmp = new SKBitmap(1200, 1800, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        bmp.Erase(SKColors.White);
        // Panel 1: [50, 950) x [50, 650) with 2px black border and blue interior tint
        bmp.Erase(SKColors.Black, new SKRectI(50, 50, 950, 650));
        bmp.Erase(new SKColor(220, 220, 220), new SKRectI(52, 52, 948, 648));
        // Gutter / outside marker pixel + Panel 2 left blank white intentionally
        bmp.SetPixel(25, 25, new SKColor(17, 34, 51, 200));
        bmp.Erase(SKColors.Black, new SKRectI(50, 750, 950, 1350));
        bmp.Erase(SKColors.White, new SKRectI(52, 752, 948, 1348));
        using var pixels = bmp.PeekPixels();
        using var encoded = pixels.Encode(SKEncodedImageFormat.Png, 100);
        return encoded.ToArray();
    }

    private static byte[] RawRgba(byte[] png, int width, int height)
    {
        using var stream = new SKMemoryStream(png);
        using var codec = SKCodec.Create(stream);
        Assert.Equal((width, height), (codec.Info.Width, codec.Info.Height));
        var info = new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        Assert.Equal(SKCodecResult.Success, codec.GetPixels(info, out var pixels));
        return pixels;
    }

    private static ImageGenResponse Response(byte[]? bytes, bool blocked = false) =>
        new(bytes != null, bytes == null ? null : Convert.ToBase64String(bytes), "image/png", blocked,
            20, 30, DateTime.UtcNow, DateTime.UtcNow, bytes == null ? "PROVIDER_ERROR" : null, null);

    private Task<bool> Run(CancellationToken ct = default, IPageFrameRenderer? frames = null) =>
        new ProcessNextAiImageDraftCommandHandler(_db, new AiUsageService(_db, Mock.Of<ICurrentUserService>()),
            PageSeed.Keys(), _client.Object, _storage.Object, _settings, new PassThroughUnitOfWork(), new WorkspaceAuthorizationService(_db),
            frames ?? new SkiaPageFrameRenderer(), new SkiaPageLetteringCompositor(),
            NullLogger<ProcessNextAiImageDraftCommandHandler>.Instance).Handle(new(), ct);

    private async Task<(PageSeed Seed, Panel Panel2, AssetReference BaseRef, ChangeRequest Cr, byte[] BaseBytes)> SeedAsync(
        string slug = "pencil", bool fallback = false, bool addSheets = false)
    {
        var s = await PageSeed.CreateAsync(_db, slug);
        s.Config.UseSharedTokenPool();
        s.Config.SetMonthlyImageQuota(10);
        _db.Add(StudioResourcePool.Create(s.Producer, 0, 100_000));
        if (fallback)
        {
            var cred = await _db.AiProviderCredentials.SingleAsync();
            cred.Update("Image", null, null, "text", "gemini-2.5-flash-image", true, "second");
        }

        var panel2 = Panel.Create(s.Page.Id, 2, 2, """{"unit":"px","x":50,"y":750,"width":900,"height":600}""", "Sun");
        _db.Panels.Add(panel2);

        if (slug is "ink" or "color")
        {
            var priorSlug = slug == "ink" ? "pencil" : "ink";
            var priorStage = await _db.PipelineStages.SingleAsync(st =>
                st.PipelineDefinitionId == s.Stage.PipelineDefinitionId && st.Slug == priorSlug);
            var priorCell = StageTask.Create(s.Series.Id, s.Chapter.Id, priorStage.Id, s.Page.Id);
            priorCell.AssignTo(Guid.NewGuid(), true);
            priorCell.Start(true);
            var priorAsset = Asset.Create(s.Series.WorkspaceId, new string('e', 64), 100, "image/png");
            var priorArt = AssetReference.Create(priorAsset.Id, s.Series.WorkspaceId, s.Chapter.Id, s.Page.Id,
                priorStage.Id, 1, null, "prior.png", s.Artist);
            var sub = StageTaskSubmission.Create(priorCell.Id, s.Chapter.Id, s.Artist, 1, [priorArt.Id], autoApproved: true);
            priorCell.Submit(sub.Id, false);
            _db.AddRange(priorCell, priorAsset, priorArt, sub);
        }

        if (addSheets)
        {
            var bible = SeriesBible.Create(s.Series.Id, s.Series.WorkspaceId, "Bible");
            var url = "data:image/png;base64," + Convert.ToBase64String(Png(64, 64));
            var mai = BibleEntry.Create(bible.Id, BibleEntryCategory.Character, "MAI", "Mai", "Mai");
            var maiRev = mai.AddRevision("Initial", "{}", "rev1", isInitialVersion: true);
            maiRev.SubmitConcept(s.Artist, url, null);
            maiRev.Lock(s.Producer);
            var ken = BibleEntry.Create(bible.Id, BibleEntryCategory.Character, "KEN", "Ken", "Ken");
            _ = ken.AddRevision("Initial", "{}", "rev2", isInitialVersion: true); // unlocked on panel 2

            var l1 = ScriptLine.Create(s.Chapter.Id, 1, stageDirection: "Rain", kind: ScriptLineKind.Action);
            l1.AssignToPanel(s.Panel.Id);
            var l2 = ScriptLine.Create(s.Chapter.Id, 2, stageDirection: "Sun", kind: ScriptLineKind.Action);
            l2.AssignToPanel(panel2.Id);
            _db.AddRange(bible, mai, ken, l1, l2,
                ScriptLineBibleLink.Create(l1.Id, mai.Id),
                ScriptLineBibleLink.Create(l2.Id, ken.Id));
        }

        var baseBytes = BaseTwoPanelPagePng();
        var baseAsset = Asset.Create(s.Series.WorkspaceId, AssetRules.ComputeSha256(baseBytes), baseBytes.Length, "image/png");
        var baseRef = AssetReference.Create(baseAsset.Id, s.Series.WorkspaceId, s.Chapter.Id, s.Page.Id,
            s.Stage.Id, 1, null, "base.png", s.Artist);
        var cr = ChangeRequest.CreateForStageTask(s.Cell.Id, s.Chapter.Id, s.Artist, s.Producer,
            "Sửa biểu cảm", null, s.Panel.Id);
        _db.AddRange(baseAsset, baseRef, cr);
        await _db.SaveChangesAsync();
        _storage.Setup(st => st.OpenReadAsync(baseAsset.StorageKey, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new MemoryStream(baseBytes));
        return (s, panel2, baseRef, cr, baseBytes);
    }

    private async Task<AiImageDraft> QueueAsync(PageSeed s, ChangeRequest cr)
    {
        var res = await new CreateAiPatchDraftCommandHandler(_db, new WorkspaceAuthorizationService(_db),
            PageSeed.Keys(), _settings, _storage.Object)
            .Handle(new(s.Chapter.Id, s.Page.Id, cr.Id, s.Panel.Id, s.Artist), default);
        Assert.True(res.IsSuccess, res.ErrorMessage);
        return await _db.AiImageDrafts.SingleAsync(d => d.Id == res.Value!.Id);
    }

    private async Task AssertBalanceAsync(long tokens, AiImageDraftStatus status, bool counted)
    {
        var draft = await _db.AiImageDrafts.AsNoTracking().SingleAsync();
        Assert.Equal(status, draft.Status);
        Assert.Equal(counted, draft.CountsTowardTryLimit);
        Assert.True(draft.ReservationSettled);
        Assert.Equal(0, draft.TakeReservation());
        Assert.Equal(tokens, (await _db.WorkspaceAiConfigs.AsNoTracking().SingleAsync()).UsedTokensCurrentMonth);
        Assert.Equal(tokens, (await _db.StudioResourcePools.AsNoTracking().SingleAsync()).UsedTokens);
    }

    [Fact]
    public async Task RealRenderer_CropsBaseWithMargin_SendsOnlyCropAndPanelSheet_ZeroDiffOutsideInterior()
    {
        var (s, _, _, cr, baseBytes) = await SeedAsync("pencil", addSheets: true);
        var draft = await QueueAsync(s, cr);
        _generate = _ => Response(Png(1184, 864));

        Assert.True(await Run());

        var sent = Assert.Single(_sent);
        Assert.True(sent.StrictAspect);
        Assert.Equal("TextToImage", sent.Tool);
        Assert.Collection(sent.References,
            r => Assert.Equal(ImageReference.InputLabel, r.Label),
            r => Assert.Contains("Mai", r.Label));
        Assert.All(sent.References, r =>
        {
            Assert.NotEqual(ImageReference.GuideFrameLabel, r.Label);
            Assert.DoesNotContain("Ken", r.Label);
        });

        // Verify stored full-page PNG has 0 pixel difference outside Panel 1 interior [52, 948) x [52, 648)
        var before = RawRgba(baseBytes, 1200, 1800);
        var after = RawRgba(_stored!, 1200, 1800);
        for (var y = 0; y < 1800; y++)
        for (var x = 0; x < 1200; x++)
        {
            if (x is >= 52 and < 948 && y is >= 52 and < 648) continue;
            var offset = (y * 1200 + x) * 4;
            Assert.True(after.AsSpan(offset, 4).SequenceEqual(before.AsSpan(offset, 4)), $"Modified pixel at ({x},{y})");
        }

        await AssertBalanceAsync(50, AiImageDraftStatus.Ready, counted: true);
        Assert.Empty(draft.CheckResult!.BlockingErrors);
        Assert.NotNull(JsonSerializer.Deserialize<CanvasTransform>(draft.CanvasTransformJson!));
    }

    [Theory]
    [InlineData("pencil", true, false, "SLOT_EMPTY")]
    [InlineData("pencil", false, true, "SLOT_HAS_COLOR")]
    [InlineData("ink", false, true, "SLOT_HAS_COLOR")]
    [InlineData("color", false, true, null)]
    public async Task SlotChecks_EvaluateOnlyPatchedPanel_MonochromeMatchesTool(string slug, bool empty, bool color, string? expectedError)
    {
        var (s, _, _, cr, _) = await SeedAsync(slug);
        var draft = await QueueAsync(s, cr);
        _generate = _ => Response(Png(1184, 864, empty: empty, color: color));

        Assert.True(await Run());
        await AssertBalanceAsync(50, AiImageDraftStatus.Ready, counted: true);

        if (expectedError is null)
            Assert.Empty(draft.CheckResult!.BlockingErrors);
        else
        {
            var err = Assert.Single(draft.CheckResult!.BlockingErrors);
            Assert.Equal(expectedError, err.Code);
            Assert.Equal(s.Panel.Id, err.PanelId);
        }
    }

    [Fact]
    public async Task AspectMismatch_DoesNotPaste_StoresRawImage_BlocksUse_AndChargesRealTokens()
    {
        var (s, _, _, cr, _) = await SeedAsync("pencil");
        var draft = await QueueAsync(s, cr);
        var square = Png(500, 500);
        _generate = _ => Response(square);

        Assert.True(await Run());
        await AssertBalanceAsync(50, AiImageDraftStatus.Ready, counted: true);

        var err = Assert.Single(draft.CheckResult!.BlockingErrors);
        Assert.Equal("IMAGE_ASPECT_MISMATCH", err.Code);
        Assert.Null(draft.CanvasTransformJson);
        Assert.Equal(square, _stored);
        Assert.Throws<InvalidOperationException>(() => draft.MarkUsed(Guid.NewGuid(), s.Artist));
    }

    [Fact]
    public async Task OutsideDiffPixelsNonZero_FailsWithPatchOutsideChanged_AndChargesRealTokens()
    {
        var (s, _, _, cr, _) = await SeedAsync("pencil");
        var draft = await QueueAsync(s, cr);
        var real = new SkiaPageFrameRenderer();
        var mockFrames = new Mock<IPageFrameRenderer>();
        mockFrames.Setup(r => r.CropForPatch(It.IsAny<byte[]>(), It.IsAny<PageSlot>(), It.IsAny<PageGeometry>(), It.IsAny<IReadOnlyList<PageCanvas>>()))
            .Returns((byte[] b, PageSlot slot, PageGeometry g, IReadOnlyList<PageCanvas> c) => real.CropForPatch(b, slot, g, c));
        mockFrames.Setup(r => r.MatchesAspect(It.IsAny<byte[]>(), It.IsAny<CanvasTransform>())).Returns(true);
        mockFrames.Setup(r => r.Patch(It.IsAny<byte[]>(), It.IsAny<byte[]>(), It.IsAny<CanvasTransform>(), It.IsAny<PageSlot>(), It.IsAny<PageGeometry>()))
            .Returns((Png(1200, 1800), 4));

        Assert.True(await Run(frames: mockFrames.Object));
        Assert.Equal("PATCH_OUTSIDE_CHANGED", draft.ErrorCode);
        Assert.Null(_stored);
        await AssertBalanceAsync(50, AiImageDraftStatus.Failed, counted: true);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BaseChangedMidFlight_FailsWithPatchBaseChanged_AndChargesRealTokens(bool newerWholePage)
    {
        var (s, panel2, baseRef, cr, _) = await SeedAsync("pencil");
        var draft = await QueueAsync(s, cr);
        _generate = _ =>
        {
            System.Threading.Thread.Sleep(25);
            var newAsset = Asset.Create(s.Series.WorkspaceId, new string('9', 64), 100, "image/png");
            var newer = AssetReference.Create(newAsset.Id, s.Series.WorkspaceId, s.Chapter.Id, s.Page.Id,
                s.Stage.Id, newerWholePage ? 2 : 1, null, "newer.png", s.Artist, newerWholePage ? null : panel2.Id);
            _db.AddRange(newAsset, newer);
            _db.SaveChanges();
            return Response(Png(1184, 864));
        };

        Assert.True(await Run());
        Assert.Equal("PATCH_BASE_CHANGED", draft.ErrorCode);
        Assert.Null(_stored);
        await AssertBalanceAsync(50, AiImageDraftStatus.Failed, counted: true);
    }

    [Fact]
    public async Task ClosedChangeRequest_FailsBeforeProviderCall_AndReleasesReservation()
    {
        var (s, _, _, cr, _) = await SeedAsync("pencil");
        var draft = await QueueAsync(s, cr);
        cr.Resolve("Đã sửa tay");
        await _db.SaveChangesAsync();

        Assert.True(await Run());
        Assert.Empty(_sent);
        Assert.Equal(ResultErrorCodes.PatchChangeRequestClosed, draft.ErrorCode);
        await AssertBalanceAsync(0, AiImageDraftStatus.Failed, counted: false);
    }

    [Theory]
    [InlineData("fallback", 2, 50, AiImageDraftStatus.Ready, true)]
    [InlineData("error", 2, 0, AiImageDraftStatus.Failed, false)]
    [InlineData("timeout", 2, 0, AiImageDraftStatus.Failed, false)]
    public async Task ProviderErrorsAndFallback_SettleReservationOnce(string mode, int attempts, long tokens,
        AiImageDraftStatus status, bool counted)
    {
        var (s, _, _, cr, _) = await SeedAsync("pencil", fallback: true);
        var draft = await QueueAsync(s, cr);
        _generate = _ =>
        {
            if (mode == "timeout") throw new TimeoutException();
            if (mode == "fallback" && _sent.Count == 2) return Response(Png(1184, 864));
            return Response(null);
        };

        Assert.True(await Run());
        Assert.Equal(attempts, _sent.Count);
        Assert.Equal(attempts, await _db.AiUsageRecords.CountAsync());
        await AssertBalanceAsync(tokens, status, counted);
        if (mode == "fallback")
            Assert.Empty(draft.CheckResult!.BlockingErrors);
    }
}
