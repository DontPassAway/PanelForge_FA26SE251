using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;
using PanelForge.AI.Contracts;
using PanelForge.AI.Gateway;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiAgents.Commands.RunThumbnail;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence.Seeders;
using Xunit;

namespace PanelForge.UnitTests.Ai;

/// <summary>Artist Thumbnail: guard BR-07/BR-03/BR-12/assignment/quota trước khi gọi AI; ảnh là AiSuggestion (BR-02); Accept thêm phiên bản artwork (BR-01).</summary>
public sealed class ThumbnailTests
{
    private sealed record Ctx(AiHarness H, Mock<IAssetStorage> Storage, Panel Panel, Guid StageId);

    /// <summary>Script + layout + prompt ảnh đã Accept; Artist đang giữ ô lưới InProgress cho trang của panel đầu.</summary>
    private static async Task<Ctx> SetupAsync(bool assign = true, AiImageTool tool = AiImageTool.TextToImage)
    {
        var h = await AiHarness.CreateAsync();
        await h.AcceptScriptAndLayoutAsync();
        var runId = await h.RunMockAsync(AiWorkflowType.Artist);
        var prompt = await h.SuggestionAsync(runId, AiSuggestionKind.ImagePrompt);
        (await h.ReviewAsync(prompt.Id, AiSuggestionStatus.Accepted, AiHarness.Artist, chapterVersion: 2)).IsSuccess.Should().BeTrue();

        h.AiClient.Setup(c => c.GenerateImageAsync(It.IsAny<ImageGenRequest>(), It.IsAny<CancellationToken>()))
            .Returns((ImageGenRequest r, CancellationToken ct) => new MockImageGenerator().GenerateAsync(r, ct));
        var panel = await h.Db.Panels.OrderBy(p => p.ReadingOrder).FirstAsync();
        // Bước Pencil thật của pipeline, Producer gắn công cụ AI (KE_HOACH mục 4)
        var pipeline = PipelineDefinition.CreateDefaultMangaPipeline(AiDemoSeeder.WorkspaceId, AiDemoSeeder.SeriesId);
        var pencil = pipeline.Stages.Single(s => s.Slug == "pencil");
        pencil.SetAiImage(tool, false);
        h.Db.PipelineDefinitions.Add(pipeline);
        await h.Db.SaveChangesAsync();
        var stageId = pencil.Id;
        if (assign)
        {
            var lot = StageTaskLot.Create(AiDemoSeeder.SeriesId, AiDemoSeeder.ChapterId, stageId, AiHarness.Artist, WorkspaceRole.Artist,
                AiHarness.Producer, "Vẽ trang", null);
            var cell = StageTask.Create(AiDemoSeeder.SeriesId, AiDemoSeeder.ChapterId, stageId, panel.PageId);
            cell.AssignTo(lot.Id, prerequisitesApproved: true);
            cell.Start(prerequisitesApproved: true);
            h.Db.AddRange(lot, cell);
            await h.Db.SaveChangesAsync();
        }
        return new Ctx(h, new Mock<IAssetStorage>(), panel, stageId);
    }

    private static RunThumbnailCommandHandler Handler(Ctx c) =>
        new(c.H.Db, c.H.Auth, c.H.Usage.Object, c.H.KeyProtector.Object, c.H.AiClient.Object, c.Storage.Object, c.H.Settings);

    private static Task<Result<PanelForge.Application.Features.AiAgents.Models.AiSuggestionDto>> RunAsync(Ctx c, Guid? user = null) =>
        Handler(c).Handle(new RunThumbnailCommand(AiDemoSeeder.SeriesId, c.Panel.Id, user ?? AiHarness.Artist, null), default);

    [Fact]
    public async Task Artist_GetsPendingThumbnail_StoredButNotAttached_ThenAcceptAddsNewArtworkVersion()
    {
        var c = await SetupAsync();
        var versionBefore = (await c.H.Db.Chapters.SingleAsync()).VersionVector;

        var first = await RunAsync(c);

        first.IsSuccess.Should().BeTrue(first.ErrorMessage);
        first.Value!.Kind.Should().Be(AiSuggestionKind.Thumbnail);
        first.Value.Status.Should().Be(AiSuggestionStatus.Pending);
        c.Storage.Verify(s => s.SaveAsync(It.IsAny<string>(), It.IsAny<byte[]>(), It.IsAny<AssetObjectInfo?>(), It.IsAny<CancellationToken>()), Times.Once);
        (await c.H.Db.AssetReferences.CountAsync()).Should().Be(0, "AI không tự gắn ảnh vào panel");
        (await c.H.Db.WorkspaceAiConfigs.SingleAsync()).UsedImagesCurrentMonth.Should().Be(1);
        (await c.H.RunAsync(first.Value.RunId)).Status.Should().Be(AiRunStatus.Completed);

        var second = await RunAsync(c); // cùng ảnh Mock → dùng lại Asset (BR-13)
        (await c.H.ReviewAsync(first.Value.Id, AiSuggestionStatus.Accepted, AiHarness.Artist, chapterVersion: null)).IsSuccess.Should().BeTrue();
        (await c.H.ReviewAsync(second.Value!.Id, AiSuggestionStatus.Accepted, AiHarness.Artist, chapterVersion: null)).IsSuccess.Should().BeTrue();

        var refs = await c.H.Db.AssetReferences.Where(r => r.PanelId == c.Panel.Id).OrderBy(r => r.VersionNumber).ToListAsync();
        refs.Select(r => r.VersionNumber).Should().Equal(1, 2);
        refs.Should().OnlyContain(r => r.PipelineStageId == c.StageId);
        refs.Select(r => r.SourceAiSuggestionId).Should().Equal(first.Value.Id, second.Value.Id); // truy vết nguồn AI trên version
        (await c.H.Db.Assets.CountAsync()).Should().Be(1);
        (await c.H.Db.Chapters.SingleAsync()).VersionVector.Should().Be(versionBefore, "artwork không phải nội dung có version");
    }

