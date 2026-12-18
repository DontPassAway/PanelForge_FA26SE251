using System.Reflection;
using System.Text.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using PanelForge.AI.Contracts;
using PanelForge.API.Common.Attributes;
using PanelForge.API.Controllers;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiAgents.Common;
using PanelForge.Application.Features.AiAgents.Models;
using PanelForge.Application.Features.AiAgents.Queries.GetProvenanceReport;
using PanelForge.Application.Features.AiImages.Commands.CleanupAiImageDraftFiles;
using PanelForge.Application.Features.AiImages.Common;
using PanelForge.Application.Features.Assets.Commands.DownloadAsset;
using PanelForge.Application.Features.Assets.Common;
using PanelForge.Application.Features.Assets.Queries.GetPageArtwork;
using PanelForge.Application.Features.Catalog;
using PanelForge.Application.Features.Chapters.Common;
using PanelForge.Application.Features.Chapters.Queries.GetChapterSnapshot;
using PanelForge.Application.Features.Chapters.Queries.GetEditionPageArt;
using PanelForge.Domain.Common;
using PanelForge.Domain.Entities.Ai;
using PanelForge.Domain.Entities.Assets;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Identity;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Domain.Events;
using PanelForge.Infrastructure.Persistence;
using PanelForge.Infrastructure.Services;
using PanelForge.UnitTests.Common;
using SkiaSharp;
using Xunit;

namespace PanelForge.UnitTests.Ai;

/// <summary>
/// TASK-456.13: nguồn chọn artwork &amp; cờ AI duy nhất theo từng công đoạn, nhãn độc giả đóng băng trên snapshot (kể cả snapshot cũ
/// và bản dịch), IPTC cho nháp Patch, đầu vào cũ (Current/Outdated/Unknown), ProductionHistory không gán Manual, quyền Publisher,
/// và CleanupAiImageDraftFiles chỉ dọn nháp chương sau phát hành.
/// </summary>
public sealed class AiStageProvenanceAndLabelsTests
{
    private static byte[] EncodePng(SKColor? color = null)
    {
        using var bitmap = new SKBitmap(8, 8);
        bitmap.Erase(color ?? SKColors.White);
        using var image = SKImage.FromBitmap(bitmap);
        return image.Encode(SKEncodedImageFormat.Png, 90).ToArray();
    }

    private sealed class SceneFixture
    {
        public readonly PanelForgeDbContext Db = InMemoryDb.Create();
        public readonly Guid WorkspaceId;
        public readonly Guid ProducerId = Guid.NewGuid();
        public readonly Guid EditorId = Guid.NewGuid();
        public readonly Guid WriterId = Guid.NewGuid();
        public readonly Guid ArtistId = Guid.NewGuid();
        public readonly Guid PublisherId = Guid.NewGuid();
        public readonly Guid OutsiderId = Guid.NewGuid();
        public readonly Series Series;
        public readonly Chapter Chapter;
        public readonly Page Page;
        public readonly Panel Panel1;
        public readonly Panel Panel2;
        public readonly PipelineStage Pencil;
        public readonly PipelineStage Ink;
        public readonly PipelineStage Color;
        public readonly Mock<IPageRepository> PageRepo = new();
        public readonly Mock<IAssetStorage> Storage = new();
        public readonly Dictionary<string, byte[]> Files = [];

