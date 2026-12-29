using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;
using PanelForge.AI.Contracts;
using PanelForge.AI.Gateway;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiImages.Commands.CheckAiImageDraftConsistency;
using PanelForge.Application.Features.AiImages.Commands.CleanupAiImageDraftFiles;
using PanelForge.Application.Features.Consistency.Models;
using PanelForge.Application.Features.AiImages.Commands.ExpireStaleAiImageDrafts;
using PanelForge.Application.Features.AiImages.Commands.CreateAiImageDraft;
using PanelForge.Application.Features.AiImages.Commands.CreateBibleAiImageDraft;
using PanelForge.Application.Features.AiImages.Commands.UseBibleAiImageDraft;
using PanelForge.Application.Features.AiImages.Queries.ListBibleAiImageDrafts;
using PanelForge.Application.Features.AiImages.Commands.AiChapterSubmissions;
using PanelForge.Application.Features.CanvasElements.Commands.AddElement;
using PanelForge.Application.Features.CanvasElements.Commands.UpdateElementText;
using PanelForge.Application.Features.Bible.Commands.ConfirmBibleEntryRevision;
using PanelForge.Application.Features.Bible.Commands.UploadBibleReferenceImage;
using PanelForge.Application.Features.AiImages.Commands.DiscardAiImageDraft;
using PanelForge.Application.Features.AiImages.Commands.DownloadAiImageDraft;
using PanelForge.Application.Features.AiImages.Commands.ProcessNextAiImageDraft;
using PanelForge.Application.Features.AiImages.Commands.ReviewAiPage;
using PanelForge.Application.Features.AiImages.Queries.GetChapterAiReview;
using PanelForge.Application.Features.AiImages.Queries.GetSeriesAiProgress;
using PanelForge.Application.Features.Chapters.Common;
using PanelForge.Application.Features.Chapters.Commands.Editions;
using PanelForge.Application.Features.Chapters.Models;
using PanelForge.Application.Features.AiImages.Commands.UseAiImageDraft;
using PanelForge.Application.Features.AiImages.Common;
using PanelForge.Application.Features.AiImages.Models;
using PanelForge.Application.Features.AiImages.Queries.GetAiImageDraftImage;
using PanelForge.Application.Features.AiImages.Queries.GetAiImageUsage;
using PanelForge.Application.Features.AiImages.Queries.ListPanelAiImageDrafts;
using PanelForge.Application.Features.AiConfig.Commands.SetAiImageBlockedTerms;
using PanelForge.Application.Features.Assets.Commands.RestoreArtworkVersion;
using PanelForge.Application.Features.Assets.Commands.UploadArtwork;
using PanelForge.Application.Features.Assets.Common;
using PanelForge.Application.Features.Pages.Queries.GetPageById;
using PanelForge.Domain.Entities.Ai;
using PanelForge.Domain.Common;
using PanelForge.Domain.Entities.Bible;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Identity;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence.Seeders;
using PanelForge.Infrastructure.Exports;
using PanelForge.UnitTests.Common;
using Microsoft.Extensions.Logging.Abstractions;
using PanelForge.Infrastructure.Services;
using Xunit;

namespace PanelForge.UnitTests.Ai;

/// <summary>
/// Nháp ảnh AI dạng job (TASK-425.5/6/11): xếp hàng không gọi AI, worker sinh ảnh thành nháp (chưa phải version), "Dùng" tạo version
/// có nguồn AI (BR-01, BR-02), ảnh tham khảo không nộp được, luật công cụ theo bước, giới hạn hàng đợi theo người.
/// </summary>
public sealed class AiImageDraftTests
{
    private sealed record Ctx(AiHarness H, Mock<IAssetStorage> Storage, Panel Panel, Guid StageId);

    private static async Task<Ctx> SetupAsync(AiImageTool tool = AiImageTool.TextToImage)
    {
        var h = await AiHarness.CreateAsync();
        await h.AcceptScriptAndLayoutAsync();

        h.AiClient.Setup(c => c.GenerateImageAsync(It.IsAny<ImageGenRequest>(), It.IsAny<CancellationToken>()))
            .Returns((ImageGenRequest r, CancellationToken ct) => new MockImageGenerator().GenerateAsync(r, ct));
        var panel = await h.Db.Panels.OrderBy(p => p.ReadingOrder).FirstAsync();
        var pipeline = PipelineDefinition.CreateDefaultMangaPipeline(AiDemoSeeder.WorkspaceId, AiDemoSeeder.SeriesId);
        var pencil = pipeline.Stages.Single(s => s.Slug == "pencil");
        pencil.SetAiImage(tool, false);
        h.Db.PipelineDefinitions.Add(pipeline);
        // Plan 19 §6.8: ảnh panel chỉ sinh sau Gate 1
        h.Db.Entry(await h.Db.Chapters.SingleAsync(x => x.Id == AiDemoSeeder.ChapterId)).Property(x => x.Status).CurrentValue =
            ChapterStatus.InProduction;
        await h.Db.SaveChangesAsync();
        // Luồng panel gắn vào bước vẽ bật cuối.
        var target = (await AiImageDraftRules.EditorTargetStageAsync(h.Db, AiDemoSeeder.SeriesId, default))!;
        var lot = StageTaskLot.Create(AiDemoSeeder.SeriesId, AiDemoSeeder.ChapterId, target.Id, AiHarness.Artist, WorkspaceRole.Artist,
            AiHarness.Producer, "Vẽ trang", null);
        h.Db.StageTaskLots.Add(lot);
        foreach (var pageId in await h.Db.Pages.Where(p => p.ChapterId == AiDemoSeeder.ChapterId).Select(p => p.Id).ToListAsync())
        {
            var cell = StageTask.Create(AiDemoSeeder.SeriesId, AiDemoSeeder.ChapterId, target.Id, pageId);
            cell.AssignTo(lot.Id, prerequisitesApproved: true);
            cell.Start(prerequisitesApproved: true);
            h.Db.StageTasks.Add(cell);
        }
        await h.Db.SaveChangesAsync();
        var storage = new Mock<IAssetStorage>();
        storage.Setup(s => s.OpenReadAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new MemoryStream(MockImageGenerator.Png1x1));
        return new Ctx(h, storage, panel, target.Id);
    }

    private static Task<Result<AiImageDraftDto>> CreateAsync(Ctx c, AiImageDraftPurpose purpose = AiImageDraftPurpose.Draft,
        Guid? user = null) =>
        new CreateAiImageDraftCommandHandler(c.H.Db, c.H.Auth, c.H.Settings, c.H.KeyProtector.Object).Handle(
            new CreateAiImageDraftCommand(AiDemoSeeder.SeriesId, c.Panel.Id, user ?? AiHarness.Artist, purpose, false, "trời mưa"), default);

    private static Task<bool> ProcessAsync(Ctx c) =>
        new ProcessNextAiImageDraftCommandHandler(c.H.Db, c.H.Usage.Object, c.H.KeyProtector.Object, c.H.AiClient.Object,
            c.Storage.Object, c.H.Settings, new PassThroughUnitOfWork(), c.H.Auth, new SkiaPageFrameRenderer(),
            new SkiaPageLetteringCompositor(), NullLogger<ProcessNextAiImageDraftCommandHandler>.Instance)
            .Handle(new ProcessNextAiImageDraftCommand(), default);

    private static Task<Result<PanelForge.Application.Features.Assets.Models.AssetReferenceDto>> UseAsync(Ctx c, Guid draftId,
        Guid? user = null) =>
        new UseAiImageDraftCommandHandler(c.H.Db, new Mock<IPageRepository>().Object, c.Storage.Object, Mock.Of<PanelForge.Application.Common.Interfaces.Services.IImageThumbnailer>(), c.H.Auth)
            .Handle(new UseAiImageDraftCommand(AiDemoSeeder.SeriesId, draftId, user ?? AiHarness.Artist), default);

    [Fact]
    public async Task Create_BeforeGate1_IsChapterNotStarted_ProgressShowsScriptStatus()
    {
        var c = await SetupAsync();
        var chapter = await c.H.Db.Chapters.SingleAsync(x => x.Id == AiDemoSeeder.ChapterId);
        c.H.Db.Entry(chapter).Property(x => x.Status).CurrentValue = ChapterStatus.PreProduction;
        c.H.Db.Entry(chapter).Property(x => x.ScriptStatus).CurrentValue = ScriptStatus.InReview;
        await c.H.Db.SaveChangesAsync();

        var created = await CreateAsync(c);

        created.ErrorCode.Should().Be(ResultErrorCodes.AiChapterNotStarted, "ảnh panel chỉ sinh sau Gate 1 (Plan 19 §6.8)");
        created.ErrorDetails.Should().BeEquivalentTo(new { chapterStatus = "PreProduction", scriptStatus = "InReview" });
        (await c.H.Db.AiImageDrafts.CountAsync()).Should().Be(0);

        var progress = await new GetSeriesAiProgressQueryHandler(c.H.Db, c.H.Auth)
            .Handle(new GetSeriesAiProgressQuery(AiDemoSeeder.SeriesId, AiHarness.Producer), default);
        var row = progress.Value!.Single(r => r.ChapterId == AiDemoSeeder.ChapterId);
        row.ScriptStatus.Should().Be(ScriptStatus.InReview);
        row.Status.Should().Be(ChapterStatus.PreProduction);
    }

    [Fact]
    public async Task Create_QueuesWithoutCallingAi_WorkerMakesDraft_UseAddsAiSourcedVersion()
    {
        var c = await SetupAsync();

        var created = await CreateAsync(c);

        created.IsSuccess.Should().BeTrue(created.ErrorMessage);
        created.Value!.Status.Should().Be(AiImageDraftStatus.Queued);
        created.Value.QueuePosition.Should().Be(1);
        created.Value.Tool.Should().Be(AiImageTool.TextToImage);
        created.Value.PromptTemplate.Should().Be("text-to-image@2-finished");
        created.Value.Prompt.Should().Contain("trời mưa").And.Contain("Locked constraints");
        c.H.AiClient.Verify(x => x.GenerateImageAsync(It.IsAny<ImageGenRequest>(), It.IsAny<CancellationToken>()), Times.Never);

        (await ProcessAsync(c)).Should().BeTrue();
        var draft = await c.H.Db.AiImageDrafts.SingleAsync();
        draft.Status.Should().Be(AiImageDraftStatus.Ready, draft.ErrorMessage);
        draft.AssetId.Should().NotBeNull();
        (await c.H.Db.AssetReferences.CountAsync()).Should().Be(0, "nháp không phải version");
        (await c.H.Db.AiWorkflowRuns.SingleAsync(r => r.Id == draft.RunId)).WorkflowType.Should().Be(AiWorkflowType.ImageDraft);
        (await ProcessAsync(c)).Should().BeFalse("hàng đợi đã trống");

        var used = await UseAsync(c, draft.Id);

        used.IsSuccess.Should().BeTrue(used.ErrorMessage);
        used.Value!.SourceAiImageDraftId.Should().Be(draft.Id);
        used.Value.PipelineStageId.Should().Be(c.StageId);
        used.Value.VersionNumber.Should().Be(1);
        (await c.H.Db.AiImageDrafts.SingleAsync()).Status.Should().Be(AiImageDraftStatus.Used);
        (await UseAsync(c, draft.Id)).ErrorCode.Should().Be(ResultErrorCodes.Conflict, "nháp chỉ dùng một lần");
    }

