using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiAgents.Models;
using PanelForge.Application.Features.AiImages.Commands.CleanupAiImageDraftFiles;
using PanelForge.Application.Features.AiImages.Commands.CreateAiImageDraft;
using PanelForge.Application.Features.AiImages.Commands.CreateAiPageDraft;
using PanelForge.Application.Features.AiImages.Commands.CreateBibleAiImageDraft;
using PanelForge.Application.Features.AiImages.Commands.DiscardAiImageDraft;
using PanelForge.Application.Features.AiImages.Commands.DownloadAiImageDraft;
using PanelForge.Application.Features.AiImages.Commands.DownloadAiImageDraftPage;
using PanelForge.Application.Features.AiImages.Commands.UseAiImageDraft;
using PanelForge.Application.Features.AiImages.Common;
using PanelForge.Application.Features.AiImages.Models;
using PanelForge.Application.Features.Assets.Commands.UploadArtwork;
using PanelForge.Application.Features.Assets.Common;
using PanelForge.Application.Features.Assets.Models;
using PanelForge.Application.Features.Panels.Services;
using PanelForge.Application.Features.TaskGrid.Commands.AssignStageTaskLots;
using PanelForge.Application.Features.TaskGrid.Commands.SubmitStageTasks;
using PanelForge.Application.Features.TaskGrid.Models;
using PanelForge.Domain.Entities.Ai;
using PanelForge.Domain.Entities.Assets;
using PanelForge.Domain.Entities.Bible;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Identity;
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

public sealed class UseDownloadAndRule2Tests
{
    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    private readonly Mock<IAssetStorage> _storage = new();
    private readonly Mock<IPageRepository> _pages = new();
    private readonly Dictionary<string, byte[]> _blobs = [];

    public UseDownloadAndRule2Tests()
    {
        _storage.Setup(s => s.SaveAsync(It.IsAny<string>(), It.IsAny<byte[]>(), It.IsAny<AssetObjectInfo?>(), It.IsAny<CancellationToken>()))
            .Callback((string key, byte[] bytes, AssetObjectInfo? _, CancellationToken _) => _blobs[key] = bytes)
            .Returns(Task.CompletedTask);
        _storage.Setup(s => s.OpenReadAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string key, CancellationToken _) => _blobs.TryGetValue(key, out var bytes) ? new MemoryStream(bytes) : null);
        _storage.Setup(s => s.DeleteAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback((string key, CancellationToken _) => _blobs.Remove(key))
            .Returns(Task.CompletedTask);
        _pages.Setup(p => p.GetStreamVersionAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync(1L);
    }

    private static byte[] PngBytes(bool colored, byte salt = 0)
    {
        using var bmp = new SKBitmap(200, 300);
        bmp.Erase(colored ? SKColors.Red : SKColors.White);
        if (!colored) bmp.Erase(SKColors.Black, new SKRectI(10, 10, 80, 80));
        using var img = bmp.Encode(SKEncodedImageFormat.Png, 100);
        var raw = img.ToArray();
        if (salt == 0) return raw;
        var extra = new byte[raw.Length + 1];
        raw.CopyTo(extra, 0);
        extra[^1] = salt;
        return extra;
    }

    private Asset StoreBlob(Guid workspaceId, byte[] bytes)
    {
        var hash = AssetRules.ComputeSha256(bytes);
        var asset = Asset.Create(workspaceId, hash, bytes.Length, "image/png");
        _blobs[asset.StorageKey] = bytes;
        _db.Assets.Add(asset);
        return asset;
    }

    private async Task<AiImageDraft> CreateReadyPageDraftAsync(PageSeed s, bool colored = false, AiImageCheckResult? check = null,
        byte salt = 0)
    {
        var created = await new CreateAiPageDraftCommandHandler(_db, new WorkspaceAuthorizationService(_db), PageSeed.Keys(),
            new AiAgentSettings(), _storage.Object).Handle(s.Command, default);
        Assert.True(created.IsSuccess, created.ErrorMessage);
        var draft = await _db.AiImageDrafts.SingleAsync(d => d.Id == created.Value!.Id);
        var asset = StoreBlob(s.Series.WorkspaceId, PngBytes(colored, salt));
        draft.Start(Guid.NewGuid());
        draft.MarkReady(asset.Id, asset.Sha256, draft.Provider, draft.Model, check);
        await _db.SaveChangesAsync();
        return draft;
    }

    private Task<Result<AssetReferenceDto>> UseAsync(Guid seriesId, Guid draftId, Guid userId, bool acceptOutdated = false) =>
        new UseAiImageDraftCommandHandler(_db, _pages.Object, _storage.Object, new SkiaImageThumbnailer(),
            new WorkspaceAuthorizationService(_db))
            .Handle(new UseAiImageDraftCommand(seriesId, draftId, userId, acceptOutdated), default);

    private Task<Result<AssetDownloadDto>> DownloadAsync(Guid seriesId, Guid draftId, Guid userId) =>
        new DownloadAiImageDraftCommandHandler(_db, _storage.Object, new WorkspaceAuthorizationService(_db))
            .Handle(new DownloadAiImageDraftCommand(seriesId, draftId, userId), default);

    private Task<Result<AiImageDraftDto>> DiscardAsync(Guid seriesId, Guid draftId, Guid userId) =>
        new DiscardAiImageDraftCommandHandler(_db, new WorkspaceAuthorizationService(_db))
            .Handle(new DiscardAiImageDraftCommand(seriesId, draftId, userId), default);

    private Task<Result<IReadOnlyList<StageTaskDto>>> SubmitAsync(Guid chapterId, Guid userId, params StageTask[] tasks) =>
        new SubmitStageTasksCommandHandler(_db, _pages.Object, _storage.Object, new SkiaImageThumbnailer())
            .Handle(new SubmitStageTasksCommand(chapterId, tasks.Select(t => t.Id).ToList(), userId), default);

    private static byte[] ManualPng(byte seed)
    {
        var bytes = new byte[64];
        new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }.CopyTo(bytes, 0);
        bytes[^1] = seed;
        return bytes;
    }

    private async Task<AssetReference> AddApprovedPriorAsync(PageSeed s, string priorSlug, Guid? panelId = null)
    {
        var priorStage = await _db.PipelineStages.SingleAsync(st => st.PipelineDefinitionId == s.Stage.PipelineDefinitionId && st.Slug == priorSlug);
        var priorCell = StageTask.Create(s.Series.Id, s.Chapter.Id, priorStage.Id, s.Page.Id);
        priorCell.AssignTo(Guid.NewGuid(), true);
        priorCell.Start(true);
        var asset = StoreBlob(s.Series.WorkspaceId, PngBytes(colored: false, salt: 3));
        var art = AssetReference.Create(asset.Id, s.Series.WorkspaceId, s.Chapter.Id, s.Page.Id,
            priorStage.Id, 1, null, "prior.png", s.Artist, panelId);
        var sub = StageTaskSubmission.Create(priorCell.Id, s.Chapter.Id, s.Artist, 1, [art.Id], autoApproved: true);
        priorCell.Submit(sub.Id, false);
        _db.AddRange(priorCell, art, sub);
        await _db.SaveChangesAsync();
        return art;
    }

    private async Task<(User SecondArtist, StageTask Cell)> ReassignToNewArtistAsync(PageSeed s)
    {
        var artist2 = User.Create("artist2@panelforge.local", "Artist 2");
        _db.Users.Add(artist2);
        _db.WorkspaceMembers.Add(WorkspaceMember.Create(s.Series.WorkspaceId, artist2.Id, WorkspaceRole.Member));
        _db.SeriesMembers.Add(SeriesMember.Create(s.Series.Id, artist2.Id, WorkspaceRole.Artist));
        var lot2 = StageTaskLot.Create(s.Series.Id, s.Chapter.Id, s.Stage.Id, artist2.Id, WorkspaceRole.Artist, s.Producer, null, null);
        _db.StageTaskLots.Add(lot2);
        s.Cell.AssignTo(lot2.Id, true);
        s.Cell.Start(true);
        await _db.SaveChangesAsync();
        return (artist2, s.Cell);
    }

    // ── UseAiImageDraft: Page & Patch ──

