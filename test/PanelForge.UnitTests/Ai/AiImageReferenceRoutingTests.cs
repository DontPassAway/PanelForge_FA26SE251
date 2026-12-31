using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using PanelForge.AI.Contracts;
using PanelForge.AI.Gateway;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiImages.Commands.CreateAiImageDraft;
using PanelForge.Application.Features.AiImages.Commands.ProcessNextAiImageDraft;
using PanelForge.Application.Features.AiImages.Common;
using PanelForge.Application.Features.Consistency.Models;
using PanelForge.Domain.Entities.Ai;
using PanelForge.Domain.Entities.Assets;
using PanelForge.Domain.Entities.Bible;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Exports;
using PanelForge.Infrastructure.Persistence.Seeders;
using PanelForge.UnitTests.Common;
using Xunit;

namespace PanelForge.UnitTests.Ai;

/// <summary>
/// TASK-451: anchor panel liền trước cùng cảnh (cùng trang + cùng Bible Location), câu prompt "same scene" chỉ gửi khi có ảnh panel trước,
/// nhãn tham chiếu riêng theo loại (Character/Location/Prop) ở cả Gemini và OpenAI, thứ tự ưu tiên + trần (4/5/8), và trần Vision giữ nguyên 3.
/// </summary>
public sealed class AiImageReferenceRoutingTests
{
    private static readonly byte[] Png = MockImageGenerator.Png1x1;
    private static readonly string DataPng = "data:image/png;base64," + Convert.ToBase64String(Png);