        public SceneFixture()
        {
            var studio = StudioWorkspace.Create("Studio Test", ProducerId);
            WorkspaceId = studio.Id;
            Db.StudioWorkspaces.Add(studio);
            Db.Users.AddRange(
                User.Create("p@pf.local", "hash", "Producer"),
                User.Create("e@pf.local", "hash", "Editor"),
                User.Create("w@pf.local", "hash", "Writer"),
                User.Create("a@pf.local", "hash", "Artist"),
                User.Create("pub@pf.local", "hash", "Publisher"));
            Db.WorkspaceMembers.AddRange(
                WorkspaceMember.Create(WorkspaceId, ProducerId, WorkspaceRole.Producer),
                WorkspaceMember.Create(WorkspaceId, EditorId, WorkspaceRole.Editor),
                WorkspaceMember.Create(WorkspaceId, WriterId, WorkspaceRole.Writer),
                WorkspaceMember.Create(WorkspaceId, ArtistId, WorkspaceRole.Artist),
                WorkspaceMember.Create(WorkspaceId, PublisherId, WorkspaceRole.Publisher));

            Series = Series.Create(WorkspaceId, "Test Series", ReadingDirection.RightToLeft);
            Chapter = Chapter.Create(Series.Id, 1, "Chương 1");
            Chapter.SubmitScript(WriterId);
            Chapter.StartProduction(ProducerId, null);

            var pipeline = PipelineDefinition.Create(WorkspaceId, "Manga", seriesId: Series.Id);
            Pencil = pipeline.AddStage("Phác thảo", "pencil", 1, allowedRole: WorkspaceRole.Artist, isApprovalGate: true, isInitial: true);
            Pencil.SetAiImage(AiImageTool.TextToImage, pixelsInFinal: false);
            Ink = pipeline.AddStage("Đi nét", "ink", 2, allowedRole: WorkspaceRole.Artist, isApprovalGate: false);
            Ink.SetAiImage(AiImageTool.LineArt, pixelsInFinal: true);
            Color = pipeline.AddStage("Tô màu", "color", 3, allowedRole: WorkspaceRole.Artist, isApprovalGate: true, isTerminal: true);
            Color.SetAiImage(AiImageTool.FlatColor, pixelsInFinal: true);

            Page = Page.CreateNew(Chapter.Id, 1, LayoutFormat.StandardPage, 1200, 1800, 300);
            Panel1 = Panel.Create(Page.Id, 1, 1, "{\"x\":0,\"y\":0,\"width\":1200,\"height\":900}");
            Panel2 = Panel.Create(Page.Id, 2, 2, "{\"x\":0,\"y\":900,\"width\":1200,\"height\":900}");

            Db.Series.Add(Series);
            Db.Chapters.Add(Chapter);
            Db.PipelineDefinitions.Add(pipeline);
            Db.PipelineStages.AddRange(Pencil, Ink, Color);
            Db.Pages.Add(Page);
            Db.Panels.AddRange(Panel1, Panel2);
            Db.SaveChanges();

            PageRepo.Setup(p => p.GetStreamVersionsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((IReadOnlyCollection<Guid> ids, CancellationToken _) => ids.ToDictionary(id => id, _ => -1L));
            PageRepo.Setup(p => p.GetAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync((Page?)null);
            PageRepo.Setup(p => p.GetAtVersionAsync(It.IsAny<Guid>(), It.IsAny<long>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((Page?)null);
            PageRepo.Setup(p => p.GetEventsAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync([]);

            Storage.Setup(s => s.SaveAsync(It.IsAny<string>(), It.IsAny<byte[]>(), It.IsAny<AssetObjectInfo?>(), It.IsAny<CancellationToken>()))
                .Callback((string k, byte[] b, AssetObjectInfo? _, CancellationToken _) => Files[k] = b)
                .Returns(Task.CompletedTask);
            Storage.Setup(s => s.OpenReadAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string k, CancellationToken _) => Files.TryGetValue(k, out var b) ? new MemoryStream(b) : null);
            Storage.Setup(s => s.DeleteAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .Callback((string k, CancellationToken _) => Files.Remove(k))
                .Returns(Task.CompletedTask);
        }

        public Asset StorePng(byte tag = 1, SKColor? color = null)
        {
            var png = EncodePng(color);
            var bytes = png.Concat([tag]).ToArray();
            var asset = Asset.Create(WorkspaceId, AssetRules.ComputeSha256(bytes), bytes.Length, "image/png");
            Files[asset.StorageKey] = bytes;
            Db.Assets.Add(asset);
            return asset;
        }

        public Asset StoreValidPng(SKColor? color = null)
        {
            var bytes = EncodePng(color);
            var asset = Asset.Create(WorkspaceId, AssetRules.ComputeSha256(bytes), bytes.Length, "image/png");
            Files[asset.StorageKey] = bytes;
            Db.Assets.Add(asset);
            return asset;
        }

        public AiImageDraft AddReadyDraft(
            PipelineStage stage,
            AiImageDraftKind kind = AiImageDraftKind.Panel,
            Guid? panelId = null,
            Guid? inputAssetRefId = null,
            IReadOnlyList<Guid>? inputSourceRefIds = null,
            Guid? baseRefId = null,
            Guid? patchPanelId = null,
            AiImageTool? tool = null,
            Asset? asset = null)
        {
            asset ??= StorePng((byte)(Db.Assets.Count() + 10));
            var t = tool ?? (stage.Slug == "pencil" ? AiImageTool.TextToImage : stage.Slug == "ink" ? AiImageTool.LineArt : AiImageTool.FlatColor);
            AiImageDraft draft = kind switch
            {
                AiImageDraftKind.Page => AiImageDraft.CreateForPage(
                    WorkspaceId, Series.Id, Chapter.Id, Page.Id, stage.Id, t, ArtistId, null, "prompt",
                    "page-text-to-image@1", "[]", "[]", inputAssetRefId, null, "gemini", "imagen-3",
                    "{}", "layout-hash", inputSourceRefIds),
                AiImageDraftKind.Patch => AiImageDraft.CreateForPatch(
                    WorkspaceId, Series.Id, Chapter.Id, Page.Id, stage.Id, baseRefId!.Value, patchPanelId!.Value, t,
                    ArtistId, null, "prompt", "patch-text-to-image@1", "[]", "[]", inputAssetRefId, null,
                    "gemini", "imagen-3", "{}", "layout-hash", inputSourceRefIds),
                _ => AiImageDraft.Create(
                    WorkspaceId, Series.Id, Chapter.Id, Page.Id, panelId ?? Panel1.Id, stage.Id, t,
                    AiImageDraftPurpose.Draft, false, ArtistId, null, "prompt", "text-to-image@2-sketch",
                    "[]", "[]", inputAssetRefId, null, "gemini", "imagen-3")
            };
            draft.Start(Guid.NewGuid());
            draft.MarkReady(asset.Id, asset.Sha256, "gemini", "imagen-3");
            Db.AiImageDrafts.Add(draft);
            Db.SaveChanges();
            return draft;
        }

        public AssetReference AddArtwork(
            PipelineStage stage,
            int version,
            Guid? panelId = null,
            Guid? sourceDraftId = null,
            Guid? sourceSuggestionId = null,
            IReadOnlyCollection<Guid>? downloadedDraftIds = null,
            bool hashChecked = false,
            Asset? asset = null)
        {
            asset ??= StorePng((byte)(version + 30));
            var r = AssetReference.Create(
                asset.Id, WorkspaceId, Chapter.Id, Page.Id, stage.Id, version, null,
                $"{stage.Slug}-v{version}.png", ArtistId, panelId,
                sourceAiSuggestionId: sourceSuggestionId,
                sourceAiImageDraftId: sourceDraftId,
                aiDownloadDraftIds: downloadedDraftIds);
            if (hashChecked) r.MarkAiDraftHashChecked();
            Db.AssetReferences.Add(r);
            Db.SaveChanges();
            return r;
        }

        public (StageTask Task, StageTaskSubmission Submission) ApproveStage(PipelineStage stage, params AssetReference[] artworks)
        {
            var task = Db.StageTasks.FirstOrDefault(t => t.ChapterId == Chapter.Id && t.PageId == Page.Id && t.PipelineStageId == stage.Id);
            if (task is null)
            {
                task = StageTask.Create(Series.Id, Chapter.Id, stage.Id, Page.Id);
                task.AssignTo(Guid.NewGuid(), true);
                task.Start(true);
                Db.StageTasks.Add(task);
            }
            else if (task.Status == StageTaskStatus.ReworkRequired)
            {
                task.Start(true);
            }
            var attempt = Db.StageTaskSubmissions.Count(s => s.StageTaskId == task.Id) + 1;
            var sub = StageTaskSubmission.Create(
                task.Id, Chapter.Id, ArtistId, attempt, artworks.Select(a => a.Id), autoApproved: !stage.IsApprovalGate);
            if (stage.IsApprovalGate)
            {
                task.Submit(sub.Id, true);
                task.OpenReview(EditorId);
                sub.Approve(EditorId);
                task.Approve();
            }
            else
            {
                task.Submit(sub.Id, false);
            }
            Db.StageTaskSubmissions.Add(sub);
            Db.SaveChanges();
            return (task, sub);
        }

        public StageTaskSubmission SubmitPendingStage(PipelineStage stage, params AssetReference[] artworks)
        {
            var task = Db.StageTasks.FirstOrDefault(t => t.ChapterId == Chapter.Id && t.PageId == Page.Id && t.PipelineStageId == stage.Id);
            if (task is null)
            {
                task = StageTask.Create(Series.Id, Chapter.Id, stage.Id, Page.Id);
                task.AssignTo(Guid.NewGuid(), true);
                task.Start(true);
                Db.StageTasks.Add(task);
            }
            var attempt = Db.StageTaskSubmissions.Count(s => s.StageTaskId == task.Id) + 1;
            var sub = StageTaskSubmission.Create(
                task.Id, Chapter.Id, ArtistId, attempt, artworks.Select(a => a.Id), autoApproved: false);
            task.Submit(sub.Id, isApprovalGate: true);
            Db.StageTaskSubmissions.Add(sub);
            Db.SaveChanges();
            return sub;
        }

        public ChapterSnapshot PublishChapterWithNewSnapshot(string language = ContentLanguages.Original, bool createSnapshot = true)
        {
            Chapter.Approve();
            Chapter.HandOff(ProducerId);
            Chapter.Publish(DateTime.UtcNow.AddMinutes(-5));
            ChapterSnapshot? snap = null;
            if (createSnapshot)
            {
                snap = ChapterSnapshotBuilder.CreateAsync(Db, PageRepo.Object, Chapter, ProducerId, default, language)
                    .GetAwaiter().GetResult();
                Db.ChapterSnapshots.Add(snap);
            }
            var ed = ChapterEdition.Create(Chapter.Id, language);
            if (snap is not null) ed.Approve(snap.Id, ProducerId);
            ed.SetMonetization(false, 0m, 0, PublisherId);
            ed.Publish(DateTime.UtcNow.AddMinutes(-5));
            Db.ChapterEditions.Add(ed);
            Db.SaveChanges();
            return snap!;
        }
    }

    // ── 1 & 2. Single Source + PageFlagsAsync ──

    [Fact]
    public async Task PencilAi_WithManualInkAndColor_FlagsPencilInReaderButNotHasAiInFinal()
    {
        var f = new SceneFixture();
        var pencilDraft = f.AddReadyDraft(f.Pencil, AiImageDraftKind.Page);
        var pencilArt = f.AddArtwork(f.Pencil, 1, null, sourceDraftId: pencilDraft.Id);
        pencilDraft.MarkUsed(pencilArt.Id, f.ArtistId);
        var inkArt = f.AddArtwork(f.Ink, 1, null, hashChecked: true);
        var colorArt = f.AddArtwork(f.Color, 1, null, hashChecked: true);
        await f.Db.SaveChangesAsync();

        f.ApproveStage(f.Pencil, pencilArt);
        f.ApproveStage(f.Ink, inkArt);
        f.ApproveStage(f.Color, colorArt);

        var flags = (await AiImageProvenanceRules.PageFlagsAsync(f.Db, [f.Page.Id], default))[f.Page.Id];
        flags.HasAiInFinal.Should().BeFalse("chỉ Pencil dùng AI, Ink và Color vẽ tay");
        flags.HasUneditedAi.Should().BeTrue("Pencil giữ bản AI dùng nguyên");

        f.PublishChapterWithNewSnapshot();
        var reader = (await new GetPublicChapterQueryHandler(f.Db, new FakeCurrentUser(f.PublisherId))
            .Handle(new GetPublicChapterQuery(f.Chapter.Id), default)).Value!;
        reader.AiStages.Should().Equal(new PublicAiStageDto("pencil", "Phác thảo"));
        reader.TranslationAiAssisted.Should().BeFalse();
    }

    [Fact]
    public async Task PanelAiReplacedByWholePageManualInSameStage_ClearsFlagsAndReaderStages()
    {
        var f = new SceneFixture();
        var panelDraft = f.AddReadyDraft(f.Ink, AiImageDraftKind.Panel, f.Panel1.Id);
        var panelAiArt = f.AddArtwork(f.Ink, 1, f.Panel1.Id, sourceDraftId: panelDraft.Id);
        var panel2Manual = f.AddArtwork(f.Ink, 1, f.Panel2.Id, hashChecked: true);
        var wholeManual = f.AddArtwork(f.Ink, 1, null, hashChecked: true);
        f.ApproveStage(f.Ink, panelAiArt, panel2Manual, wholeManual);

        var flags = (await AiImageProvenanceRules.PageFlagsAsync(f.Db, [f.Page.Id], default))[f.Page.Id];
        flags.HasAiInFinal.Should().BeFalse("bản vẽ tay cả trang thắng ảnh panel AI trong cùng công đoạn");
        flags.HasUneditedAi.Should().BeFalse();

        var selected = await AiImageProvenanceRules.SelectStageArtworksAsync(
            f.Db, [f.Page.Id], AiImageProvenanceRules.StageArtworkScope.ApprovedOnly, default);
        selected.Should().ContainSingle();
        selected[0].Artworks.Select(a => a.Id).Should().Equal(wholeManual.Id);
        selected[0].HasAi.Should().BeFalse();
    }

    [Fact]
    public async Task PendingSubmissionUnderReview_ShowsAiFlagToEditor_WhileApprovedOnlyExcludesIt()
    {
        var f = new SceneFixture();
        var pencilManual = f.AddArtwork(f.Pencil, 1, null, hashChecked: true);
        f.ApproveStage(f.Pencil, pencilManual);

        var inkManual = f.AddArtwork(f.Ink, 1, null, hashChecked: true);
        f.ApproveStage(f.Ink, inkManual);

        var colorDraft = f.AddReadyDraft(f.Color, AiImageDraftKind.Page);
        var colorAi = f.AddArtwork(f.Color, 1, null, sourceDraftId: colorDraft.Id);
        var sub = f.SubmitPendingStage(f.Color, colorAi);
        var colorTask = await f.Db.StageTasks.SingleAsync(t => t.Id == sub.StageTaskId);
        colorTask.OpenReview(f.EditorId);
        await f.Db.SaveChangesAsync();

        var currentFlags = (await AiImageProvenanceRules.PageFlagsAsync(f.Db, [f.Page.Id], default))[f.Page.Id];
        currentFlags.HasAiInFinal.Should().BeTrue("Editor đang duyệt lần nộp chờ nên phải thấy cờ AI");
        currentFlags.HasUneditedAi.Should().BeTrue();

        var approvedOnly = await AiImageProvenanceRules.SelectStageArtworksAsync(
            f.Db, [f.Page.Id], AiImageProvenanceRules.StageArtworkScope.ApprovedOnly, default);
        approvedOnly.Should().NotContain(x => x.PipelineStageId == f.Color.Id);
    }

    // ── 3. Snapshots & Public Reader Labels & IPTC ──

    [Fact]
    public async Task NewSnapshot_DoesNotLeakModelPromptOrUserNames_AndFreezesLabelsAfterReopenAndEdit()
    {
        var f = new SceneFixture();
        var pencilDraft = f.AddReadyDraft(f.Pencil, AiImageDraftKind.Page);
        var pencilAi = f.AddArtwork(f.Pencil, 1, null, sourceDraftId: pencilDraft.Id);
        var inkAsset = f.StoreValidPng(SKColors.Black);
        var inkManual = f.AddArtwork(f.Ink, 1, null, hashChecked: true, asset: inkAsset);
        f.ApproveStage(f.Pencil, pencilAi);
        f.ApproveStage(f.Ink, inkManual);

        var snap = f.PublishChapterWithNewSnapshot();

        snap.ManifestJson.Should().NotContain("imagen-3");
        snap.ManifestJson.Should().NotContain("prompt");
        snap.ManifestJson.Should().NotContain("Artist");
        var manifest = AiJson.Deserialize<SnapshotManifest>(snap.ManifestJson)!;
        manifest.AiStages.Should().Equal(new SnapshotAiStage("pencil", "Phác thảo"));
        manifest.AiFinalPageIds.Should().BeEmpty();
        manifest.TranslationAiAssisted.Should().BeFalse();

        // Giả lập trường hợp chương phát hành nhưng có bản mở lại / thêm bản vẽ tay và nháp AI mới ở Ink:
        // nhãn độc giả + IPTC vẫn đọc từ snapshot đã gắn trên ChapterEdition.CurrentSnapshotId.
        var pencilManualV2 = f.AddArtwork(f.Pencil, 2, null, hashChecked: true);
        var pencilTask = await f.Db.StageTasks.SingleAsync(t => t.PipelineStageId == f.Pencil.Id);
        pencilTask.Reopen("Vẽ lại tay");
        await f.Db.SaveChangesAsync();
        f.ApproveStage(f.Pencil, pencilManualV2);

        var inkAiDraftAfterPublish = f.AddReadyDraft(f.Ink, AiImageDraftKind.Page);
        var inkAiV2 = f.AddArtwork(f.Ink, 2, null, sourceDraftId: inkAiDraftAfterPublish.Id);
        var inkTask = await f.Db.StageTasks.SingleAsync(t => t.PipelineStageId == f.Ink.Id);
        inkTask.Reopen("Vẽ lại đi nét bằng AI");
        await f.Db.SaveChangesAsync();
        f.ApproveStage(f.Ink, inkAiV2);

        var reader = (await new GetPublicChapterQueryHandler(f.Db, new FakeCurrentUser(f.OutsiderId))
            .Handle(new GetPublicChapterQuery(f.Chapter.Id), default)).Value!;
        reader.AiStages.Should().Equal(new PublicAiStageDto("pencil", "Phác thảo"));

        var pageImage = await GetPublicPageImageQueryHandler.LoadImageAsync(
            f.Db, f.Storage.Object, f.PageRepo.Object, Mock.Of<IPageLetteringCompositor>(),
            f.Chapter.Id, f.Page.Id, ContentLanguages.Original, default);
        pageImage.Should().NotBeNull();
        using var ms = new MemoryStream();
        await pageImage!.Content.CopyToAsync(ms);
        AiContentLabel.Read(ms.ToArray()).Should().BeNull("snapshot phát hành có Ink vẽ tay");
    }

    [Fact]
    public async Task LegacySnapshot_HashVerifiedRemainsTrue_AndHandlesWithAndWithoutSubmissions()
    {
        var f = new SceneFixture();
        var inkAsset = f.StoreValidPng(SKColors.Black);
        var inkManual = f.AddArtwork(f.Ink, 1, null, hashChecked: true, asset: inkAsset);

        string BuildLegacyJson(Guid refId) =>
            $"{{\"chapterId\":\"{f.Chapter.Id}\",\"chapterVersion\":1,\"pages\":[{{\"pageId\":\"{f.Page.Id}\",\"pageNumber\":1,\"canvasStreamVersion\":-1,\"artworkReferenceId\":\"{refId}\",\"artworkSha256\":\"sha\",\"panelArtworks\":null,\"widthPx\":1200,\"heightPx\":1800}}],\"frozenScriptVersionId\":null,\"cast\":[],\"panelVariants\":[],\"scriptRevisionIds\":[],\"bibleRevisionIds\":[]}}";

        var oldJson = BuildLegacyJson(inkManual.Id);
        var oldSnap = ChapterSnapshot.Create(
            f.Chapter.Id, 1, 1, f.ProducerId, oldJson, AiContentValidator.Sha256(oldJson), ContentLanguages.Original);
        f.Chapter.Approve();
        f.Chapter.HandOff(f.ProducerId);
        f.Chapter.Publish(DateTime.UtcNow.AddMinutes(-1));
        f.Db.ChapterSnapshots.Add(oldSnap);
        var ed = ChapterEdition.Create(f.Chapter.Id, ContentLanguages.Original);
        ed.Approve(oldSnap.Id, f.ProducerId);
        ed.SetMonetization(false, 0m, 0, f.PublisherId);
        ed.Publish(DateTime.UtcNow.AddMinutes(-1));
        f.Db.ChapterEditions.Add(ed);
        await f.Db.SaveChangesAsync();

        // 1) HashVerified trên JSON cũ giữ nguyên true
        var snapDetail = await new GetChapterSnapshotQueryHandler(f.Db)
            .Handle(new GetChapterSnapshotQuery(f.Chapter.Id, oldSnap.Id), default);
        snapDetail.IsSuccess.Should().BeTrue();
        snapDetail.Value!.HashVerified.Should().BeTrue();

        // 2) Snapshot cũ KHÔNG có lần nộp nào và artwork không mang AI -> AiStages = null (không rõ)
        var readerNoSubs = (await new GetPublicChapterQueryHandler(f.Db, new FakeCurrentUser())
            .Handle(new GetPublicChapterQuery(f.Chapter.Id), default)).Value!;
        readerNoSubs.AiStages.Should().BeNull();
        readerNoSubs.TranslationAiAssisted.Should().BeNull();

        // 3) Snapshot cũ CÓ lần nộp Approved <= snapshot.CreatedAt (không AI) -> AiStages = [] (đã xét, không AI)
        var (_, inkSub) = f.ApproveStage(f.Ink, inkManual);
        f.Db.Entry(inkSub).Property(s => s.DecidedAt).CurrentValue = oldSnap.CreatedAt.AddMinutes(-2);
        // Lần nộp tương lai > snapshot.CreatedAt phải bị bỏ qua
        var pencilDraftFuture = f.AddReadyDraft(f.Pencil, AiImageDraftKind.Page);
        var pencilAiFuture = f.AddArtwork(f.Pencil, 1, null, sourceDraftId: pencilDraftFuture.Id);
        var (_, pencilSubFuture) = f.ApproveStage(f.Pencil, pencilAiFuture);
        f.Db.Entry(pencilSubFuture).Property(s => s.DecidedAt).CurrentValue = oldSnap.CreatedAt.AddMinutes(5);
        await f.Db.SaveChangesAsync();

        var readerEvaluatedManual = (await new GetPublicChapterQueryHandler(f.Db, new FakeCurrentUser())
            .Handle(new GetPublicChapterQuery(f.Chapter.Id), default)).Value!;
        readerEvaluatedManual.AiStages.Should().NotBeNull().And.BeEmpty();
        readerEvaluatedManual.TranslationAiAssisted.Should().BeNull();

        // 4) Snapshot cũ có lần nộp Pencil AI <= snapshot.CreatedAt + Ink AI trong manifest -> AiStages có đủ & IPTC gắn trên ảnh
        f.Db.Entry(pencilSubFuture).Property(s => s.DecidedAt).CurrentValue = oldSnap.CreatedAt.AddMinutes(-1);
        var inkAiDraft = f.AddReadyDraft(f.Ink, AiImageDraftKind.Page);
        var inkAi = f.AddArtwork(f.Ink, 2, null, sourceDraftId: inkAiDraft.Id, asset: inkAsset);
        var oldJsonWithInkAi = BuildLegacyJson(inkAi.Id);
        var oldSnapWithInkAi = ChapterSnapshot.Create(
            f.Chapter.Id, 2, 1, f.ProducerId, oldJsonWithInkAi, AiContentValidator.Sha256(oldJsonWithInkAi), ContentLanguages.Original);
        f.Db.ChapterSnapshots.Add(oldSnapWithInkAi);
        ed.Approve(oldSnapWithInkAi.Id, f.ProducerId);
        ed.Publish(DateTime.UtcNow.AddMinutes(-1));
        await f.Db.SaveChangesAsync();

        var readerWithAi = (await new GetPublicChapterQueryHandler(f.Db, new FakeCurrentUser())
            .Handle(new GetPublicChapterQuery(f.Chapter.Id), default)).Value!;
        readerWithAi.AiStages.Should().BeEquivalentTo([
            new PublicAiStageDto("pencil", "Phác thảo"),
            new PublicAiStageDto("ink", "Đi nét")
        ]);

        var img = await GetPublicPageImageQueryHandler.LoadImageAsync(
            f.Db, f.Storage.Object, f.PageRepo.Object, Mock.Of<IPageLetteringCompositor>(),
            f.Chapter.Id, f.Page.Id, ContentLanguages.Original, default);
        using var imgBuf = new MemoryStream();
        await img!.Content.CopyToAsync(imgBuf);
        AiContentLabel.Read(imgBuf.ToArray()).Should().Be(AiContentLabel.CompositeWithTrainedAlgorithmicMedia);
    }

    [Fact]
    public async Task PublishedEditionWithoutSnapshot_UsesApprovedOnlyFallback_AndNullTranslationFlag()
    {
        var f = new SceneFixture();
        var pencilDraft = f.AddReadyDraft(f.Pencil, AiImageDraftKind.Page);
        var pencilAi = f.AddArtwork(f.Pencil, 1, null, sourceDraftId: pencilDraft.Id);
        f.ApproveStage(f.Pencil, pencilAi);
        f.PublishChapterWithNewSnapshot(createSnapshot: false);

        var reader = (await new GetPublicChapterQueryHandler(f.Db, new FakeCurrentUser())
            .Handle(new GetPublicChapterQuery(f.Chapter.Id), default)).Value!;
        reader.AiStages.Should().Equal(new PublicAiStageDto("pencil", "Phác thảo"));
        reader.TranslationAiAssisted.Should().BeNull();
    }

    [Theory]
    [InlineData("accepted")]
    [InlineData("accepted-then-edited")]
    [InlineData("manual-only")]
    [InlineData("accepted-then-removed")]
    [InlineData("original-lang")]
    public async Task TranslationAiAssisted_OnNewSnapshot_ReflectsExactCanvasStreamVersion(string scenario)
    {
        var f = new SceneFixture();
        var inkManual = f.AddArtwork(f.Ink, 1, null, hashChecked: true);
        f.ApproveStage(f.Ink, inkManual);

        var translatorId = Guid.NewGuid();
        var page = Page.CreateNew(f.Chapter.Id, 2, LayoutFormat.StandardPage, 1200, 1800, 300);
        page.AddElement("SPEECH_BALLOON", 10, 10, 200, 100, 1, f.ArtistId, "Xin chào");
        page.BranchTranslationLayer("en", translatorId);
        var target = page.ActiveTranslationLayer("en").Single();

        switch (scenario)
        {
            case "accepted":
                page.UpsertTranslationElement("en", target.ElementId, "SPEECH_BALLOON", 10, 10, 200, 100, 0, 1,
                    "Hello", null, null, translatorId, TranslationDisposition.Translated, null,
                    providerUsed: TranslationProvider.Gemini, isFallbackUsed: false, isHumanEdited: false);
                break;
            case "accepted-then-edited":
                page.UpsertTranslationElement("en", target.ElementId, "SPEECH_BALLOON", 10, 10, 200, 100, 0, 1,
                    "Hello", null, null, translatorId, TranslationDisposition.Translated, null,
                    providerUsed: TranslationProvider.OpenAI, isFallbackUsed: false, isHumanEdited: false);
                page.UpsertTranslationElement("en", target.ElementId, "SPEECH_BALLOON", 10, 10, 200, 100, 0, 1,
                    "Hi!", null, null, translatorId, TranslationDisposition.Translated, null,
                    providerUsed: null, isFallbackUsed: null, isHumanEdited: true);
                break;
            case "manual-only":
                page.UpsertTranslationElement("en", target.ElementId, "SPEECH_BALLOON", 10, 10, 200, 100, 0, 1,
                    "Hi!", null, null, translatorId, TranslationDisposition.Translated, null,
                    providerUsed: null);
                break;
            case "accepted-then-removed":
                page.UpsertTranslationElement("en", target.ElementId, "SPEECH_BALLOON", 10, 10, 200, 100, 0, 1,
                    "Hello", null, null, translatorId, TranslationDisposition.Translated, null,
                    providerUsed: TranslationProvider.Gemini, isFallbackUsed: false, isHumanEdited: false);
                page.RemoveTranslationElement("en", target.ElementId, translatorId);
                break;
            case "original-lang":
                page.UpsertTranslationElement("en", target.ElementId, "SPEECH_BALLOON", 10, 10, 200, 100, 0, 1,
                    "Hello", null, null, translatorId, TranslationDisposition.Translated, null,
                    providerUsed: TranslationProvider.Gemini, isFallbackUsed: false, isHumanEdited: false);
                break;
        }

        // Lưu bản Page tại thời điểm snapshot (Marten replay theo version)
        var frozenVersion = page.UncommittedEvents.Count;
        var eventsAtSnapshot = page.UncommittedEvents.ToList();
        var rebuiltAtSnapshot = (Page)Activator.CreateInstance(typeof(Page), nonPublic: true)!;
        foreach (var e in eventsAtSnapshot) rebuiltAtSnapshot.Apply(e);

        f.Db.Pages.Remove(f.Page);
        f.Db.Pages.Add(page);
        await f.Db.SaveChangesAsync();

        f.PageRepo.Setup(p => p.GetStreamVersionsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, long> { [page.Id] = frozenVersion });
        f.PageRepo.Setup(p => p.GetAtVersionAsync(page.Id, frozenVersion, It.IsAny<CancellationToken>()))
            .ReturnsAsync(rebuiltAtSnapshot);

        var lang = scenario == "original-lang" ? ContentLanguages.Original : "en";
        var snap = f.PublishChapterWithNewSnapshot(lang);

        // Chỉnh sửa sau khi chụp snapshot không được làm đổi nhãn đã đóng băng
        if (scenario == "manual-only")
        {
            page.UpsertTranslationElement("en", target.ElementId, "SPEECH_BALLOON", 10, 10, 200, 100, 0, 1,
                "Later AI", null, null, translatorId, TranslationDisposition.Translated, null,
                providerUsed: TranslationProvider.Gemini, isFallbackUsed: false, isHumanEdited: false);
        }

        var reader = (await new GetPublicChapterQueryHandler(f.Db, new FakeCurrentUser())
            .Handle(new GetPublicChapterQuery(f.Chapter.Id, lang), default)).Value!;
        var expected = scenario is "accepted" or "accepted-then-edited";
        reader.TranslationAiAssisted.Should().Be(expected);
    }

    // ── 4. IPTC in DownloadAssetCommand ──

    [Theory]
    [InlineData("page")]
    [InlineData("panel")]
    [InlineData("patch-on-manual")]
    [InlineData("patch-on-download-edit")]
    [InlineData("patch-on-ai-page")]
    [InlineData("patch-on-patch-on-ai-page")]
    public async Task DownloadAsset_EmbedsExpectedIptcLabel_ForPagePanelAndPatchChains(string kind)
    {
        var f = new SceneFixture();
        var validPng = f.StoreValidPng(SKColors.CornflowerBlue);
        AssetReference target;

        switch (kind)
        {
            case "page":
                var pageDraft = f.AddReadyDraft(f.Ink, AiImageDraftKind.Page, asset: validPng);
                target = f.AddArtwork(f.Ink, 1, null, sourceDraftId: pageDraft.Id, asset: validPng);
                break;
            case "panel":
                var panelDraft = f.AddReadyDraft(f.Ink, AiImageDraftKind.Panel, f.Panel1.Id, asset: validPng);
                target = f.AddArtwork(f.Ink, 1, f.Panel1.Id, sourceDraftId: panelDraft.Id, asset: validPng);
                break;
            case "patch-on-manual":
                var manualBase = f.AddArtwork(f.Ink, 1, null, hashChecked: true, asset: validPng);
                var patchOnManual = f.AddReadyDraft(f.Ink, AiImageDraftKind.Patch, baseRefId: manualBase.Id, patchPanelId: f.Panel1.Id, asset: validPng);
                target = f.AddArtwork(f.Ink, 2, null, sourceDraftId: patchOnManual.Id, asset: validPng);
                break;
            case "patch-on-download-edit":
                var dlEditBase = f.AddArtwork(f.Ink, 1, null, downloadedDraftIds: [Guid.NewGuid()], asset: validPng);
                var patchOnDl = f.AddReadyDraft(f.Ink, AiImageDraftKind.Patch, baseRefId: dlEditBase.Id, patchPanelId: f.Panel1.Id, asset: validPng);
                target = f.AddArtwork(f.Ink, 2, null, sourceDraftId: patchOnDl.Id, asset: validPng);
                break;
            case "patch-on-ai-page":
                var aiPage = f.AddReadyDraft(f.Ink, AiImageDraftKind.Page, asset: validPng);
                var aiPageRef = f.AddArtwork(f.Ink, 1, null, sourceDraftId: aiPage.Id, asset: validPng);
                var patchOnAi = f.AddReadyDraft(f.Ink, AiImageDraftKind.Patch, baseRefId: aiPageRef.Id, patchPanelId: f.Panel1.Id, asset: validPng);
                target = f.AddArtwork(f.Ink, 2, null, sourceDraftId: patchOnAi.Id, asset: validPng);
                break;
            default: // patch-on-patch-on-ai-page
                var rootAiPage = f.AddReadyDraft(f.Ink, AiImageDraftKind.Page, asset: validPng);
                var rootAiRef = f.AddArtwork(f.Ink, 1, null, sourceDraftId: rootAiPage.Id, asset: validPng);
                var patch1 = f.AddReadyDraft(f.Ink, AiImageDraftKind.Patch, baseRefId: rootAiRef.Id, patchPanelId: f.Panel1.Id, asset: validPng);
                var patch1Ref = f.AddArtwork(f.Ink, 2, null, sourceDraftId: patch1.Id, asset: validPng);
                var patch2 = f.AddReadyDraft(f.Ink, AiImageDraftKind.Patch, baseRefId: patch1Ref.Id, patchPanelId: f.Panel2.Id, asset: validPng);
                target = f.AddArtwork(f.Ink, 3, null, sourceDraftId: patch2.Id, asset: validPng);
                break;
        }

        var signer = new Mock<IAssetLinkSigner>();
        signer.Setup(s => s.Validate("tok")).Returns(new AssetLinkClaims(target.Id, f.ArtistId));
        var auth = new Mock<IWorkspaceAuthorizationService>();
        auth.Setup(a => a.IsMemberAsync(f.ArtistId, f.WorkspaceId, It.IsAny<CancellationToken>())).ReturnsAsync(true);

        var dl = await new DownloadAssetCommandHandler(
                f.Db, f.Storage.Object, signer.Object, auth.Object, Mock.Of<IImageThumbnailer>())
            .Handle(new DownloadAssetCommand("tok", null), default);

        dl.IsSuccess.Should().BeTrue(dl.ErrorMessage);
        using var ms = new MemoryStream();
        await dl.Value!.Content.CopyToAsync(ms);
        var expectedLabel = kind is "patch-on-manual" or "patch-on-download-edit"
            ? AiContentLabel.CompositeWithTrainedAlgorithmicMedia
            : AiContentLabel.TrainedAlgorithmicMedia;
        AiContentLabel.Read(ms.ToArray()).Should().Be(expectedLabel);
    }

    // ── 5. Input Freshness (Current / Outdated / Unknown / null) ──

    [Fact]
    public async Task InputFreshness_DistinguishesNullCurrentOutdatedAndUnknown_AcrossQueries()
    {
        var f = new SceneFixture();
        var pencilV1 = f.AddArtwork(f.Pencil, 1, null, hashChecked: true);
        var (pencilTask, _) = f.ApproveStage(f.Pencil, pencilV1);

        var pencilAiDraft = f.AddReadyDraft(f.Pencil, AiImageDraftKind.Page);
        var pencilAiNoInput = f.AddArtwork(f.Pencil, 2, null, sourceDraftId: pencilAiDraft.Id);

        var inkPanelDraft = f.AddReadyDraft(f.Ink, AiImageDraftKind.Panel, f.Panel1.Id, inputAssetRefId: pencilV1.Id);
        var inkPanelArt = f.AddArtwork(f.Ink, 1, f.Panel1.Id, sourceDraftId: inkPanelDraft.Id);

        var inkPageDraft = f.AddReadyDraft(
            f.Ink, AiImageDraftKind.Page, inputAssetRefId: pencilV1.Id, inputSourceRefIds: [pencilV1.Id]);
        var inkPageArt = f.AddArtwork(f.Ink, 1, null, sourceDraftId: inkPageDraft.Id);

        // 1) Bước trước đã duyệt khớp bản đầu vào -> Current; vẽ tay & Pencil TextToImage -> null
        var list1 = (await new GetPageArtworkQueryHandler(f.Db).Handle(new GetPageArtworkQuery(f.Chapter.Id, f.Page.Id), default)).Value!;
        list1.Single(x => x.Id == pencilV1.Id).InputFreshness.Should().BeNull();
        list1.Single(x => x.Id == pencilAiNoInput.Id).InputFreshness.Should().BeNull();
        list1.Single(x => x.Id == inkPanelArt.Id).InputFreshness.Should().Be(AiImageProvenanceRules.ArtworkInputFreshness.Current);
        list1.Single(x => x.Id == inkPageArt.Id).InputFreshness.Should().Be(AiImageProvenanceRules.ArtworkInputFreshness.Current);

        // 2) Bước trước bị mở lại -> Unknown (chưa kết luận cũ)
        pencilTask.Reopen("Sửa phác thảo");
        await f.Db.SaveChangesAsync();

        var list2 = (await new GetPageArtworkQueryHandler(f.Db).Handle(new GetPageArtworkQuery(f.Chapter.Id, f.Page.Id), default)).Value!;
        list2.Single(x => x.Id == inkPanelArt.Id).InputFreshness.Should().Be(AiImageProvenanceRules.ArtworkInputFreshness.Unknown);
        list2.Single(x => x.Id == inkPageArt.Id).InputFreshness.Should().Be(AiImageProvenanceRules.ArtworkInputFreshness.Unknown);

        // 3) Bước trước duyệt lại bản mới -> Outdated
        var pencilV2 = f.AddArtwork(f.Pencil, 3, null, hashChecked: true);
        f.ApproveStage(f.Pencil, pencilV2);

        var list3 = (await new GetPageArtworkQueryHandler(f.Db).Handle(new GetPageArtworkQuery(f.Chapter.Id, f.Page.Id), default)).Value!;
        list3.Single(x => x.Id == inkPanelArt.Id).InputFreshness.Should().Be(AiImageProvenanceRules.ArtworkInputFreshness.Outdated);
        list3.Single(x => x.Id == inkPageArt.Id).InputFreshness.Should().Be(AiImageProvenanceRules.ArtworkInputFreshness.Outdated);

        // ProductionHistory phản ánh đúng Outdated và null
        var auth = new WorkspaceAuthorizationService(f.Db);
        var report = (await new GetProvenanceReportQueryHandler(f.Db, auth, f.PageRepo.Object)
            .Handle(new GetProvenanceReportQuery(f.Series.Id, f.Chapter.Id, f.PublisherId), default)).Value!;
        JsonSerializer.SerializeToElement(report.Nodes.Single(n => n.Id == inkPageArt.Id).Details)
            .GetProperty("production").GetProperty("inputFreshness").GetString()
            .Should().Be(AiImageProvenanceRules.ArtworkInputFreshness.Outdated);
        JsonSerializer.SerializeToElement(report.Nodes.Single(n => n.Id == pencilV1.Id).Details)
            .GetProperty("production").GetProperty("inputFreshness").ValueKind
            .Should().Be(JsonValueKind.Null);
    }

    // ── 6. ProductionHistory & Publisher RBAC ──

    [Fact]
    public async Task ProductionHistory_ShowsPageAndPatchDetails_CleanedDrafts_BasedOnEdges_AndPublisherReadOnly()
    {
        var f = new SceneFixture();
        var p1 = f.AddArtwork(f.Pencil, 1, f.Panel1.Id, hashChecked: true);
        var p2 = f.AddArtwork(f.Pencil, 1, f.Panel2.Id, hashChecked: true);
        var deletedPanelArt = f.AddArtwork(f.Pencil, 1, Guid.NewGuid(), hashChecked: true);
        f.ApproveStage(f.Pencil, p1, p2);

        var inkPageDraft = f.AddReadyDraft(
            f.Ink, AiImageDraftKind.Page, inputAssetRefId: null, inputSourceRefIds: [p1.Id, p2.Id]);
        var inkWhole = f.AddArtwork(f.Ink, 1, null, sourceDraftId: inkPageDraft.Id);
        inkPageDraft.MarkUsed(inkWhole.Id, f.ArtistId);

        var patchDraft = f.AddReadyDraft(
            f.Ink, AiImageDraftKind.Patch, inputAssetRefId: null, inputSourceRefIds: [p1.Id, p2.Id],
            baseRefId: inkWhole.Id, patchPanelId: f.Panel2.Id);
        var inkPatched = f.AddArtwork(f.Ink, 2, null, sourceDraftId: patchDraft.Id);
        patchDraft.MarkUsed(inkPatched.Id, f.ArtistId);

        // Nháp đã dọn AssetId vật lý nhưng còn Sha256 vẫn xuất hiện trong ProductionHistory
        var cleanedDraft = f.AddReadyDraft(f.Pencil, AiImageDraftKind.Page);
        cleanedDraft.Discard(f.ArtistId);
        var cleanedAssetId = cleanedDraft.AssetId!.Value;
        f.Db.Entry(cleanedDraft).Property(d => d.AssetId).CurrentValue = null;
        f.Db.Assets.Remove(await f.Db.Assets.SingleAsync(a => a.Id == cleanedAssetId));
        await f.Db.SaveChangesAsync();

        var auth = new WorkspaceAuthorizationService(f.Db);
        var handler = new GetProvenanceReportQueryHandler(f.Db, auth, f.PageRepo.Object);

        var pubReport = await handler.Handle(new GetProvenanceReportQuery(f.Series.Id, f.Chapter.Id, f.PublisherId), default);
        pubReport.IsSuccess.Should().BeTrue(pubReport.ErrorMessage);
        (await handler.Handle(new GetProvenanceReportQuery(f.Series.Id, f.Chapter.Id, f.ArtistId), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Forbidden);

        var report = pubReport.Value!;
        JsonElement ArtworkProduction(Guid id) => JsonSerializer.SerializeToElement(
            report.Nodes.Single(n => n.Id == id).Details).GetProperty("production");
        ArtworkProduction(p1.Id).GetProperty("panelNumber").GetInt32().Should().Be(1);
        ArtworkProduction(p2.Id).GetProperty("panelNumber").GetInt32().Should().Be(2);
        ArtworkProduction(inkWhole.Id).GetProperty("panelNumber").ValueKind.Should().Be(JsonValueKind.Null);
        ArtworkProduction(deletedPanelArt.Id).GetProperty("panelNumber").ValueKind.Should().Be(JsonValueKind.Null);

        var pageDraftNode = report.Nodes.Single(n => n.Id == inkPageDraft.Id);
        pageDraftNode.Summary.Should().Contain("cả trang").And.NotContain("khung ?");

        var patchDraftNode = report.Nodes.Single(n => n.Id == patchDraft.Id);
        patchDraftNode.Summary.Should().Contain("khung 2");
        var patchDetails = JsonSerializer.SerializeToElement(patchDraftNode.Details);
        patchDetails.GetProperty("BaseReferenceId").GetGuid().Should().Be(inkWhole.Id);
        patchDetails.GetProperty("PatchPanelId").GetGuid().Should().Be(f.Panel2.Id);
        patchDetails.GetProperty("patchPanelNumber").GetInt32().Should().Be(2);

        report.Nodes.Should().Contain(n => n.Id == cleanedDraft.Id);

        report.Edges.Should().Contain(new ProvenanceEdge(p1.Id, inkPageDraft.Id, "basedOn"));
        report.Edges.Should().Contain(new ProvenanceEdge(p2.Id, inkPageDraft.Id, "basedOn"));
        report.Edges.Should().Contain(new ProvenanceEdge(inkWhole.Id, patchDraft.Id, "basedOn"));
        report.Edges.Should().Contain(new ProvenanceEdge(p1.Id, patchDraft.Id, "basedOn"));
        report.Edges.Should().Contain(new ProvenanceEdge(p2.Id, patchDraft.Id, "basedOn"));

        // Kiểm tra attribute trên controller chấp nhận Publisher
        var method = typeof(AiAgentsController).GetMethod(nameof(AiAgentsController.GetProvenanceReport))!;
        var attrData = method.GetCustomAttributesData()
            .Single(a => a.AttributeType == typeof(RequireWorkspaceRoleAttribute));
        var rolesArg = (IReadOnlyCollection<CustomAttributeTypedArgument>)attrData.ConstructorArguments[0].Value!;
        rolesArg.Select(x => (WorkspaceRole)x.Value!).Should().Contain(WorkspaceRole.Publisher);
    }

    // ── 7. CleanupAiImageDraftFilesCommand ──

    [Fact]
    public async Task Cleanup_OnlyDeletesChapterDraftsAfterPublish_RespectsSharedHash_AndKeepsBibleRule()
    {
        var f = new SceneFixture();
        var now = DateTime.UtcNow;
        var retention = new AiAgentSettings();
        var afterRetention = now.AddDays(retention.ImageDraftRetentionDays + 5);

        var chapterDraft = f.AddReadyDraft(f.Pencil, AiImageDraftKind.Page);
        chapterDraft.Discard(f.ArtistId);
        var chapterAsset = await f.Db.Assets.SingleAsync(a => a.Id == chapterDraft.AssetId);

        // Nháp Model Sheet Bible (ChapterId == null) vẫn dọn theo luật cũ không cần chương phát hành
        var bibleAsset = f.StorePng(99);
        var bibleDraft = AiImageDraft.CreateForBibleEntry(
            f.WorkspaceId, f.Series.Id, Guid.NewGuid(), f.EditorId, null, "model sheet", "bible-model-sheet@1",
            "[]", "[]", null, "gemini", "imagen-3");
        bibleDraft.Start(null);
        bibleDraft.MarkReady(bibleAsset.Id, bibleAsset.Sha256, "gemini", "imagen-3");
        bibleDraft.Discard(f.EditorId);
        f.Db.AiImageDrafts.Add(bibleDraft);
        await f.Db.SaveChangesAsync();

        var cleanup = new CleanupAiImageDraftFilesCommandHandler(
            f.Db, f.Storage.Object, retention, NullLogger<CleanupAiImageDraftFilesCommandHandler>.Instance);

        // Chương còn InProduction -> chỉ dọn nháp Bible, giữ nháp chương
        (await cleanup.Handle(new CleanupAiImageDraftFilesCommand(afterRetention), default)).Should().Be(1);
        (await f.Db.Assets.AnyAsync(a => a.Id == bibleAsset.Id)).Should().BeFalse();
        (await f.Db.Assets.AnyAsync(a => a.Id == chapterAsset.Id)).Should().BeTrue();

        // Chương đã duyệt nhưng chưa phát hành -> vẫn giữ
        f.Chapter.Approve();
        await f.Db.SaveChangesAsync();
        (await cleanup.Handle(new CleanupAiImageDraftFilesCommand(afterRetention), default)).Should().Be(0);

        // Chương hẹn giờ phát hành ở tương lai -> vẫn giữ
        f.Chapter.HandOff(f.ProducerId);
        f.Chapter.Publish(afterRetention.AddDays(1));
        await f.Db.SaveChangesAsync();
        (await cleanup.Handle(new CleanupAiImageDraftFilesCommand(afterRetention), default)).Should().Be(0);

        // Chương khác (chưa phát hành) giữ cùng hash -> vẫn giữ kể cả khi chương 1 đã đến giờ phát hành
        var ch2 = Chapter.Create(f.Series.Id, 2, "Chương 2");
        ch2.SubmitScript(f.WriterId);
        ch2.StartProduction(f.ProducerId, null);
        var page2 = Page.CreateNew(ch2.Id, 1, LayoutFormat.StandardPage, 1200, 1800, 300);
        var panel2 = Panel.Create(page2.Id, 1, 1, "{\"x\":0,\"y\":0,\"width\":1200,\"height\":900}");
        var ch2Draft = AiImageDraft.Create(
            f.WorkspaceId, f.Series.Id, ch2.Id, page2.Id, panel2.Id, f.Pencil.Id, AiImageTool.TextToImage,
            AiImageDraftPurpose.Draft, false, f.ArtistId, null, "prompt", "text-to-image@2-sketch",
            "[]", "[]", null, null, "gemini", "imagen-3");
        ch2Draft.Start(Guid.NewGuid());
        ch2Draft.MarkReady(chapterAsset.Id, chapterAsset.Sha256, "gemini", "imagen-3");
        ch2Draft.Discard(f.ArtistId);
        f.Db.Chapters.Add(ch2);
        f.Db.Pages.Add(page2);
        f.Db.Panels.Add(panel2);
        f.Db.AiImageDrafts.Add(ch2Draft);
        // Cho chương 1 đã qua giờ phát hành
        f.Db.Entry(f.Chapter).Property(c => c.PublishedAt).CurrentValue = now.AddMinutes(-1);
        await f.Db.SaveChangesAsync();

        (await cleanup.Handle(new CleanupAiImageDraftFilesCommand(afterRetention), default)).Should().Be(0, "ch2 chưa phát hành giữ cùng hash");

        // Khi ch2 cũng phát hành xong -> dọn được file dùng chung
        ch2.Approve();
        ch2.HandOff(f.ProducerId);
        ch2.Publish(now.AddMinutes(-1));
        await f.Db.SaveChangesAsync();

        (await cleanup.Handle(new CleanupAiImageDraftFilesCommand(afterRetention), default)).Should().Be(1);
        (await f.Db.Assets.AnyAsync(a => a.Id == chapterAsset.Id)).Should().BeFalse();
    }

    // ── 8. Nghiệm thu vòng 1: 1a, 1b, 2, 3, 4, 5 ──

    [Fact]
    public async Task LegacySnapshot_InkAiWithManualColorInManifest_PreservesIptcLabel_AndIgnoresFutureAi()
    {
        static string BuildLegacyJson(Guid chapterId, Guid pageId, Guid refId) =>
            $"{{\"chapterId\":\"{chapterId}\",\"chapterVersion\":1,\"pages\":[{{\"pageId\":\"{pageId}\",\"pageNumber\":1,\"canvasStreamVersion\":-1,\"artworkReferenceId\":\"{refId}\",\"artworkSha256\":\"sha\",\"panelArtworks\":null,\"widthPx\":1200,\"heightPx\":1800}}],\"frozenScriptVersionId\":null,\"cast\":[],\"panelVariants\":[],\"scriptRevisionIds\":[],\"bibleRevisionIds\":[]}}";

        // 1a) Ink dùng AI được duyệt <= CreatedAt + Color vẽ tay ghi trong manifest snapshot cũ -> giữ IPTC
        var f = new SceneFixture();
        var inkAiDraft = f.AddReadyDraft(f.Ink, AiImageDraftKind.Page);
        var inkAi = f.AddArtwork(f.Ink, 1, null, sourceDraftId: inkAiDraft.Id);
        var (_, inkSub) = f.ApproveStage(f.Ink, inkAi);

        var colorAsset = f.StoreValidPng(SKColors.DarkGreen);
        var colorManual = f.AddArtwork(f.Color, 1, null, hashChecked: true, asset: colorAsset);
        var (_, colorSub) = f.ApproveStage(f.Color, colorManual);

        var oldJson = BuildLegacyJson(f.Chapter.Id, f.Page.Id, colorManual.Id);
        var oldSnap = ChapterSnapshot.Create(
            f.Chapter.Id, 1, 1, f.ProducerId, oldJson, AiContentValidator.Sha256(oldJson), ContentLanguages.Original);
        f.Db.Entry(inkSub).Property(s => s.DecidedAt).CurrentValue = oldSnap.CreatedAt.AddMinutes(-5);
        f.Db.Entry(colorSub).Property(s => s.DecidedAt).CurrentValue = oldSnap.CreatedAt.AddMinutes(-1);

        f.Chapter.Approve();
        f.Chapter.HandOff(f.ProducerId);
        f.Chapter.Publish(DateTime.UtcNow.AddMinutes(-2));
        f.Db.ChapterSnapshots.Add(oldSnap);
        var ed = ChapterEdition.Create(f.Chapter.Id, ContentLanguages.Original);
        ed.Approve(oldSnap.Id, f.ProducerId);
        ed.SetMonetization(false, 0m, 0, f.PublisherId);
        ed.Publish(DateTime.UtcNow.AddMinutes(-2));
        f.Db.ChapterEditions.Add(ed);
        await f.Db.SaveChangesAsync();

        var reader = (await new GetPublicChapterQueryHandler(f.Db, new FakeCurrentUser())
            .Handle(new GetPublicChapterQuery(f.Chapter.Id), default)).Value!;
        reader.AiStages.Should().Equal(new PublicAiStageDto("ink", "Đi nét"));

        var pageImage = await GetPublicPageImageQueryHandler.LoadImageAsync(
            f.Db, f.Storage.Object, f.PageRepo.Object, Mock.Of<IPageLetteringCompositor>(),
            f.Chapter.Id, f.Page.Id, ContentLanguages.Original, default);
        pageImage.Should().NotBeNull();
        using var buf = new MemoryStream();
        await pageImage!.Content.CopyToAsync(buf);
        AiContentLabel.Read(buf.ToArray()).Should().Be(AiContentLabel.CompositeWithTrainedAlgorithmicMedia);

        // Ngược lại: tại mốc CreatedAt cả Ink lẫn Color đều vẽ tay, AI ở Ink chỉ duyệt SAU CreatedAt -> không gắn nhãn
        var f2 = new SceneFixture();
        var inkManual = f2.AddArtwork(f2.Ink, 1, null, hashChecked: true);
        var (inkTask2, inkManualSub) = f2.ApproveStage(f2.Ink, inkManual);
        var colorManual2 = f2.AddArtwork(f2.Color, 1, null, hashChecked: true, asset: f2.StoreValidPng(SKColors.Blue));
        var (_, colorSub2) = f2.ApproveStage(f2.Color, colorManual2);

        var oldJson2 = BuildLegacyJson(f2.Chapter.Id, f2.Page.Id, colorManual2.Id);
        var oldSnap2 = ChapterSnapshot.Create(
            f2.Chapter.Id, 1, 1, f2.ProducerId, oldJson2, AiContentValidator.Sha256(oldJson2), ContentLanguages.Original);
        f2.Db.Entry(inkManualSub).Property(s => s.DecidedAt).CurrentValue = oldSnap2.CreatedAt.AddMinutes(-5);
        f2.Db.Entry(colorSub2).Property(s => s.DecidedAt).CurrentValue = oldSnap2.CreatedAt.AddMinutes(-1);

        f2.Chapter.Approve();
        f2.Chapter.HandOff(f2.ProducerId);
        f2.Chapter.Publish(DateTime.UtcNow.AddMinutes(-2));
        f2.Db.ChapterSnapshots.Add(oldSnap2);
        var ed2 = ChapterEdition.Create(f2.Chapter.Id, ContentLanguages.Original);
        ed2.Approve(oldSnap2.Id, f2.ProducerId);
        ed2.SetMonetization(false, 0m, 0, f2.PublisherId);
        ed2.Publish(DateTime.UtcNow.AddMinutes(-2));
        f2.Db.ChapterEditions.Add(ed2);
        await f2.Db.SaveChangesAsync();

        var futureInkAiDraft = f2.AddReadyDraft(f2.Ink, AiImageDraftKind.Page);
        var futureInkAi = f2.AddArtwork(f2.Ink, 2, null, sourceDraftId: futureInkAiDraft.Id);
        inkTask2.Reopen("Sửa sau phát hành");
        await f2.Db.SaveChangesAsync();
        var (_, futureInkSub) = f2.ApproveStage(f2.Ink, futureInkAi);
        f2.Db.Entry(futureInkSub).Property(s => s.DecidedAt).CurrentValue = oldSnap2.CreatedAt.AddMinutes(5);
        await f2.Db.SaveChangesAsync();

        var pageImage2 = await GetPublicPageImageQueryHandler.LoadImageAsync(
            f2.Db, f2.Storage.Object, f2.PageRepo.Object, Mock.Of<IPageLetteringCompositor>(),
            f2.Chapter.Id, f2.Page.Id, ContentLanguages.Original, default);
        using var buf2 = new MemoryStream();
        await pageImage2!.Content.CopyToAsync(buf2);
        AiContentLabel.Read(buf2.ToArray()).Should().BeNull("tại mốc snapshot cũ chưa có AI ở bất kỳ công đoạn AiPixelsInFinal nào");
    }

    [Fact]
    public async Task NoSnapshot_GetEditionPageArt_WithUnsubmittedAiOrApprovedPriorAi_EmbedsIptcLabel()
    {
        var handler = (SceneFixture f) => new GetEditionPageArtQueryHandler(
            f.Db, f.Storage.Object, f.PageRepo.Object, Mock.Of<IPageLetteringCompositor>());

        // 1b-1) Ô chưa nộp lần nào, artwork mới nhất là ảnh AI -> FinalArtwork lấy bản mới nhất và vẫn phải gắn IPTC
        var f1 = new SceneFixture();
        var inkPng = f1.StoreValidPng(SKColors.Teal);
        var inkDraft = f1.AddReadyDraft(f1.Ink, AiImageDraftKind.Page, asset: inkPng);
        f1.AddArtwork(f1.Ink, 1, null, sourceDraftId: inkDraft.Id, asset: inkPng);

        var res1 = await handler(f1).Handle(new GetEditionPageArtQuery(f1.Chapter.Id, f1.Page.Id), default);
        res1.IsSuccess.Should().BeTrue(res1.ErrorMessage);
        using var buf1 = new MemoryStream();
        await res1.Value!.Content.CopyToAsync(buf1);
        AiContentLabel.Read(buf1.ToArray()).Should().Be(AiContentLabel.CompositeWithTrainedAlgorithmicMedia);

        // 1b-2) Ink đã duyệt có AI, Color mới tải lên bản vẽ tay chưa nộp -> FinalArtwork trả bản Color vẽ tay, vẫn giữ IPTC từ Ink
        var f2 = new SceneFixture();
        var inkDraft2 = f2.AddReadyDraft(f2.Ink, AiImageDraftKind.Page);
        var inkAi2 = f2.AddArtwork(f2.Ink, 1, null, sourceDraftId: inkDraft2.Id);
        f2.ApproveStage(f2.Ink, inkAi2);
        f2.AddArtwork(f2.Color, 1, null, hashChecked: true, asset: f2.StoreValidPng(SKColors.Orange));

        var res2 = await handler(f2).Handle(new GetEditionPageArtQuery(f2.Chapter.Id, f2.Page.Id), default);
        res2.IsSuccess.Should().BeTrue(res2.ErrorMessage);
        using var buf2 = new MemoryStream();
        await res2.Value!.Content.CopyToAsync(buf2);
        AiContentLabel.Read(buf2.ToArray()).Should().Be(AiContentLabel.CompositeWithTrainedAlgorithmicMedia);
    }

    [Fact]
    public async Task LoadImageAsync_CorruptSnapshotManifestJson_ThrowsInsteadOfFallingBackToLiveArtwork()
    {
        var f = new SceneFixture();
        var livePng = f.StoreValidPng(SKColors.Navy);
        var liveInk = f.AddArtwork(f.Ink, 1, null, hashChecked: true, asset: livePng);
        f.ApproveStage(f.Ink, liveInk);

        var corruptSnap = ChapterSnapshot.Create(
            f.Chapter.Id, 1, 1, f.ProducerId, "{invalid-json", "deadbeef", ContentLanguages.Original);
        f.Chapter.Approve();
        f.Chapter.HandOff(f.ProducerId);
        f.Chapter.Publish(DateTime.UtcNow.AddMinutes(-1));
        f.Db.ChapterSnapshots.Add(corruptSnap);
        var ed = ChapterEdition.Create(f.Chapter.Id, ContentLanguages.Original);
        ed.Approve(corruptSnap.Id, f.ProducerId);
        ed.SetMonetization(false, 0m, 0, f.PublisherId);
        ed.Publish(DateTime.UtcNow.AddMinutes(-1));
        f.Db.ChapterEditions.Add(ed);
        await f.Db.SaveChangesAsync();

        await FluentActions.Awaiting(() => GetPublicPageImageQueryHandler.LoadImageAsync(
                f.Db, f.Storage.Object, f.PageRepo.Object, Mock.Of<IPageLetteringCompositor>(),
                f.Chapter.Id, f.Page.Id, ContentLanguages.Original, default))
            .Should().ThrowAsync<JsonException>();

        // GetPublicChapterQueryHandler vẫn trả chương với nhãn null khi ManifestJson hỏng
        var reader = await new GetPublicChapterQueryHandler(f.Db, new FakeCurrentUser())
            .Handle(new GetPublicChapterQuery(f.Chapter.Id), default);
        reader.IsSuccess.Should().BeTrue();
        reader.Value!.AiStages.Should().BeNull();
        reader.Value.TranslationAiAssisted.Should().BeNull();
    }

    [Fact]
    public async Task RejectedSubmissionOnly_CurrentScopeFallsBackToLatestArtwork_WhileApprovedOnlyRemainsEmpty()
    {
        var f = new SceneFixture();
        var pencilManual = f.AddArtwork(f.Pencil, 1, null, hashChecked: true);
        f.ApproveStage(f.Pencil, pencilManual);
        var inkManual = f.AddArtwork(f.Ink, 1, null, hashChecked: true);
        f.ApproveStage(f.Ink, inkManual);

        var colorDraft = f.AddReadyDraft(f.Color, AiImageDraftKind.Page);
        var colorAiV1 = f.AddArtwork(f.Color, 1, null, sourceDraftId: colorDraft.Id);
        var rejectedSub = f.SubmitPendingStage(f.Color, colorAiV1);
        var colorTask = await f.Db.StageTasks.SingleAsync(t => t.Id == rejectedSub.StageTaskId);
        colorTask.OpenReview(f.EditorId);
        rejectedSub.Reject(f.EditorId, "Làm lại hoàn toàn");
        colorTask.RequestChanges(prerequisitesApproved: true);
        await f.Db.SaveChangesAsync();

        // Ô chỉ có lần nộp bị trả về (chưa có Approved/Pending): Current vẫn lấy bản mới nhất -> còn cờ AI
        var flagsWithAiLatest = (await AiImageProvenanceRules.PageFlagsAsync(f.Db, [f.Page.Id], default))[f.Page.Id];
        flagsWithAiLatest.HasAiInFinal.Should().BeTrue();
        flagsWithAiLatest.HasUneditedAi.Should().BeTrue();

        var approvedOnly = await AiImageProvenanceRules.SelectStageArtworksAsync(
            f.Db, [f.Page.Id], AiImageProvenanceRules.StageArtworkScope.ApprovedOnly, default);
        approvedOnly.Should().NotContain(x => x.PipelineStageId == f.Color.Id);

        // Artist tải bản vẽ tay mới khi đang sửa -> cờ Current chuyển sang bản mới nhất (hết AI)
        f.AddArtwork(f.Color, 2, null, hashChecked: true);
        var flagsAfterManualUpload = (await AiImageProvenanceRules.PageFlagsAsync(f.Db, [f.Page.Id], default))[f.Page.Id];
        flagsAfterManualUpload.HasAiInFinal.Should().BeFalse();
        flagsAfterManualUpload.HasUneditedAi.Should().BeFalse();
    }

    [Fact]
    public async Task ChapterSnapshotBuilder_CanvasStreamVersionZero_DoesNotQueryMartenAtVersionZero()
    {
        var f = new SceneFixture();
        var inkManual = f.AddArtwork(f.Ink, 1, null, hashChecked: true);
        f.ApproveStage(f.Ink, inkManual);

        // Nếu caller truyền nhầm version 0 vào Marten, mock cố tình trả Page có dịch AI để phát hiện bug
        var sneakyPage = Page.CreateNew(f.Chapter.Id, 2, LayoutFormat.StandardPage, 1200, 1800, 300);
        sneakyPage.AddElement("SPEECH_BALLOON", 10, 10, 200, 100, 1, f.ArtistId, "Xin chào");
        sneakyPage.BranchTranslationLayer("en", f.WriterId);
        var target = sneakyPage.ActiveTranslationLayer("en").Single();
        sneakyPage.UpsertTranslationElement("en", target.ElementId, "SPEECH_BALLOON", 10, 10, 200, 100, 0, 1,
            "Hello", null, null, f.WriterId, TranslationDisposition.Translated, null,
            providerUsed: TranslationProvider.Gemini, isFallbackUsed: false, isHumanEdited: false);

        f.PageRepo.Setup(p => p.GetStreamVersionsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, long> { [f.Page.Id] = 0L });
        f.PageRepo.Setup(p => p.GetAtVersionAsync(f.Page.Id, 0L, It.IsAny<CancellationToken>()))
            .ReturnsAsync(sneakyPage);

        var snap = await ChapterSnapshotBuilder.CreateAsync(f.Db, f.PageRepo.Object, f.Chapter, f.ProducerId, default, "en");
        var manifest = AiJson.Deserialize<SnapshotManifest>(snap.ManifestJson)!;

        manifest.TranslationAiAssisted.Should().BeFalse("CanvasStreamVersion == 0 không phải bản đã ghim ở Marten");
        f.PageRepo.Verify(p => p.GetAtVersionAsync(It.IsAny<Guid>(), 0L, It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData("whole-page")]
    [InlineData("all-panels")]
    [InlineData("missing-panel")]
    [InlineData("reopened")]
    [InlineData("is-input-outdated")]
    [InlineData("multiple-whole-pages")]
    public async Task ComputeInputFreshnessAsync_MatchesOriginalPriorInputResolvers_AcrossAllCases(string scenario)
    {
        var f = new SceneFixture();
        var whole1 = f.AddArtwork(f.Pencil, 1, null, hashChecked: true);
        var whole2 = f.AddArtwork(f.Pencil, 2, null, hashChecked: true);
        var p1Art = f.AddArtwork(f.Pencil, 1, f.Panel1.Id, hashChecked: true);
        var p2Art = f.AddArtwork(f.Pencil, 1, f.Panel2.Id, hashChecked: true);
        var staleOther = f.AddArtwork(f.Pencil, 9, null, hashChecked: true);

        StageTask pencilTask;
        switch (scenario)
        {
            case "whole-page":
                (pencilTask, _) = f.ApproveStage(f.Pencil, whole1);
                break;
            case "all-panels":
                (pencilTask, _) = f.ApproveStage(f.Pencil, p1Art, p2Art);
                break;
            case "missing-panel":
                (pencilTask, _) = f.ApproveStage(f.Pencil, p1Art);
                break;
            case "reopened":
                (pencilTask, _) = f.ApproveStage(f.Pencil, whole1);
                pencilTask.Reopen("Mở lại phác thảo");
                await f.Db.SaveChangesAsync();
                break;
            case "is-input-outdated":
                (pencilTask, _) = f.ApproveStage(f.Pencil, whole1);
                pencilTask.MarkInputOutdated("Kịch bản đổi");
                await f.Db.SaveChangesAsync();
                break;
            default: // multiple-whole-pages
                (pencilTask, _) = f.ApproveStage(f.Pencil, whole1, whole2);
                break;
        }

        var drafts = new List<(AiImageDraft Draft, AssetReference Artwork)>();
        void AddCase(AiImageDraftKind kind, Guid? panelId, Guid? inputRefId, IReadOnlyList<Guid>? srcIds, int version, Guid? baseId = null)
        {
            var d = f.AddReadyDraft(
                f.Ink, kind, panelId: panelId, inputAssetRefId: inputRefId,
                inputSourceRefIds: srcIds, baseRefId: baseId,
                patchPanelId: kind == AiImageDraftKind.Patch ? f.Panel1.Id : null);
            var a = f.AddArtwork(f.Ink, version, kind == AiImageDraftKind.Panel ? panelId : null, sourceDraftId: d.Id);
            drafts.Add((d, a));
        }

        var manualBase = f.AddArtwork(f.Ink, 1, null, hashChecked: true);
        // Page: khớp bản cả trang, khớp đủ 2 panel, và lệch
        AddCase(AiImageDraftKind.Page, null, whole1.Id, [whole1.Id], 2);
        AddCase(AiImageDraftKind.Page, null, null, [p1Art.Id, p2Art.Id], 3);
        AddCase(AiImageDraftKind.Page, null, staleOther.Id, [staleOther.Id], 4);
        // Patch: khớp bản cả trang, khớp đủ 2 panel, và lệch
        AddCase(AiImageDraftKind.Patch, null, whole1.Id, [whole1.Id], 5, manualBase.Id);
        AddCase(AiImageDraftKind.Patch, null, null, [p1Art.Id, p2Art.Id], 6, manualBase.Id);
        AddCase(AiImageDraftKind.Patch, null, staleOther.Id, [staleOther.Id], 7, manualBase.Id);
        // Panel: Panel1 khớp whole / panel, Panel2 khớp whole / panel, và lệch
        AddCase(AiImageDraftKind.Panel, f.Panel1.Id, whole1.Id, null, 2);
        AddCase(AiImageDraftKind.Panel, f.Panel1.Id, p1Art.Id, null, 3);
        AddCase(AiImageDraftKind.Panel, f.Panel2.Id, p2Art.Id, null, 2);
        AddCase(AiImageDraftKind.Panel, f.Panel1.Id, staleOther.Id, null, 4);

        var actual = await AiImageProvenanceRules.ComputeInputFreshnessAsync(
            f.Db, drafts.Select(x => x.Artwork).ToList(), default);

        var expectedPagePrior = await AiImageDraftRules.ResolveApprovedPriorPageInputAsync(
            f.Db, f.Chapter.Id, f.Page.Id, f.Ink.Id, default);
        var expectedPanel1Prior = await AiImageDraftRules.ApprovedPriorInputAsync(
            f.Db, f.Chapter.Id, f.Page.Id, f.Panel1.Id, f.Ink.Id, default);
        var expectedPanel2Prior = await AiImageDraftRules.ApprovedPriorInputAsync(
            f.Db, f.Chapter.Id, f.Page.Id, f.Panel2.Id, f.Ink.Id, default);

        foreach (var (draft, artwork) in drafts)
        {
            string expected;
            if (draft.Kind is AiImageDraftKind.Page or AiImageDraftKind.Patch)
            {
                expected = expectedPagePrior.Reason is not null
                    ? AiImageProvenanceRules.ArtworkInputFreshness.Unknown
                    : AiImageDraftRules.MatchesPageInput(draft, expectedPagePrior)
                        ? AiImageProvenanceRules.ArtworkInputFreshness.Current
                        : AiImageProvenanceRules.ArtworkInputFreshness.Outdated;
            }
            else
            {
                var priorPanelRef = draft.PanelId == f.Panel1.Id ? expectedPanel1Prior : expectedPanel2Prior;
                expected = priorPanelRef is null
                    ? AiImageProvenanceRules.ArtworkInputFreshness.Unknown
                    : priorPanelRef.Id == draft.InputAssetReferenceId
                        ? AiImageProvenanceRules.ArtworkInputFreshness.Current
                        : AiImageProvenanceRules.ArtworkInputFreshness.Outdated;
            }

            actual[artwork.Id].Should().Be(expected, $"scenario={scenario}, kind={draft.Kind}, panel={draft.PanelId}");
        }
    }
}