    [Fact]
    public async Task UsePageDraft_Succeeds_CreatesWholePageRef_FlagsBalloonFit_AndBlocksDoubleUse()
    {
        var s = await PageSeed.CreateAsync(_db, "ink");
        await AddApprovedPriorAsync(s, "pencil");
        s.Page.AddElement("SPEECH_BALLOON", 60, 60, 200, 100, 1, s.Artist, content: "Hello", panelId: s.Panel.Id);
        _pages.Setup(p => p.GetAsync(s.Page.Id, It.IsAny<CancellationToken>())).ReturnsAsync(s.Page);
        var draft = await CreateReadyPageDraftAsync(s);

        var first = await UseAsync(s.Series.Id, draft.Id, s.Artist);

        Assert.True(first.IsSuccess, first.ErrorMessage);
        Assert.Null(first.Value!.PanelId);
        Assert.Equal(draft.Id, first.Value.SourceAiImageDraftId);
        Assert.Equal(1, first.Value.VersionNumber);
        Assert.NotNull((await _db.Panels.AsNoTracking().SingleAsync(p => p.Id == s.Panel.Id)).BalloonCheckRequestedAt);

        var second = await UseAsync(s.Series.Id, draft.Id, s.Artist);
        Assert.Equal(ResultErrorCodes.Conflict, second.ErrorCode);
        Assert.Equal(1, await _db.AssetReferences.CountAsync(r => r.PipelineStageId == s.Stage.Id));
    }

    [Fact]
    public async Task UsePageDraft_Fails409_WhenLayoutChanged_OrPriorInputChanged_OrHasBlockingErrors()
    {
        var s = await PageSeed.CreateAsync(_db, "ink");
        var priorPanelArt = await AddApprovedPriorAsync(s, "pencil", s.Panel.Id);
        var blockedDraft = await CreateReadyPageDraftAsync(s, check: new([new("SLOT_EMPTY", "Khung trống.", s.Panel.Id)], []));

        var blocked = await UseAsync(s.Series.Id, blockedDraft.Id, s.Artist);
        Assert.Equal(ResultErrorCodes.Conflict, blocked.ErrorCode);
        var issues = Assert.IsAssignableFrom<IReadOnlyList<AiImageCheckIssue>>(blocked.ErrorDetails);
        Assert.Contains(issues, i => i.Code == "SLOT_EMPTY" && i.PanelId == s.Panel.Id);

        blockedDraft.Discard(s.Artist);
        await _db.SaveChangesAsync();

        var draft = await CreateReadyPageDraftAsync(s, salt: 5);
        // Layout đổi -> 409
        var originalBox = s.Panel.BoundingBox;
        s.Panel.UpdateBoundingBox("""{"unit":"px","x":60,"y":60,"width":850,"height":550}""");
        await _db.SaveChangesAsync();
        Assert.Equal(ResultErrorCodes.Conflict, (await UseAsync(s.Series.Id, draft.Id, s.Artist)).ErrorCode);

        s.Panel.UpdateBoundingBox(originalBox);
        await _db.SaveChangesAsync();

        // Đầu vào bước trước đổi (bản mới ở bước trước cho cùng panel hoặc cả trang) -> 409
        var pencilStage = await _db.PipelineStages.SingleAsync(st => st.Id == priorPanelArt.PipelineStageId);
        var priorCell = await _db.StageTasks.SingleAsync(t => t.PipelineStageId == pencilStage.Id && t.PageId == s.Page.Id);
        var artV2 = AssetReference.Create(priorPanelArt.AssetId, s.Series.WorkspaceId, s.Chapter.Id, s.Page.Id,
            pencilStage.Id, 2, null, "prior2.png", s.Artist, null);
        var sub2 = StageTaskSubmission.Create(priorCell.Id, s.Chapter.Id, s.Artist, 2, [artV2.Id], autoApproved: true);
        priorCell.Reopen();
        priorCell.Start(true);
        priorCell.Submit(sub2.Id, false);
        _db.AddRange(artV2, sub2);
        await _db.SaveChangesAsync();

        Assert.Equal(ResultErrorCodes.Conflict, (await UseAsync(s.Series.Id, draft.Id, s.Artist)).ErrorCode);
    }

    [Fact]
    public async Task UsePageDraft_ContentChanged_RequiresAcceptOutdatedContent()
    {
        var s = await PageSeed.CreateAsync(_db);
        var line = ScriptLine.Create(s.Chapter.Id, 1, stageDirection: "Rain", kind: ScriptLineKind.Action);
        line.AssignToPanel(s.Panel.Id);
        _db.Add(line);
        await _db.SaveChangesAsync();

        var draft = await CreateReadyPageDraftAsync(s);
        line.UpdateContent(null, "Storm");
        await _db.SaveChangesAsync();

        Assert.Equal(ResultErrorCodes.AiDraftOutdated, (await UseAsync(s.Series.Id, draft.Id, s.Artist)).ErrorCode);
        var accepted = await UseAsync(s.Series.Id, draft.Id, s.Artist, acceptOutdated: true);
        Assert.True(accepted.IsSuccess, accepted.ErrorMessage);
    }

    [Fact]
    public async Task UsePageAndPanelDraft_EnforcesCellAssignment_AndApprovedCellGate_IgnoresOldAiSubmission()
    {
        var s = await PageSeed.CreateAsync(_db);
        var pageDraft = await CreateReadyPageDraftAsync(s);
        var panelDraft = AiImageDraft.Create(s.Series.WorkspaceId, s.Series.Id, s.Chapter.Id, s.Page.Id, s.Panel.Id,
            s.Stage.Id, AiImageTool.TextToImage, AiImageDraftPurpose.Draft, false, s.Artist, null, "p",
            "text-to-image@2-finished", "[]", "[]", null, null, "Gemini", "m");
        var panelAsset = StoreBlob(s.Series.WorkspaceId, PngBytes(colored: false, salt: 9));
        panelDraft.Start(Guid.NewGuid());
        panelDraft.MarkReady(panelAsset.Id, panelAsset.Sha256, "Gemini", "m");
        // Tạo AiChapterSubmission Submitted (luồng Q45 cũ) -> không còn chặn Use ở chương có lưới
        _db.AiImageDrafts.Add(panelDraft);
        _db.AiChapterSubmissions.Add(AiChapterSubmission.Create(s.Series.WorkspaceId, s.Series.Id, s.Chapter.Id,
            AiChapterSubmissionAction.Submitted, s.Producer));
        await _db.SaveChangesAsync();

        // Đổi người giữ ô: người cũ bị 403, người mới dùng được
        var (artist2, cell) = await ReassignToNewArtistAsync(s);
        Assert.Equal(ResultErrorCodes.Forbidden, (await UseAsync(s.Series.Id, pageDraft.Id, s.Artist)).ErrorCode);

        // Ô Submitted vẫn dùng và tải được; UnderReview và Approved bị 409; ReworkRequired vẫn dùng và tải được (cả Page và Panel)
        var pageDraftSubmitted = await CreateReadyPageDraftAsync(s with { Artist = artist2.Id }, salt: 21);
        var panelDraftSubmitted = AiImageDraft.Create(s.Series.WorkspaceId, s.Series.Id, s.Chapter.Id, s.Page.Id, s.Panel.Id,
            s.Stage.Id, AiImageTool.TextToImage, AiImageDraftPurpose.Draft, false, artist2.Id, null, "p",
            "text-to-image@2-finished", "[]", "[]", null, null, "Gemini", "m");
        var panelAssetSubmitted = StoreBlob(s.Series.WorkspaceId, PngBytes(colored: false, salt: 22));
        panelDraftSubmitted.Start(Guid.NewGuid());
        panelDraftSubmitted.MarkReady(panelAssetSubmitted.Id, panelAssetSubmitted.Sha256, "Gemini", "m");
        _db.AiImageDrafts.Add(panelDraftSubmitted);
        cell.Submit(Guid.NewGuid(), isApprovalGate: true);
        await _db.SaveChangesAsync();

        Assert.True((await DownloadAsync(s.Series.Id, pageDraft.Id, artist2.Id)).IsSuccess);
        Assert.True((await DownloadAsync(s.Series.Id, panelDraft.Id, artist2.Id)).IsSuccess);
        Assert.True((await UseAsync(s.Series.Id, pageDraftSubmitted.Id, artist2.Id)).IsSuccess);
        Assert.True((await UseAsync(s.Series.Id, panelDraftSubmitted.Id, artist2.Id)).IsSuccess);

        cell.OpenReview(s.Producer);
        await _db.SaveChangesAsync();
        Assert.Equal(ResultErrorCodes.Conflict, (await DownloadAsync(s.Series.Id, pageDraft.Id, artist2.Id)).ErrorCode);
        Assert.Equal(ResultErrorCodes.Conflict, (await UseAsync(s.Series.Id, pageDraft.Id, artist2.Id)).ErrorCode);
        Assert.Equal(ResultErrorCodes.Conflict, (await UseAsync(s.Series.Id, panelDraft.Id, artist2.Id)).ErrorCode);

        cell.Approve();
        await _db.SaveChangesAsync();
        Assert.Equal(ResultErrorCodes.Conflict, (await DownloadAsync(s.Series.Id, pageDraft.Id, artist2.Id)).ErrorCode);
        Assert.Equal(ResultErrorCodes.Conflict, (await UseAsync(s.Series.Id, pageDraft.Id, artist2.Id)).ErrorCode);
        Assert.Equal(ResultErrorCodes.Conflict, (await UseAsync(s.Series.Id, panelDraft.Id, artist2.Id)).ErrorCode);

        cell.Reopen();
        await _db.SaveChangesAsync();
        Assert.Equal(StageTaskStatus.ReworkRequired, cell.Status);
        Assert.True((await DownloadAsync(s.Series.Id, pageDraft.Id, artist2.Id)).IsSuccess);
        Assert.True((await DownloadAsync(s.Series.Id, panelDraft.Id, artist2.Id)).IsSuccess);
        Assert.True((await UseAsync(s.Series.Id, pageDraft.Id, artist2.Id)).IsSuccess);
        Assert.True((await UseAsync(s.Series.Id, panelDraft.Id, artist2.Id)).IsSuccess);
    }