    private sealed class CapturingHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<(HttpRequestMessage Req, string Body)> Calls { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
            Calls.Add((request, body));
            return respond(request);
        }
    }

    private static HttpResponseMessage JsonResponse(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static HttpResponseMessage GeminiOk() =>
        JsonResponse($$$"""{"candidates":[{"content":{"parts":[{"inlineData":{"mimeType":"image/png","data":"{{{Convert.ToBase64String(Png)}}}"}}]}}]}""");

    private static HttpResponseMessage OpenAiOk() =>
        JsonResponse($$$"""{"data":[{"b64_json":"{{{Convert.ToBase64String(Png)}}}"}]}""");

    private sealed record HarnessCtx(
        AiHarness H,
        Mock<IAssetStorage> Storage,
        SeriesBible Bible,
        Page Page1,
        Page Page2,
        Panel P1,
        Panel P2,
        Panel P3,
        Panel Page2P1,
        Guid StageId);

    private static async Task<HarnessCtx> SetupSceneAsync()
    {
        var h = await AiHarness.CreateAsync();
        await h.AcceptScriptAndLayoutAsync();

        var pipeline = PipelineDefinition.CreateDefaultMangaPipeline(AiDemoSeeder.WorkspaceId, AiDemoSeeder.SeriesId);
        h.Db.PipelineDefinitions.Add(pipeline);
        var chapter = await h.Db.Chapters.SingleAsync(x => x.Id == AiDemoSeeder.ChapterId);
        h.Db.Entry(chapter).Property(x => x.Status).CurrentValue = ChapterStatus.InProduction;
        await h.Db.SaveChangesAsync();

        // Xoá ImagePrompt và liên kết cũ để mỗi test chủ động gắn Location/Character/Prop rõ ràng
        h.Db.ContentRevisions.RemoveRange(await h.Db.ContentRevisions.Where(r => r.Kind == ContentRevisionKind.ImagePrompt).ToListAsync());
        h.Db.ScriptLineBibleLinks.RemoveRange(await h.Db.ScriptLineBibleLinks.ToListAsync());
        h.Db.ScriptLines.RemoveRange(await h.Db.ScriptLines.ToListAsync());
        h.Db.Panels.RemoveRange(await h.Db.Panels.ToListAsync());
        h.Db.Pages.RemoveRange(await h.Db.Pages.ToListAsync());
        await h.Db.SaveChangesAsync();

        var page1 = Page.CreateNew(AiDemoSeeder.ChapterId, 1, LayoutFormat.StandardPage, 1200, 1800, 300);
        var page2 = Page.CreateNew(AiDemoSeeder.ChapterId, 2, LayoutFormat.StandardPage, 1200, 1800, 300);
        var p1 = Panel.Create(page1.Id, 1, 1, """{"x":0,"y":0,"width":400,"height":400}""", "Cảnh mở đầu");
        var p2 = Panel.Create(page1.Id, 2, 2, """{"x":400,"y":0,"width":400,"height":400}""", "Cảnh tiếp theo");
        var p3 = Panel.Create(page1.Id, 3, 3, """{"x":800,"y":0,"width":400,"height":400}""", "Cảnh thứ ba");
        var page2P1 = Panel.Create(page2.Id, 1, 1, """{"x":0,"y":0,"width":400,"height":400}""", "Đầu trang hai");
        h.Db.Pages.AddRange(page1, page2);
        h.Db.Panels.AddRange(p1, p2, p3, page2P1);
        await h.Db.SaveChangesAsync();

        var stage = (await AiImageDraftRules.EditorTargetStageAsync(h.Db, AiDemoSeeder.SeriesId, default))!;
        var lot = StageTaskLot.Create(AiDemoSeeder.SeriesId, AiDemoSeeder.ChapterId, stage.Id, AiHarness.Artist,
            WorkspaceRole.Artist, AiHarness.Producer, "Vẽ", null);
        h.Db.StageTaskLots.Add(lot);
        foreach (var pg in new[] { page1, page2 })
        {
            var cell = StageTask.Create(AiDemoSeeder.SeriesId, AiDemoSeeder.ChapterId, stage.Id, pg.Id);
            cell.AssignTo(lot.Id, prerequisitesApproved: true);
            cell.Start(prerequisitesApproved: true);
            h.Db.StageTasks.Add(cell);
        }
        await h.Db.SaveChangesAsync();

        var bible = await h.Db.SeriesBibles.SingleAsync(b => b.SeriesId == AiDemoSeeder.SeriesId);
        var storage = new Mock<IAssetStorage>();
        storage.Setup(s => s.OpenReadAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new MemoryStream(Png));

        return new HarnessCtx(h, storage, bible, page1, page2, p1, p2, p3, page2P1, stage.Id);
    }

    private static async Task<(BibleEntry Entry, BibleEntryRevision Revision)> AddCanonEntryAsync(
        HarnessCtx c, BibleEntryCategory category, string name, bool withImage = true)
    {
        var entry = BibleEntry.Create(c.Bible.Id, category, name.ToUpperInvariant(), name, $"Mô tả {name}");
        var rev = entry.AddRevision("Bản đầu", "{}", $"hash-{Guid.NewGuid():N}", isInitialVersion: true);
        if (withImage) rev.SubmitConcept(AiHarness.Artist, DataPng, null);
        rev.Lock(AiHarness.Editor);
        c.H.Db.BibleEntries.Add(entry);
        c.H.Db.BibleEntryRevisions.Add(rev);
        await c.H.Db.SaveChangesAsync();
        return (entry, rev);
    }

    private static async Task LinkEntryToPanelAsync(HarnessCtx c, Panel panel, BibleEntry entry, int lineOrder)
    {
        var line = ScriptLine.Create(AiDemoSeeder.ChapterId, lineOrder, stageDirection: $"Nhắc tới {entry.Name}", kind: ScriptLineKind.Action);
        line.AssignToPanel(panel.Id);
        c.H.Db.ScriptLines.Add(line);
        c.H.Db.ScriptLineBibleLinks.Add(ScriptLineBibleLink.Create(line.Id, entry.Id, entry.Name));
        await c.H.Db.SaveChangesAsync();
    }

    private static async Task<AssetReference> AddApprovedArtworkAsync(HarnessCtx c, Page page, Panel panel, bool approved = true)
    {
        var pencil = await c.H.Db.PipelineStages.SingleAsync(s => s.Slug == "pencil");
        var asset = Asset.Create(AiDemoSeeder.WorkspaceId, Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N"), Png.Length, "image/png");
        var art = AssetReference.Create(asset.Id, AiDemoSeeder.WorkspaceId, AiDemoSeeder.ChapterId, page.Id,
            pencil.Id, 1, null, $"p-{panel.PanelNumber}.png", AiHarness.Artist, panel.Id);
        c.H.Db.Assets.Add(asset);
        c.H.Db.AssetReferences.Add(art);

        var existingTask = await c.H.Db.StageTasks.FirstOrDefaultAsync(
            t => t.ChapterId == AiDemoSeeder.ChapterId && t.PageId == page.Id && t.PipelineStageId == pencil.Id);
        if (existingTask is null)
        {
            var task = StageTask.Create(AiDemoSeeder.SeriesId, AiDemoSeeder.ChapterId, pencil.Id, page.Id);
            task.AssignTo(Guid.NewGuid(), prerequisitesApproved: true);
            task.Start(prerequisitesApproved: true);
            if (approved)
            {
                var sub = StageTaskSubmission.Create(task.Id, AiDemoSeeder.ChapterId, AiHarness.Artist, 1, [art.Id], true);
                task.Submit(sub.Id, isApprovalGate: false);
                c.H.Db.StageTaskSubmissions.Add(sub);
            }
            c.H.Db.StageTasks.Add(task);
        }
        await c.H.Db.SaveChangesAsync();
        return art;
    }

    private static async Task UseImageModelAsync(HarnessCtx c, string provider, string model, string? fallback = null)
    {
        var cred = AiProviderCredential.Create("Ảnh", provider, null, "enc", "text-model", model, fallback);
        c.H.Db.AiProviderCredentials.Add(cred);
        c.H.Db.AiRoutes.RemoveRange(c.H.Db.AiRoutes.Where(r => r.Capability == AiCapability.Image));
        c.H.Db.AiRoutes.Add(AiRoute.Create(AiCapability.Image, cred.Id, null, null, DateTime.UtcNow));
        await c.H.Db.SaveChangesAsync();
        c.H.KeyProtector.Setup(p => p.Unprotect(It.IsAny<string>())).Returns("image-key");
    }

    private static Task<bool> ProcessOneAsync(HarnessCtx c) =>
        new ProcessNextAiImageDraftCommandHandler(c.H.Db, c.H.Usage.Object, c.H.KeyProtector.Object, c.H.AiClient.Object,
            c.Storage.Object, c.H.Settings, new PassThroughUnitOfWork(), c.H.Auth, new SkiaPageFrameRenderer(),
            new SkiaPageLetteringCompositor(), NullLogger<ProcessNextAiImageDraftCommandHandler>.Instance)
            .Handle(new ProcessNextAiImageDraftCommand(), default);

    // ── 1. Anchor cùng cảnh: cùng trang + cùng Bible Location ──

    [Fact]
    public async Task PreviousPanelArtwork_SamePageAndSameLocation_ReturnsApprovedArtwork()
    {
        var c = await SetupSceneAsync();
        var (loc, _) = await AddCanonEntryAsync(c, BibleEntryCategory.Location, "Tiệm đồng hồ");
        await LinkEntryToPanelAsync(c, c.P1, loc, 1);
        await LinkEntryToPanelAsync(c, c.P2, loc, 2);
        var prevArt = await AddApprovedArtworkAsync(c, c.Page1, c.P1);

        var found = await AiImageDraftRules.PreviousPanelArtworkAsync(c.H.Db, AiDemoSeeder.ChapterId, c.P2, c.Page1, default);

        found.Should().NotBeNull();
        found!.Id.Should().Be(prevArt.Id);
    }

    [Fact]
    public async Task PreviousPanelArtwork_SamePageAndSameLocationViaImagePrompt_ReturnsApprovedArtwork()
    {
        var c = await SetupSceneAsync();
        var (loc, _) = await AddCanonEntryAsync(c, BibleEntryCategory.Location, "Sân thượng");
        var promptSet = new ArtistPromptSet(AiProtocol.SchemaVersion, Guid.NewGuid(), AiDemoSeeder.ChapterId, Guid.NewGuid(),
        [
            new ArtistPanelPrompt(c.P1.Id, 1, 1, "Khung 1", [loc.Id], null),
            new ArtistPanelPrompt(c.P2.Id, 1, 2, "Khung 2", [loc.Id], null)
        ], null);
        c.H.Db.ContentRevisions.Add(ContentRevision.Create(AiDemoSeeder.ChapterId, ContentRevisionKind.ImagePrompt, 1,
            "Prompt", AiJson.Serialize(promptSet), "hash-ip", null, null));
        await c.H.Db.SaveChangesAsync();
        var prevArt = await AddApprovedArtworkAsync(c, c.Page1, c.P1);

        var found = await AiImageDraftRules.PreviousPanelArtworkAsync(c.H.Db, AiDemoSeeder.ChapterId, c.P2, c.Page1, default);

        found.Should().NotBeNull();
        found!.Id.Should().Be(prevArt.Id);
    }

    [Fact]
    public async Task PreviousPanelArtwork_DifferentLocationOnSamePage_ReturnsNull()
    {
        var c = await SetupSceneAsync();
        var (locA, _) = await AddCanonEntryAsync(c, BibleEntryCategory.Location, "Tiệm đồng hồ");
        var (locB, _) = await AddCanonEntryAsync(c, BibleEntryCategory.Location, "Nhà ga");
        await LinkEntryToPanelAsync(c, c.P1, locA, 1);
        await LinkEntryToPanelAsync(c, c.P2, locB, 2);
        await AddApprovedArtworkAsync(c, c.Page1, c.P1);

        var found = await AiImageDraftRules.PreviousPanelArtworkAsync(c.H.Db, AiDemoSeeder.ChapterId, c.P2, c.Page1, default);

        found.Should().BeNull("khác địa điểm Bible không được coi là cùng cảnh");
    }

    [Fact]
    public async Task PreviousPanelArtwork_DifferentPageEvenWithSameLocation_ReturnsNull()
    {
        var c = await SetupSceneAsync();
        var (loc, _) = await AddCanonEntryAsync(c, BibleEntryCategory.Location, "Tiệm đồng hồ");
        await LinkEntryToPanelAsync(c, c.P3, loc, 1);
        await LinkEntryToPanelAsync(c, c.Page2P1, loc, 2);
        await AddApprovedArtworkAsync(c, c.Page1, c.P3);

        var found = await AiImageDraftRules.PreviousPanelArtworkAsync(c.H.Db, AiDemoSeeder.ChapterId, c.Page2P1, c.Page2, default);

        found.Should().BeNull("không lùi sang trang trước dù cùng Location");
    }

    [Fact]
    public async Task PreviousPanelArtwork_NoLocationAttached_EvenWithSharedCharacter_ReturnsNull()
    {
        var c = await SetupSceneAsync();
        var (chr, _) = await AddCanonEntryAsync(c, BibleEntryCategory.Character, "Mai");
        await LinkEntryToPanelAsync(c, c.P1, chr, 1);
        await LinkEntryToPanelAsync(c, c.P2, chr, 2);
        await AddApprovedArtworkAsync(c, c.Page1, c.P1);

        var found = await AiImageDraftRules.PreviousPanelArtworkAsync(c.H.Db, AiDemoSeeder.ChapterId, c.P2, c.Page1, default);

        found.Should().BeNull("chỉ chung nhân vật, không gắn Bible Location thì không tính cùng cảnh");
    }

    [Fact]
    public async Task PreviousPanelArtwork_NonAdjacentSameLocation_ReturnsNull()
    {
        var c = await SetupSceneAsync();
        var (locA, _) = await AddCanonEntryAsync(c, BibleEntryCategory.Location, "Tiệm đồng hồ");
        var (locB, _) = await AddCanonEntryAsync(c, BibleEntryCategory.Location, "Con hẻm");
        await LinkEntryToPanelAsync(c, c.P1, locA, 1);
        await LinkEntryToPanelAsync(c, c.P2, locB, 2);
        await LinkEntryToPanelAsync(c, c.P3, locA, 3);
        await AddApprovedArtworkAsync(c, c.Page1, c.P1);

        var found = await AiImageDraftRules.PreviousPanelArtworkAsync(c.H.Db, AiDemoSeeder.ChapterId, c.P3, c.Page1, default);

        found.Should().BeNull("chỉ xét panel liền trước (P2), không nhảy cóc về P1");
    }

    [Fact]
    public async Task PreviousPanelArtwork_UnapprovedStage_ReturnsNull()
    {
        var c = await SetupSceneAsync();
        var (loc, _) = await AddCanonEntryAsync(c, BibleEntryCategory.Location, "Tiệm đồng hồ");
        await LinkEntryToPanelAsync(c, c.P1, loc, 1);
        await LinkEntryToPanelAsync(c, c.P2, loc, 2);
        await AddApprovedArtworkAsync(c, c.Page1, c.P1, approved: false);

        var found = await AiImageDraftRules.PreviousPanelArtworkAsync(c.H.Db, AiDemoSeeder.ChapterId, c.P2, c.Page1, default);

        found.Should().BeNull("ảnh chưa duyệt không bao giờ làm anchor (BR-06)");
    }

    // ── 2. Prompt "same scene" & nháp cũ đã lưu PreviousPanelAssetReferenceId ──

    [Fact]
    public void BuildEditable_AndStrip_IncludeSameSceneOnlyWhenPreviousPanelSent()
    {
        var withoutPrev = AiImageDraftRules.BuildEditable(AiImageTool.TextToImage, false, null, "Cảnh mưa", [], null, hasPreviousPanel: false);
        var withPrev = AiImageDraftRules.BuildEditable(AiImageTool.TextToImage, false, null, "Cảnh mưa", [], null, hasPreviousPanel: true);

        withoutPrev.Should().NotContain("same scene");
        withPrev.Should().Contain("same scene").And.Contain(AiImageDraftRules.PreviousPanelLine);

        var locked = AiImageDraftRules.LockedConstraints(AiImageTool.TextToImage, false, false);
        var full = AiImageDraftRules.Compose(withPrev, locked);
        var stripped = AiImageDraftRules.WithoutPreviousPanelInstruction(full);

        stripped.Should().NotContain("same scene");
        stripped.Should().Contain("Scene: Cảnh mưa").And.EndWith(locked);
    }

    [Fact]
    public async Task CreateDraft_UsePreviousPanel_SucceedsWithSameSceneOnlyWhenSamePageAndSameLocation()
    {
        var c = await SetupSceneAsync();
        await UseImageModelAsync(c, ImageProviders.Gemini, "gemini-nano-banana-2.1");
        var (loc, _) = await AddCanonEntryAsync(c, BibleEntryCategory.Location, "Tiệm đồng hồ");
        await LinkEntryToPanelAsync(c, c.P1, loc, 1);
        var prevArt = await AddApprovedArtworkAsync(c, c.Page1, c.P1);
        var handler = new CreateAiImageDraftCommandHandler(c.H.Db, c.H.Auth, c.H.Settings, c.H.KeyProtector.Object);

        // P2 chưa gắn Location -> UsePreviousPanel = true bị từ chối; UsePreviousPanel = false không có "same scene"
        var rejected = await handler.Handle(new CreateAiImageDraftCommand(AiDemoSeeder.SeriesId, c.P2.Id, AiHarness.Artist,
            AiImageDraftPurpose.Reference, false, "vẽ tiếp", UsePreviousPanel: true), default);
        rejected.ErrorCode.Should().Be(PanelForge.Application.Common.ResultErrorCodes.Validation);

        var withoutPrev = await handler.Handle(new CreateAiImageDraftCommand(AiDemoSeeder.SeriesId, c.P2.Id, AiHarness.Artist,
            AiImageDraftPurpose.Reference, false, "vẽ tiếp", UsePreviousPanel: false), default);
        withoutPrev.IsSuccess.Should().BeTrue(withoutPrev.ErrorMessage);
        withoutPrev.Value!.PreviousPanelAssetReferenceId.Should().BeNull();
        withoutPrev.Value.Prompt.Should().NotContain("same scene");

        // Gắn cùng Location cho P2 -> UsePreviousPanel = true thành công và có "same scene"
        await LinkEntryToPanelAsync(c, c.P2, loc, 2);
        var withPrev = await handler.Handle(new CreateAiImageDraftCommand(AiDemoSeeder.SeriesId, c.P2.Id, AiHarness.Artist,
            AiImageDraftPurpose.Reference, false, "vẽ tiếp", UsePreviousPanel: true), default);
        withPrev.IsSuccess.Should().BeTrue(withPrev.ErrorMessage);
        withPrev.Value!.PreviousPanelAssetReferenceId.Should().Be(prevArt.Id);
        withPrev.Value.Prompt.Should().Contain("same scene");
    }

    [Fact]
    public async Task Worker_LegacyQueuedDraft_RunsSafelyWhenPreviousPanelMissing_AndStripsSameScene()
    {
        var c = await SetupSceneAsync();
        await UseImageModelAsync(c, ImageProviders.Gemini, "gemini-nano-banana-2.1");
        var missingPrevId = Guid.NewGuid();
        var promptWithSameScene = AiImageDraftRules.Compose(
            AiImageDraftRules.BuildEditable(AiImageTool.TextToImage, false, null, "Cảnh mưa", [], null, hasPreviousPanel: true),
            AiImageDraftRules.LockedConstraints(AiImageTool.TextToImage, false, false));

        var legacyDraft = AiImageDraft.Create(AiDemoSeeder.WorkspaceId, AiDemoSeeder.SeriesId, AiDemoSeeder.ChapterId,
            c.Page1.Id, c.P2.Id, c.StageId, AiImageTool.TextToImage, AiImageDraftPurpose.Draft, false, AiHarness.Artist,
            null, promptWithSameScene, AiImageDraftRules.Template(AiImageTool.TextToImage, AiImageDraftRules.ImageMedium.Finished),
            "[]", "[]", null, null, ImageProviders.Gemini, "gemini-nano-banana-2.1", previousPanelAssetReferenceId: missingPrevId);
        c.H.Db.AiImageDrafts.Add(legacyDraft);
        await c.H.Db.SaveChangesAsync();

        var sent = new List<ImageGenRequest>();
        c.H.AiClient.Setup(x => x.GenerateImageAsync(It.IsAny<ImageGenRequest>(), It.IsAny<CancellationToken>()))
            .Callback((ImageGenRequest r, CancellationToken _) => sent.Add(r))
            .Returns((ImageGenRequest r, CancellationToken ct) => new MockImageGenerator().GenerateAsync(r, ct));

        (await ProcessOneAsync(c)).Should().BeTrue();

        var done = await c.H.Db.AiImageDrafts.AsNoTracking().SingleAsync(d => d.Id == legacyDraft.Id);
        done.Status.Should().Be(AiImageDraftStatus.Ready, done.ErrorMessage);
        sent.Should().ContainSingle();
        sent[0].References.Should().NotContain(r => r.Label == ImageReference.PreviousPanelLabel);
        sent[0].Prompt.Should().NotContain("same scene");
    }

    [Fact]
    public async Task RegeneratingLegacyParentWithPreviousPanel_WhenNotSameScene_SucceedsWithoutSameScene()
    {
        var c = await SetupSceneAsync();
        await UseImageModelAsync(c, ImageProviders.Gemini, "gemini-nano-banana-2.1");
        var prevArt = await AddApprovedArtworkAsync(c, c.Page1, c.P1);
        var oldPrompt = AiImageDraftRules.Compose(
            AiImageDraftRules.BuildEditable(AiImageTool.TextToImage, false, null, "Cảnh cũ", [], null, hasPreviousPanel: true),
            AiImageDraftRules.LockedConstraints(AiImageTool.TextToImage, false, false));
        var asset = Asset.Create(AiDemoSeeder.WorkspaceId, new string('b', 64), Png.Length, "image/png");
        c.H.Db.Assets.Add(asset);
        var parent = AiImageDraft.Create(AiDemoSeeder.WorkspaceId, AiDemoSeeder.SeriesId, AiDemoSeeder.ChapterId,
            c.Page1.Id, c.P2.Id, c.StageId, AiImageTool.TextToImage, AiImageDraftPurpose.Draft, false, AiHarness.Artist,
            null, oldPrompt, "text-to-image@2-finished+edited", "[]", "[]", null, null,
            ImageProviders.Gemini, "gemini-nano-banana-2.1", previousPanelAssetReferenceId: prevArt.Id);
        parent.Start(null);
        parent.MarkReady(asset.Id, asset.Sha256, ImageProviders.Gemini, "gemini-nano-banana-2.1");
        c.H.Db.AiImageDrafts.Add(parent);
        await c.H.Db.SaveChangesAsync();

        var handler = new CreateAiImageDraftCommandHandler(c.H.Db, c.H.Auth, c.H.Settings, c.H.KeyProtector.Object);
        var child = await handler.Handle(new CreateAiImageDraftCommand(AiDemoSeeder.SeriesId, c.P2.Id, AiHarness.Artist,
            AiImageDraftPurpose.Draft, false, "thêm gió", ParentDraftId: parent.Id), default);

        child.IsSuccess.Should().BeTrue(child.ErrorMessage);
        child.Value!.PreviousPanelAssetReferenceId.Should().BeNull("P1 và P2 không có Bible Location chung");
        child.Value.Prompt.Should().NotContain("same scene");
    }

    // ── 3 & 4 & 5. Thứ tự gửi ảnh, ưu tiên Prop > panel trước, và trần model 4 / 8 + trần luật 5 ──

    private async Task<AiImageDraft> QueuePanelDraftAsync(
        HarnessCtx c,
        string model,
        IReadOnlyList<(BibleEntry Entry, BibleEntryRevision Rev)> sheetsInStoredOrder,
        Guid? inputRefId = null,
        Guid? parentDraftId = null,
        Guid? previousPanelRefId = null)
    {
        var prompt = AiImageDraftRules.Compose(
            AiImageDraftRules.BuildEditable(AiImageTool.TextToImage, false, null, "Cảnh kiểm thử", [], null, previousPanelRefId is not null),
            AiImageDraftRules.LockedConstraints(AiImageTool.TextToImage, false, sheetsInStoredOrder.Count > 0));
        var template = AiImageDraftRules.Template(AiImageTool.TextToImage, AiImageDraftRules.ImageMedium.Finished)
            + (parentDraftId is not null ? AiImageDraftRules.ParentImageSuffix : "");

        var draft = AiImageDraft.Create(
            AiDemoSeeder.WorkspaceId, AiDemoSeeder.SeriesId, AiDemoSeeder.ChapterId, c.Page1.Id, c.P2.Id, c.StageId,
            AiImageTool.TextToImage, AiImageDraftPurpose.Draft, false, AiHarness.Artist, null, prompt, template,
            JsonSerializer.Serialize(sheetsInStoredOrder.Select(x => x.Rev.Id)),
            JsonSerializer.Serialize(sheetsInStoredOrder.Select(x => x.Entry.Id)),
            inputRefId, parentDraftId, ImageProviders.Gemini, model, previousPanelRefId);
        c.H.Db.AiImageDrafts.Add(draft);
        await c.H.Db.SaveChangesAsync();
        return draft;
    }

    private static async Task<AiImageDraft> AddReadyParentDraftAsync(HarnessCtx c, string model)
    {
        var asset = Asset.Create(AiDemoSeeder.WorkspaceId, Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N"), Png.Length, "image/png");
        c.H.Db.Assets.Add(asset);
        var parent = AiImageDraft.Create(AiDemoSeeder.WorkspaceId, AiDemoSeeder.SeriesId, AiDemoSeeder.ChapterId,
            c.Page1.Id, c.P2.Id, c.StageId, AiImageTool.TextToImage, AiImageDraftPurpose.Draft, false, AiHarness.Artist,
            null, "prompt cha", "text-to-image@2-finished", "[]", "[]", null, null, ImageProviders.Gemini, model);
        parent.Start(null);
        parent.MarkReady(asset.Id, asset.Sha256, ImageProviders.Gemini, model);
        c.H.Db.AiImageDrafts.Add(parent);
        await c.H.Db.SaveChangesAsync();
        return parent;
    }

    [Fact]
    public async Task Worker_ModelCap8_SendsInputParentCharacterLocationPropPreviousPanel_InExactOrderWithCategories()
    {
        var c = await SetupSceneAsync();
        const string model = "gemini-nano-banana-2.1";
        await UseImageModelAsync(c, ImageProviders.Gemini, model);

        var inputRef = await AddApprovedArtworkAsync(c, c.Page1, c.P2);
        var parentDraft = await AddReadyParentDraftAsync(c, model);
        var prevRef = await AddApprovedArtworkAsync(c, c.Page1, c.P1);

        var prop = await AddCanonEntryAsync(c, BibleEntryCategory.Prop, "Đồng hồ bỏ túi");
        var loc = await AddCanonEntryAsync(c, BibleEntryCategory.Location, "Tiệm đồng hồ");
        var chr1 = await AddCanonEntryAsync(c, BibleEntryCategory.Character, "An");
        var chr2 = await AddCanonEntryAsync(c, BibleEntryCategory.Character, "Bà Lan");
        var chr3 = await AddCanonEntryAsync(c, BibleEntryCategory.Character, "Kiên");

        // Cố tình lưu ngược thứ tự (Prop → Location → Character) để kiểm worker vẫn sắp lại đúng thứ tự
        await QueuePanelDraftAsync(c, model, [prop, loc, chr1, chr2, chr3], inputRef.Id, parentDraft.Id, prevRef.Id);

        var sent = new List<ImageGenRequest>();
        c.H.AiClient.Setup(x => x.GenerateImageAsync(It.IsAny<ImageGenRequest>(), It.IsAny<CancellationToken>()))
            .Callback((ImageGenRequest r, CancellationToken _) => sent.Add(r))
            .Returns((ImageGenRequest r, CancellationToken ct) => new MockImageGenerator().GenerateAsync(r, ct));

        (await ProcessOneAsync(c)).Should().BeTrue();

        var req = sent.Should().ContainSingle().Subject;
        req.References.Should().HaveCount(8);
        req.References.Select(r => r.Label).Should().Equal(
            ImageReference.InputLabel,
            ImageReference.ParentDraftLabel,
            "An", "Bà Lan", "Kiên",
            "Tiệm đồng hồ",
            "Đồng hồ bỏ túi",
            ImageReference.PreviousPanelLabel);
        req.References.Skip(2).Take(5).Select(r => r.Category).Should().Equal(
            ImageReference.CategoryCharacter,
            ImageReference.CategoryCharacter,
            ImageReference.CategoryCharacter,
            ImageReference.CategoryLocation,
            ImageReference.CategoryProp);
        req.Prompt.Should().Contain("same scene");
    }

    [Fact]
    public async Task Worker_ModelCap8_RuleCap5_CapsBibleSheetsAtFive()
    {
        var c = await SetupSceneAsync();
        const string model = "gemini-nano-banana-2.1";
        await UseImageModelAsync(c, ImageProviders.Gemini, model);

        var chr1 = await AddCanonEntryAsync(c, BibleEntryCategory.Character, "An");
        var chr2 = await AddCanonEntryAsync(c, BibleEntryCategory.Character, "Bình");
        var chr3 = await AddCanonEntryAsync(c, BibleEntryCategory.Character, "Chi");
        var chr4 = await AddCanonEntryAsync(c, BibleEntryCategory.Character, "Dũng");
        var loc = await AddCanonEntryAsync(c, BibleEntryCategory.Location, "Tiệm đồng hồ");
        var prop = await AddCanonEntryAsync(c, BibleEntryCategory.Prop, "Chiếc ô");

        await QueuePanelDraftAsync(c, model, [prop, loc, chr1, chr2, chr3, chr4]);

        var sent = new List<ImageGenRequest>();
        c.H.AiClient.Setup(x => x.GenerateImageAsync(It.IsAny<ImageGenRequest>(), It.IsAny<CancellationToken>()))
            .Callback((ImageGenRequest r, CancellationToken _) => sent.Add(r))
            .Returns((ImageGenRequest r, CancellationToken ct) => new MockImageGenerator().GenerateAsync(r, ct));

        (await ProcessOneAsync(c)).Should().BeTrue();

        var req = sent.Should().ContainSingle().Subject;
        req.References.Should().HaveCount(AiImageDraftRules.MaxReferences);
        req.References.Select(r => r.Label).Should().Equal("An", "Bình", "Chi", "Dũng", "Tiệm đồng hồ");
    }

    [Fact]
    public async Task Worker_ModelCap4_DropsPreviousPanelFirst_PropBeatsPreviousPanel_AndStripsSameScene()
    {
        var c = await SetupSceneAsync();
        const string model = "gemini-2.5-flash-image"; // trần model = 4
        await UseImageModelAsync(c, ImageProviders.Gemini, model);

        var prevRef = await AddApprovedArtworkAsync(c, c.Page1, c.P1);
        var prop = await AddCanonEntryAsync(c, BibleEntryCategory.Prop, "Chiếc ô");
        var loc = await AddCanonEntryAsync(c, BibleEntryCategory.Location, "Tiệm đồng hồ");
        var chr1 = await AddCanonEntryAsync(c, BibleEntryCategory.Character, "An");
        var chr2 = await AddCanonEntryAsync(c, BibleEntryCategory.Character, "Bà Lan");

        await QueuePanelDraftAsync(c, model, [prop, loc, chr1, chr2], previousPanelRefId: prevRef.Id);

        var sent = new List<ImageGenRequest>();
        c.H.AiClient.Setup(x => x.GenerateImageAsync(It.IsAny<ImageGenRequest>(), It.IsAny<CancellationToken>()))
            .Callback((ImageGenRequest r, CancellationToken _) => sent.Add(r))
            .Returns((ImageGenRequest r, CancellationToken ct) => new MockImageGenerator().GenerateAsync(r, ct));

        (await ProcessOneAsync(c)).Should().BeTrue();

        var req = sent.Should().ContainSingle().Subject;
        req.References.Should().HaveCount(4);
        req.References.Select(r => r.Label).Should().Equal("An", "Bà Lan", "Tiệm đồng hồ", "Chiếc ô");
        req.References.Should().NotContain(r => r.Label == ImageReference.PreviousPanelLabel, "chạm trần 4 thì bỏ panel trước đầu tiên, giữ Prop");
        req.Prompt.Should().NotContain("same scene", "panel trước bị cắt thì prompt không được nói 'same scene'");
    }

    [Fact]
    public async Task Worker_ModelCap4_WithInputAndParent_PropBeatsPreviousPanel_AndStripsSameScene()
    {
        var c = await SetupSceneAsync();
        const string model = "gemini-3.1-flash-lite-image"; // trần model = 4
        await UseImageModelAsync(c, ImageProviders.Gemini, model);

        var inputRef = await AddApprovedArtworkAsync(c, c.Page1, c.P2);
        var parentDraft = await AddReadyParentDraftAsync(c, model);
        var prevRef = await AddApprovedArtworkAsync(c, c.Page1, c.P1);
        var prop = await AddCanonEntryAsync(c, BibleEntryCategory.Prop, "Đèn lồng");
        var chr = await AddCanonEntryAsync(c, BibleEntryCategory.Character, "An");

        await QueuePanelDraftAsync(c, model, [prop, chr], inputRef.Id, parentDraft.Id, prevRef.Id);

        var sent = new List<ImageGenRequest>();
        c.H.AiClient.Setup(x => x.GenerateImageAsync(It.IsAny<ImageGenRequest>(), It.IsAny<CancellationToken>()))
            .Callback((ImageGenRequest r, CancellationToken _) => sent.Add(r))
            .Returns((ImageGenRequest r, CancellationToken ct) => new MockImageGenerator().GenerateAsync(r, ct));

        (await ProcessOneAsync(c)).Should().BeTrue();

        var req = sent.Should().ContainSingle().Subject;
        req.References.Should().HaveCount(4);
        req.References.Select(r => r.Label).Should().Equal(
            ImageReference.InputLabel,
            ImageReference.ParentDraftLabel,
            "An",
            "Đèn lồng");
        req.Prompt.Should().NotContain("same scene");
    }

    [Fact]
    public async Task Worker_ModelCap4_WhenRoomRemains_SendsPreviousPanelLastAndKeepsSameScene()
    {
        var c = await SetupSceneAsync();
        const string model = "gemini-2.5-flash-image"; // trần model = 4
        await UseImageModelAsync(c, ImageProviders.Gemini, model);

        var prevRef = await AddApprovedArtworkAsync(c, c.Page1, c.P1);
        var chr = await AddCanonEntryAsync(c, BibleEntryCategory.Character, "An");
        var loc = await AddCanonEntryAsync(c, BibleEntryCategory.Location, "Tiệm đồng hồ");
        var prop = await AddCanonEntryAsync(c, BibleEntryCategory.Prop, "Chiếc ô");

        await QueuePanelDraftAsync(c, model, [prop, loc, chr], previousPanelRefId: prevRef.Id);

        var sent = new List<ImageGenRequest>();
        c.H.AiClient.Setup(x => x.GenerateImageAsync(It.IsAny<ImageGenRequest>(), It.IsAny<CancellationToken>()))
            .Callback((ImageGenRequest r, CancellationToken _) => sent.Add(r))
            .Returns((ImageGenRequest r, CancellationToken ct) => new MockImageGenerator().GenerateAsync(r, ct));

        (await ProcessOneAsync(c)).Should().BeTrue();

        var req = sent.Should().ContainSingle().Subject;
        req.References.Should().HaveCount(4);
        req.References.Select(r => r.Label).Should().Equal("An", "Tiệm đồng hồ", "Chiếc ô", ImageReference.PreviousPanelLabel);
        req.Prompt.Should().Contain("same scene");
    }

    [Theory]
    [InlineData(5, 1)] // model dự phòng chỉ nhận 4 ảnh: bỏ qua, không cắt ảnh thiết kế
    [InlineData(4, 2)]
    public async Task WeakFallback_IsTriedOnlyWhenItHoldsEveryReference(int sheets, int calls)
    {
        var c = await SetupSceneAsync();
        const string model = "gemini-nano-banana-2.1";
        await UseImageModelAsync(c, ImageProviders.Gemini, model, "gemini-3.1-flash-lite-image");
        var entries = new List<(BibleEntry Entry, BibleEntryRevision Rev)>();
        for (var i = 0; i < sheets; i++) entries.Add(await AddCanonEntryAsync(c, BibleEntryCategory.Character, $"C{i}"));
        await QueuePanelDraftAsync(c, model, [.. entries], previousPanelRefId: null);

        var sent = new List<ImageGenRequest>();
        c.H.AiClient.Setup(x => x.GenerateImageAsync(It.IsAny<ImageGenRequest>(), It.IsAny<CancellationToken>()))
            .Callback((ImageGenRequest r, CancellationToken _) => sent.Add(r))
            .ReturnsAsync(new ImageGenResponse(false, null, null, false, null, null, DateTime.UtcNow, DateTime.UtcNow, "PROVIDER_ERROR", "x"));

        (await ProcessOneAsync(c)).Should().BeTrue();

        sent.Should().HaveCount(calls).And.OnlyContain(r => r.References.Count == sheets);
    }

    // ── 3. Nhãn tham chiếu theo loại (Character / Location / Prop) ở CẢ Gemini và OpenAI ──

    [Fact]
    public async Task Gemini_TypedReferences_UsesDistinctWordingPerCategory_AndDefaultsNullToCharacter()
    {
        var handler = new CapturingHandler(_ => GeminiOk());
        var b64 = Convert.ToBase64String(Png);
        var req = new ImageGenRequest(ImageProviders.Gemini, "gemini-nano-banana-2.1", "k", "draw panel",
        [
            new ImageReference("Mai", "image/png", b64, ImageReference.CategoryCharacter),
            new ImageReference("Tiệm đồng hồ", "image/png", b64, ImageReference.CategoryLocation),
            new ImageReference("Đồng hồ bỏ túi", "image/png", b64, ImageReference.CategoryProp),
            new ImageReference("Rin", "image/png", b64) // Category mặc định null (tương thích ngược)
        ]);

        var res = await new GeminiImageGenerator(new HttpClient(handler), new ImageGenOptions()).GenerateAsync(req, default);

        res.Succeeded.Should().BeTrue();
        var parts = JsonNode.Parse(handler.Calls.Single().Body)!["contents"]![0]!["parts"]!.AsArray();
        var texts = parts.Where(p => p?["text"] is not null).Select(p => p!["text"]!.GetValue<string>()).ToList();

        texts[0].Should().Contain("character reference sheet").And.Contain("Mai").And.Contain("face");
        texts[1].Should().Contain("location reference sheet").And.Contain("Tiệm đồng hồ").And.Contain("architecture").And.Contain("lighting")
            .And.NotContain("face").And.NotContain("character");
        texts[2].Should().Contain("prop reference sheet").And.Contain("Đồng hồ bỏ túi").And.Contain("shape").And.Contain("material")
            .And.NotContain("face").And.NotContain("character").And.NotContain("architecture");
        texts[3].Should().Contain("character reference sheet").And.Contain("Rin").And.Contain("face");
        texts[4].Should().Be("draw panel");
    }

    [Fact]
    public async Task OpenAi_TypedReferences_UsesDistinctWordingPerCategory_AndDefaultsNullToCharacter()
    {
        var handler = new CapturingHandler(_ => OpenAiOk());
        var b64 = Convert.ToBase64String(Png);
        var req = new ImageGenRequest(ImageProviders.OpenAi, "gpt-image-2", "k", "draw panel",
        [
            new ImageReference("Mai", "image/png", b64, ImageReference.CategoryCharacter),
            new ImageReference("Tiệm đồng hồ", "image/png", b64, ImageReference.CategoryLocation),
            new ImageReference("Đồng hồ bỏ túi", "image/png", b64, ImageReference.CategoryProp),
            new ImageReference("Rin", "image/png", b64) // Category mặc định null (tương thích ngược)
        ]);

        var res = await new OpenAiImageGenerator(new HttpClient(handler), new ImageGenOptions()).GenerateAsync(req, default);

        res.Succeeded.Should().BeTrue();
        var body = handler.Calls.Single().Body;
        var lines = body.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        var line1 = lines.Single(l => l.StartsWith("Image 1,", StringComparison.Ordinal));
        var line2 = lines.Single(l => l.StartsWith("Image 2,", StringComparison.Ordinal));
        var line3 = lines.Single(l => l.StartsWith("Image 3,", StringComparison.Ordinal));
        var line4 = lines.Single(l => l.StartsWith("Image 4,", StringComparison.Ordinal));

        line1.Should().Contain("character reference sheet: Mai").And.Contain("face");
        line2.Should().Contain("location reference sheet: Tiệm đồng hồ").And.Contain("architecture").And.Contain("lighting")
            .And.NotContain("face").And.NotContain("character");
        line3.Should().Contain("prop reference sheet: Đồng hồ bỏ túi").And.Contain("shape").And.Contain("material")
            .And.NotContain("face").And.NotContain("character").And.NotContain("architecture");
        line4.Should().Contain("character reference sheet: Rin").And.Contain("face");
    }

    [Theory]
    [InlineData(ImageProviders.Gemini)]
    [InlineData(ImageProviders.OpenAi)]
    public async Task SpecialLabels_TakePrecedenceEvenWhenCategoryIsSet(string provider)
    {
        var handler = new CapturingHandler(_ => provider == ImageProviders.Gemini ? GeminiOk() : OpenAiOk());
        var b64 = Convert.ToBase64String(Png);
        var req = new ImageGenRequest(provider, "model", "k", "draw",
        [
            new ImageReference(ImageReference.InputLabel, "image/png", b64, ImageReference.CategoryLocation),
            new ImageReference(ImageReference.ParentDraftLabel, "image/png", b64, ImageReference.CategoryProp),
            new ImageReference(ImageReference.PreviousPanelLabel, "image/png", b64, ImageReference.CategoryLocation)
        ]);

        IImageGenerator gen = provider == ImageProviders.Gemini
            ? new GeminiImageGenerator(new HttpClient(handler), new ImageGenOptions())
            : new OpenAiImageGenerator(new HttpClient(handler), new ImageGenOptions());

        var res = await gen.GenerateAsync(req, default);

        res.Succeeded.Should().BeTrue();
        var body = handler.Calls.Single().Body;
        var text = provider == ImageProviders.Gemini
            ? string.Join('\n', JsonNode.Parse(body)!["contents"]![0]!["parts"]!.AsArray()
                .Where(p => p?["text"] is not null)
                .Select(p => p!["text"]!.GetValue<string>()))
            : body;
        text.Should().Contain("input image").And.Contain("previous version").And.Contain("previous panel");
        text.Should().NotContain("location reference").And.NotContain("prop reference");
    }

    // ── 4. Vision (AiDraftVision.CompareAsync) giữ nguyên trần 3 mục ──

    [Fact]
    public async Task VisionCompare_StillCapsAtThreeEntries_WhenDraftHasFiveReferences()
    {
        var c = await SetupSceneAsync();
        var chr1 = await AddCanonEntryAsync(c, BibleEntryCategory.Character, "An");
        var chr2 = await AddCanonEntryAsync(c, BibleEntryCategory.Character, "Bình");
        var chr3 = await AddCanonEntryAsync(c, BibleEntryCategory.Character, "Chi");
        var loc = await AddCanonEntryAsync(c, BibleEntryCategory.Location, "Tiệm đồng hồ");
        var prop = await AddCanonEntryAsync(c, BibleEntryCategory.Prop, "Chiếc ô");

        var draft = await QueuePanelDraftAsync(c, "gemini-nano-banana-2.1", [prop, loc, chr1, chr2, chr3]);

        var seen = new List<ImageConsistencyInput>();
        var vision = new Mock<IImageConsistencyService>();
        vision.Setup(v => v.CompareImagesAsync(It.IsAny<ImageConsistencyInput>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ImageConsistencyInput input, CancellationToken _) =>
            {
                seen.Add(input);
                return new ImageConsistencyResultDto(input.PanelId, input.CharacterId, input.CharacterName,
                    input.CharacterVersion, 0.9m, AiDraftVision.Threshold, true, "Khớp", []);
            });

        var results = new List<ImageConsistencyResultDto>();
        await AiDraftVision.CompareAsync(c.H.Db, c.Storage.Object, vision.Object, draft, AiDemoSeeder.ChapterId,
            AiHarness.Artist, Png, "image/png", results, default);

        AiDraftVision.MaxReferences.Should().Be(3);
        AiImageDraftRules.MaxReferences.Should().Be(5);
        seen.Should().HaveCount(3, "Vision giữ trần 3 mục riêng, tách khỏi trần 5 sheet của sinh ảnh");
        seen.Select(x => x.CharacterName).Should().Equal("An", "Bình", "Chi");
        results.Should().HaveCount(3);
    }
}