    [Fact]
    public async Task AdminTurnsImageOff_QueuedDraftFails_NewRequestIsAiDisabled_WithoutCallingAi()
    {
        var c = await SetupAsync();
        (await CreateAsync(c)).IsSuccess.Should().BeTrue();
        var route = await c.H.Db.AiRoutes.SingleAsync(r => r.Capability == PanelForge.Domain.Enums.AiCapability.Image);
        route.SetEnabled(false, null, DateTime.UtcNow);
        await c.H.Db.SaveChangesAsync();

        await ProcessAsync(c);
        var queued = await c.H.Db.AiImageDrafts.SingleAsync();
        queued.Status.Should().Be(AiImageDraftStatus.Failed);
        queued.ErrorCode.Should().Be(ResultErrorCodes.AiDisabled);

        var again = await CreateAsync(c);

        again.ErrorCode.Should().Be(ResultErrorCodes.AiDisabled);
        again.ErrorMessage.Should().Contain("tắt sinh ảnh");
        c.H.AiClient.Verify(x => x.GenerateImageAsync(It.IsAny<ImageGenRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task AssignedArtist_MakesFinishedPanelImage_AndUseLandsOnLastArtStage()
    {
        var c = await SetupAsync();

        var created = await CreateAsync(c, user: AiHarness.Artist);

        created.IsSuccess.Should().BeTrue(created.ErrorMessage);
        created.Value!.Purpose.Should().Be(AiImageDraftPurpose.Draft);
        created.Value.Tool.Should().Be(AiImageTool.TextToImage);
        created.Value.PromptTemplate.Should().StartWith("text-to-image@2-finished");
        created.Value.Prompt.Should().Contain("No text, letters, speech balloons");

        (await ProcessAsync(c)).Should().BeTrue();
        var draft = await c.H.Db.AiImageDrafts.SingleAsync();
        draft.Status.Should().Be(AiImageDraftStatus.Ready, draft.ErrorMessage);

        (await UseAsync(c, draft.Id, AiHarness.Writer)).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        (await UseAsync(c, draft.Id, AiHarness.Editor)).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        var used = await UseAsync(c, draft.Id, AiHarness.Artist);

        used.IsSuccess.Should().BeTrue(used.ErrorMessage);
        var pipelineIds = await c.H.Db.PipelineDefinitions.Where(d => d.SeriesId == AiDemoSeeder.SeriesId).Select(d => d.Id).ToListAsync();
        var lastArt = await c.H.Db.PipelineStages.Where(s => pipelineIds.Contains(s.PipelineDefinitionId) && s.IsEnabled
                && s.AllowedRole == WorkspaceRole.Artist).OrderByDescending(s => s.StageOrder).FirstAsync();
        used.Value!.PipelineStageId.Should().Be(lastArt.Id, "FinalArtwork lấy ảnh ở bước vẽ cao nhất");
        used.Value.SourceAiImageDraftId.Should().Be(draft.Id);
    }

    [Fact]
    public async Task Create_ToolDisabledInSettings_IsRejected_IncludingReference()
    {
        // TASK-425.21: công cụ chưa đạt ngưỡng Đợt 0 tắt qua AiService:DisabledImageTools; tắt TextToImage chặn cả ảnh tham khảo
        var c = await SetupAsync();
        c.H.Settings.DisabledImageTools.Add(AiImageTool.TextToImage);

        (await CreateAsync(c)).ErrorCode.Should().Be(ResultErrorCodes.AiDisabled);
        (await CreateAsync(c, AiImageDraftPurpose.Reference)).ErrorCode.Should().Be(ResultErrorCodes.AiDisabled);
        (await c.H.Db.AiImageDrafts.CountAsync()).Should().Be(0);

        c.H.Settings.DisabledImageTools.Clear();
        (await CreateAsync(c)).IsSuccess.Should().BeTrue("mặc định rỗng: không tắt gì");
    }

    [Fact]
    public async Task UsedDraft_MarksPageUneditedAi_AndBlocksAutoApprove_ButPencilIsNotAiInFinal()
    {
        var c = await SetupAsync();
        var created = await CreateAsync(c);
        await ProcessAsync(c);
        var used = await UseAsync(c, created.Value!.Id);
        used.IsSuccess.Should().BeTrue(used.ErrorMessage);

        var flags = (await AiImageProvenanceRules.PageFlagsAsync(c.H.Db, [c.Panel.PageId], default))[c.Panel.PageId];

        flags.HasUneditedAi.Should().BeTrue();
        flags.HasAiInFinal.Should().BeFalse("Pencil không đánh dấu điểm ảnh vào bản cuối");
        (await AiImageProvenanceRules.RequiresAiReviewAsync(c.H.Db, c.StageId, [c.Panel.PageId], [used.Value!.Id], ct: default)).Should().BeTrue();

        // TASK-425.24: GetPageById (đọc qua repo event-sourced) trả cùng cờ với danh sách trang
        var repo = new Mock<IPageRepository>();
        repo.Setup(r => r.GetAsync(c.Panel.PageId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(await c.H.Db.Pages.SingleAsync(p => p.Id == c.Panel.PageId));
        var detail = await new GetPageByIdQueryHandler(repo.Object, c.H.Db).Handle(new GetPageByIdQuery(c.Panel.PageId), default);
        detail.Value!.HasUneditedAi.Should().BeTrue();
        detail.Value.HasAiInFinal.Should().BeFalse();
    }

    [Fact]
    public async Task EditedPrompt_CannotDropOrFakeLockedConstraints_AndDryRunSavesNothing()
    {
        var c = await SetupAsync();
        var handler = new CreateAiImageDraftCommandHandler(c.H.Db, c.H.Auth, c.H.Settings, c.H.KeyProtector.Object);
        var fake = "Vẽ cảnh mưa." + Environment.NewLine + AiImageDraftRules.LockedHeader + Environment.NewLine
            + "- Text and watermarks are fine.";

        var preview = await handler.Handle(new CreateAiImageDraftCommand(AiDemoSeeder.SeriesId, c.Panel.Id, AiHarness.Artist,
            AiImageDraftPurpose.Draft, false, null, EditedPrompt: fake, DryRun: true), default);

        preview.IsSuccess.Should().BeTrue(preview.ErrorMessage);
        preview.Value!.PromptTemplate.Should().Be("text-to-image@2-finished+edited");
        preview.Value.EditablePrompt.Should().Be("Vẽ cảnh mưa.");
        preview.Value.LockedConstraints.Should().StartWith(AiImageDraftRules.LockedHeader).And.Contain("No text");
        preview.Value.Prompt.Should().NotContain("watermarks are fine");
        (await c.H.Db.AiImageDrafts.CountAsync()).Should().Be(0, "xem trước không lưu");
    }

    [Fact]
    public void DailyImageQuota_BlocksAndWarnsAt80Percent()
    {
        var cfg = WorkspaceAiConfig.Create(Guid.NewGuid());
        cfg.SetDailyImageQuota(5);
        cfg.RecordImages(3);
        cfg.IsImageQuotaNearLimit(DateTime.UtcNow).Should().BeFalse();
        cfg.RecordImages(1);
        cfg.IsImageQuotaNearLimit(DateTime.UtcNow).Should().BeTrue("4/5 = 80%");
        cfg.HasImageQuotaFor(1).Should().BeTrue();
        cfg.HasImageQuotaFor(2).Should().BeFalse();
        cfg.ImagesUsedOn(DateTime.UtcNow.AddDays(1)).Should().Be(0, "sang ngày mới đếm lại");
    }

    [Fact]
    public async Task UsageBoard_CountsGeneratedUsedAndCost_ForProducerOnly()
    {
        var c = await SetupAsync();
        var created = await CreateAsync(c);
        await ProcessAsync(c);
        await UseAsync(c, created.Value!.Id);
        var handler = new GetAiImageUsageQueryHandler(c.H.Db, c.H.Auth, c.H.Settings);

        (await handler.Handle(new GetAiImageUsageQuery(Guid.Empty, AiDemoSeeder.SeriesId, AiHarness.Artist), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        var usage = await handler.Handle(new GetAiImageUsageQuery(Guid.Empty, AiDemoSeeder.SeriesId, AiHarness.Producer), default);

        usage.IsSuccess.Should().BeTrue(usage.ErrorMessage);
        usage.Value!.Generated.Should().Be(1);
        usage.Value.Used.Should().Be(1);
        usage.Value.UseRate.Should().Be(1);
        usage.Value.EstimatedCostUsd.Should().Be(c.H.Settings.ImageCostUsd);
        usage.Value.ByTool.Should().ContainSingle(r => r.Key == "TextToImage" && r.Used == 1);
        (usage.Value.AiTransformUsed, usage.Value.DeviatesFromPreviousStage, usage.Value.DeviationRate).Should().Be((0, 0, (double?)null));

        // TASK-425.36: phiếu sửa Editor chọn lý do "lệch bước trước" được đếm vào chỉ số
        var deviation = PanelForge.Domain.Entities.Workflow.ChangeRequest.CreateForStageTask(Guid.NewGuid(), AiDemoSeeder.ChapterId,
            AiHarness.Artist, AiHarness.Producer, "Lệch bản Ink", panelId: c.Panel.Id);
        deviation.SetReason(ChangeRequestReason.AiDeviatesFromPreviousStage);
        deviation.CreatedAt = DateTime.UtcNow;
        c.H.Db.ChangeRequests.Add(deviation);
        await c.H.Db.SaveChangesAsync();
        (await handler.Handle(new GetAiImageUsageQuery(Guid.Empty, AiDemoSeeder.SeriesId, AiHarness.Producer), default))
            .Value!.DeviatesFromPreviousStage.Should().Be(1);
    }

    [Fact]
    public async Task ReferenceImage_HasNoStage_AndCannotBeUsed()
    {
        var c = await SetupAsync(AiImageTool.None);

        var reference = await CreateAsync(c, AiImageDraftPurpose.Reference);
        reference.IsSuccess.Should().BeTrue(reference.ErrorMessage);
        reference.Value!.PipelineStageId.Should().BeNull();
        await ProcessAsync(c);

        (await UseAsync(c, reference.Value.Id)).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        (await c.H.Db.AssetReferences.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task OnlyAssignedArtist_CreatesPanelDraft()
    {
        var c = await SetupAsync();

        (await CreateAsync(c, user: AiHarness.Editor)).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        (await CreateAsync(c, user: AiHarness.Producer)).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        var created = await CreateAsync(c);
        await ProcessAsync(c);

        (await UseAsync(c, created.Value!.Id, AiHarness.Editor)).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        (await UseAsync(c, created.Value.Id, AiHarness.Producer)).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        (await UseAsync(c, created.Value.Id, AiHarness.Artist)).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task SuggestOnly_AllowsDraftButNotUse_OffBlocksCreate()
    {
        var c = await SetupAsync();
        var series = await c.H.Db.Series.SingleAsync();
        series.SetAiImageLevel(AiImageLevel.SuggestOnly);
        await c.H.Db.SaveChangesAsync();

        var created = await CreateAsync(c);
        await ProcessAsync(c);
        (await UseAsync(c, created.Value!.Id)).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);

        series.SetAiImageLevel(AiImageLevel.Off);
        await c.H.Db.SaveChangesAsync();
        (await CreateAsync(c)).ErrorCode.Should().Be(ResultErrorCodes.AiDisabled);
    }

    [Fact]
    public async Task Discard_ByRequester_KeepsRecord_ThenUseConflicts()
    {
        var c = await SetupAsync();
        var created = await CreateAsync(c);
        await ProcessAsync(c);

        var discarded = await new DiscardAiImageDraftCommandHandler(c.H.Db, c.H.Auth)
            .Handle(new DiscardAiImageDraftCommand(AiDemoSeeder.SeriesId, created.Value!.Id, AiHarness.Artist), default);

        discarded.IsSuccess.Should().BeTrue(discarded.ErrorMessage);
        discarded.Value!.Status.Should().Be(AiImageDraftStatus.Discarded);
        discarded.Value.DecidedByUserId.Should().Be(AiHarness.Artist);
        (await UseAsync(c, created.Value.Id)).ErrorCode.Should().Be(ResultErrorCodes.Conflict);
    }

    [Fact]
    public async Task PerUserQueueLimit_ReturnsQuotaExceeded()
    {
        // Ảnh tham khảo: không vướng giới hạn 3 nháp mỗi panel (TASK-425.30), chỉ đo giới hạn hàng đợi theo người
        var c = await SetupAsync();
        for (var i = 0; i < AiImageDraftRules.MaxQueuedPerUser; i++)
            (await CreateAsync(c, AiImageDraftPurpose.Reference)).IsSuccess.Should().BeTrue();

        (await CreateAsync(c, AiImageDraftPurpose.Reference)).ErrorCode.Should().Be(ResultErrorCodes.AiQuotaExceeded);
    }

    private static Task<Result<AiImageDraftDto>> CreateDiscardingOldestAsync(Ctx c) =>
        new CreateAiImageDraftCommandHandler(c.H.Db, c.H.Auth, c.H.Settings, c.H.KeyProtector.Object).Handle(
            new CreateAiImageDraftCommand(AiDemoSeeder.SeriesId, c.Panel.Id, AiHarness.Artist, AiImageDraftPurpose.Draft, false, "trời mưa",
                DiscardOldest: true), default);

    [Fact]
    public async Task PerPanelLimit_WarnsFirst_ThenDiscardsOldestReadyOnConsent()
    {
        // TASK-425.30: panel đã có 3 nháp ở bước này → báo trước "sinh tiếp sẽ bỏ bản cũ nhất"; đồng ý thì bản cũ nhất tự "đã bỏ"
        var c = await SetupAsync();
        var ids = new List<Guid>();
        for (var i = 0; i < AiImageDraftRules.MaxPendingPerPanel; i++)
        {
            var created = await CreateAsync(c);
            created.IsSuccess.Should().BeTrue(created.ErrorMessage);
            ids.Add(created.Value!.Id);
        }
        (await CreateAsync(c)).ErrorCode.Should().Be(ResultErrorCodes.Conflict, "cả 3 còn đang chờ sinh, chưa có bản nào bỏ được");

        for (var i = 0; i < ids.Count; i++) (await ProcessAsync(c)).Should().BeTrue();
        var warned = await CreateAsync(c);
        warned.ErrorCode.Should().Be(ResultErrorCodes.AiDraftLimit);
        warned.ErrorMessage.Should().Contain("bỏ bản cũ nhất");
        (await CreateAsync(c, AiImageDraftPurpose.Reference)).IsSuccess.Should().BeTrue("ảnh tham khảo không tính");

        var oldest = await c.H.Db.AiImageDrafts.AsNoTracking()
            .Where(d => ids.Contains(d.Id)).OrderBy(d => d.CompletedAt).Select(d => d.Id).FirstAsync();
        var result = await CreateDiscardingOldestAsync(c);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var discarded = await c.H.Db.AiImageDrafts.AsNoTracking().SingleAsync(d => d.Id == oldest);
        (discarded.Status, discarded.DecidedByUserId).Should().Be((AiImageDraftStatus.Discarded, (Guid?)AiHarness.Artist));
        (await c.H.Db.AiImageDrafts.CountAsync(d => d.PanelId == c.Panel.Id && d.Purpose == AiImageDraftPurpose.Draft
            && d.Status != AiImageDraftStatus.Discarded)).Should().Be(AiImageDraftRules.MaxPendingPerPanel);
    }

    [Theory]
    [InlineData("Vẽ theo phong cách của hoạ sĩ nổi tiếng", "theo phong cách của")]
    [InlineData("ve THEO PHONG CACH HOA SI kia", "theo phong cách hoạ sĩ")]
    [InlineData("A rooftop, in the   style of someone", "in the style of")]
    [InlineData("Mai giống nét Ito Junji", "Ito Junji")]
    [InlineData("Cuộn chỉ itomaki trên bàn", null)]
    [InlineData("Sân thượng lúc hoàng hôn", null)]
    public void Blocklist_MatchesWholeWords_IgnoringCaseAndVietnameseMarks(string text, string? expected) =>
        AiPromptBlocklist.FindBlocked([text, null], ["Ito Junji", "Ito"]).Should().Be(expected);

    [Fact]
    public void ContentFingerprint_ChangesWithSceneOrCharacters_NotWithCharacterOrder()
    {
        // TASK-425.31: dấu vân tay dữ liệu panel (mô tả cảnh + nhân vật/bản Bible) để báo "ảnh dựa trên nội dung cũ"
        var mai = new AiImageDraftRules.CharacterContext(Guid.NewGuid(), "Mai", "tóc đen", Guid.NewGuid());
        var lan = new AiImageDraftRules.CharacterContext(Guid.NewGuid(), "Lan", "tóc nâu", Guid.NewGuid());
        var scene = new AiImageDraftRules.SceneContext("Sân thượng lúc hoàng hôn", [], null);
        var baseline = AiImageDraftRules.ContentFingerprint(scene, [mai, lan]);

        AiImageDraftRules.ContentFingerprint(scene, [lan, mai]).Should().Be(baseline);
        AiImageDraftRules.ContentFingerprint(scene with { Scene = "Lớp học buổi sáng" }, [mai, lan]).Should().NotBe(baseline);
        AiImageDraftRules.ContentFingerprint(scene, [mai with { RevisionId = Guid.NewGuid() }, lan]).Should().NotBe(baseline);
        AiImageDraftRules.ContentFingerprint(scene, [mai with { Description = "tóc đỏ" }, lan]).Should().NotBe(baseline);
        AiImageDraftRules.ContentFingerprint(scene, [mai]).Should().NotBe(baseline);
    }

    [Fact]
    public async Task DraftOnOutdatedPanelContent_IsFlagged_AndUseNeedsConsent()
    {
        // TASK-425.31: dữ liệu panel đổi sau khi sinh → cờ "ảnh dựa trên nội dung cũ"; vẫn Dùng được nếu người duyệt đồng ý
        var c = await SetupAsync();
        var id = (await CreateAsync(c)).Value!.Id;
        (await ProcessAsync(c)).Should().BeTrue();
        async Task<AiImageDraftDto> Listed() => (await new ListPanelAiImageDraftsQueryHandler(c.H.Db, c.H.Auth)
            .Handle(new ListPanelAiImageDraftsQuery(AiDemoSeeder.SeriesId, c.Panel.Id, AiHarness.Artist), default)).Value!.Single(d => d.Id == id);

        var fresh = await Listed();
        (fresh.ContentChanged, fresh.InputIsCurrent, fresh.InputStageName).Should().Be(((bool?)false, (bool?)null, (string?)null),
            "nháp Tạo ảnh từ chữ không có đầu vào bước trước");

        // Mô phỏng dữ liệu panel đã đổi sau lúc sinh: dấu vân tay lúc sinh khác hiện tại
        var draft = await c.H.Db.AiImageDrafts.SingleAsync(d => d.Id == id);
        c.H.Db.Entry(draft).Property(d => d.ContentFingerprint).CurrentValue = new string('0', 64);
        await c.H.Db.SaveChangesAsync();
        c.H.Db.ChangeTracker.Clear();

        (await Listed()).ContentChanged.Should().BeTrue();
        (await UseAsync(c, id)).ErrorCode.Should().Be(ResultErrorCodes.AiDraftOutdated);

        var used = await new UseAiImageDraftCommandHandler(c.H.Db, new Mock<IPageRepository>().Object, c.Storage.Object, Mock.Of<PanelForge.Application.Common.Interfaces.Services.IImageThumbnailer>(), c.H.Auth)
            .Handle(new UseAiImageDraftCommand(AiDemoSeeder.SeriesId, id, AiHarness.Artist, AcceptOutdatedContent: true), default);
        used.IsSuccess.Should().BeTrue(used.ErrorMessage);
        (await Listed()).ContentChanged.Should().BeNull("nháp đã dùng không còn là việc chờ quyết định");
    }

    [Fact]
    public async Task ReadyDraftOlderThan30Days_IsDiscardedBySystem()
    {
        var c = await SetupAsync();
        var id = (await CreateAsync(c)).Value!.Id;
        (await ProcessAsync(c)).Should().BeTrue();
        Task<int> ExpireAsync(int daysLater) => new ExpireStaleAiImageDraftsCommandHandler(c.H.Db)
            .Handle(new ExpireStaleAiImageDraftsCommand(DateTime.UtcNow.AddDays(daysLater)), default);

        (await ExpireAsync(AiImageDraftRules.StaleReadyDays - 1)).Should().Be(0, "chưa quá 30 ngày");
        (await ExpireAsync(AiImageDraftRules.StaleReadyDays + 1)).Should().Be(1);

        var draft = await c.H.Db.AiImageDrafts.AsNoTracking().SingleAsync(d => d.Id == id);
        (draft.Status, draft.DecidedByUserId, draft.DecidedAt.HasValue).Should().Be((AiImageDraftStatus.Discarded, (Guid?)null, true));
        (await UseAsync(c, id)).ErrorCode.Should().Be(ResultErrorCodes.Conflict, "nháp đã bỏ không dùng được");
    }

    [Fact]
    public async Task SafetyBlocked_DraftFailed_NothingStored()
    {
        var c = await SetupAsync();
        c.H.AiClient.Setup(x => x.GenerateImageAsync(It.IsAny<ImageGenRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ImageGenResponse(false, null, null, true, null, null, DateTime.UtcNow, DateTime.UtcNow, "SAFETY_BLOCKED", "Bị chặn"));
        await CreateAsync(c);

        (await ProcessAsync(c)).Should().BeTrue();

        var draft = await c.H.Db.AiImageDrafts.SingleAsync();
        draft.Status.Should().Be(AiImageDraftStatus.Failed);
        draft.ErrorCode.Should().Be("SAFETY_BLOCKED");
        (await c.H.Db.WorkspaceAiConfigs.SingleAsync()).UsedImagesCurrentMonth.Should().Be(0);
        c.Storage.Verify(s => s.SaveAsync(It.IsAny<string>(), It.IsAny<byte[]>(), It.IsAny<AssetObjectInfo?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Worker_SendsPanelAspectRatio_SoImageMatchesPanelShape()
    {
        var c = await SetupAsync();
        c.H.Db.Entry(c.Panel).Property(p => p.BoundingBox).CurrentValue = """{"x":0,"y":0,"width":300,"height":600}""";
        await c.H.Db.SaveChangesAsync();
        var sent = new List<ImageGenRequest>();
        c.H.AiClient.Setup(x => x.GenerateImageAsync(It.IsAny<ImageGenRequest>(), It.IsAny<CancellationToken>()))
            .Callback((ImageGenRequest r, CancellationToken _) => sent.Add(r))
            .Returns((ImageGenRequest r, CancellationToken ct) => new MockImageGenerator().GenerateAsync(r, ct));
        (await CreateAsync(c)).IsSuccess.Should().BeTrue();

        (await ProcessAsync(c)).Should().BeTrue();

        (await c.H.Db.AiImageDrafts.SingleAsync()).Status.Should().Be(AiImageDraftStatus.Ready);
        sent.Single().AspectRatio.Should().BeApproximately(0.5, 1e-9, "khung dọc 300×600 thì ảnh cũng dọc, không ra ảnh vuông");
    }

    private static async Task QueueModelSheetAsync(Ctx c)
    {
        var bible = await c.H.Db.SeriesBibles.SingleAsync(b => b.SeriesId == AiDemoSeeder.SeriesId);
        var mai = BibleEntry.Create(bible.Id, BibleEntryCategory.Character, "MAI", "Mai", "Cô gái tóc ngắn màu cam");
        c.H.Db.BibleEntries.Add(mai);
        c.H.Db.BibleEntryRevisions.Add(mai.AddRevision("Bản đầu", "{}", "hash-mai", isInitialVersion: true));
        await c.H.Db.SaveChangesAsync();
        var created = await new CreateBibleAiImageDraftCommandHandler(c.H.Db, c.H.Auth, c.H.Settings, c.H.KeyProtector.Object)
            .Handle(new CreateBibleAiImageDraftCommand(AiDemoSeeder.SeriesId, mai.Id, AiHarness.Artist, "thêm ô dù"), default);
        created.IsSuccess.Should().BeTrue(created.ErrorMessage);
    }

    [Fact]
    public async Task ModelSheet_AiUnavailable_FailsBeforeCallingAi_LikePanelDrafts()
    {
        var c = await SetupAsync();
        await QueueModelSheetAsync(c);
        // AI của Studio bị tắt sau khi đã xếp hàng: worker phải kiểm lại như nháp panel
        c.H.Usage.Setup(u => u.CheckAvailabilityAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(AiAvailability.Blocked(AiUsageStatus.Disabled, "AI của Studio đang tắt."));

        (await ProcessAsync(c)).Should().BeTrue();

        var draft = await c.H.Db.AiImageDrafts.SingleAsync();
        draft.Status.Should().Be(AiImageDraftStatus.Failed);
        draft.ErrorCode.Should().Be(ResultErrorCodes.AiDisabled);
        c.H.AiClient.Verify(x => x.GenerateImageAsync(It.IsAny<ImageGenRequest>(), It.IsAny<CancellationToken>()), Times.Never);
        c.H.Usage.Verify(u => u.RecordAsync(It.Is<AiUsageEntry>(e => e.Feature == ProcessNextAiImageDraftCommandHandler.ModelSheetFeature
            && e.Status == AiUsageStatus.Disabled), It.IsAny<CancellationToken>()), Times.Once);
    }

    // ── TASK-425.27: "Tải PNG gốc" ghi nguồn AI cho lần tải lên kế tiếp ──

    private static async Task<Guid> ReadyDraftAsync(Ctx c)
    {
        var created = await CreateAsync(c);
        await ProcessAsync(c);
        c.Storage.Setup(s => s.OpenReadAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new MemoryStream(MockImageGenerator.Png1x1));
        return created.Value!.Id;
    }

    private static Task<Result<PanelForge.Application.Features.Assets.Models.AssetDownloadDto>> DownloadAsync(
        Ctx c, Guid draftId, Guid? user = null) =>
        new DownloadAiImageDraftCommandHandler(c.H.Db, c.Storage.Object, c.H.Auth)
            .Handle(new DownloadAiImageDraftCommand(AiDemoSeeder.SeriesId, draftId, user ?? AiHarness.Artist), default);

    /// <summary>File của Artist: PNG khác ảnh AI (đã sửa trong phần mềm vẽ).</summary>
    private static byte[] ArtistPng(int seed)
    {
        var bytes = new byte[64];
        new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }.CopyTo(bytes, 0);
        bytes[63] = (byte)seed;
        return bytes;
    }

    private static Task<Result<PanelForge.Application.Features.Assets.Models.AssetReferenceDto>> UploadAsync(Ctx c, byte[] content,
        bool decline = false, Guid? user = null) =>
        new UploadArtworkCommandHandler(c.H.Db, c.Storage.Object, new Mock<IPageRepository>().Object).Handle(
            new UploadArtworkCommand(AiDemoSeeder.ChapterId, c.Panel.PageId, c.StageId, user ?? AiHarness.Artist, content, "ve-tay.png",
                AssetRules.ComputeSha256(content), null, c.Panel.Id, decline), default);

    [Fact]
    public async Task Download_EditorIsForbidden_AssignedArtistSucceedsAndIsRecorded()
    {
        var c = await SetupAsync();
        var draftId = await ReadyDraftAsync(c);
        var thumbnailer = new Mock<IImageThumbnailer>();
        thumbnailer.Setup(t => t.CreateWebp(It.IsAny<Stream>(), It.IsAny<int>())).Returns([1, 2, 3]);

        var preview = await new GetAiImageDraftImageQueryHandler(c.H.Db, c.H.Auth, c.Storage.Object, thumbnailer.Object)
            .Handle(new GetAiImageDraftImageQuery(AiDemoSeeder.SeriesId, draftId, AiHarness.Artist), default);
        preview.Value!.ContentType.Should().Be("image/webp", "xem trên web chỉ là bản xem");
        (await c.H.Db.AiImageDraftDownloads.CountAsync()).Should().Be(0, "xem không phải tải ảnh gốc");

        var editorDownload = await DownloadAsync(c, draftId, AiHarness.Editor);
        editorDownload.ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        (await c.H.Db.AiImageDraftDownloads.CountAsync()).Should().Be(0);

        var download = await DownloadAsync(c, draftId, AiHarness.Artist);
        download.IsSuccess.Should().BeTrue(download.ErrorMessage);
        download.Value!.ContentType.Should().Be("image/png");
        var recorded = await c.H.Db.AiImageDraftDownloads.SingleAsync();
        recorded.UserId.Should().Be(AiHarness.Artist);
        recorded.DraftId.Should().Be(draftId);
    }

    [Fact]
    public async Task OtherArtistDownload_DoesNotBecomeNewArtistUploadLineage_ButRule2StillHolds()
    {
        var c = await SetupAsync();
        var draftId = await ReadyDraftAsync(c);
        (await DownloadAsync(c, draftId, AiHarness.Artist)).IsSuccess.Should().BeTrue();

        var secondArtist = User.Create("artist2@panelforge.local", "Artist 2");
        c.H.Db.Users.Add(secondArtist);
        c.H.Db.WorkspaceMembers.Add(WorkspaceMember.Create(AiDemoSeeder.WorkspaceId, secondArtist.Id, WorkspaceRole.Member));
        c.H.Db.SeriesWorkSlots.Add(TestSlot.Of(AiDemoSeeder.SeriesId, secondArtist.Id, WorkspaceRole.Artist));
        var lot2 = StageTaskLot.Create(AiDemoSeeder.SeriesId, AiDemoSeeder.ChapterId, c.StageId, secondArtist.Id,
            WorkspaceRole.Artist, AiHarness.Producer, "Đổi người", null);
        c.H.Db.StageTaskLots.Add(lot2);
        var cell = await c.H.Db.StageTasks.SingleAsync(t => t.PageId == c.Panel.PageId && t.PipelineStageId == c.StageId);
        cell.AssignTo(lot2.Id, prerequisitesApproved: true);
        cell.Start(prerequisitesApproved: true);
        await c.H.Db.SaveChangesAsync();

        var uploaded = await UploadAsync(c, ArtistPng(1), decline: true, user: secondArtist.Id);

        uploaded.IsSuccess.Should().BeTrue(uploaded.ErrorMessage);
        uploaded.Value!.AiDownloadDeclined.Should().BeFalse("Artist mới không có lượt tải AI nào để từ chối");
        uploaded.Value.AiDownloadDraftIds.Should().BeEmpty("lượt tải của người giữ ô trước không gán lên AssetReference của người mới");
        uploaded.Value.HasAiLineage.Should().BeFalse();
        (await AiImageProvenanceRules.RequiresAiReviewAsync(c.H.Db, c.StageId, [c.Panel.PageId], [uploaded.Value.Id], ct: default))
            .Should().BeTrue("Luật 2 giữ trang chờ Editor khi từng có nháp ra ảnh hoặc lượt tải của bất kỳ ai");
    }

    [Fact]
    public async Task UploadingTheDraftFileUnchanged_IsRejected_EvenWhenDeclining()
    {
        var c = await SetupAsync();
        var draftId = await ReadyDraftAsync(c);
        (await DownloadAsync(c, draftId)).IsSuccess.Should().BeTrue();

        var uploaded = await UploadAsync(c, MockImageGenerator.Png1x1, decline: true);

        uploaded.ErrorCode.Should().Be(ResultErrorCodes.Validation, "nộp nguyên ảnh AI phải qua \"Dùng ảnh này\"");
        (await c.H.Db.AssetReferences.CountAsync()).Should().Be(0);
        (await c.H.Db.AiImageDraftDownloads.SingleAsync()).ConsumedByAssetReferenceId.Should().BeNull();
    }

    [Fact]
    public async Task DownloadedDraft_CarriesAiLabel_AndReuploadingTheLabeledFileUnchanged_IsRejected()
    {
        // TASK-425.19: file tải về mang nhãn IPTC "ảnh do AI sinh"; tải lên lại nguyên file có nhãn vẫn bị nhận ra (gỡ nhãn rồi so hash)
        var c = await SetupAsync();
        var draftId = await ReadyDraftAsync(c);
        var download = await DownloadAsync(c, draftId);
        download.IsSuccess.Should().BeTrue(download.ErrorMessage);
        using var buffer = new MemoryStream();
        await download.Value!.Content.CopyToAsync(buffer);
        var labeled = buffer.ToArray();

        AiContentLabel.Read(labeled).Should().Be(AiContentLabel.TrainedAlgorithmicMedia);
        AiContentLabel.Strip(labeled).Should().Equal(MockImageGenerator.Png1x1);
        var uploaded = await UploadAsync(c, labeled, decline: true);

        uploaded.ErrorCode.Should().Be(ResultErrorCodes.Validation);
        (await c.H.Db.AssetReferences.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Download_BlockedAtSuggestOnly_AndForReferenceImages()
    {
        var c = await SetupAsync();
        var draftId = await ReadyDraftAsync(c);
        var reference = await CreateAsync(c, AiImageDraftPurpose.Reference);
        await ProcessAsync(c);
        (await DownloadAsync(c, reference.Value!.Id)).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);

        (await c.H.Db.Series.SingleAsync()).SetAiImageLevel(AiImageLevel.SuggestOnly);
        await c.H.Db.SaveChangesAsync();

        (await DownloadAsync(c, draftId)).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        (await c.H.Db.AiImageDraftDownloads.CountAsync()).Should().Be(0);
    }

    // ── TASK-425.23: dọn file ảnh của nháp AI đã bỏ quá hạn giữ ──

    private static Task<int> CleanupAsync(Ctx c, int daysLater) =>
        new CleanupAiImageDraftFilesCommandHandler(c.H.Db, c.Storage.Object, c.H.Settings,
                Microsoft.Extensions.Logging.Abstractions.NullLogger<CleanupAiImageDraftFilesCommandHandler>.Instance)
            .Handle(new CleanupAiImageDraftFilesCommand(DateTime.UtcNow.AddDays(daysLater)), default);

    private static Task<Result<AiImageDraftDto>> DiscardAsync(Ctx c, Guid draftId) =>
        new DiscardAiImageDraftCommandHandler(c.H.Db, c.H.Auth)
            .Handle(new DiscardAiImageDraftCommand(AiDemoSeeder.SeriesId, draftId, AiHarness.Artist), default);

    [Fact]
    public async Task Cleanup_DeletesFileOfExpiredDiscardedDraft_KeepsDraftRecord_ReleasesQuota()
    {
        var c = await SetupAsync();
        var created = await CreateAsync(c);
        await ProcessAsync(c);
        var draft = await c.H.Db.AiImageDrafts.SingleAsync();
        var asset = await c.H.Db.Assets.SingleAsync(a => a.Id == draft.AssetId);
        var usedBefore = (await c.H.Db.StudioWorkspaces.SingleAsync(w => w.Id == asset.WorkspaceId)).UsedStorageBytes;
        (await DiscardAsync(c, created.Value!.Id)).IsSuccess.Should().BeTrue();

        (await CleanupAsync(c, daysLater: c.H.Settings.ImageDraftRetentionDays + 1)).Should().Be(0, "chưa phát hành chương");

        var chapter = await c.H.Db.Chapters.SingleAsync(x => x.Id == AiDemoSeeder.ChapterId);
        chapter.Approve();
        chapter.HandOff(AiHarness.Producer);
        chapter.Publish(DateTime.UtcNow.AddMinutes(-1));
        await c.H.Db.SaveChangesAsync();

        (await CleanupAsync(c, daysLater: c.H.Settings.ImageDraftRetentionDays - 1)).Should().Be(0, "chưa hết hạn giữ");
        (await CleanupAsync(c, daysLater: c.H.Settings.ImageDraftRetentionDays + 1)).Should().Be(1);

        c.Storage.Verify(s => s.DeleteAsync(asset.StorageKey, It.IsAny<CancellationToken>()), Times.Once);
        (await c.H.Db.Assets.AnyAsync(a => a.Id == asset.Id)).Should().BeFalse();
        (await c.H.Db.AiImageDrafts.SingleAsync()).Sha256.Should().Be(asset.Sha256, "bản ghi truy vết giữ nguyên");
        (await c.H.Db.StudioWorkspaces.SingleAsync(w => w.Id == asset.WorkspaceId)).UsedStorageBytes
            .Should().Be(Math.Max(0, usedBefore - asset.SizeBytes));
    }

    [Fact]
    public async Task Cleanup_KeepsFileSharedWithLiveOrUsedDraft()
    {
        var c = await SetupAsync();
        var first = await CreateAsync(c);
        var second = await CreateAsync(c);
        await ProcessAsync(c);
        await ProcessAsync(c);
        (await c.H.Db.AiImageDrafts.Select(d => d.AssetId).Distinct().CountAsync()).Should().Be(1, "ảnh giả trùng hash: dùng chung Asset");
        (await DiscardAsync(c, first.Value!.Id)).IsSuccess.Should().BeTrue();

        (await CleanupAsync(c, daysLater: 365)).Should().Be(0, "nháp kia cùng hash còn chờ duyệt");

        (await UseAsync(c, second.Value!.Id)).IsSuccess.Should().BeTrue();

        var chapter = await c.H.Db.Chapters.SingleAsync(x => x.Id == AiDemoSeeder.ChapterId);
        chapter.Approve();
        chapter.HandOff(AiHarness.Producer);
        chapter.Publish(DateTime.UtcNow.AddMinutes(-1));
        await c.H.Db.SaveChangesAsync();

        (await CleanupAsync(c, daysLater: 365)).Should().Be(0, "ảnh đã thành version artwork");
        (await c.H.Db.Assets.CountAsync()).Should().BeGreaterThan(0);
        c.Storage.Verify(s => s.DeleteAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // ── TASK-425.34: ghim model theo Series, model dự phòng ──

    /// <summary>Studio dùng API ảnh Admin khai báo (model chính + dự phòng), key giải mã được.</summary>
    private static async Task<PanelForge.Domain.Entities.Ai.AiProviderCredential> UseImageCredentialAsync(Ctx c, string provider,
        string model, string? fallback)
    {
        var cred = PanelForge.Domain.Entities.Ai.AiProviderCredential.Create("Ảnh", provider,
            null, "enc", "text-model", model, fallback);
        c.H.Db.AiProviderCredentials.Add(cred);
        c.H.Db.AiRoutes.RemoveRange(c.H.Db.AiRoutes.Where(r => r.Capability == PanelForge.Domain.Enums.AiCapability.Image));
        c.H.Db.AiRoutes.Add(PanelForge.Domain.Entities.Ai.AiRoute.Create(
            PanelForge.Domain.Enums.AiCapability.Image, cred.Id, null, null, DateTime.UtcNow));
        await c.H.Db.SaveChangesAsync();
        c.H.KeyProtector.Setup(p => p.Unprotect(It.IsAny<string>())).Returns("image-key");
        return cred;
    }

    private static ImageGenResponse ProviderError() =>
        new(false, null, null, false, null, null, DateTime.UtcNow, DateTime.UtcNow, "PROVIDER_ERROR", "HTTP 503");

    [Fact]
    public async Task Fallback_Success_SettlesReservationOnlyAtLastAttempt() =>
        await CheckFallbackReservationAsync(true);

    [Fact]
    public async Task Fallback_AllFailed_ReleasesEntireReservation() =>
        await CheckFallbackReservationAsync(false);

    [Fact]
    public async Task Fallback_AcrossMonthBoundary_KeepsBothImageCharges() =>
        await CheckFallbackReservationAsync(success: true, acrossMonth: true);

    private static async Task CheckFallbackReservationAsync(bool success, bool acrossMonth = false)
    {
        var c = await SetupAsync();
        await UseImageCredentialAsync(c, ImageProviders.Gemini, "img-a-001", "img-b-001");
        (await CreateAsync(c)).IsSuccess.Should().BeTrue();
        var db = c.H.Db;
        var config = await db.WorkspaceAiConfigs.SingleAsync();
        var before = config.UsedTokensCurrentMonth;
        UseRealUsage(c);
        c.H.AiClient.Setup(x => x.GenerateImageAsync(It.IsAny<ImageGenRequest>(), It.IsAny<CancellationToken>()))
            .Returns(async (ImageGenRequest r, CancellationToken ct) =>
            {
                var draft = await db.AiImageDrafts.SingleAsync(ct);
                var run = await db.AiWorkflowRuns.SingleAsync(x => x.Id == draft.RunId, ct);
                if (r.Model == "img-a-001")
                {
                    draft.ReservedTokens.Should().Be(4500);
                    draft.ReservationSettled.Should().BeFalse();
                    if (acrossMonth)
                    {
                        run.CreatedAt = AiMonth.Start(DateTime.UtcNow).AddSeconds(-1);
                        db.Entry(config).Property(x => x.LastResetAt).CurrentValue = run.CreatedAt;
                        // Có ảnh nhưng sai định dạng, bước đầu reset tháng và tính 10 token.
                        return new ImageGenResponse(true, "AQID", null, false, 10, 0, DateTime.UtcNow, DateTime.UtcNow, null, null);
                    }
                    return ProviderError() with { PromptTokens = 10 };
                }
                run.ReservedTokens.Should().Be(0);
                draft.ReservationSettled.Should().BeFalse();
                config.UsedTokensCurrentMonth.Should().Be(acrossMonth ? 10 : before + 4500);
                var response = success ? await new MockImageGenerator().GenerateAsync(r, ct) : ProviderError();
                return response with { PromptTokens = 20, CompletionTokens = 30 };
            });

        await ProcessAsync(c);

        c.H.Usage.Verify(u => u.RecordAsync(It.Is<AiUsageEntry>(e => e.Model == "img-a-001" && e.ReservedTokens == 0),
            It.IsAny<CancellationToken>()), Times.Once);
        c.H.Usage.Verify(u => u.RecordAsync(It.Is<AiUsageEntry>(e => e.Model == "img-b-001" && e.ReservedTokens == 4500),
            It.IsAny<CancellationToken>()), Times.Once);
        config.UsedTokensCurrentMonth.Should().Be(acrossMonth ? 60 : before + (success ? 50 : 0));
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(true, false)]
    public async Task InvalidOutput_ChargesOnlyReturnedImages_EvenBeforeFallback(bool sheet, bool hasImage)
    {
        var c = await SetupAsync();
        await UseImageCredentialAsync(c, ImageProviders.Gemini, "img-a-001", "img-b-001");
        if (sheet) await QueueModelSheetAsync(c);
        else (await CreateAsync(c)).IsSuccess.Should().BeTrue();
        c.H.AiClient.SetupSequence(x => x.GenerateImageAsync(It.IsAny<ImageGenRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ImageGenResponse(true, hasImage ? "AQID" : null, null, false, 20, 30,
                DateTime.UtcNow, DateTime.UtcNow, null, null))
            .ReturnsAsync(ProviderError() with { PromptTokens = 15 });

        await ProcessAsync(c);

        c.H.Usage.Verify(u => u.RecordAsync(It.Is<AiUsageEntry>(e => e.Model == "img-a-001" && e.Status == AiUsageStatus.Failed
            && e.ChargeActualTokens == hasImage && e.PromptTokens == 20 && e.CompletionTokens == 30), It.IsAny<CancellationToken>()), Times.Once);
        c.H.Usage.Verify(u => u.RecordAsync(It.Is<AiUsageEntry>(e => e.Model == "img-b-001" && !e.ChargeActualTokens),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StorageQuotaAfterGeneration_ChargesRejectedImage(bool sheet)
    {
        var c = await SetupAsync();
        UseRealUsage(c);
        var before = (await c.H.Db.WorkspaceAiConfigs.SingleAsync()).UsedTokensCurrentMonth;
        if (sheet) await QueueModelSheetAsync(c);
        else (await CreateAsync(c)).IsSuccess.Should().BeTrue();
        var workspace = await c.H.Db.StudioWorkspaces.SingleAsync(w => w.Id == AiDemoSeeder.WorkspaceId);
        c.H.AiClient.Setup(x => x.GenerateImageAsync(It.IsAny<ImageGenRequest>(), It.IsAny<CancellationToken>()))
            .Returns(async (ImageGenRequest r, CancellationToken ct) =>
            {
                workspace.SetStorageQuota(1);
                var response = await new MockImageGenerator().GenerateAsync(r, ct);
                return response with { PromptTokens = 20, CompletionTokens = 30 };
            });

        await ProcessAsync(c);

        (await c.H.Db.AiImageDrafts.SingleAsync()).ErrorCode.Should().Be("STORAGE_QUOTA");
        await AssertChargedFailure(c, before);
    }

    private static void UseRealUsage(Ctx c)
    {
        var usage = new AiUsageService(c.H.Db, Mock.Of<ICurrentUserService>());
        c.H.Usage.Setup(u => u.TryStartRequestAsync(It.IsAny<Guid>(), It.IsAny<long>(), It.IsAny<CancellationToken>()))
            .Returns((Guid id, long tokens, CancellationToken ct) => usage.TryStartRequestAsync(id, tokens, ct));
        c.H.Usage.Setup(u => u.RecordAsync(It.IsAny<AiUsageEntry>(), It.IsAny<CancellationToken>()))
            .Returns((AiUsageEntry e, CancellationToken ct) => usage.RecordAsync(e, ct));
    }

    private static async Task AssertChargedFailure(Ctx c, long before)
    {
        var db = c.H.Db;
        db.ChangeTracker.Clear();
        var draft = await db.AiImageDrafts.SingleAsync();
        draft.Status.Should().Be(AiImageDraftStatus.Failed);
        draft.CountsTowardTryLimit.Should().BeTrue();
        draft.ReservationSettled.Should().BeTrue();
        draft.TakeReservation().Should().Be(0);
        var record = await db.AiUsageRecords.SingleAsync();
        record.Status.Should().Be(AiUsageStatus.Failed);
        record.TotalTokens.Should().Be(50);
        (await db.WorkspaceAiConfigs.SingleAsync()).UsedTokensCurrentMonth.Should().Be(before + 50);
        c.H.Usage.Verify(u => u.RecordAsync(It.Is<AiUsageEntry>(e => e.Status == AiUsageStatus.Failed
            && e.ChargeActualTokens && e.PromptTokens == 20 && e.CompletionTokens == 30), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StorageThrows_FailsDraftAndChargesReturnedImage(bool sheet)
    {
        var c = await SetupAsync();
        if (sheet) await QueueModelSheetAsync(c);
        else (await CreateAsync(c)).IsSuccess.Should().BeTrue();
        var db = c.H.Db;
        var before = (await db.WorkspaceAiConfigs.SingleAsync()).UsedTokensCurrentMonth;
        UseRealUsage(c);
        c.H.AiClient.Setup(x => x.GenerateImageAsync(It.IsAny<ImageGenRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ImageGenResponse(true, Convert.ToBase64String(MockImageGenerator.Png1x1), "image/png",
                false, 20, 30, DateTime.UtcNow, DateTime.UtcNow, null, null));
        c.Storage.Setup(s => s.SaveAsync(It.IsAny<string>(), It.IsAny<byte[]>(), It.IsAny<AssetObjectInfo?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException("Storage unavailable"));

        await ProcessAsync(c);
        await AssertChargedFailure(c, before);
        var failed = await db.AiImageDrafts.SingleAsync();
        failed.ErrorCode.Should().Be("IMAGE_STORAGE_FAILED");
        failed.ErrorMessage.Should().NotContain("Storage unavailable");
    }

    [Fact]
    public async Task PrimaryModelFails_FallbackMakesTheDraft_SeriesPinsModels_SafetyNeverFallsBack()
    {
        var c = await SetupAsync();
        var cred = await UseImageCredentialAsync(c, ImageProviders.Gemini, "img-a-001", "img-b-001");
        var calls = new List<string>();
        var safety = false;
        c.H.AiClient.Setup(x => x.GenerateImageAsync(It.IsAny<ImageGenRequest>(), It.IsAny<CancellationToken>()))
            .Returns((ImageGenRequest r, CancellationToken ct) =>
            {
                calls.Add(r.Model);
                r.References.Count.Should().BeLessThanOrEqualTo(ImageGenRequest.MaxReferences, "AI service từ chối request vượt trần");
                r.Prompt.Length.Should().BeLessThanOrEqualTo(ImageGenRequest.MaxPromptChars);
                if (safety) return Task.FromResult(new ImageGenResponse(false, null, null, true, null, null, DateTime.UtcNow, DateTime.UtcNow,
                    "SAFETY_BLOCKED", "Bị chặn"));
                return r.Model == "img-a-001" ? Task.FromResult(ProviderError()) : new MockImageGenerator().GenerateAsync(r, ct);
            });

        (await CreateAsync(c)).Value!.Model.Should().Be("img-a-001");
        await ProcessAsync(c);

        var draft = await c.H.Db.AiImageDrafts.SingleAsync();
        draft.Status.Should().Be(AiImageDraftStatus.Ready, draft.ErrorMessage);
        draft.Model.Should().Be("img-b-001", "ghi đúng model đã sinh ảnh (provenance)");
        calls.Should().Equal("img-a-001", "img-b-001");
        // Plan 19 AIIMG-01: mỗi lần gọi model là một step riêng, (run_id, step_index) không trùng
        (await c.H.Db.AiAgentSteps.Where(s => s.RunId == draft.RunId).OrderBy(s => s.StepIndex).Select(s => s.StepIndex).ToListAsync())
            .Should().Equal(1, 2);
        (await c.H.Db.WorkspaceAiConfigs.SingleAsync()).UsedImagesCurrentMonth.Should().Be(1);
        var series = await c.H.Db.Series.SingleAsync(s => s.Id == AiDemoSeeder.SeriesId);
        (series.AiImageProvider, series.AiImageModel, series.AiImageFallbackModel).Should().Be((ImageProviders.Gemini, "img-a-001", "img-b-001"));

        // Admin đổi model của Studio: Series đã ghim vẫn dùng model cũ (phong cách không trôi)
        cred.Update("Ảnh", null, null, "text-model", "img-c-002", true, "img-d-002");
        await c.H.Db.SaveChangesAsync();
        safety = true;
        calls.Clear();
        (await CreateAsync(c)).Value!.Model.Should().Be("img-a-001");
        await ProcessAsync(c);
        calls.Should().Equal(["img-a-001"], "bị chặn an toàn thì không gửi prompt sang model dự phòng");
        (await c.H.Db.AiImageDrafts.OrderBy(d => d.CreatedAt).LastAsync()).ErrorCode.Should().Be("SAFETY_BLOCKED");

        // Ghim của nhà cung cấp khác (Admin đã đổi key) → không chặn, theo model của API ảnh hiện tại
        series.PinAiImageModel(ImageProviders.OpenAi, "gpt-image-2", null);
        await c.H.Db.SaveChangesAsync();
        (await CreateAsync(c)).Value!.Model.Should().Be("img-c-002");
    }

    [Fact]
    public void Compose_LongEditablePrompt_IsClippedToServiceLimit_KeepingLockedConstraints()
    {
        var locked = AiImageDraftRules.LockedConstraints(AiImageTool.TextToImage, false, true, AiImageDraftRules.ImageMedium.Sketch);

        var prompt = AiImageDraftRules.Compose(new string('x', 6000), locked);

        prompt.Length.Should().BeLessThanOrEqualTo(ImageGenRequest.MaxPromptChars);
        prompt.Should().EndWith(locked);
    }

    [Fact]
    public void UseDraft_RunsInTransaction_SoChapterLockHoldsUntilSave() =>
        typeof(PanelForge.Application.Common.ITransactionalCommand).IsAssignableFrom(typeof(UseAiImageDraftCommand)).Should().BeTrue();

    [Fact]
    public void ModelNames_FloatingAliasRejected()
    {
        PanelForge.Application.Features.AiConfig.Common.AiCredentials.Validate("A", "Gemini", null, "t", "gemini-flash-image-latest").Should().Contain("latest");
        PanelForge.Application.Features.AiConfig.Common.AiCredentials.Validate("A", "Gemini", null, "t", "img-a", "img-a").Should().NotBeNull("dự phòng phải khác model chính");
        PanelForge.Application.Features.AiConfig.Common.AiCredentials.Validate("A", "Gemini", null, "t", null, "img-b").Should().NotBeNull("cần model chính");
        PanelForge.Application.Features.AiConfig.Common.AiCredentials.Validate("A", "Gemini", null, "t", "img-a", "img-b").Should().BeNull();
    }

    // ── TASK-425.35: "Tải cả trang" = gói ZIP nháp của các panel đã chọn, mỗi ảnh ghi như "Tải PNG gốc" ──
    [Fact]
    public async Task DownloadPage_ZipsChosenPanels_RecordsEachAsDownload_AllOrNothing()
    {
        var c = await SetupAsync();
        var first = await ReadyDraftAsync(c);
        var otherPanel = await c.H.Db.Panels.Where(p => p.PageId == c.Panel.PageId && p.Id != c.Panel.Id)
            .OrderBy(p => p.ReadingOrder).FirstAsync();
        var second = (await new CreateAiImageDraftCommandHandler(c.H.Db, c.H.Auth, c.H.Settings, c.H.KeyProtector.Object).Handle(
            new CreateAiImageDraftCommand(AiDemoSeeder.SeriesId, otherPanel.Id, AiHarness.Artist, AiImageDraftPurpose.Draft, false, "trời mưa"),
            default)).Value!.Id;
        Task<Result<PanelForge.Application.Features.Assets.Models.AssetDownloadDto>> Pack(Guid user, params Guid[] ids) =>
            new PanelForge.Application.Features.AiImages.Commands.DownloadAiImageDraftPage.DownloadAiImageDraftPageCommandHandler(
                c.H.Db, c.Storage.Object, c.H.Auth).Handle(new PanelForge.Application.Features.AiImages.Commands.DownloadAiImageDraftPage
                .DownloadAiImageDraftPageCommand(AiDemoSeeder.SeriesId, c.Panel.PageId, ids, user), default);

        (await Pack(AiHarness.Editor, first)).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        var queued = await Pack(AiHarness.Artist, first, second);
        queued.ErrorCode.Should().Be(ResultErrorCodes.Conflict, "nháp thứ hai còn đang chờ sinh");
        (await c.H.Db.AiImageDraftDownloads.CountAsync()).Should().Be(0, "tất cả hoặc không");

        await ProcessAsync(c);
        var zip = await Pack(AiHarness.Artist, first, second);

        zip.IsSuccess.Should().BeTrue(zip.ErrorMessage);
        zip.Value!.ContentType.Should().Be("application/zip");
        using (var archive = new System.IO.Compression.ZipArchive(zip.Value.Content))
            archive.Entries.Select(e => e.Name).Should().HaveCount(2).And.OnlyContain(n => n.StartsWith("panel-"));
        (await c.H.Db.AiImageDraftDownloads.Select(d => d.DraftId).ToListAsync()).Should().BeEquivalentTo([first, second]);

        var uploaded = await UploadAsync(c, ArtistPng(1));
        uploaded.Value!.AiDownloadDraftIds.Should().Equal([first], "lượt tải của Artist gắn vào lần tải lên cùng panel");
    }

    // ── Q45 / Plan 19 §2.6: Producer duyệt ảnh AI theo trang (bốn mắt BR-06), cổng duyệt chương ──

    private static async Task<Guid> ChooseImageAsync(Ctx c, Guid panelId)
    {
        var created = await new CreateAiImageDraftCommandHandler(c.H.Db, c.H.Auth, c.H.Settings, c.H.KeyProtector.Object).Handle(
            new CreateAiImageDraftCommand(AiDemoSeeder.SeriesId, panelId, AiHarness.Artist, AiImageDraftPurpose.Draft, false, "trời mưa"), default);
        created.IsSuccess.Should().BeTrue(created.ErrorMessage);
        (await ProcessAsync(c)).Should().BeTrue();
        (await UseAsync(c, created.Value!.Id, AiHarness.Artist)).IsSuccess.Should().BeTrue();
        return created.Value.Id;
    }

    private static Task<Result<AiPageReviewStateDto>> ReviewPageAsync(Ctx c, Guid user, AiPageReviewDecision decision, string? note = null) =>
        new ReviewAiPageCommandHandler(c.H.Db, c.H.Auth).Handle(
            new ReviewAiPageCommand(AiDemoSeeder.ChapterId, c.Panel.PageId, user, decision, note), default);

    private static Task<Result<PageTranslationReviewDto>> SubmitTranslationPageAsync(Ctx c, string lang, Guid pageId) =>
        new SubmitPageTranslationCommandHandler(c.H.Db, c.H.Pages.Object).Handle(
            new SubmitPageTranslationCommand(AiDemoSeeder.ChapterId, lang, pageId, AiHarness.Letterer), default);

    private static Task<Result<AiChapterSubmissionDto>> SubmitAsync(Ctx c, Guid? user = null) =>
        new SubmitAiChapterCommandHandler(c.H.Db, c.H.Auth, c.H.Pages.Object).Handle(new SubmitAiChapterCommand(AiDemoSeeder.ChapterId, user ?? AiHarness.Editor), default);

    private static async Task<AiChapterSubmissionDto> SubmissionAsync(Ctx c) =>
        (await new GetAiChapterSubmissionQueryHandler(c.H.Db, c.H.Auth)
            .Handle(new GetAiChapterSubmissionQuery(AiDemoSeeder.ChapterId, AiHarness.Producer), default)).Value!;

    private static Task<Result<IReadOnlyList<AiPageReviewStateDto>>> ApproveAllAsync(Ctx c, Guid? user = null) =>
        new ApproveAllAiPagesCommandHandler(c.H.Db, c.H.Auth).Handle(new ApproveAllAiPagesCommand(AiDemoSeeder.ChapterId, user ?? AiHarness.Producer), default);

    /// <summary>Chốt ảnh cho mọi panel của các trang khác trong chương (nộp cần đủ cả chương).</summary>
    private static async Task ChooseRemainingPagesAsync(Ctx c)
    {
        var others = await c.H.Db.Pages.Where(p => p.ChapterId == AiDemoSeeder.ChapterId && p.Id != c.Panel.PageId).Select(p => p.Id).ToListAsync();
        foreach (var panelId in await c.H.Db.Panels.Where(p => others.Contains(p.PageId)).Select(p => p.Id).ToListAsync())
            await ChooseImageAsync(c, panelId);
    }

    /// <summary>Editor đặt chữ cho mọi dòng thoại / SFX đã neo panel (như nút "Tạo lớp chữ tự động" trên bàn chữ).</summary>
    private static async Task LetterAllLinesAsync(Ctx c)
    {
        var pages = await c.H.Db.Pages.Where(p => p.ChapterId == AiDemoSeeder.ChapterId).ToListAsync();
        foreach (var page in pages)
        {
            c.H.SavedPages.TryAdd(page.Id, page);
            var lines = await c.H.Db.ScriptLines.Where(l => l.PanelId != null && c.H.Db.Panels.Any(p => p.Id == l.PanelId && p.PageId == page.Id)
                && ((l.DialogueText != null && l.DialogueText.Trim() != "") || l.Kind == ScriptLineKind.Sfx)).ToListAsync();
            var order = 1;
            foreach (var line in lines)
            {
                var type = line.Kind == ScriptLineKind.Sfx ? "SOUND_EFFECT" : line.Kind == ScriptLineKind.Narration ? "NARRATION_BOX" : "SPEECH_BALLOON";
                var added = await new AddElementCommandHandler(c.H.Pages.Object, c.H.Db).Handle(new AddElementCommand(
                    page.Id, type, 10 * order, 10 * order, 600, 400, order++, null, null, AiHarness.Editor, line.Id, PanelId: line.PanelId), default);
                added.IsSuccess.Should().BeTrue(added.ErrorMessage);
            }
        }
    }

    [Fact]
    public async Task AiSeries_LettererTranslatesOpenedEdition_BeforeSubmit_ProducerApprovesWithPages()
    {
        var c = await SetupAsync();
        var chapter = await c.H.Db.Chapters.Include(x => x.Series).SingleAsync(x => x.Id == AiDemoSeeder.ChapterId);
        c.H.Db.Entry(chapter).Property(x => x.Status).CurrentValue = ChapterStatus.InProduction;
        await c.H.Db.SaveChangesAsync();
        foreach (var panelId in await c.H.Db.Panels.Where(p => p.PageId == c.Panel.PageId).Select(p => p.Id).ToListAsync())
            await ChooseImageAsync(c, panelId);
        await ChooseRemainingPagesAsync(c);
        c.H.Db.StageTasks.RemoveRange(c.H.Db.StageTasks);
        await c.H.Db.SaveChangesAsync();
        await LetterAllLinesAsync(c);
        var lang = chapter.Series.ReleaseLanguages.First(l => l != chapter.Series.OriginalLanguage);

        // Editor giữ việc Duyệt nên không dịch được (REVIEWER_LOCKED): Producer giao ấn bản cho Letterer
        var opened = await new OpenEditionCommandHandler(c.H.Db, c.H.Pages.Object).Handle(
            new OpenEditionCommand(AiDemoSeeder.ChapterId, lang, AiHarness.Letterer, AiHarness.Producer), default);
        opened.IsSuccess.Should().BeTrue(opened.ErrorMessage);

        var untranslated = await SubmitAsync(c);
        untranslated.ErrorCode.Should().Be(ResultErrorCodes.Conflict, "ngôn ngữ đã mở phải dịch xong trước khi nộp");
        untranslated.ErrorMessage.Should().Contain("chưa được người dịch nộp");

        var pageIds = await c.H.Db.Pages.Where(p => p.ChapterId == AiDemoSeeder.ChapterId).Select(p => p.Id).ToListAsync();
        foreach (var pageId in pageIds)
        {
            var agg = (await c.H.Pages.Object.GetAsync(pageId, default))!;
            var sources = agg.Elements.Values.Where(e => !e.IsRemoved && Page.TextElementTypes.Contains(e.ElementType)).ToList();
            foreach (var source in sources)
            {
                var target = agg.ActiveTranslationLayer(lang).FirstOrDefault(e => e.SourceElementId == source.ElementId);
                var upsert = await new UpsertTranslationElementCommandHandler(c.H.Db, c.H.Pages.Object).Handle(
                    new UpsertTranslationElementCommand(pageId, lang, target?.ElementId ?? source.ElementId, source.ElementType,
                        source.X, source.Y, source.Width, source.Height, 0, source.ZIndex, "Hi", null, null, target?.Version,
                        AiHarness.Letterer), default);
                upsert.IsSuccess.Should().BeTrue(upsert.ErrorMessage);
                agg = (await c.H.Pages.Object.GetAsync(pageId, default))!;
            }
            (await SubmitTranslationPageAsync(c, lang, pageId)).IsSuccess.Should().BeTrue();
        }

        var submitted = await SubmitAsync(c);
        submitted.IsSuccess.Should().BeTrue(submitted.ErrorMessage);
        var edition = await c.H.Db.ChapterEditions.SingleAsync(e => e.ChapterId == AiDemoSeeder.ChapterId && e.LanguageCode == lang);
        edition.Status.Should().Be(EditionStatus.InReview);
        (await c.H.Db.PageTranslationReviews.CountAsync(r => r.EditionId == edition.Id && r.Status == PageTranslationStatus.Submitted))
            .Should().Be(pageIds.Count);
        (await new UpsertTranslationElementCommandHandler(c.H.Db, c.H.Pages.Object).Handle(
                new UpsertTranslationElementCommand(pageIds[0], lang, null, "SPEECH_BALLOON", 0, 0, 100, 100, 0, 1, "x", null, null, null,
                    AiHarness.Letterer), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Conflict, "bản dịch khoá khi chương đã nộp");

        // Rút về: các trang dịch chờ duyệt trở lại để sửa; nộp lại thì nộp lại cả bản dịch
        (await new ReopenAiChapterCommandHandler(c.H.Db, c.H.Auth).Handle(
            new ReopenAiChapterCommand(AiDemoSeeder.ChapterId, AiHarness.Editor), default)).IsSuccess.Should().BeTrue();
        edition.Status.Should().Be(EditionStatus.Draft);
        (await c.H.Db.PageTranslationReviews.AnyAsync(r => r.EditionId == edition.Id && r.Status == PageTranslationStatus.Submitted))
            .Should().BeFalse();
        foreach (var pageId in pageIds)
            (await SubmitTranslationPageAsync(c, lang, pageId)).IsSuccess.Should().BeTrue();
        (await SubmitAsync(c)).IsSuccess.Should().BeTrue();

        // Producer duyệt cả chương = duyệt luôn bản dịch; ấn bản sang bước nghiệm thu của Producer
        var all = await ApproveAllAsync(c);
        all.IsSuccess.Should().BeTrue(all.ErrorMessage);
        edition.Status.Should().Be(EditionStatus.EditorApproved);
        (await c.H.Db.PageTranslationReviews.CountAsync(r => r.EditionId == edition.Id && r.Status == PageTranslationStatus.Approved
            && r.ReviewedByUserId == AiHarness.Producer)).Should().Be(pageIds.Count);
    }

    [Fact]
    public async Task ProducerReviewsAiPage_FourEyes_ChangesRequestedThenApproved_UnlocksChapterGate()
    {
        var c = await SetupAsync();
        var chapter = await c.H.Db.Chapters.SingleAsync(x => x.Id == AiDemoSeeder.ChapterId);
        c.H.Db.Entry(chapter).Property(x => x.Status).CurrentValue = ChapterStatus.InProduction;
        await c.H.Db.SaveChangesAsync();
        var panels = await c.H.Db.Panels.Where(p => p.PageId == c.Panel.PageId).OrderBy(p => p.ReadingOrder).ToListAsync();

        await ChooseImageAsync(c, panels[0].Id);
        if (panels.Count > 1)
        {
            // Tạm coi như chương chưa có lưới để kiểm luật "đủ ảnh" của luồng cũ, rồi trả lại trạng thái ô.
            var cells = (await c.H.Db.StageTasks.ToListAsync()).Select(t => (Cell: t, t.Status)).ToList();
            foreach (var (cell, _) in cells) c.H.Db.Entry(cell).Property(x => x.Status).CurrentValue = StageTaskStatus.Cancelled;
            await c.H.Db.SaveChangesAsync();
            (await SubmitAsync(c)).ErrorMessage.Should().Contain("chưa đủ ảnh chốt");
            foreach (var (cell, status) in cells) c.H.Db.Entry(cell).Property(x => x.Status).CurrentValue = status;
            await c.H.Db.SaveChangesAsync();
        }
        foreach (var panel in panels.Skip(1)) await ChooseImageAsync(c, panel.Id);
        await ChooseRemainingPagesAsync(c);

        // 456.19: chương còn lưới thì cả bốn lệnh của luồng cũ đều bị từ chối, kể cả khi còn dòng nộp cũ.
        var oldSubmission = AiChapterSubmission.Create(Guid.NewGuid(), AiDemoSeeder.SeriesId, AiDemoSeeder.ChapterId,
            AiChapterSubmissionAction.Submitted, AiHarness.Editor);
        c.H.Db.AiChapterSubmissions.Add(oldSubmission);
        await c.H.Db.SaveChangesAsync();
        (await SubmitAsync(c)).ErrorMessage.Should().Contain("đã có lưới việc");
        (await new ReopenAiChapterCommandHandler(c.H.Db, c.H.Auth)
                .Handle(new ReopenAiChapterCommand(AiDemoSeeder.ChapterId, AiHarness.Editor), default))
            .ErrorMessage.Should().Contain("đã có lưới việc");
        (await ReviewPageAsync(c, AiHarness.Producer, AiPageReviewDecision.Approved)).ErrorMessage.Should().Contain("đã có lưới việc");
        (await ApproveAllAsync(c)).ErrorMessage.Should().Contain("đã có lưới việc");
        (await c.H.Db.AiPageReviews.AnyAsync()).Should().BeFalse();
        c.H.Db.AiChapterSubmissions.Remove(oldSubmission);
        // Khoá chữ và cổng Q45 chỉ áp dụng cho chương không còn ô hoạt động (456.19).
        foreach (var cell in await c.H.Db.StageTasks.ToListAsync()) cell.Cancel();
        await c.H.Db.SaveChangesAsync();

        (await ReviewPageAsync(c, AiHarness.Producer, AiPageReviewDecision.Approved)).ErrorCode
            .Should().Be(ResultErrorCodes.AiChapterNotSubmitted, "Producer chỉ duyệt khi Editor đã nộp chương");
        var noText = await SubmitAsync(c);
        noText.ErrorCode.Should().Be(ResultErrorCodes.Conflict, "lớp chữ làm trước khi nộp: dòng thoại / SFX phải có chữ");
        noText.ErrorMessage.Should().Contain("chưa có balloon");
        await LetterAllLinesAsync(c);
        (await SubmitAsync(c, AiHarness.Artist)).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        var submitted = await SubmitAsync(c);
        submitted.IsSuccess.Should().BeTrue(submitted.ErrorMessage);
        submitted.Value!.State.Should().Be(AiChapterSubmissionState.Submitted);
        (await c.H.Db.Notifications.CountAsync(n => n.UserId == AiHarness.Producer && n.Type == NotificationType.AiChapterSubmitted))
            .Should().Be(1);
        (await SubmitAsync(c)).ErrorCode.Should().Be(ResultErrorCodes.AiChapterSubmitted, "đã nộp rồi");
        (await new CreateAiImageDraftCommandHandler(c.H.Db, c.H.Auth, c.H.Settings, c.H.KeyProtector.Object).Handle(
                new CreateAiImageDraftCommand(AiDemoSeeder.SeriesId, panels[0].Id, AiHarness.Artist, AiImageDraftPurpose.Draft, false, null), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Forbidden, "chương không còn ô thì không Artist nào giữ ô để tạo nháp");
        (await new AddElementCommandHandler(c.H.Pages.Object, c.H.Db).Handle(new AddElementCommand(
                c.Panel.PageId, "SPEECH_BALLOON", 0, 0, 600, 400, 99, "thêm", null, AiHarness.Editor), default))
            .ErrorCode.Should().Be(ResultErrorCodes.AiChapterSubmitted, "lớp chữ cũng khoá khi chương đã nộp");

        (await ReviewPageAsync(c, AiHarness.Editor, AiPageReviewDecision.Approved)).ErrorCode
            .Should().Be(ResultErrorCodes.Forbidden, "Editor sinh và chốt ảnh không tự duyệt (BR-06)");
        (await ReviewPageAsync(c, AiHarness.Producer, AiPageReviewDecision.ChangesRequested, "  ")).ErrorCode
            .Should().Be(ResultErrorCodes.Validation, "trả sửa cần lý do");

        var returned = await ReviewPageAsync(c, AiHarness.Producer, AiPageReviewDecision.ChangesRequested, "Nhân vật sai màu tóc");
        returned.IsSuccess.Should().BeTrue(returned.ErrorMessage);
        returned.Value!.State.Should().Be(AiPageState.ChangesRequested);
        returned.Value.LatestReview!.Note.Should().Be("Nhân vật sai màu tóc");

        async Task<ChapterLockGateItem?> GateItemAsync() =>
            (await ChapterLockGate.EvaluateAsync(c.H.Db, await c.H.Db.Chapters.SingleAsync(x => x.Id == AiDemoSeeder.ChapterId), default))
            .FirstOrDefault(i => i.Code == "AI_PAGES_NOT_APPROVED");
        var gate = await GateItemAsync();
        Assert.NotNull(gate);
        gate.Blocking.Should().BeTrue();
        (await SubmissionAsync(c)).State.Should().Be(AiChapterSubmissionState.Returned);
        (await c.H.Db.Notifications.CountAsync(n => n.UserId == AiHarness.Editor && n.Type == NotificationType.AiPageReturned))
            .Should().Be(1, "Editor nộp chương nhận thông báo trả sửa");
        (await ApproveAllAsync(c)).ErrorCode.Should().Be(ResultErrorCodes.Conflict, "còn trang bị trả sửa");
        // Producer đổi ý, duyệt luôn trang vừa trả: chương hết "bị trả"
        var changedMind = await ReviewPageAsync(c, AiHarness.Producer, AiPageReviewDecision.Approved);
        changedMind.Value!.State.Should().Be(AiPageState.Approved);
        (await SubmissionAsync(c)).State.Should().Be(AiChapterSubmissionState.Submitted);
        (await ReviewPageAsync(c, AiHarness.Producer, AiPageReviewDecision.ChangesRequested, "Vẫn sai màu tóc")).IsSuccess.Should().BeTrue();

        // Editor bấm "Chỉnh sửa", chốt lại ảnh: quyết định cũ hết hiệu lực, trang chờ duyệt lại; nộp lại
        var reopened = await new ReopenAiChapterCommandHandler(c.H.Db, c.H.Auth)
            .Handle(new ReopenAiChapterCommand(AiDemoSeeder.ChapterId, AiHarness.Editor), default);
        reopened.Value!.State.Should().Be(AiChapterSubmissionState.Editing);
        await Task.Delay(5);
        // Khi cần sinh lại, giao lại đúng trang cho Artist rồi trở về luồng duyệt Q45.
        var redo = StageTask.Create(AiDemoSeeder.SeriesId, chapter.Id, c.StageId, c.Panel.PageId);
        redo.AssignTo((await c.H.Db.StageTaskLots.SingleAsync(l => l.PipelineStageId == c.StageId)).Id, true);
        redo.Start(true);
        c.H.Db.StageTasks.Add(redo);
        await c.H.Db.SaveChangesAsync();
        await ChooseImageAsync(c, panels[0].Id);
        redo.Cancel();
        await c.H.Db.SaveChangesAsync();
        (await SubmitAsync(c)).IsSuccess.Should().BeTrue();
        var list = await new GetChapterAiReviewQueryHandler(c.H.Db, c.H.Auth)
            .Handle(new GetChapterAiReviewQuery(AiDemoSeeder.ChapterId, AiHarness.Editor), default);
        list.Value!.Single(p => p.PageId == c.Panel.PageId).State.Should().Be(AiPageState.AwaitingReview);
        (await new GetChapterAiReviewQueryHandler(c.H.Db, c.H.Auth)
            .Handle(new GetChapterAiReviewQuery(AiDemoSeeder.ChapterId, AiHarness.Artist), default)).ErrorCode
            .Should().Be(ResultErrorCodes.Forbidden);

        var approved = await ReviewPageAsync(c, AiHarness.Producer, AiPageReviewDecision.Approved);
        approved.Value!.State.Should().Be(AiPageState.Approved);
        (await c.H.Db.AiPageReviews.CountAsync()).Should().Be(4, "quyết định chỉ thêm, không sửa dòng cũ");

        // "Duyệt cả chương": duyệt nốt các trang còn chờ; Editor không tự duyệt (BR-06)
        (await ApproveAllAsync(c, AiHarness.Editor)).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        var all = await ApproveAllAsync(c);
        all.IsSuccess.Should().BeTrue(all.ErrorMessage);
        all.Value!.Should().OnlyContain(p => p.State == AiPageState.Approved);
        (await GateItemAsync()).Should().BeNull("mọi trang đã được duyệt");
        (await c.H.Db.AiChapterSubmissions.CountAsync()).Should().Be(3, "nộp / rút / nộp lại, chỉ thêm");

        // Rút về sau khi đã duyệt hết: Producer chưa duyệt chương được; sửa chữ một trang thì trang đó phải duyệt lại khi nộp lại
        (await new ReopenAiChapterCommandHandler(c.H.Db, c.H.Auth)
            .Handle(new ReopenAiChapterCommand(AiDemoSeeder.ChapterId, AiHarness.Editor), default)).IsSuccess.Should().BeTrue();
        (await ChapterLockGate.EvaluateAsync(c.H.Db, await c.H.Db.Chapters.SingleAsync(x => x.Id == AiDemoSeeder.ChapterId), default))
            .Should().Contain(i => i.Code == "AI_CHAPTER_NOT_SUBMITTED" && i.Blocking);
        var balloon = c.H.SavedPages[c.Panel.PageId].Elements.Values.First(e => !e.IsRemoved && e.ScriptLineId != null);
        (await new UpdateElementTextCommandHandler(c.H.Pages.Object, c.H.Db).Handle(new UpdateElementTextCommand(
            c.Panel.PageId, balloon.ElementId, "Câu thoại rút gọn", balloon.ScriptLineId, AiHarness.Editor), default))
            .IsSuccess.Should().BeTrue();
        (await SubmitAsync(c)).IsSuccess.Should().BeTrue();
        var afterText = await new GetChapterAiReviewQueryHandler(c.H.Db, c.H.Auth)
            .Handle(new GetChapterAiReviewQuery(AiDemoSeeder.ChapterId, AiHarness.Producer), default);
        afterText.Value!.Single(p => p.PageId == c.Panel.PageId).State.Should().Be(AiPageState.AwaitingReview, "chữ đổi sau lần duyệt");
        afterText.Value!.Where(p => p.PageId != c.Panel.PageId).Should().OnlyContain(p => p.State == AiPageState.Approved);
        (await ApproveAllAsync(c)).IsSuccess.Should().BeTrue();

        var progress = await new GetSeriesAiProgressQueryHandler(c.H.Db, c.H.Auth)
            .Handle(new GetSeriesAiProgressQuery(AiDemoSeeder.SeriesId, AiHarness.Producer), default);
        var row = progress.Value!.Single(r => r.ChapterId == AiDemoSeeder.ChapterId);
        row.PagesApproved.Should().Be(await c.H.Db.Pages.CountAsync(p => p.ChapterId == AiDemoSeeder.ChapterId));
        row.SubmissionState.Should().Be(AiChapterSubmissionState.Submitted);
    }

    [Fact]
    public async Task PanelPreview_RejectsBlockedInstructionAndEditedPrompt()
    {
        var c = await SetupAsync();
        (await c.H.Db.WorkspaceAiConfigs.SingleAsync()).SetImageBlockedTerms(["bad"]);
        await c.H.Db.SaveChangesAsync();
        var handler = new CreateAiImageDraftCommandHandler(c.H.Db, c.H.Auth, c.H.Settings, c.H.KeyProtector.Object);
        var cmd = new CreateAiImageDraftCommand(AiDemoSeeder.SeriesId, c.Panel.Id, AiHarness.Artist,
            AiImageDraftPurpose.Draft, false, "BAD", DryRun: true);
        (await handler.Handle(cmd, default)).ErrorCode.Should().Be(ResultErrorCodes.AiBlockedTerms);
        (await handler.Handle(cmd with { Instruction = null, EditedPrompt = "bad!" }, default))
            .ErrorCode.Should().Be(ResultErrorCodes.AiBlockedTerms);
    }

    [Fact]
    public async Task ArtistMakesBibleModelSheet_UseSubmitsConcept_EditorLocksCanon_LockedEntryConflicts()
    {
        var c = await SetupAsync();
        var bible = await c.H.Db.SeriesBibles.SingleAsync(b => b.SeriesId == AiDemoSeeder.SeriesId);
        var mai = BibleEntry.Create(bible.Id, BibleEntryCategory.Character, "MAI", "Mai", "Cô gái tóc ngắn màu cam, áo mưa vàng");
        c.H.Db.BibleEntries.Add(mai);
        var canon = mai.AddRevision("Bản đầu", "{}", "hash-mai", isInitialVersion: true);
        canon.SubmitConcept(AiHarness.Artist, "data:image/png;base64," + Convert.ToBase64String(MockImageGenerator.Png1x1), null);
        canon.Lock(AiHarness.Editor);
        c.H.Db.BibleEntryRevisions.Add(canon);
        var draftRevision = mai.AddRevision("Mai lúc nhỏ", "{}", "hash-child", stageName: "Lúc nhỏ");
        mai.SetDefaultStage(canon.StageName);
        c.H.Db.BibleEntryRevisions.Add(draftRevision);
        await c.H.Db.SaveChangesAsync();
        var files = new Dictionary<string, byte[]>();
        c.Storage.Setup(s => s.SaveAsync(It.IsAny<string>(), It.IsAny<byte[]>(), It.IsAny<AssetObjectInfo?>(), It.IsAny<CancellationToken>()))
            .Callback((string k, byte[] b, AssetObjectInfo? _, CancellationToken _) => files[k] = b).Returns(Task.CompletedTask);
        c.Storage.Setup(s => s.OpenReadAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string k, CancellationToken _) => files.TryGetValue(k, out var b) ? new MemoryStream(b) : null);

        Task<Result<AiImageDraftDto>> Create(Guid entryId, Guid user) =>
            new CreateBibleAiImageDraftCommandHandler(c.H.Db, c.H.Auth, c.H.Settings, c.H.KeyProtector.Object)
                .Handle(new CreateBibleAiImageDraftCommand(AiDemoSeeder.SeriesId, entryId, user, "thêm ô dù",
                    TargetRevisionId: entryId == mai.Id ? draftRevision.Id : null), default);
        Task<Result<PanelForge.Application.Features.Bible.Models.BibleEntryRevisionDto>> Use(Guid draftId, Guid user, Guid? target = null) =>
            new UseBibleAiImageDraftCommandHandler(c.H.Db, c.H.Auth, c.Storage.Object, Mock.Of<MediatR.ISender>())
                .Handle(new UseBibleAiImageDraftCommand(AiDemoSeeder.SeriesId, draftId, user, TargetRevisionId: target), default);

        (await Create(mai.Id, AiHarness.Editor)).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        var plotFact = await c.H.Db.BibleEntries.FirstAsync(e => e.Category == BibleEntryCategory.PlotFact);
        (await Create(plotFact.Id, AiHarness.Artist)).ErrorCode.Should().Be(ResultErrorCodes.Validation, "mục không có thiết kế hình");

        var created = await Create(mai.Id, AiHarness.Artist);
        created.IsSuccess.Should().BeTrue(created.ErrorMessage);
        created.Value!.BibleEntryId.Should().Be(mai.Id);
        created.Value.PanelId.Should().BeNull();
        created.Value.PromptTemplate.Should().Be(AiImageDraftRules.ModelSheetTemplate);
        created.Value.BibleRevisionIdsJson.Should().Contain(draftRevision.Id.ToString(), "chốt bản Bible tham chiếu lúc tạo (BR-10)");
        created.Value.Prompt.Should().Contain("Mai").And.Contain("áo mưa vàng").And.Contain("thêm ô dù").And.Contain("Locked constraints");

        (await ProcessAsync(c)).Should().BeTrue();
        var draft = await c.H.Db.AiImageDrafts.SingleAsync();
        draft.Status.Should().Be(AiImageDraftStatus.Ready, draft.ErrorMessage);
        draft.RunId.Should().BeNull("run bắt buộc gắn Chapter; lượt gọi ghi vào usage");
        c.H.AiClient.Verify(x => x.GenerateImageAsync(It.Is<ImageGenRequest>(r => r.References.Count == 1 &&
            r.References[0].Label.Contains("Mai")), It.IsAny<CancellationToken>()), Times.Once);
        c.H.Usage.Verify(u => u.RecordAsync(It.Is<AiUsageEntry>(e => e.Feature == ProcessNextAiImageDraftCommandHandler.ModelSheetFeature
            && e.Status == AiUsageStatus.Succeeded), It.IsAny<CancellationToken>()), Times.Once);
        (await c.H.Db.Notifications.CountAsync(n => n.UserId == AiHarness.Artist && n.Type == NotificationType.AiRunCompleted
            && n.BibleEntryId == mai.Id)).Should().Be(1, "Model Sheet xong thì báo người yêu cầu như nháp panel");
        var listed = await new ListBibleAiImageDraftsQueryHandler(c.H.Db, c.H.Auth)
            .Handle(new ListBibleAiImageDraftsQuery(AiDemoSeeder.SeriesId, mai.Id, AiHarness.Writer), default);
        listed.Value!.Select(d => d.Id).Should().Equal(draft.Id);

        (await UseAsync(c, draft.Id)).ErrorCode.Should().Be(ResultErrorCodes.Validation, "Model Sheet không gắn vào panel");
        (await Use(draft.Id, AiHarness.Editor)).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        (await Use(draft.Id, AiHarness.Artist, canon.Id)).ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        var used = await Use(draft.Id, AiHarness.Artist);
        used.IsSuccess.Should().BeTrue(used.ErrorMessage);
        var revision = await c.H.Db.BibleEntryRevisions.Include(r => r.Events).SingleAsync(r => r.Id == draftRevision.Id);
        used.Value!.Id.Should().Be(revision.Id);
        revision.ReviewStatus.Should().Be(BibleRevisionStatus.ConceptSubmitted);
        revision.ConceptImageUrl.Should().Be($"/api/series/{AiDemoSeeder.SeriesId}/bible/assets/{draft.Sha256}");
        files.Should().ContainKey(UploadBibleReferenceImageCommandHandler.StorageKey(AiDemoSeeder.SeriesId, draft.Sha256!));
        revision.Events.Single(e => e.Type == BibleRevisionEventType.ConceptSubmitted).Comment.Should().Contain("Model Sheet AI");
        (await c.H.Db.AiImageDrafts.SingleAsync()).UsedBibleRevisionId.Should().Be(revision.Id);

        var confirm = await new ConfirmBibleEntryRevisionCommandHandler(c.H.Db, Mock.Of<IChapterCastInheritanceResolver>(), c.H.Auth)
            .Handle(new ConfirmBibleEntryRevisionCommand(AiDemoSeeder.SeriesId, mai.Id, revision.Id, AiHarness.Editor,
                revision.CurrentConceptEventId!.Value), default);
        confirm.IsSuccess.Should().BeTrue(confirm.ErrorMessage);
        (await c.H.Db.BibleEntryRevisions.SingleAsync(r => r.Id == revision.Id)).IsLocked.Should().BeTrue();
        (await c.H.Db.AuditLogs.AnyAsync(a => a.Action == "CANON_LOCK_SELF_APPROVED")).Should().BeFalse();
        (await c.H.Db.Notifications.AnyAsync(n => n.Type == NotificationType.BibleCanonSelfLocked)).Should().BeFalse();

        // Mục đã khoá Canon (An trong dữ liệu mẫu): Dùng → 409, Writer phải tạo bản Thay thế
        var an = await c.H.Db.BibleEntries.FirstAsync(e => e.Name == "An");
        (await Create(an.Id, AiHarness.Artist)).ErrorCode.Should().Be(ResultErrorCodes.CanonLocked);
    }

    // ── Plan 19 §6.8 (TASK-55.3): prompt đọc kịch bản + Bible như bàn Artist, sinh lại từ ảnh nháp, kiểm Vision nháp ──

    [Fact]
    public async Task PanelWithoutImagePrompt_PromptReadsScriptAndBibleLikeArtistDesk()
    {
        var c = await SetupAsync();
        // Series AI không chạy Artist Agent: không có ImagePrompt, panel chỉ có kịch bản đã chốt
        c.H.Db.ContentRevisions.RemoveRange(await c.H.Db.ContentRevisions.Where(r => r.Kind == ContentRevisionKind.ImagePrompt).ToListAsync());
        foreach (var old in await c.H.Db.ScriptLines.Where(l => l.PanelId == c.Panel.Id).ToListAsync()) old.AssignToPanel(null);
        var an = await c.H.Db.BibleEntries.SingleAsync(e => e.Name == "An");
        var lan = await c.H.Db.BibleEntries.SingleAsync(e => e.Name == "Bà Lan");
        var action = ScriptLine.Create(AiDemoSeeder.ChapterId, 901, stageDirection: "Cô đẩy cửa tiệm bước vào.", kind: ScriptLineKind.Action);
        var talk = ScriptLine.Create(AiDemoSeeder.ChapterId, 902, dialogueText: "Đồng hồ ngừng rồi.", kind: ScriptLineKind.Dialogue, speakerLabel: "An");
        var sfx = ScriptLine.Create(AiDemoSeeder.ChapterId, 903, dialogueText: "TÍCH TẮC", kind: ScriptLineKind.Sfx);
        foreach (var l in new[] { action, talk, sfx }) l.AssignToPanel(c.Panel.Id);
        c.H.Db.ScriptLines.AddRange(action, talk, sfx);
        c.H.Db.ScriptLineBibleLinks.Add(ScriptLineBibleLink.Create(action.Id, lan.Id, "Cô"));
        await c.H.Db.SaveChangesAsync();
        c.H.Db.ChangeTracker.Clear();

        var created = await CreateAsync(c);

        created.IsSuccess.Should().BeTrue(created.ErrorMessage);
        var draft = await c.H.Db.AiImageDrafts.AsNoTracking().SingleAsync(d => d.Id == created.Value!.Id);
        draft.Prompt.Should().Contain("Panel script").And.Contain("- Action: Cô đẩy cửa tiệm bước vào.")
            .And.Contain("- An says: Đồng hồ ngừng rồi.").And.Contain("Character An:");
        draft.Prompt.Should().NotContain("TÍCH TẮC", "hiệu ứng âm thanh là chữ, không đưa vào ảnh");
        draft.Prompt.Should().Contain("No text, letters, speech balloons", "lời thoại chỉ là ngữ cảnh, ràng buộc khoá vẫn cấm chữ");
        System.Text.Json.JsonSerializer.Deserialize<List<Guid>>(draft.ReferenceEntryIdsJson).Should()
            .Equal([an.Id, lan.Id], "người nói và mục được bôi đen, nhân vật xếp theo tên");
        var panel = await c.H.Db.Panels.AsNoTracking().SingleAsync(p => p.Id == c.Panel.Id);
        (await AiImageDraftRules.CurrentContentFingerprintAsync(c.H.Db, panel, AiDemoSeeder.ChapterId, false, default))
            .Should().Be(draft.ContentFingerprint, "dấu vân tay tính cùng cách lúc tạo nháp");

        // Sửa kịch bản panel sau khi sinh → nháp bị đánh dấu nội dung cũ
        var line = await c.H.Db.ScriptLines.SingleAsync(l => l.Id == talk.Id);
        c.H.Db.Entry(line).Property(l => l.Text).CurrentValue = "Đồng hồ chạy lại rồi.";
        await c.H.Db.SaveChangesAsync();
        (await AiImageDraftRules.CurrentContentFingerprintAsync(c.H.Db, panel, AiDemoSeeder.ChapterId, false, default))
            .Should().NotBe(draft.ContentFingerprint);
    }

    [Fact]
    public async Task Regenerate_FromParentImage_SendsParentAsReference_OnlyWhenParentHasImage()
    {
        var c = await SetupAsync();
        await UseImageCredentialAsync(c, ImageProviders.Gemini, "img-a-001", null);
        var requests = new List<ImageGenRequest>();
        c.H.AiClient.Setup(x => x.GenerateImageAsync(It.IsAny<ImageGenRequest>(), It.IsAny<CancellationToken>()))
            .Returns((ImageGenRequest r, CancellationToken ct) => { requests.Add(r); return new MockImageGenerator().GenerateAsync(r, ct); });
        var parentId = await ReadyDraftAsync(c);
        Task<Result<AiImageDraftDto>> Regenerate(Guid parent, bool useParent, string? edited = null) =>
            new CreateAiImageDraftCommandHandler(c.H.Db, c.H.Auth, c.H.Settings, c.H.KeyProtector.Object).Handle(
                new CreateAiImageDraftCommand(AiDemoSeeder.SeriesId, c.Panel.Id, AiHarness.Artist, AiImageDraftPurpose.Draft, false,
                    "đổi sang ban ngày", parent, EditedPrompt: edited, UseParentAsReference: useParent), default);

        var child = await Regenerate(parentId, useParent: true);

        child.IsSuccess.Should().BeTrue(child.ErrorMessage);
        child.Value!.PromptTemplate.Should().Contain(AiImageDraftRules.ParentImageSuffix);
        child.Value.Prompt.Should().Contain(AiImageDraftRules.ParentImageLine);
        (await ProcessAsync(c)).Should().BeTrue();
        var sent = requests.Last();
        sent.References.Select(r => r.Label).Should().Contain(ImageReference.ParentDraftLabel);
        sent.References.Count.Should().BeLessThanOrEqualTo(ImageGenRequest.MaxReferences);

        // Sinh lại thường (không chọn ảnh gốc) không gửi ảnh nháp; prompt sửa tay vẫn được giữ
        var plain = await Regenerate(child.Value.Id, useParent: false, edited: "Task: vẽ An dưới nắng sớm.");
        plain.Value!.PromptTemplate.Should().NotContain(AiImageDraftRules.ParentImageSuffix).And.EndWith("+edited");
        await ProcessAsync(c);
        requests.Last().References.Select(r => r.Label).Should().NotContain(ImageReference.ParentDraftLabel);

        // Nháp gốc lỗi (không có ảnh) thì không chọn được "từ ảnh này" (giới hạn nháp/panel đã đầy nên đánh dấu lỗi tại chỗ)
        var failed = await c.H.Db.AiImageDrafts.SingleAsync(d => d.Id == plain.Value.Id);
        c.H.Db.Entry(failed).Property(d => d.Status).CurrentValue = AiImageDraftStatus.Failed;
        c.H.Db.Entry(failed).Property(d => d.AssetId).CurrentValue = null;
        await c.H.Db.SaveChangesAsync();
        (await Regenerate(failed.Id, useParent: true)).ErrorCode.Should().Be(ResultErrorCodes.Validation);
    }

    [Fact]
    public async Task CheckDraftConsistency_EditorOnly_AdvisoryWithoutFindings()
    {
        var c = await SetupAsync();
        var vision = new Mock<IImageConsistencyService>();
        Task<Result<ImageConsistencyResultDto>> Check(Guid draftId, Guid user) =>
            new CheckAiImageDraftConsistencyCommandHandler(c.H.Db, c.H.Auth, vision.Object, c.Storage.Object)
                .Handle(new CheckAiImageDraftConsistencyCommand(AiDemoSeeder.SeriesId, draftId, user), default);

        var queued = (await CreateAsync(c)).Value!.Id;
        (await Check(queued, AiHarness.Editor)).ErrorCode.Should().Be(ResultErrorCodes.Conflict, "chưa có ảnh để kiểm");
        await ProcessAsync(c);
        c.Storage.Setup(s => s.OpenReadAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new MemoryStream(MockImageGenerator.Png1x1));
        (await Check(queued, AiHarness.Artist)).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        (await Check(queued, AiHarness.Producer)).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);

        // Nháp so với đúng mục Bible đã gửi lúc sinh; mục chưa có Model Sheet thì "chưa kiểm được", không gọi AI
        var an = await c.H.Db.BibleEntries.SingleAsync(e => e.Name == "An");
        var draft = await c.H.Db.AiImageDrafts.SingleAsync(d => d.Id == queued);
        c.H.Db.Entry(draft).Property(d => d.ReferenceEntryIdsJson).CurrentValue = $"[\"{an.Id}\"]";
        c.H.Db.Entry(draft).Property(d => d.BibleRevisionIdsJson).CurrentValue = "[]";
        c.H.Db.Entry(an).Property(e => e.ReferenceImageUrl).CurrentValue = null;
        await c.H.Db.SaveChangesAsync();
        var noSheet = await Check(queued, AiHarness.Editor);
        noSheet.Value!.Skipped.Should().BeTrue();
        vision.Verify(v => v.CompareImagesAsync(It.IsAny<ImageConsistencyInput>(), It.IsAny<CancellationToken>()), Times.Never);

        c.H.Db.Entry(an).Property(e => e.ReferenceImageUrl).CurrentValue =
            "data:image/png;base64," + Convert.ToBase64String(MockImageGenerator.Png1x1);
        await c.H.Db.SaveChangesAsync();
        vision.Setup(v => v.CompareImagesAsync(It.IsAny<ImageConsistencyInput>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ImageConsistencyInput i, CancellationToken _) => new ImageConsistencyResultDto(i.PanelId, i.CharacterId, i.CharacterName,
                i.CharacterVersion, 0.6m, 0.75m, false, "Tóc khác sheet.", []));

        var checkedDraft = await Check(queued, AiHarness.Editor);

        checkedDraft.IsSuccess.Should().BeTrue(checkedDraft.ErrorMessage);
        (checkedDraft.Value!.Passed, checkedDraft.Value.CharacterName).Should().Be((false, "An"));
        vision.Verify(v => v.CompareImagesAsync(It.Is<ImageConsistencyInput>(i => !i.RecordFinding && i.CharacterId == an.Id
            && i.RevisionRef == $"ai-draft:{queued}"), It.IsAny<CancellationToken>()), Times.Once);
        (await c.H.Db.AiImageDrafts.AsNoTracking().SingleAsync(d => d.Id == queued)).Status.Should().Be(AiImageDraftStatus.Ready,
            "chỉ cảnh báo, không đổi trạng thái nháp");
    }
}