    [Fact]
    public async Task UsePageDraft_ColoredOrStorageErrorOnMonochromeStage_Returns409_NoVersionCreated()
    {
        var s = await PageSeed.CreateAsync(_db);
        var coloredDraft = await CreateReadyPageDraftAsync(s, colored: true);
        Assert.Equal(ResultErrorCodes.Conflict, (await UseAsync(s.Series.Id, coloredDraft.Id, s.Artist)).ErrorCode);
        Assert.Equal(0, await _db.AssetReferences.CountAsync());

        coloredDraft.Discard(s.Artist);
        await _db.SaveChangesAsync();

        var monoDraft = await CreateReadyPageDraftAsync(s, colored: false);
        _storage.Setup(st => st.OpenReadAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException("R2 down"));
        Assert.Equal(ResultErrorCodes.Conflict, (await UseAsync(s.Series.Id, monoDraft.Id, s.Artist)).ErrorCode);
        Assert.Equal(AiImageDraftStatus.Ready, (await _db.AiImageDrafts.AsNoTracking().SingleAsync(d => d.Id == monoDraft.Id)).Status);
        Assert.Equal(0, await _db.AssetReferences.CountAsync());
    }

    [Fact]
    public async Task UsePatchDraft_RequiresLatestWholePageVersion_AndCreatesNextWholePageVersion()
    {
        var s = await PageSeed.CreateAsync(_db);
        var asset1 = StoreBlob(s.Series.WorkspaceId, PngBytes(colored: false, salt: 1));
        var v1 = AssetReference.Create(asset1.Id, s.Series.WorkspaceId, s.Chapter.Id, s.Page.Id, s.Stage.Id, 1, null, "v1.png", s.Artist);
        _db.AssetReferences.Add(v1);
        await _db.SaveChangesAsync();

        var geom = PageGeometry.Read(s.Page.WidthPx, s.Page.HeightPx, [s.Panel], [new PageCanvas(800, 1200)]).Value!;
        var hash = PageGeometry.Hash(geom);
        var snap = new PageDraftSnapshot(geom, []).Write();

        var patch1 = AiImageDraft.CreateForPatch(s.Series.WorkspaceId, s.Series.Id, s.Chapter.Id, s.Page.Id, s.Stage.Id,
            v1.Id, s.Panel.Id, AiImageTool.TextToImage, s.Artist, null, "patch", "patch-text-to-image@1",
            "[]", "[]", null, null, "Gemini", "m", snap, hash);
        var patchAsset1 = StoreBlob(s.Series.WorkspaceId, PngBytes(colored: false, salt: 2));
        patch1.Start(Guid.NewGuid());
        patch1.MarkReady(patchAsset1.Id, patchAsset1.Sha256, "Gemini", "m", new AiImageCheckResult([], []));

        var patch2 = AiImageDraft.CreateForPatch(s.Series.WorkspaceId, s.Series.Id, s.Chapter.Id, s.Page.Id, s.Stage.Id,
            v1.Id, s.Panel.Id, AiImageTool.TextToImage, s.Artist, null, "patch", "patch-text-to-image@1",
            "[]", "[]", null, null, "Gemini", "m", snap, hash);
        var patchAsset2 = StoreBlob(s.Series.WorkspaceId, PngBytes(colored: false, salt: 3));
        patch2.Start(Guid.NewGuid());
        patch2.MarkReady(patchAsset2.Id, patchAsset2.Sha256, "Gemini", "m", new AiImageCheckResult([], []));
        _db.AiImageDrafts.AddRange(patch1, patch2);
        await _db.SaveChangesAsync();

        var used = await UseAsync(s.Series.Id, patch1.Id, s.Artist);
        Assert.True(used.IsSuccess, used.ErrorMessage);
        Assert.Equal(2, used.Value!.VersionNumber);
        Assert.Null(used.Value.PanelId);

        // Bản vá thứ 2 vẫn trỏ BaseReferenceId = v1 trong khi bản mới nhất đã là v2 -> 409
        var stale = await UseAsync(s.Series.Id, patch2.Id, s.Artist);
        Assert.Equal(ResultErrorCodes.Conflict, stale.ErrorCode);
    }

    [Fact]
    public async Task UsePatchDraft_NewerPanelArtworkOrMissingCheckResult_Returns409_DraftStaysReady()
    {
        var s = await PageSeed.CreateAsync(_db);
        var asset1 = StoreBlob(s.Series.WorkspaceId, PngBytes(colored: false, salt: 1));
        var v1 = AssetReference.Create(asset1.Id, s.Series.WorkspaceId, s.Chapter.Id, s.Page.Id, s.Stage.Id, 1, null, "v1.png", s.Artist);
        _db.AssetReferences.Add(v1);
        await _db.SaveChangesAsync();

        var geom = PageGeometry.Read(s.Page.WidthPx, s.Page.HeightPx, [s.Panel], [new PageCanvas(800, 1200)]).Value!;
        var hash = PageGeometry.Hash(geom);
        var snap = new PageDraftSnapshot(geom, []).Write();

        var patchNoCheck = AiImageDraft.CreateForPatch(s.Series.WorkspaceId, s.Series.Id, s.Chapter.Id, s.Page.Id, s.Stage.Id,
            v1.Id, s.Panel.Id, AiImageTool.TextToImage, s.Artist, null, "patch", "patch-text-to-image@1",
            "[]", "[]", null, null, "Gemini", "m", snap, hash);
        var noCheckAsset = StoreBlob(s.Series.WorkspaceId, PngBytes(colored: false, salt: 4));
        patchNoCheck.Start(Guid.NewGuid());
        patchNoCheck.MarkReady(noCheckAsset.Id, noCheckAsset.Sha256, "Gemini", "m");

        var patchValid = AiImageDraft.CreateForPatch(s.Series.WorkspaceId, s.Series.Id, s.Chapter.Id, s.Page.Id, s.Stage.Id,
            v1.Id, s.Panel.Id, AiImageTool.TextToImage, s.Artist, null, "patch", "patch-text-to-image@1",
            "[]", "[]", null, null, "Gemini", "m", snap, hash);
        var validAsset = StoreBlob(s.Series.WorkspaceId, PngBytes(colored: false, salt: 5));
        patchValid.Start(Guid.NewGuid());
        patchValid.MarkReady(validAsset.Id, validAsset.Sha256, "Gemini", "m", new AiImageCheckResult([], []));
        _db.AiImageDrafts.AddRange(patchNoCheck, patchValid);
        await _db.SaveChangesAsync();

        // Patch không có CheckResult -> 409, nháp vẫn Ready
        var missingCheck = await UseAsync(s.Series.Id, patchNoCheck.Id, s.Artist);
        Assert.Equal(ResultErrorCodes.Conflict, missingCheck.ErrorCode);
        Assert.Equal(AiImageDraftStatus.Ready, (await _db.AiImageDrafts.AsNoTracking().SingleAsync(d => d.Id == patchNoCheck.Id)).Status);

        // Ảnh khung tải lên mới hơn bản nền v1 -> 409, nháp vẫn Ready và không tạo bản cả trang mới
        await Task.Delay(25);
        var newerPanelAsset = StoreBlob(s.Series.WorkspaceId, PngBytes(colored: false, salt: 6));
        _db.AssetReferences.Add(AssetReference.Create(newerPanelAsset.Id, s.Series.WorkspaceId, s.Chapter.Id, s.Page.Id,
            s.Stage.Id, 1, null, "panel.png", s.Artist, s.Panel.Id));
        await _db.SaveChangesAsync();

        var newerPanel = await UseAsync(s.Series.Id, patchValid.Id, s.Artist);
        Assert.Equal(ResultErrorCodes.Conflict, newerPanel.ErrorCode);
        Assert.Equal(AiImageDraftStatus.Ready, (await _db.AiImageDrafts.AsNoTracking().SingleAsync(d => d.Id == patchValid.Id)).Status);
        Assert.Equal(1, await _db.AssetReferences.CountAsync(r => r.PanelId == null));
    }