    [Fact]
    public async Task WrongRole_NoHeldCell_LockedChapter_AreBlockedBeforeCallingAi()
    {
        var c = await SetupAsync(assign: false);

        (await RunAsync(c, AiHarness.Writer)).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        (await RunAsync(c)).ErrorCode.Should().Be(ResultErrorCodes.Forbidden, "Artist chưa giữ việc cho panel");

        typeof(Chapter).GetProperty(nameof(Chapter.Status))!.SetValue(await c.H.Db.Chapters.SingleAsync(), ChapterStatus.ChapterApproved);
        await c.H.Db.SaveChangesAsync();
        (await RunAsync(c)).ErrorCode.Should().Be(ResultErrorCodes.Conflict);

        c.H.AiClient.Verify(x => x.GenerateImageAsync(It.IsAny<ImageGenRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Accept_OnApprovedCell_IsConflict_AndAttachesNothing()
    {
        var c = await SetupAsync();
        var run = await RunAsync(c);
        run.IsSuccess.Should().BeTrue(run.ErrorMessage);
        var cell = await c.H.Db.StageTasks.SingleAsync(t => t.PageId == c.Panel.PageId && t.PipelineStageId == c.StageId);
        cell.Submit(Guid.NewGuid(), isApprovalGate: true);
        cell.OpenReview(AiHarness.Editor);
        cell.Approve();
        await c.H.Db.SaveChangesAsync();

        foreach (var user in new[] { AiHarness.Artist, AiHarness.Producer })
        {
            var accepted = await c.H.ReviewAsync(run.Value!.Id, AiSuggestionStatus.Accepted, user, chapterVersion: null);
            accepted.ErrorCode.Should().Be(ResultErrorCodes.PageApproved);
            accepted.ErrorMessage.Should().Contain("mở lại trang");
        }
        (await c.H.Db.AssetReferences.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task SafetyBlocked_StoresNothing_RunFailed_NoImageCounted()
    {
        var c = await SetupAsync();
        c.H.AiClient.Setup(x => x.GenerateImageAsync(It.IsAny<ImageGenRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ImageGenResponse(false, null, null, true, null, null, DateTime.UtcNow, DateTime.UtcNow, "SAFETY_BLOCKED", "Bị chặn"));

        var result = await RunAsync(c);

        result.IsSuccess.Should().BeFalse();
        (await c.H.Db.AiSuggestions.CountAsync(s => s.Kind == AiSuggestionKind.Thumbnail)).Should().Be(0);
        (await c.H.Db.AiWorkflowRuns.SingleAsync(r => r.WorkflowType == AiWorkflowType.Thumbnail)).Status.Should().Be(AiRunStatus.Failed);
        (await c.H.Db.WorkspaceAiConfigs.SingleAsync()).UsedImagesCurrentMonth.Should().Be(0);
        c.Storage.Verify(s => s.SaveAsync(It.IsAny<string>(), It.IsAny<byte[]>(), It.IsAny<AssetObjectInfo?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task StorageAlmostFull_ReturnsConflict_BeforeCallingAi_OPS02()
    {
        var c = await SetupAsync();
        var workspace = await c.H.Db.StudioWorkspaces.SingleAsync();
        workspace.SetStorageQuota(1024);
        await c.H.Db.SaveChangesAsync();

        (await RunAsync(c)).ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        c.H.AiClient.Verify(a => a.GenerateImageAsync(It.IsAny<ImageGenRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ImageQuotaAndConcurrentJobLimit_ReturnQuotaExceeded_BeforeDecryptingKey()
    {
        var c = await SetupAsync();
        c.H.KeyProtector.Invocations.Clear();
        c.H.Settings.ImageJobsPerSeries = 0;
        (await RunAsync(c)).ErrorCode.Should().Be(ResultErrorCodes.AiQuotaExceeded);
        c.H.KeyProtector.Verify(k => k.Unprotect(It.IsAny<string>()), Times.Never, "vượt số job đồng thời thì không giải mã key");

        c.H.Settings.ImageJobsPerSeries = 2;
        var cfg = await c.H.Db.WorkspaceAiConfigs.SingleAsync();
        cfg.SetMonthlyImageQuota(1);
        await c.H.Db.SaveChangesAsync();
        (await RunAsync(c)).IsSuccess.Should().BeTrue();

        c.H.KeyProtector.Invocations.Clear();
        (await RunAsync(c)).ErrorCode.Should().Be(ResultErrorCodes.AiQuotaExceeded);
        c.H.KeyProtector.Verify(k => k.Unprotect(It.IsAny<string>()), Times.Never, "hết quota ảnh thì không giải mã key");

        // Sang tháng mới với AiUsageService thật: CheckAvailabilityAsync chạy trước nên tự reset UsedImagesCurrentMonth về 0
        typeof(PanelForge.Domain.Entities.Workspaces.WorkspaceAiConfig)
            .GetProperty(nameof(PanelForge.Domain.Entities.Workspaces.WorkspaceAiConfig.LastResetAt))!
            .SetValue(cfg, DateTime.UtcNow.AddMonths(-1));
        await c.H.Db.SaveChangesAsync();
        var realUsage = new PanelForge.Infrastructure.Services.AiUsageService(
            c.H.Db, new PanelForge.UnitTests.Common.FakeCurrentUser(AiHarness.Artist, "artist@panelforge.com"));
        var handlerWithRealUsage = new RunThumbnailCommandHandler(
            c.H.Db, c.H.Auth, realUsage, c.H.KeyProtector.Object, c.H.AiClient.Object, c.Storage.Object, c.H.Settings);
        (await handlerWithRealUsage.Handle(new RunThumbnailCommand(AiDemoSeeder.SeriesId, c.Panel.Id, AiHarness.Artist, null), default))
            .IsSuccess.Should().BeTrue("sang tháng mới phải tự mở khoá quota ảnh ngay từ lần sinh ảnh đầu tiên");
    }

    [Fact]
    public async Task Accept_Conflicts_WhenImagePromptChangedAfterGeneration()
    {
        var c = await SetupAsync();
        var result = await RunAsync(c);
        // Artist soạn và Accept prompt ảnh mới sau khi đã sinh ảnh
        var runId = await c.H.RunMockAsync(AiWorkflowType.Artist);
        var prompt = await c.H.SuggestionAsync(runId, AiSuggestionKind.ImagePrompt);
        (await c.H.ReviewAsync(prompt.Id, AiSuggestionStatus.Accepted, AiHarness.Artist,
            chapterVersion: (await c.H.Db.Chapters.SingleAsync()).VersionVector)).IsSuccess.Should().BeTrue();

        var accept = await c.H.ReviewAsync(result.Value!.Id, AiSuggestionStatus.Accepted, AiHarness.Artist, chapterVersion: null);

        accept.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
    }

    [Fact]
    public async Task StageWithoutTextToImageTool_BlocksGeneration_BeforeCallingAi()
    {
        var c = await SetupAsync(tool: AiImageTool.None);

        (await RunAsync(c)).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);

        c.H.AiClient.Verify(x => x.GenerateImageAsync(It.IsAny<ImageGenRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task SeriesAiImageLevelOff_BlocksGeneration_BeforeCallingAi()
    {
        var c = await SetupAsync();
        (await c.H.Db.Series.SingleAsync()).SetAiImageLevel(AiImageLevel.Off);
        await c.H.Db.SaveChangesAsync();

        (await RunAsync(c)).ErrorCode.Should().Be(ResultErrorCodes.AiDisabled);

        c.H.AiClient.Verify(x => x.GenerateImageAsync(It.IsAny<ImageGenRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task SeriesAiImageLevelSuggestOnly_AllowsViewingButNotAttaching()
    {
        var c = await SetupAsync();
        (await c.H.Db.Series.SingleAsync()).SetAiImageLevel(AiImageLevel.SuggestOnly);
        await c.H.Db.SaveChangesAsync();

        var result = await RunAsync(c);
        result.IsSuccess.Should().BeTrue(result.ErrorMessage);

        var accept = await c.H.ReviewAsync(result.Value!.Id, AiSuggestionStatus.Accepted, AiHarness.Artist, chapterVersion: null);

        accept.ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        (await c.H.Db.AssetReferences.CountAsync()).Should().Be(0, "mức Chỉ gợi ý không gắn ảnh AI vào bản nộp");
    }

    [Theory]
    [InlineData("A young man searching for herbs", "Manga style. A young man searching for herbs")]
    [InlineData("Manga comic panel, a young man", "Manga comic panel, a young man")]
    [InlineData("Full-color webtoon, a young man", "Full-color webtoon, a young man")]
    public void WithStyle_AddsComicStyleOnlyWhenPromptHasNone(string prompt, string expected) =>
        ThumbnailRules.WithStyle(prompt, "Manga style.").Should().Be(expected);

    [Fact]
    public void WithStyle_EmptyPrefix_LeavesPromptUnchanged() =>
        ThumbnailRules.WithStyle("A young man", "  ").Should().Be("A young man");
}