    // ── Download & Upload ──

    [Fact]
    public async Task DownloadPageDraft_WorksEvenWhenBlocked_RecordsNullPanel_AndCarriesLineageToPanelUpload()
    {
        var s = await PageSeed.CreateAsync(_db);
        var draft = await CreateReadyPageDraftAsync(s, check: new([new("SLOT_EMPTY", "Khung trống.", s.Panel.Id)], []));

        // DownloadPage ZIP từ chối nháp cả trang bằng 400 (không 500)
        var zipAttempt = await new DownloadAiImageDraftPageCommandHandler(_db, _storage.Object, new WorkspaceAuthorizationService(_db))
            .Handle(new DownloadAiImageDraftPageCommand(s.Series.Id, s.Page.Id, [draft.Id], s.Artist), default);
        Assert.Equal(ResultErrorCodes.Validation, zipAttempt.ErrorCode);

        // Download trực tiếp thành công dù nháp bị kiểm chặn, ghi PanelId = null
        var dl = await DownloadAsync(s.Series.Id, draft.Id, s.Artist);
        Assert.True(dl.IsSuccess, dl.ErrorMessage);
        var row = await _db.AiImageDraftDownloads.SingleAsync();
        Assert.Null(row.PanelId);
        Assert.Equal(draft.Id, row.DraftId);

        // Sau đó tải artwork cho MỘT panel -> vẫn ăn dấu tải từ nháp cả trang
        var panelFile = ManualPng(7);
        var upload = await new UploadArtworkCommandHandler(_db, _storage.Object, _pages.Object).Handle(
            new UploadArtworkCommand(s.Chapter.Id, s.Page.Id, s.Stage.Id, s.Artist, panelFile, "p1.png",
                AssetRules.ComputeSha256(panelFile), null, s.Panel.Id), default);
        Assert.True(upload.IsSuccess, upload.ErrorMessage);
        Assert.Contains(draft.Id, upload.Value!.AiDownloadDraftIds!);
        Assert.True(upload.Value.HasAiLineage);

        // Ô Approved -> 409 khi Download
        s.Cell.Submit(Guid.NewGuid(), isApprovalGate: false);
        await _db.SaveChangesAsync();
        Assert.Equal(ResultErrorCodes.Conflict, (await DownloadAsync(s.Series.Id, draft.Id, s.Artist)).ErrorCode);
    }

    [Fact]
    public async Task DownloadPageDraft_PanelUploadLineage_CoversTwoPanels_ManualSecondUploadClean_DeclineIsolated_RedownloadReattaches_LayoutReplaceCarriesLineage()
    {
        var s = await PageSeed.CreateAsync(_db);
        var panel2 = Panel.Create(s.Page.Id, 2, 2, """{"unit":"px","x":50,"y":700,"width":900,"height":600}""", "Sun");
        _db.Panels.Add(panel2);
        await _db.SaveChangesAsync();

        Task<Result<AssetReferenceDto>> UploadPanelAsync(PageSeed seed, Guid panelId, byte pngSeed, bool decline = false)
        {
            var bytes = ManualPng(pngSeed);
            return new UploadArtworkCommandHandler(_db, _storage.Object, _pages.Object).Handle(
                new UploadArtworkCommand(seed.Chapter.Id, seed.Page.Id, seed.Stage.Id, seed.Artist, bytes,
                    $"p-{pngSeed}.png", AssetRules.ComputeSha256(bytes), null, panelId, decline), default);
        }

        // 1. Tải nháp cả trang rồi tải lên khung 1 và khung 2 -> cả hai đều mang HasAiLineage
        var draft1 = await CreateReadyPageDraftAsync(s, salt: 1);
        Assert.True((await DownloadAsync(s.Series.Id, draft1.Id, s.Artist)).IsSuccess);

        var up1 = await UploadPanelAsync(s, s.Panel.Id, 11);
        var up2 = await UploadPanelAsync(s, panel2.Id, 12);
        Assert.True(up1.IsSuccess, up1.ErrorMessage);
        Assert.True(up2.IsSuccess, up2.ErrorMessage);
        Assert.Contains(draft1.Id, up1.Value!.AiDownloadDraftIds!);
        Assert.Contains(draft1.Id, up2.Value!.AiDownloadDraftIds!);
        Assert.True(up1.Value.HasAiLineage);
        Assert.True(up2.Value.HasAiLineage);

        // 2. Khung 1 tải lần hai bản vẽ tay -> không dính lại draft1
        var up1Manual = await UploadPanelAsync(s, s.Panel.Id, 13);
        Assert.True(up1Manual.IsSuccess, up1Manual.ErrorMessage);
        Assert.Empty(up1Manual.Value!.AiDownloadDraftIds!);
        Assert.False(up1Manual.Value.HasAiLineage);

        // 3. Khai DeclineDownloadedAi ở khung 1 không ảnh hưởng khung 2
        draft1.Discard(s.Artist);
        await _db.SaveChangesAsync();
        var draft2 = await CreateReadyPageDraftAsync(s, salt: 2);
        Assert.True((await DownloadAsync(s.Series.Id, draft2.Id, s.Artist)).IsSuccess);

        var up1Decline = await UploadPanelAsync(s, s.Panel.Id, 14, decline: true);
        Assert.True(up1Decline.IsSuccess, up1Decline.ErrorMessage);
        Assert.Contains(draft2.Id, up1Decline.Value!.AiDownloadDraftIds!);
        Assert.False(up1Decline.Value.HasAiLineage);

        var up2AfterDecline = await UploadPanelAsync(s, panel2.Id, 15, decline: false);
        Assert.True(up2AfterDecline.IsSuccess, up2AfterDecline.ErrorMessage);
        Assert.Contains(draft2.Id, up2AfterDecline.Value!.AiDownloadDraftIds!);
        Assert.True(up2AfterDecline.Value.HasAiLineage);

        // 4. Tải lại nháp draft2 lần nữa -> khung 1 dính lại
        Assert.True((await DownloadAsync(s.Series.Id, draft2.Id, s.Artist)).IsSuccess);
        var up1Redownload = await UploadPanelAsync(s, s.Panel.Id, 16);
        Assert.True(up1Redownload.IsSuccess, up1Redownload.ErrorMessage);
        Assert.Contains(draft2.Id, up1Redownload.Value!.AiDownloadDraftIds!);
        Assert.True(up1Redownload.Value.HasAiLineage);
    }

    [Fact]
    public async Task DownloadPanelDraft_AfterLayoutReplace_NewPanelCarriesAiLineage()
    {
        var s = await PageSeed.CreateAsync(_db);
        var panelDraft = AiImageDraft.Create(s.Series.WorkspaceId, s.Series.Id, s.Chapter.Id, s.Page.Id, s.Panel.Id,
            s.Stage.Id, AiImageTool.TextToImage, AiImageDraftPurpose.Draft, false, s.Artist, null, "p",
            "text-to-image@1", "[]", "[]", null, null, "Gemini", "m");
        var panelAsset = StoreBlob(s.Series.WorkspaceId, PngBytes(colored: false, salt: 9));
        panelDraft.Start(Guid.NewGuid());
        panelDraft.MarkReady(panelAsset.Id, panelAsset.Sha256, "Gemini", "m");
        _db.AiImageDrafts.Add(panelDraft);
        await _db.SaveChangesAsync();

        Assert.True((await DownloadAsync(s.Series.Id, panelDraft.Id, s.Artist)).IsSuccess);
        var replaced = await new PageLayoutReplacer(_db, _pages.Object, new PassThroughUnitOfWork())
            .ReplaceAsync(s.Page, [Panel.Create(s.Page.Id, 2, 1, s.Panel.BoundingBox, "New panel")], s.Artist, default);
        var newPanel = Assert.Single(replaced.Panels);
        Assert.NotEqual(s.Panel.Id, newPanel.Id);

        var bytes = ManualPng(17);
        var upNewPanel = await new UploadArtworkCommandHandler(_db, _storage.Object, _pages.Object).Handle(
            new UploadArtworkCommand(s.Chapter.Id, s.Page.Id, s.Stage.Id, s.Artist, bytes,
                "p-17.png", AssetRules.ComputeSha256(bytes), null, newPanel.Id), default);
        Assert.True(upNewPanel.IsSuccess, upNewPanel.ErrorMessage);
        Assert.Contains(panelDraft.Id, upNewPanel.Value!.AiDownloadDraftIds!);
        Assert.True(upNewPanel.Value.HasAiLineage);
    }

    // ── Discard ──

    [Fact]
    public async Task Discard_AllowsCurrentCellArtist_QueuedExcludesFromTryLimit_BibleStaysRestricted()
    {
        var s = await PageSeed.CreateAsync(_db);
        var ready = await CreateReadyPageDraftAsync(s);
        var queued = await new CreateAiPageDraftCommandHandler(_db, new WorkspaceAuthorizationService(_db), PageSeed.Keys(),
            new AiAgentSettings(), _storage.Object).Handle(s.Command, default);
        Assert.True(queued.IsSuccess, queued.ErrorMessage);
        var (artist2, _) = await ReassignToNewArtistAsync(s);

        // Artist mới đang giữ ô bỏ được nháp Queued của Artist cũ và tắt CountsTowardTryLimit
        var d1 = await DiscardAsync(s.Series.Id, queued.Value!.Id, artist2.Id);
        Assert.True(d1.IsSuccess, d1.ErrorMessage);
        Assert.False(d1.Value!.CountsTowardTryLimit);

        // Bỏ nháp Ready giữ nguyên CountsTowardTryLimit
        var d2 = await DiscardAsync(s.Series.Id, ready.Id, artist2.Id);
        Assert.True(d2.IsSuccess, d2.ErrorMessage);
        Assert.True(d2.Value!.CountsTowardTryLimit);

        // Nháp Model Sheet Bible: Artist khác (không phải người tạo hay Producer) bị 403
        var bible = SeriesBible.Create(s.Series.Id, s.Series.WorkspaceId, "Bible");
        var entry = BibleEntry.Create(bible.Id, BibleEntryCategory.Character, "MAI", "Mai", "desc");
        var rev = entry.AddRevision("Main", "{}", "h1", isInitialVersion: true);
        _db.AddRange(bible, entry, rev);
        var bibleDraft = AiImageDraft.CreateForBibleEntry(s.Series.WorkspaceId, s.Series.Id, entry.Id, s.Artist, null,
            "prompt", "bible-model-sheet@1", $"[\"{rev.Id}\"]", "[]", null, "Gemini", "m");
        _db.AiImageDrafts.Add(bibleDraft);
        await _db.SaveChangesAsync();

        Assert.Equal(ResultErrorCodes.Forbidden, (await DiscardAsync(s.Series.Id, bibleDraft.Id, artist2.Id)).ErrorCode);
    }

    // ── Submit Color Check (Whole-Page + Superseded + Storage Failure) ──

    [Fact]
    public async Task Submit_ColoredWholePageAi_ReportsPageNumber_SupersededPanelColorPasses_StorageErrorReturns409()
    {
        var s = await PageSeed.CreateAsync(_db);
        var page3 = Page.CreateNew(s.Chapter.Id, 3, default, 1200, 1800, 300);
        var panel3 = Panel.Create(page3.Id, 1, 1, """{"unit":"px","x":50,"y":50,"width":900,"height":600}""", "Rain");
        var lot = await _db.StageTaskLots.SingleAsync();
        var cell3 = StageTask.Create(s.Series.Id, s.Chapter.Id, s.Stage.Id, page3.Id);
        cell3.AssignTo(lot.Id, true);
        cell3.Start(true);
        _db.AddRange(page3, panel3, cell3);
        await _db.SaveChangesAsync();

        // Trang 3: có nháp panel cũ bị màu, nhưng đã được thay thế bằng bản cả trang đơn sắc -> phải nộp được
        var badPanelDraft = AiImageDraft.Create(s.Series.WorkspaceId, s.Series.Id, s.Chapter.Id, page3.Id, panel3.Id,
            s.Stage.Id, AiImageTool.LineArt, AiImageDraftPurpose.Draft, false, s.Artist, null, "p", "line-art@1",
            "[]", "[]", null, null, "Gemini", "m");
        var badAsset = StoreBlob(s.Series.WorkspaceId, PngBytes(colored: true, salt: 1));
        badPanelDraft.Start(Guid.NewGuid());
        badPanelDraft.MarkReady(badAsset.Id, badAsset.Sha256, "Gemini", "m");
        var badPanelRef = AssetReference.Create(badAsset.Id, s.Series.WorkspaceId, s.Chapter.Id, page3.Id, s.Stage.Id,
            1, null, "panel.png", s.Artist, panel3.Id, sourceAiImageDraftId: badPanelDraft.Id);
        badPanelDraft.MarkUsed(badPanelRef.Id, s.Artist);
        var goodWhole = StoreBlob(s.Series.WorkspaceId, PngBytes(colored: false, salt: 2));
        var goodWholeRef = AssetReference.Create(goodWhole.Id, s.Series.WorkspaceId, s.Chapter.Id, page3.Id, s.Stage.Id,
            1, null, "whole.png", s.Artist, null);
        _db.AddRange(badPanelDraft, badPanelRef, goodWholeRef);
        await _db.SaveChangesAsync();
        Assert.True((await SubmitAsync(s.Chapter.Id, s.Artist, cell3)).IsSuccess);
        cell3.Withdraw();
        await _db.SaveChangesAsync();

        // Bây giờ nộp bản cả trang có màu ở trang 3 -> báo "trang 3 (cả trang)"
        var coloredWholeDraft = await CreateReadyPageDraftAsync(
            s with { Page = page3, Panel = panel3, Cell = cell3 }, colored: true, salt: 4);
        var coloredWholeRef = AssetReference.Create(coloredWholeDraft.AssetId!.Value, s.Series.WorkspaceId, s.Chapter.Id,
            page3.Id, s.Stage.Id, 2, null, "whole-color.png", s.Artist, null, sourceAiImageDraftId: coloredWholeDraft.Id);
        coloredWholeDraft.MarkUsed(coloredWholeRef.Id, s.Artist);
        _db.AssetReferences.Add(coloredWholeRef);
        await _db.SaveChangesAsync();

        var colorErr = await SubmitAsync(s.Chapter.Id, s.Artist, cell3);
        Assert.Equal(ResultErrorCodes.Conflict, colorErr.ErrorCode);
        Assert.Contains("trang 3 (cả trang)", colorErr.ErrorMessage);

        // Lỗi đọc kho khi kiểm màu -> 409, không 500, không cho qua
        _storage.Setup(st => st.OpenReadAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException("R2 unavailable"));
        var ioErr = await SubmitAsync(s.Chapter.Id, s.Artist, cell3);
        Assert.Equal(ResultErrorCodes.Conflict, ioErr.ErrorCode);
        Assert.Contains("thử lại sau", ioErr.ErrorMessage);
    }

    // ── Rule 2 (SubmitStageTasksCommand, cổng tắt) ──

    private async Task<(PageSeed Seed, StageTask Cell)> SetupNonGateInkAsync(bool passWithMark = false)
    {
        var s = await PageSeed.CreateAsync(_db, "ink");
        Assert.False(s.Stage.IsApprovalGate);
        if (passWithMark)
        {
            s.Series.SetAiReviewMode(AiReviewMode.PassWithMark);
            var colorStage = await _db.PipelineStages.SingleAsync(st => st.PipelineDefinitionId == s.Stage.PipelineDefinitionId && st.Slug == "color");
            colorStage.UpdateDetails("Color", null, WorkspaceRole.Artist, isApprovalGate: true, null);
        }
        await AddApprovedPriorAsync(s, "pencil");
        var manual = StoreBlob(s.Series.WorkspaceId, ManualPng(1));
        _db.AssetReferences.Add(AssetReference.Create(manual.Id, s.Series.WorkspaceId, s.Chapter.Id, s.Page.Id,
            s.Stage.Id, 1, null, "hand.png", s.Artist));
        await _db.SaveChangesAsync();
        return (s, s.Cell);
    }

    [Fact]
    public async Task Rule2_Controls_NeverHadAi_OrFailedOrQueuedDiscarded_AutoApprove()
    {
        var (s, cell) = await SetupNonGateInkAsync();
        var failed = AiImageDraft.Create(s.Series.WorkspaceId, s.Series.Id, s.Chapter.Id, s.Page.Id, s.Panel.Id,
            s.Stage.Id, AiImageTool.LineArt, AiImageDraftPurpose.Draft, false, s.Artist, null, "p", "line-art@1",
            "[]", "[]", null, null, "Gemini", "m");
        failed.Start(Guid.NewGuid());
        failed.MarkFailed("PROVIDER_ERROR", "err");
        var queuedDiscarded = AiImageDraft.Create(s.Series.WorkspaceId, s.Series.Id, s.Chapter.Id, s.Page.Id, s.Panel.Id,
            s.Stage.Id, AiImageTool.LineArt, AiImageDraftPurpose.Draft, false, s.Artist, null, "p", "line-art@1",
            "[]", "[]", null, null, "Gemini", "m");
        queuedDiscarded.Discard(s.Artist);
        _db.AiImageDrafts.AddRange(failed, queuedDiscarded);
        await _db.SaveChangesAsync();

        var res = await SubmitAsync(s.Chapter.Id, s.Artist, cell);
        Assert.True(res.IsSuccess, res.ErrorMessage);
        Assert.Equal(StageTaskStatus.Approved, cell.Status);
    }

    [Theory]
    [InlineData("discarded-ready")]
    [InlineData("declined-download")]
    [InlineData("other-user-download")]
    [InlineData("expired-and-cleaned")]
    [InlineData("pass-with-mark")]
    public async Task Rule2_AnyAiTraceOnPageStage_HoldsForEditor_IgnoringPassWithMark(string scenario)
    {
        var (s, cell) = await SetupNonGateInkAsync(passWithMark: scenario == "pass-with-mark");
        var draft = await CreateReadyPageDraftAsync(s);

        switch (scenario)
        {
            case "discarded-ready":
                draft.Discard(s.Artist);
                await _db.SaveChangesAsync();
                break;
            case "declined-download":
                var dl = await DownloadAsync(s.Series.Id, draft.Id, s.Artist);
                Assert.True(dl.IsSuccess);
                var manual2 = ManualPng(22);
                var up = await new UploadArtworkCommandHandler(_db, _storage.Object, _pages.Object).Handle(
                    new UploadArtworkCommand(s.Chapter.Id, s.Page.Id, s.Stage.Id, s.Artist, manual2, "hand2.png",
                        AssetRules.ComputeSha256(manual2), null, s.Panel.Id, DeclineDownloadedAi: true), default);
                Assert.True(up.IsSuccess);
                Assert.False(up.Value!.HasAiLineage);
                // Tách riêng nhánh AiImageDraftDownloads khỏi điều kiện "nháp từng ra ảnh" (Sha256 != null)
                _db.Entry(draft).Property(d => d.Sha256).CurrentValue = null;
                await _db.SaveChangesAsync();
                break;
            case "other-user-download":
                draft.MarkUsed(Guid.NewGuid(), s.Artist);
                // Ngắt liên kết Sha256 để tách riêng điều kiện "người khác từng tải"
                _db.Entry(draft).Property(d => d.Sha256).CurrentValue = null;
                var otherDownload = AiImageDraftDownload.Create(draft, Guid.NewGuid());
                _db.AiImageDraftDownloads.Add(otherDownload);
                await _db.SaveChangesAsync();
                break;
            case "expired-and-cleaned":
                draft.Expire();
                _db.Entry(draft).Property(d => d.DecidedAt).CurrentValue = DateTime.UtcNow.AddDays(-60);
                await _db.SaveChangesAsync();
                var skipped = await new CleanupAiImageDraftFilesCommandHandler(_db, _storage.Object, new AiAgentSettings(),
                    NullLogger<CleanupAiImageDraftFilesCommandHandler>.Instance).Handle(new CleanupAiImageDraftFilesCommand(), default);
                Assert.Equal(0, skipped);
                _db.Assets.Remove(await _db.Assets.SingleAsync(a => a.Id == draft.AssetId!.Value));
                await _db.SaveChangesAsync();
                Assert.False(await _db.Assets.AnyAsync(a => a.Id == draft.AssetId));
                break;
            case "pass-with-mark":
                var used = await UseAsync(s.Series.Id, draft.Id, s.Artist);
                Assert.True(used.IsSuccess);
                break;
        }

        var submitted = await SubmitAsync(s.Chapter.Id, s.Artist, cell);
        Assert.True(submitted.IsSuccess, submitted.ErrorMessage);
        Assert.Equal(StageTaskStatus.Submitted, cell.Status);
        var sub = await _db.StageTaskSubmissions.SingleAsync(x => x.StageTaskId == cell.Id && x.Status == SubmissionStatus.Pending);
        Assert.False(sub.AiMarked);
    }

    [Fact]
    public async Task Rule2_ChapterLevelNonGateTask_HoldsWhenAnyPageHasAiDraft()
    {
        var s = await PageSeed.CreateAsync(_db, "ink");
        await AddApprovedPriorAsync(s, "pencil");
        var draft = await CreateReadyPageDraftAsync(s);
        draft.Discard(s.Artist);

        var chapterLot = StageTaskLot.Create(s.Series.Id, s.Chapter.Id, s.Stage.Id, s.Artist, WorkspaceRole.Artist, s.Producer, null, null);
        var chapterTask = StageTask.Create(s.Series.Id, s.Chapter.Id, s.Stage.Id, pageId: null);
        chapterTask.AssignTo(chapterLot.Id, true);
        chapterTask.Start(true);
        _db.AddRange(chapterLot, chapterTask);
        await _db.SaveChangesAsync();

        var res = await SubmitAsync(s.Chapter.Id, s.Artist, chapterTask);
        Assert.True(res.IsSuccess, res.ErrorMessage);
        Assert.Equal(StageTaskStatus.Submitted, chapterTask.Status);
    }

    // ── Mục 2, 4, 5, 6, 9 (Review Round 2) ──

    [Fact]
    public async Task RestartFromPreviousStage_CopiesAiProvenance_NonGateInkSubmitHoldsForEditor()
    {
        var s = await PageSeed.CreateAsync(_db, "ink");
        Assert.False(s.Stage.IsApprovalGate);

        // Pencil đã duyệt mang nguồn nháp AI đơn sắc
        var pencilStage = await _db.PipelineStages.SingleAsync(st => st.PipelineDefinitionId == s.Stage.PipelineDefinitionId && st.Slug == "pencil");
        var pencilCell = StageTask.Create(s.Series.Id, s.Chapter.Id, pencilStage.Id, s.Page.Id);
        pencilCell.AssignTo(Guid.NewGuid(), true);
        pencilCell.Start(true);
        var pencilAsset = StoreBlob(s.Series.WorkspaceId, PngBytes(colored: false, salt: 30));
        var pencilDraft = AiImageDraft.CreateForPage(s.Series.WorkspaceId, s.Series.Id, s.Chapter.Id, s.Page.Id,
            pencilStage.Id, AiImageTool.TextToImage, s.Artist, null, "p", "page-text-to-image@1", "[]", "[]", null, null,
            "Gemini", "m", "{}", "h");
        pencilDraft.Start(Guid.NewGuid());
        pencilDraft.MarkReady(pencilAsset.Id, pencilAsset.Sha256, "Gemini", "m");
        var pencilArt = AssetReference.Create(pencilAsset.Id, s.Series.WorkspaceId, s.Chapter.Id, s.Page.Id,
            pencilStage.Id, 1, null, "pencil-ai.png", s.Artist, sourceAiImageDraftId: pencilDraft.Id);
        var pencilSub = StageTaskSubmission.Create(pencilCell.Id, s.Chapter.Id, s.Artist, 1, [pencilArt.Id], autoApproved: true);
        pencilCell.Submit(pencilSub.Id, false);

        // Artist 1 vẽ tay một bản Ink v1 (Asset khác Pencil AI)
        var manualInkAsset = StoreBlob(s.Series.WorkspaceId, ManualPng(31));
        var manualInkRef = AssetReference.Create(manualInkAsset.Id, s.Series.WorkspaceId, s.Chapter.Id, s.Page.Id,
            s.Stage.Id, 1, null, "ink-v1.png", s.Artist);
        var artist2 = User.Create("ink2@panelforge.local", "Ink 2");
        _db.AddRange(pencilCell, pencilDraft, pencilArt, pencilSub, manualInkRef, artist2,
            WorkspaceMember.Create(s.Series.WorkspaceId, artist2.Id, WorkspaceRole.Member),
            SeriesMember.Create(s.Series.Id, artist2.Id, WorkspaceRole.Artist));
        await _db.SaveChangesAsync();

        // Bàn giao ô Ink cho Artist 2 với chế độ Restart -> chép bản Pencil AI sang Ink v2 kèm nguồn AI
        var reassigned = await new AssignStageTaskLotsCommandHandler(_db).Handle(new AssignStageTaskLotsCommand(
            s.Chapter.Id, s.Producer, [new(s.Stage.Id, artist2.Id, [s.Cell.Id])],
            DryRun: false, Reassign: true, ConfirmStartedWork: true,
            ExpectedRowVersions: new Dictionary<Guid, uint> { [s.Cell.Id] = s.Cell.RowVersion },
            Reason: HandoverReason.Quality, Takeover: HandoverTakeover.Restart), default);
        Assert.True(reassigned.IsSuccess, reassigned.ErrorMessage);

        var inkV2 = await _db.AssetReferences.AsNoTracking()
            .Where(r => r.PageId == s.Page.Id && r.PipelineStageId == s.Stage.Id && r.VersionNumber == 2)
            .SingleAsync();
        Assert.Equal(pencilDraft.Id, inkV2.SourceAiImageDraftId);
        Assert.True(inkV2.HasAiLineage);

        s.Cell.Start(true);
        await _db.SaveChangesAsync();
        var submitted = await SubmitAsync(s.Chapter.Id, artist2.Id, s.Cell);
        Assert.True(submitted.IsSuccess, submitted.ErrorMessage);
        Assert.Equal(StageTaskStatus.Submitted, s.Cell.Status);
    }

    [Fact]
    public async Task StudioOwnerWithArtistSeriesRole_CanCreateAndUsePageDraft_WithoutArtistRoleGets403()
    {
        var s = await PageSeed.CreateAsync(_db);
        // Tạo sẵn 1 nháp khi Artist giữ ô, rồi giao ô lại cho chủ Studio (Producer)
        var preexisting = await CreateReadyPageDraftAsync(s, salt: 40);
        var ownerLot = StageTaskLot.Create(s.Series.Id, s.Chapter.Id, s.Stage.Id, s.Producer, WorkspaceRole.Artist, s.Producer, null, null);
        _db.StageTaskLots.Add(ownerLot);
        s.Cell.AssignTo(ownerLot.Id, true);
        s.Cell.Start(true);
        await _db.SaveChangesAsync();

        // Chủ Studio chưa có vai Artist trong Series -> 403 cho cả Create và Use dù đang giữ ô
        var createDenied = await new CreateAiPageDraftCommandHandler(_db, new WorkspaceAuthorizationService(_db), PageSeed.Keys(),
            new AiAgentSettings(), _storage.Object).Handle(new CreateAiPageDraftCommand(s.Chapter.Id, s.Page.Id, s.Stage.Id, s.Producer), default);
        Assert.Equal(ResultErrorCodes.Forbidden, createDenied.ErrorCode);
        Assert.Equal(ResultErrorCodes.Forbidden, (await UseAsync(s.Series.Id, preexisting.Id, s.Producer)).ErrorCode);

        // Thêm SeriesMember Artist cho chủ Studio (ROLE-04) -> cả Create và Use đều thành công
        _db.SeriesMembers.Add(SeriesMember.Create(s.Series.Id, s.Producer, WorkspaceRole.Artist));
        await _db.SaveChangesAsync();

        var ownerCmd = new CreateAiPageDraftCommand(s.Chapter.Id, s.Page.Id, s.Stage.Id, s.Producer);
        var created = await new CreateAiPageDraftCommandHandler(_db, new WorkspaceAuthorizationService(_db), PageSeed.Keys(),
            new AiAgentSettings(), _storage.Object).Handle(ownerCmd, default);
        Assert.True(created.IsSuccess, created.ErrorMessage);
        var ownerDraft = await _db.AiImageDrafts.SingleAsync(d => d.Id == created.Value!.Id);
        var asset = StoreBlob(s.Series.WorkspaceId, PngBytes(colored: false, salt: 41));
        ownerDraft.Start(Guid.NewGuid());
        ownerDraft.MarkReady(asset.Id, asset.Sha256, ownerDraft.Provider, ownerDraft.Model);
        await _db.SaveChangesAsync();

        var used = await UseAsync(s.Series.Id, ownerDraft.Id, s.Producer);
        Assert.True(used.IsSuccess, used.ErrorMessage);
    }

    [Fact]
    public async Task UseDraft_ColorNonMonochrome_MissingFileOrStorageError_Returns409_NoVersionCreated()
    {
        var colorSeed = await PageSeed.CreateAsync(_db, "color");
        await AddApprovedPriorAsync(colorSeed, "ink");
        var colorDraft = await CreateReadyPageDraftAsync(colorSeed, colored: true, salt: 50);
        Assert.False(AiImageDraftRules.MustBeMonochrome(colorDraft.Kind, colorDraft.Tool, colorDraft.PromptTemplate));
        var colorAsset = await _db.Assets.AsNoTracking().SingleAsync(a => a.Id == colorDraft.AssetId);

        _blobs.Remove(colorAsset.StorageKey);
        Assert.Equal(ResultErrorCodes.Conflict, (await UseAsync(colorSeed.Series.Id, colorDraft.Id, colorSeed.Artist)).ErrorCode);
        Assert.Equal(0, await _db.AssetReferences.CountAsync(r => r.PageId == colorSeed.Page.Id && r.PipelineStageId == colorSeed.Stage.Id));

        _storage.Setup(st => st.OpenReadAsync(colorAsset.StorageKey, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException("R2 down"));
        Assert.Equal(ResultErrorCodes.Conflict, (await UseAsync(colorSeed.Series.Id, colorDraft.Id, colorSeed.Artist)).ErrorCode);
        Assert.Equal(0, await _db.AssetReferences.CountAsync(r => r.PageId == colorSeed.Page.Id && r.PipelineStageId == colorSeed.Stage.Id));
    }

    [Fact]
    public async Task UseDraft_MonochromeStage_ReadsStorageOnlyOnce()
    {
        var pencilSeed = await PageSeed.CreateAsync(_db, "pencil");
        var monoDraft = await CreateReadyPageDraftAsync(pencilSeed, colored: false, salt: 51);
        var monoAsset = await _db.Assets.AsNoTracking().SingleAsync(a => a.Id == monoDraft.AssetId);
        _storage.Invocations.Clear();

        var monoUsed = await UseAsync(pencilSeed.Series.Id, monoDraft.Id, pencilSeed.Artist);
        Assert.True(monoUsed.IsSuccess, monoUsed.ErrorMessage);
        _storage.Verify(st => st.OpenReadAsync(monoAsset.StorageKey, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Submit_RunsAllCheapChecksBeforeStorageColorRead_AndReportsAllColorErrors()
    {
        var s = await PageSeed.CreateAsync(_db);
        var page2 = Page.CreateNew(s.Chapter.Id, 2, default, 1200, 1800, 300);
        var panel2 = Panel.Create(page2.Id, 1, 1, s.Panel.BoundingBox, "Moon");
        var lot = await _db.StageTaskLots.SingleAsync();
        var cell2 = StageTask.Create(s.Series.Id, s.Chapter.Id, s.Stage.Id, page2.Id);
        cell2.AssignTo(lot.Id, true);
        cell2.Start(true);
        _db.AddRange(page2, panel2, cell2);
        await _db.SaveChangesAsync();

        var d1 = await CreateReadyPageDraftAsync(s, colored: true, salt: 60);
        var r1 = AssetReference.Create(d1.AssetId!.Value, s.Series.WorkspaceId, s.Chapter.Id, s.Page.Id, s.Stage.Id,
            1, null, "p1-color.png", s.Artist, null, sourceAiImageDraftId: d1.Id);
        d1.MarkUsed(r1.Id, s.Artist);
        _db.AssetReferences.Add(r1);
        await _db.SaveChangesAsync();

        // Trang 2 chưa có artwork (kiểm rẻ rớt): không được đọc kho để kiểm màu trang 1
        _storage.Invocations.Clear();
        var cheapFail = await SubmitAsync(s.Chapter.Id, s.Artist, s.Cell, cell2);
        Assert.Equal(ResultErrorCodes.Conflict, cheapFail.ErrorCode);
        _storage.Verify(st => st.OpenReadAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);

        // Khi cả hai trang đều đủ artwork (kiểm rẻ đạt), kiểm màu báo đủ mọi trang lỗi màu
        var d2 = await CreateReadyPageDraftAsync(s with { Page = page2, Panel = panel2, Cell = cell2 }, colored: true, salt: 61);
        var r2 = AssetReference.Create(d2.AssetId!.Value, s.Series.WorkspaceId, s.Chapter.Id, page2.Id, s.Stage.Id,
            1, null, "p2-color.png", s.Artist, null, sourceAiImageDraftId: d2.Id);
        d2.MarkUsed(r2.Id, s.Artist);
        _db.AssetReferences.Add(r2);
        await _db.SaveChangesAsync();

        var colorFail = await SubmitAsync(s.Chapter.Id, s.Artist, s.Cell, cell2);
        Assert.Equal(ResultErrorCodes.Conflict, colorFail.ErrorCode);
        Assert.Contains("trang 1 (cả trang)", colorFail.ErrorMessage);
        Assert.Contains("trang 2 (cả trang)", colorFail.ErrorMessage);
    }

    [Fact]
    public async Task DownloadDraft_Returns409_WhenChapterNotEditableOrPreProduction()
    {
        var s = await PageSeed.CreateAsync(_db);
        var draft = await CreateReadyPageDraftAsync(s, salt: 70);

        _db.Entry(s.Chapter).Property(c => c.Status).CurrentValue = ChapterStatus.PreProduction;
        await _db.SaveChangesAsync();
        Assert.Equal(ResultErrorCodes.Conflict, (await DownloadAsync(s.Series.Id, draft.Id, s.Artist)).ErrorCode);

        _db.Entry(s.Chapter).Property(c => c.Status).CurrentValue = ChapterStatus.ChapterApproved;
        await _db.SaveChangesAsync();
        Assert.Equal(ResultErrorCodes.Conflict, (await DownloadAsync(s.Series.Id, draft.Id, s.Artist)).ErrorCode);
    }

    // ── TASK-456.25 ──

    private async Task<(AiImageDraft Draft, AssetReference BaseRef)> ReadyPatchAsync(PageSeed s, Guid? baseSourceDraftId, byte salt, bool composited = true)
    {
        var baseAsset = StoreBlob(s.Series.WorkspaceId, PngBytes(colored: false, salt: salt));
        var baseRef = AssetReference.Create(baseAsset.Id, s.Series.WorkspaceId, s.Chapter.Id, s.Page.Id, s.Stage.Id, 1, null, "base.png",
            s.Artist, sourceAiImageDraftId: baseSourceDraftId);
        _db.AssetReferences.Add(baseRef);
        var geom = PageGeometry.Read(s.Page.WidthPx, s.Page.HeightPx, [s.Panel], [new PageCanvas(800, 1200)]).Value!;
        var patch = AiImageDraft.CreateForPatch(s.Series.WorkspaceId, s.Series.Id, s.Chapter.Id, s.Page.Id, s.Stage.Id,
            baseRef.Id, s.Panel.Id, AiImageTool.TextToImage, s.Artist, null, "patch", "patch-text-to-image@1",
            "[]", "[]", null, null, "Gemini", "m", new PageDraftSnapshot(geom, []).Write(), PageGeometry.Hash(geom));
        var patchAsset = StoreBlob(s.Series.WorkspaceId, PngBytes(colored: false, salt: (byte)(salt + 50)));
        patch.Start(Guid.NewGuid());
        patch.MarkReady(patchAsset.Id, patchAsset.Sha256, "Gemini", "m", new AiImageCheckResult([], []),
            composited ? """{"scale":1}""" : null); // null = ảnh thô chưa ghép (lệch tỉ lệ)
        _db.AiImageDrafts.Add(patch);
        await _db.SaveChangesAsync();
        return (patch, baseRef);
    }

    private async Task<string> DownloadLabelAsync(Guid seriesId, Guid draftId, Guid userId)
    {
        var dl = await DownloadAsync(seriesId, draftId, userId);
        Assert.True(dl.IsSuccess, dl.ErrorMessage);
        using var buffer = new MemoryStream();
        await dl.Value!.Content.CopyToAsync(buffer);
        return AiContentLabel.Read(buffer.ToArray())!;
    }

    [Fact]
    public async Task DownloadPatchDraft_OnHandDrawnBase_CarriesCompositeLabel_SameAsAfterUse()
    {
        var s = await PageSeed.CreateAsync(_db);
        var (patch, _) = await ReadyPatchAsync(s, baseSourceDraftId: null, salt: 1);

        Assert.Equal(AiContentLabel.CompositeWithTrainedAlgorithmicMedia, await DownloadLabelAsync(s.Series.Id, patch.Id, s.Artist));
    }


    [Fact]
    public async Task DownloadPatchDraft_RawUncompositedImage_OnHandDrawnBase_KeepsTrainedLabel()
    {
        var s = await PageSeed.CreateAsync(_db);
        var (patch, _) = await ReadyPatchAsync(s, baseSourceDraftId: null, salt: 3, composited: false);

        Assert.Equal(AiContentLabel.TrainedAlgorithmicMedia, await DownloadLabelAsync(s.Series.Id, patch.Id, s.Artist));
    }
    [Fact]
    public async Task DownloadPatchDraft_OnAiBase_AndPageDraft_KeepTrainedLabel()
    {
        var s = await PageSeed.CreateAsync(_db);
        var pageDraft = await CreateReadyPageDraftAsync(s);
        var (patch, _) = await ReadyPatchAsync(s, baseSourceDraftId: pageDraft.Id, salt: 2);

        Assert.Equal(AiContentLabel.TrainedAlgorithmicMedia, await DownloadLabelAsync(s.Series.Id, patch.Id, s.Artist));
        Assert.Equal(AiContentLabel.TrainedAlgorithmicMedia, await DownloadLabelAsync(s.Series.Id, pageDraft.Id, s.Artist));
    }

    private AiImageDraft ReferenceDraft(PageSeed s, bool ready, AiImageDraftKind? bible = null)
    {
        var draft = bible is null
            ? AiImageDraft.Create(s.Series.WorkspaceId, s.Series.Id, s.Chapter.Id, s.Page.Id, s.Panel.Id, null,
                AiImageTool.TextToImage, AiImageDraftPurpose.Reference, false, s.Artist, null, "p", "text-to-image@1",
                "[]", "[]", null, null, "Gemini", "m")
            : AiImageDraft.CreateForBibleEntry(s.Series.WorkspaceId, s.Series.Id, Guid.NewGuid(), s.Artist, null, "p",
                "bible@1", "[]", "[]", null, "Gemini", "m");
        draft.Start(Guid.NewGuid());
        if (ready)
        {
            var asset = StoreBlob(s.Series.WorkspaceId, PngBytes(colored: false, salt: (byte)Random.Shared.Next(1, 250)));
            draft.MarkReady(asset.Id, asset.Sha256, "Gemini", "m");
        }
        else draft.MarkFailed("PROVIDER_ERROR", "err");
        _db.AiImageDrafts.Add(draft);
        return draft;
    }

    [Fact]
    public async Task Rule2_ReferencePreviewWithImage_CountsForEveryStageOfPage_FailedReferenceAndBibleDoNot()
    {
        var (s, _) = await SetupNonGateInkAsync();

        ReferenceDraft(s, ready: false);
        ReferenceDraft(s, ready: true, bible: AiImageDraftKind.Bible);
        await _db.SaveChangesAsync();
        Assert.False(await AiImageProvenanceRules.RequiresAiReviewAsync(_db, s.Stage.Id, [s.Page.Id], []),
            "nháp Reference lỗi không ảnh và nháp Bible không ảnh hưởng");

        ReferenceDraft(s, ready: true);
        await _db.SaveChangesAsync();
        Assert.True(await AiImageProvenanceRules.RequiresAiReviewAsync(_db, s.Stage.Id, [s.Page.Id], []),
            "Reference đã ra ảnh (PipelineStageId = null) áp cho mọi công đoạn của trang");
        Assert.False(await AiImageProvenanceRules.RequiresAiReviewAsync(_db, s.Stage.Id, [Guid.NewGuid()], []), "trang khác không bị ảnh hưởng");
    }

    [Fact]
    public async Task Cleanup_BatchIsNotBlockedByDeletedOrHeldAssetsAhead()
    {
        var s = await PageSeed.CreateAsync(_db);
        var user = s.Artist;
        var settings = new AiAgentSettings();
        AiImageDraft BibleDraft(Asset asset)
        {
            var d = AiImageDraft.CreateForBibleEntry(s.Series.WorkspaceId, s.Series.Id, Guid.NewGuid(), user, null, "p", "bible@1",
                "[]", "[]", null, "Gemini", "m");
            d.Start(Guid.NewGuid());
            d.MarkReady(asset.Id, asset.Sha256, "Gemini", "m");
            return d;
        }
        Asset NewAsset() => StoreBlob(s.Series.WorkspaceId, Guid.NewGuid().ToByteArray().Concat(new byte[40]).ToArray());

        var expired = new List<AiImageDraft>();
        var removed = new List<Asset>();
        var deletable = new List<Asset>();
        for (var i = 0; i < CleanupAiImageDraftFilesCommand.BatchSize + 20; i++)
        {
            var asset = NewAsset();
            var d = BibleDraft(asset);
            expired.Add(d);
            if (i % 2 == 0) removed.Add(asset);
            else _db.AiImageDrafts.Add(BibleDraft(asset)); // nháp khác cùng hash còn sống (Ready) giữ file lại
        }
        for (var i = 0; i < 3; i++)
        {
            var asset = NewAsset();
            deletable.Add(asset);
            expired.Add(BibleDraft(asset));
        }
        _db.AiImageDrafts.AddRange(expired);
        await _db.SaveChangesAsync();
        foreach (var d in expired.Select(e => e)) { d.Discard(user); }
        await _db.SaveChangesAsync();
        foreach (var d in expired) _db.Entry(d).Property(x => x.DecidedAt).CurrentValue = DateTime.UtcNow.AddDays(-60);
        _db.Assets.RemoveRange(removed);
        await _db.SaveChangesAsync();

        var deleted = await new CleanupAiImageDraftFilesCommandHandler(_db, _storage.Object, settings,
            NullLogger<CleanupAiImageDraftFilesCommandHandler>.Instance).Handle(new CleanupAiImageDraftFilesCommand(), default);

        Assert.Equal(3, deleted);
        foreach (var a in deletable) _storage.Verify(x => x.DeleteAsync(a.StorageKey, It.IsAny<CancellationToken>()), Times.Once);
        _storage.Verify(x => x.DeleteAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Exactly(3));
    }
}
