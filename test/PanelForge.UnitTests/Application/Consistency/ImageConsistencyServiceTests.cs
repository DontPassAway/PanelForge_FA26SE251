using PanelForge.Domain.Entities.Ai;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Moq;
using PanelForge.AI.Contracts;
using PanelForge.API.Controllers;
using PanelForge.Application.Common.Interfaces.Authentication;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiAgents.Models;
using PanelForge.Application.Features.Bible.Commands.UploadBibleReferenceImage;
using PanelForge.Application.Features.Bible.Common;
using PanelForge.Application.Features.Consistency.Common;
using PanelForge.Application.Features.Consistency.Models;
using PanelForge.Domain.Entities.Assets;
using PanelForge.Domain.Entities.Bible;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.Infrastructure.Services;
using PanelForge.UnitTests.Common;
using Xunit;

namespace PanelForge.UnitTests.Application.Consistency;

/// <summary>Kiểm ảnh panel đi qua PanelForge.AI (IAiClient.CompareImagesAsync); key chỉ lấy từ Workspace, không còn key dự phòng.</summary>
public class ImageConsistencyServiceTests
{
    private sealed class TestFixture
    {
        public readonly PanelForgeDbContext Db = InMemoryDb.Create();
        public readonly Mock<IAssetStorage> StorageMock = new();
        public readonly Mock<IAiKeyProtector> KeyProtectorMock = new();
        public readonly Mock<IAiUsageService> UsageServiceMock = new();
        public readonly Mock<IAiClient> AiClientMock = new();
        public readonly AiAgentSettings Settings = new() { GeminiModel = "gemini-2.5-flash" };
        public readonly Guid WorkspaceId = Guid.NewGuid();
        public readonly Guid SeriesId = Guid.NewGuid();
        public readonly Chapter Chapter;
        public readonly Page Page;
        public readonly Panel Panel;
        public readonly BibleEntry Character;
        public VisionCompareRequest? LastRequest;

        public TestFixture(VisionCompareResponse reply)
        {
            var workspace = StudioWorkspace.Create("Test Studio", Guid.NewGuid(), 10_000_000);
            typeof(StudioWorkspace).GetProperty(nameof(StudioWorkspace.Id))!.SetValue(workspace, WorkspaceId);
            Db.StudioWorkspaces.Add(workspace);

            var series = Series.Create(WorkspaceId, "Test Manga", ReadingDirection.RightToLeft);
            typeof(Series).GetProperty(nameof(Series.Id))!.SetValue(series, SeriesId);
            Db.Series.Add(series);

            Chapter = Chapter.Create(SeriesId, 1, "Chapter 1");
            Db.Chapters.Add(Chapter);
            Page = Page.CreateNew(Chapter.Id, 1, LayoutFormat.StandardPage, 1200, 1800, 300);
            Db.Pages.Add(Page);
            Panel = Panel.Create(Page.Id, 1, 1);
            Db.Panels.Add(Panel);

            var bible = SeriesBible.Create(SeriesId, WorkspaceId, "Series Bible");
            Db.SeriesBibles.Add(bible);
            Character = bible.AddEntry(BibleEntryCategory.Character, "HERO", "Hero Main", "The protagonist",
                referenceImageUrl: "data:image/png;base64,iVBORw0KGgo=");
            Character.AddRevision("v1", "{}", "hash-hero", isInitialVersion: true)
                .Lock(Guid.NewGuid());
            Db.SaveChanges();

            var line = ScriptLine.Create(Guid.NewGuid(), 1, "I will protect everyone!", null, null);
            line.AssignToPanel(Panel.Id);
            Db.ScriptLines.Add(line);
            Db.ScriptLineBibleLinks.Add(ScriptLineBibleLink.Create(line.Id, Character.Id));

            var asset = Asset.Create(WorkspaceId, new string('b', 64), 1024, "image/png");
            Db.Assets.Add(asset);
            Db.AssetReferences.Add(AssetReference.Create(asset.Id, WorkspaceId, Chapter.Id, Page.Id, Guid.NewGuid(), 1, null,
                "panel1.png", Guid.NewGuid(), Panel.Id));
            var cred = AiProviderCredential.Create("Gemini", AiProviderCredential.Gemini, null, "encrypted-workspace-key", "gemini-2.5-flash", null);
            Db.AiProviderCredentials.Add(cred);
            Db.WorkspaceAiConfigs.Add(WorkspaceAiConfig.Create(WorkspaceId));
            Db.AiRoutes.Add(AiRoute.Create(AiCapability.Text, cred.Id, null, null, DateTime.UtcNow));
            Db.SaveChanges();

            StorageMock.Setup(s => s.OpenReadAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => new MemoryStream(new byte[] { 1, 2, 3 }));
            UsageServiceMock.Setup(u => u.CheckAvailabilityAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(AiAvailability.Available());
            UsageServiceMock.Setup(u => u.TryStartRequestAsync(It.IsAny<Guid>(), It.IsAny<long>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(AiAvailability.Available());
            KeyProtectorMock.Setup(k => k.Unprotect("encrypted-workspace-key")).Returns("decrypted-workspace-key");
            AiClientMock.Setup(c => c.CompareImagesAsync(It.IsAny<VisionCompareRequest>(), It.IsAny<CancellationToken>()))
                .Callback((VisionCompareRequest r, CancellationToken _) => LastRequest = r)
                .ReturnsAsync(reply);
        }

        public ImageConsistencyService CreateService() => new(Db, StorageMock.Object, KeyProtectorMock.Object,
            UsageServiceMock.Object, AiClientMock.Object, Settings, Mock.Of<ILogger<ImageConsistencyService>>());

        public void VerifyNoAiCall() =>
            AiClientMock.Verify(c => c.CompareImagesAsync(It.IsAny<VisionCompareRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    private static VisionCompareResponse Reply(decimal? score, string? summary = null, params VisionDeviation[] devs) =>
        new(score is not null, score, devs, summary, "gemini-2.5-flash", 250, 60, DateTime.UtcNow, DateTime.UtcNow,
            score is null ? "INVALID_OUTPUT" : null, score is null ? "Kết quả vision không đọc được" : null);

    [Fact]
    public async Task ScoreBelowThreshold_CreatesWarningFinding_AndRecordsUsage()
    {
        var fixture = new TestFixture(Reply(0.62m, "Tóc và trang phục sai khác so với Character Sheet khóa v1",
            new VisionDeviation("hair", "Màu tóc bị đổi từ đen sang nâu sáng", "top-left"),
            new VisionDeviation("outfit", "Thiếu áo khoác choàng đặc trưng", "torso")));

        var result = await fixture.CreateService().CheckPanelConsistencyAsync(fixture.Panel.Id, threshold: 0.75m);

        result.Passed.Should().BeFalse();
        result.Score.Should().Be(0.62m);
        result.Deviations.Should().HaveCount(2);
        var finding = await fixture.Db.ConsistencyFindings.SingleAsync(f => f.Id == result.FindingId);
        finding.RuleCode.Should().Be(ConsistencyChecker.ImageInconsistency);
        finding.Severity.Should().Be(ConsistencyFindingSeverity.Warning, "vision chỉ cảnh báo, không chặn duyệt chương");
        finding.Evidence.Should().Contain("Màu tóc bị đổi");
        fixture.UsageServiceMock.Verify(u => u.RecordAsync(It.Is<AiUsageEntry>(e =>
            e.Status == AiUsageStatus.Succeeded && e.PromptTokens == 250 && e.Feature == "Consistency.ImageConsistencyCheck"),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task NotComparable_IsSkippedWithReason_NoFinding_ButUsageRecorded()
    {
        // TASK-408: sheet trừu tượng / artwork người que → "chưa kiểm được", không phải "lệch 0%"
        var reply = Reply(null) with
        {
            Succeeded = true, Comparable = false, ErrorCode = null, ErrorMessage = null,
            SummaryReason = "Ảnh 1 là hình trừu tượng, không phải thiết kế nhân vật."
        };
        var fixture = new TestFixture(reply);

        var result = await fixture.CreateService().CheckPanelConsistencyAsync(fixture.Panel.Id);

        result.Skipped.Should().BeTrue();
        result.Passed.Should().BeFalse();
        result.SummaryReason.Should().Contain("Chưa kiểm được").And.Contain("hình trừu tượng");
        result.Characters.Should().ContainSingle(c => c.Skipped);
        fixture.Db.ConsistencyFindings.Should().BeEmpty();
        fixture.UsageServiceMock.Verify(u => u.RecordAsync(It.Is<AiUsageEntry>(e => e.Status == AiUsageStatus.Succeeded),
            It.IsAny<CancellationToken>()), Times.Once, "model đã chạy nên vẫn tính quota");
    }

    [Fact]
    public async Task NotComparable_LeavesEarlierFindingUntouched()
    {
        var fixture = new TestFixture(Reply(0.4m, "Lệch tóc"));
        var first = await fixture.CreateService().CheckPanelConsistencyAsync(fixture.Panel.Id);
        var findingId = first.FindingId!.Value;

        fixture.AiClientMock.Setup(c => c.CompareImagesAsync(It.IsAny<VisionCompareRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Reply(null) with { Succeeded = true, Comparable = false, ErrorCode = null, ErrorMessage = null, SummaryReason = "Người que" });
        var second = await fixture.CreateService().CheckPanelConsistencyAsync(fixture.Panel.Id);

        second.Skipped.Should().BeTrue();
        var finding = await fixture.Db.ConsistencyFindings.SingleAsync();
        finding.Id.Should().Be(findingId);
        finding.Status.Should().Be(ConsistencyFindingStatus.Open, "không so được thì không đủ căn cứ để đóng lỗi cũ");
    }

    [Fact]
    public async Task ScoreAboveThreshold_PassesWithoutFinding_UsingWorkspaceKeyThroughAiService()
    {
        var fixture = new TestFixture(Reply(0.92m, "Rất nhất quán"));

        var result = await fixture.CreateService().CheckPanelConsistencyAsync(fixture.Panel.Id);

        result.Passed.Should().BeTrue();
        fixture.Db.ConsistencyFindings.Should().BeEmpty();
        fixture.LastRequest!.ApiKey.Should().Be("decrypted-workspace-key");
        fixture.LastRequest.Provider.Should().Be(AiProtocol.ProviderGemini);
        fixture.LastRequest.CharacterName.Should().Be("Hero Main");
    }

    [Fact]
    public async Task WithoutTextRoute_Throws_NoSystemFallbackKey()
    {
        var fixture = new TestFixture(Reply(0.9m));
        fixture.Db.AiRoutes.Remove(await fixture.Db.AiRoutes.SingleAsync());
        fixture.Db.SaveChanges();

        var act = () => fixture.CreateService().CheckPanelConsistencyAsync(fixture.Panel.Id);

        await act.Should().ThrowAsync<InvalidOperationException>();
        fixture.VerifyNoAiCall();
    }

    [Fact]
    public async Task NoCharacterSheet_IsSkipped_WithoutCallingAi()
    {
        var fixture = new TestFixture(Reply(0.9m));
        fixture.Character.UpdateDetails(fixture.Character.Description, null, null);
        fixture.Db.SaveChanges();

        var result = await fixture.CreateService().CheckPanelConsistencyAsync(fixture.Panel.Id);

        result.Skipped.Should().BeTrue();
        fixture.VerifyNoAiCall();
    }

    [Fact]
    public async Task PanelWithNoBibleEntry_IsSkipped_NotPassed_WithoutCallingAi()
    {
        // TASK-400: trước đây trả Passed = true, Score = 1.0 dù không so gì cả
        var fixture = new TestFixture(Reply(0.9m));
        fixture.Db.ScriptLineBibleLinks.RemoveRange(fixture.Db.ScriptLineBibleLinks);
        fixture.Db.SaveChanges();

        var result = await fixture.CreateService().CheckPanelConsistencyAsync(fixture.Panel.Id);

        result.Skipped.Should().BeTrue();
        result.Passed.Should().BeFalse();
        result.Score.Should().Be(0m);
        result.SummaryReason.Should().Contain("chưa xác định");
        fixture.VerifyNoAiCall();
    }

    /// <summary>Hồi quy: sheet tải lên kho Bible có URL /api/series/{id}/bible/assets/{sha} (không chứa id Asset) trước đây bị coi là "chưa có ảnh".</summary>
    [Fact]
    public async Task BibleStoreSheetUrl_IsRead_AndSentToVision()
    {
        var fixture = new TestFixture(Reply(0.9m, "Khớp"));
        var sheet = new byte[] { 0xFF, 0xD8, 0x42 };
        fixture.Character.UpdateDetails(fixture.Character.Description, null, $"/api/series/{fixture.SeriesId}/bible/assets/{Sha}");
        fixture.Db.SaveChanges();
        fixture.StorageMock.Setup(s => s.OpenReadAsync(UploadBibleReferenceImageCommandHandler.StorageKey(fixture.SeriesId, Sha), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new MemoryStream(sheet));

        var result = await fixture.CreateService().CheckPanelConsistencyAsync(fixture.Panel.Id);

        result.Skipped.Should().BeFalse();
        fixture.LastRequest!.CharacterSheet.Base64.Should().Be(Convert.ToBase64String(sheet));
        fixture.LastRequest.CharacterSheet.MimeType.Should().Be("image/jpeg");
    }

    [Theory]
    [InlineData("https://example.com/sheet.png")]                                        // URL ngoài: không tải (SSRF)
    [InlineData("/api/series/00000000-0000-0000-0000-000000000001/bible/assets/" + Sha)] // kho Bible của series khác
    [InlineData("/api/series/{series}/bible/assets/not-a-sha")]                          // đúng dạng kho nhưng SHA hỏng
    [InlineData("data:image/png;base64,@@@")]                                            // base64 hỏng
    public async Task BibleImageReader_RejectsForeignOrBrokenUrls(string url)
    {
        var fixture = new TestFixture(Reply(0.9m));

        var bytes = await BibleImageReader.ReadAsync(fixture.Db, fixture.StorageMock.Object, fixture.SeriesId,
            url.Replace("{series}", fixture.SeriesId.ToString()), default);

        bytes.Should().BeNull();
    }

    [Fact]
    public async Task BibleImageReader_ReadsAssetOfSameStudio_ButNotOfAnotherStudio()
    {
        var fixture = new TestFixture(Reply(0.9m));
        var own = Asset.Create(fixture.WorkspaceId, new string('d', 64), 10, "image/png");
        var foreign = Asset.Create(Guid.NewGuid(), new string('e', 64), 10, "image/png");
        fixture.Db.Assets.AddRange(own, foreign);
        fixture.Db.SaveChanges();
        fixture.StorageMock.Setup(s => s.OpenReadAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new MemoryStream(new byte[] { 0x89, 0x50 }));

        var ownBytes = await BibleImageReader.ReadAsync(fixture.Db, fixture.StorageMock.Object, fixture.SeriesId,
            $"/api/assets/{own.Id}/download", default);
        var foreignBytes = await BibleImageReader.ReadAsync(fixture.Db, fixture.StorageMock.Object, fixture.SeriesId,
            $"/api/assets/{foreign.Id}/download", default);

        ownBytes.Should().NotBeNull();
        foreignBytes.Should().BeNull();
    }

    private const string Sha = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";

    private void ReplyWith(TestFixture f, decimal score) =>
        f.AiClientMock.Setup(c => c.CompareImagesAsync(It.IsAny<VisionCompareRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Reply(score, score >= 0.75m ? "Khớp" : "Lệch"));

    /// <summary>Địa điểm/Đạo cụ được dòng thoại của Panel liên kết cũng được Vision kiểm; finding ảnh lưu Panel ở PanelId, không ở SceneId.</summary>
    [Fact]
    public async Task LinkedLocation_IsVisionChecked_WithKindPrefix_AndFindingStoresPanelId()
    {
        var f = new TestFixture(Reply(0.5m, "Lệch"));
        var bible = await f.Db.SeriesBibles.SingleAsync();
        var tower = bible.AddEntry(BibleEntryCategory.Location, "TOWER", "Tháp đồng hồ", "Bối cảnh",
            referenceImageUrl: "data:image/png;base64,iVBORw0KGgo=");
        tower.AddRevision("v1", "{}", "h-tower", isInitialVersion: true).Lock(Guid.NewGuid());
        var line = await f.Db.ScriptLines.SingleAsync();
        f.Db.ScriptLineBibleLinks.Add(ScriptLineBibleLink.Create(line.Id, tower.Id));
        await f.Db.SaveChangesAsync();

        var result = await f.CreateService().CheckPanelConsistencyAsync(f.Panel.Id);

        result.Characters.Should().HaveCount(2, "nhân vật + địa điểm");
        f.LastRequest!.CharacterName.Should().Be("Địa điểm: Tháp đồng hồ");
        var finding = await f.Db.ConsistencyFindings.SingleAsync(x => x.BibleEntryId == tower.Id);
        finding.PanelId.Should().Be(f.Panel.Id);
        finding.Message.Should().StartWith("Thiết kế địa điểm");
    }

    [Fact]
    public async Task PassingRecheck_ClosesOpenImageFinding()
    {
        var f = new TestFixture(Reply(0.5m, "Lệch"));
        var failed = await f.CreateService().CheckPanelConsistencyAsync(f.Panel.Id);
        failed.FindingId.Should().NotBeNull();

        ReplyWith(f, 0.9m);
        var passed = await f.CreateService().CheckPanelConsistencyAsync(f.Panel.Id);

        passed.Passed.Should().BeTrue();
        (await f.Db.ConsistencyFindings.SingleAsync()).Status.Should().Be(ConsistencyFindingStatus.Stale, "Artist đã sửa, lần kiểm sau đạt");
    }

    [Fact]
    public async Task RedrawnArtwork_ClosesFindingOfOldArtwork_AndOpensOneForNewArtwork()
    {
        var f = new TestFixture(Reply(0.5m, "Lệch"));
        var oldFinding = (await f.CreateService().CheckPanelConsistencyAsync(f.Panel.Id)).FindingId!.Value;
        var asset = await f.Db.Assets.SingleAsync();
        f.Db.AssetReferences.Add(AssetReference.Create(asset.Id, f.WorkspaceId, f.Chapter.Id, f.Page.Id, Guid.NewGuid(), 2, null,
            "panel1-v2.png", Guid.NewGuid(), f.Panel.Id));
        await f.Db.SaveChangesAsync();

        var redrawn = await f.CreateService().CheckPanelConsistencyAsync(f.Panel.Id);

        redrawn.FindingId.Should().NotBe(oldFinding);
        (await f.Db.ConsistencyFindings.SingleAsync(x => x.Id == oldFinding)).Status.Should().Be(ConsistencyFindingStatus.Stale);
        (await f.Db.ConsistencyFindings.SingleAsync(x => x.Id == redrawn.FindingId)).Status.Should().Be(ConsistencyFindingStatus.Open);
    }

    [Fact]
    public async Task PanelArtwork_WinsOverNewerPageArtwork()
    {
        // TASK-409: ảnh panel Artist đã tách (v1) phải thắng ảnh cả trang dù trang có version cao hơn
        var f = new TestFixture(Reply(0.9m, "Khớp"));
        var pageAsset = Asset.Create(f.WorkspaceId, new string('c', 64), 2048, "image/png");
        f.Db.Assets.Add(pageAsset);
        f.Db.AssetReferences.Add(AssetReference.Create(pageAsset.Id, f.WorkspaceId, f.Chapter.Id, f.Page.Id, Guid.NewGuid(), 5, null,
            "page1.png", Guid.NewGuid()));
        await f.Db.SaveChangesAsync();
        f.StorageMock.Setup(s => s.OpenReadAsync(pageAsset.StorageKey, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new MemoryStream(new byte[] { 9, 9, 9 }));

        await f.CreateService().CheckPanelConsistencyAsync(f.Panel.Id);

        f.LastRequest!.Artwork.Base64.Should().Be(Convert.ToBase64String(new byte[] { 1, 2, 3 }));
    }

    [Fact]
    public async Task PageArtwork_UsedWhenPanelHasNoOwnArtwork()
    {
        var f = new TestFixture(Reply(0.9m, "Khớp"));
        var panel2 = Panel.Create(f.Page.Id, 2, 2);
        f.Db.Panels.Add(panel2);
        var line = ScriptLine.Create(Guid.NewGuid(), 2, "Đi thôi!", null, null);
        line.AssignToPanel(panel2.Id);
        f.Db.ScriptLines.Add(line);
        f.Db.ScriptLineBibleLinks.Add(ScriptLineBibleLink.Create(line.Id, f.Character.Id));
        var pageAsset = await f.Db.Assets.SingleAsync();
        f.Db.AssetReferences.Add(AssetReference.Create(pageAsset.Id, f.WorkspaceId, f.Chapter.Id, f.Page.Id, Guid.NewGuid(), 1, null,
            "page1.png", Guid.NewGuid()));
        await f.Db.SaveChangesAsync();

        var result = await f.CreateService().CheckPanelConsistencyAsync(panel2.Id);

        result.Skipped.Should().BeFalse();
        f.LastRequest.Should().NotBeNull("chương chưa tách panel vẫn so bằng ảnh cả trang");
    }

    [Fact]
    public async Task PanelArtwork_FromLaterStage_WinsOverHigherVersionOfEarlierStage()
    {
        // Version đánh riêng theo công đoạn: Pencil v2 không được thắng Ink v1 của cùng panel
        var f = new TestFixture(Reply(0.9m, "Khớp"));
        var pipelineId = Guid.NewGuid();
        var pencil = PanelForge.Domain.Entities.Workflow.PipelineStage.Create(pipelineId, "Pencil", "pencil", 3);
        var ink = PanelForge.Domain.Entities.Workflow.PipelineStage.Create(pipelineId, "Ink", "ink", 4);
        f.Db.PipelineStages.AddRange(pencil, ink);
        var pencilAsset = Asset.Create(f.WorkspaceId, new string('d', 64), 10, "image/png");
        var inkAsset = Asset.Create(f.WorkspaceId, new string('e', 64), 10, "image/png");
        f.Db.Assets.AddRange(pencilAsset, inkAsset);
        f.Db.AssetReferences.Add(AssetReference.Create(pencilAsset.Id, f.WorkspaceId, f.Chapter.Id, f.Page.Id, pencil.Id, 2, null,
            "pencil-v2.png", Guid.NewGuid(), f.Panel.Id));
        f.Db.AssetReferences.Add(AssetReference.Create(inkAsset.Id, f.WorkspaceId, f.Chapter.Id, f.Page.Id, ink.Id, 1, null,
            "ink-v1.png", Guid.NewGuid(), f.Panel.Id));
        await f.Db.SaveChangesAsync();
        f.StorageMock.Setup(s => s.OpenReadAsync(pencilAsset.StorageKey, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new MemoryStream(new byte[] { 3, 3, 3 }));
        f.StorageMock.Setup(s => s.OpenReadAsync(inkAsset.StorageKey, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new MemoryStream(new byte[] { 4, 4, 4 }));

        await f.CreateService().CheckPanelConsistencyAsync(f.Panel.Id);

        f.LastRequest!.Artwork.Base64.Should().Be(Convert.ToBase64String(new byte[] { 4, 4, 4 }));
    }

    [Fact]
    public async Task SameArtworkStillFailing_RefreshesFinding_NoDuplicate()
    {
        var f = new TestFixture(Reply(0.5m, "Lệch"));
        var first = await f.CreateService().CheckPanelConsistencyAsync(f.Panel.Id);
        ReplyWith(f, 0.6m);

        var second = await f.CreateService().CheckPanelConsistencyAsync(f.Panel.Id);

        second.FindingId.Should().Be(first.FindingId);
        (await f.Db.ConsistencyFindings.SingleAsync()).Message.Should().Contain("60");
    }

    /// <summary>Nhân vật có v1, v2 (đã khoá) và biến thể "Lúc nhỏ" (đã khoá), mỗi bản một ảnh concept riêng.</summary>
    private static (BibleEntry Entry, BibleEntryRevision V1, BibleEntryRevision V2, BibleEntryRevision Child) VersionedCharacter(TestFixture f)
    {
        var bible = f.Db.SeriesBibles.Single();
        var entry = bible.AddEntry(BibleEntryCategory.Character, "LAM", "Lam", "Nhân vật chính");
        var by = Guid.NewGuid();
        BibleEntryRevision Locked(string summary, string url, string? stage = null, bool initial = false)
        {
            var r = entry.AddRevision(summary, "{}", $"hash-{summary}", isInitialVersion: initial, stageName: stage);
            r.SubmitConcept(by, url, null);
            r.Lock(by);
            return r;
        }
        var v1 = Locked("v1", "url-v1-toc-den", initial: true);
        var v2 = Locked("v2", "url-v2-toc-bac");
        var child = Locked("nho", "url-luc-nho", stage: "Lúc nhỏ");
        f.Db.SaveChanges();
        return (entry, v1, v2, child);
    }

    [Fact]
    public async Task PickSheets_NoBinding_UsesLatestLockedVersion()
    {
        var f = new TestFixture(Reply(0.9m));
        var (entry, _, v2, _) = VersionedCharacter(f);

        var sheets = await BibleImageReader.PickSheetsAsync(f.Db, f.Panel.Id, f.Chapter.Id, [entry], default);

        sheets[entry.Id].Revision!.Id.Should().Be(v2.Id);
        sheets[entry.Id].Url.Should().Be("url-v2-toc-bac");
    }

    [Fact]
    public async Task PickSheets_NoBinding_PrefersDefaultVariant_OverHigherVersionOfOtherVariant()
    {
        // TASK-402: số phiên bản đánh theo từng biến thể, "Lúc nhỏ" v2 không được thắng "Mặc định" v1
        var f = new TestFixture(Reply(0.9m));
        var entry = f.Db.SeriesBibles.Single().AddEntry(BibleEntryCategory.Character, "LAM", "Lam", "Nhân vật chính");
        var by = Guid.NewGuid();
        BibleEntryRevision Locked(string summary, string url, string? stage = null, bool initial = false)
        {
            var r = entry.AddRevision(summary, "{}", $"hash-{summary}", isInitialVersion: initial, stageName: stage);
            r.SubmitConcept(by, url, null);
            r.Lock(by);
            return r;
        }
        var adult = Locked("v1", "url-mac-dinh", initial: true);
        Locked("nho-1", "url-luc-nho-1", stage: "Lúc nhỏ");
        Locked("nho-2", "url-luc-nho-2", stage: "Lúc nhỏ");
        f.Db.SaveChanges();

        var sheets = await BibleImageReader.PickSheetsAsync(f.Db, f.Panel.Id, f.Chapter.Id, [entry], default);

        sheets[entry.Id].Revision!.Id.Should().Be(adult.Id);
        sheets[entry.Id].Url.Should().Be("url-mac-dinh");
    }

    [Fact]
    public async Task PickSheets_NoBinding_DefaultVariantNotLocked_FallsBackToLockedVariant()
    {
        var f = new TestFixture(Reply(0.9m));
        var entry = f.Db.SeriesBibles.Single().AddEntry(BibleEntryCategory.Character, "LAM", "Lam", "Nhân vật chính");
        var by = Guid.NewGuid();
        entry.AddRevision("v1", "{}", "hash-v1", isInitialVersion: true).SubmitConcept(by, "url-mac-dinh-nhap", null);
        var child = entry.AddRevision("nho", "{}", "hash-nho", stageName: "Lúc nhỏ");
        child.SubmitConcept(by, "url-luc-nho", null);
        child.Lock(by);
        f.Db.SaveChanges();

        var sheets = await BibleImageReader.PickSheetsAsync(f.Db, f.Panel.Id, f.Chapter.Id, [entry], default);

        sheets[entry.Id].Url.Should().Be("url-luc-nho", "bản mặc định chưa khoá Canon thì không dùng làm ảnh tham chiếu");
    }

    [Fact]
    public async Task PickSheets_ChapterBoundToOldVersion_UsesBoundVersion_NotLatest()
    {
        var f = new TestFixture(Reply(0.9m));
        var (entry, v1, _, _) = VersionedCharacter(f);
        f.Db.ChapterBibleBindings.Add(ChapterBibleBinding.Create(f.Chapter.Id, entry.Id, v1.Id, ChapterBibleBindingSource.Speaker, chosenByWriter: true));
        f.Db.SaveChanges();

        var sheets = await BibleImageReader.PickSheetsAsync(f.Db, f.Panel.Id, f.Chapter.Id, [entry], default);

        sheets[entry.Id].Url.Should().Be("url-v1-toc-den", "chương đã chốt v1 thì AI vẽ và Vision chấm theo v1");
    }

    [Fact]
    public async Task PickSheets_FlashbackPanelVariant_BeatsChapterBinding()
    {
        var f = new TestFixture(Reply(0.9m));
        var (entry, v1, _, child) = VersionedCharacter(f);
        f.Db.ChapterBibleBindings.Add(ChapterBibleBinding.Create(f.Chapter.Id, entry.Id, v1.Id, ChapterBibleBindingSource.Speaker, chosenByWriter: true));
        f.Db.PanelBibleVariants.Add(PanelBibleVariant.Create(f.Panel.Id, entry.Id, child.Id, Guid.NewGuid()));
        f.Db.SaveChanges();

        var sheets = await BibleImageReader.PickSheetsAsync(f.Db, f.Panel.Id, f.Chapter.Id, [entry], default);

        sheets[entry.Id].Url.Should().Be("url-luc-nho");
    }

    [Fact]
    public async Task UnreadableReply_Throws_InsteadOfPassing()
    {
        var fixture = new TestFixture(Reply(null));

        var act = () => fixture.CreateService().CheckPanelConsistencyAsync(fixture.Panel.Id);

        await act.Should().ThrowAsync<InvalidOperationException>();
        (await fixture.Db.ConsistencyFindings.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task AiUnavailable_Throws_BeforeCallingProvider()
    {
        var fixture = new TestFixture(Reply(0.9m));
        fixture.UsageServiceMock.Setup(u => u.CheckAvailabilityAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(AiAvailability.Blocked(AiUsageStatus.Disabled, "AI tắt"));

        var act = () => fixture.CreateService().CheckPanelConsistencyAsync(fixture.Panel.Id);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("AI tắt");
        fixture.VerifyNoAiCall();
    }

    [Theory]
    [InlineData(AiUsageStatus.QuotaExceeded, false, "AI_QUOTA_EXCEEDED")]
    [InlineData(AiUsageStatus.QuotaExceeded, true, "AI_TOKENS_EXHAUSTED")]
    [InlineData(AiUsageStatus.Disabled, false, "AI_DISABLED")]
    public async Task BlockedAi_KeepsErrorCode_ForPanelAndPageChecks(AiUsageStatus reason, bool outOfTokens, string code)
    {
        var fixture = new TestFixture(Reply(0.9m));
        fixture.UsageServiceMock.Setup(u => u.TryStartRequestAsync(It.IsAny<Guid>(), It.IsAny<long>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(AiAvailability.Blocked(reason, "Bị chặn", outOfTokens));

        var panel = await new PanelForge.Application.Features.Consistency.Commands.CheckPanelImageConsistency.CheckPanelImageConsistencyCommandHandler(
            fixture.Db, fixture.CreateService()).Handle(new(fixture.Panel.Id, Guid.NewGuid(), null, null), default);
        var page = await new PanelForge.Application.Features.Consistency.Commands.CheckPageVisualContinuity.CheckPageVisualContinuityCommandHandler(
            fixture.Db, fixture.CreateService()).Handle(new(fixture.Panel.PageId, Guid.NewGuid()), default);

        panel.ErrorCode.Should().Be(code);
        page.ErrorCode.Should().Be(code);
        fixture.VerifyNoAiCall();
    }

    [Theory]
    [InlineData("AI_TOKENS_EXHAUSTED", 429)]
    [InlineData("AI_QUOTA_EXCEEDED", 429)]
    [InlineData("AI_UNAVAILABLE", 503)]
    [InlineData("AI_DISABLED", 403)]
    public async Task PanelCheck_MapsAiErrors_ToHttpStatus(string code, int status)
    {
        var mediator = new Mock<MediatR.IMediator>();
        mediator.Setup(m => m.Send(It.IsAny<PanelForge.Application.Features.Consistency.Commands.CheckPanelImageConsistency.CheckPanelImageConsistencyCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(PanelForge.Application.Common.Result<ImageConsistencyResultDto>.Failure("lỗi", code));
        var controller = new PanelsController(mediator.Object) { ControllerContext = new ControllerContext { HttpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext() } };

        var result = await controller.CheckImageConsistency(Guid.NewGuid(), null, null, CancellationToken.None);

        result.Should().BeOfType<ObjectResult>().Which.StatusCode.Should().Be(status);
    }

    [Fact]
    public async Task VisionAgent_ParsesModelJson_AndRejectsMissingScore()
    {
        var req = new VisionCompareRequest(AiProtocol.ProviderGemini, "mock", null, "Lan",
            new ImageReference("sheet", "image/png", Convert.ToBase64String(new byte[] { 1, 2, 3 })),
            new ImageReference("art", "image/png", Convert.ToBase64String(new byte[] { 4, 5, 6 })));

        var ok = await new PanelForge.AI.Agents.VisionAgent(new PanelForge.AI.Demo.MockChatClient()).RunAsync(req, default);
        ok.Succeeded.Should().BeTrue(ok.ErrorMessage);
        ok.Score.Should().Be(0.9m);

        var chat = new Mock<IChatClient>();
        chat.Setup(c => c.GetResponseAsync(It.IsAny<IEnumerable<ChatMessage>>(), It.IsAny<ChatOptions?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ChatResponse(new ChatMessage(ChatRole.Assistant, "{\"summaryReason\":\"thiếu điểm\"}")));
        var bad = await new PanelForge.AI.Agents.VisionAgent(chat.Object).RunAsync(req, default);
        bad.Succeeded.Should().BeFalse();
        bad.ErrorCode.Should().Be("INVALID_OUTPUT");
    }

    [Fact]
    public async Task CheckPanel_ComparesEveryCharacter_AndReturnsLowestScore()
    {
        var fixture = new TestFixture(Reply(0.9m, "Khớp"));
        var bible = await fixture.Db.SeriesBibles.SingleAsync();
        var second = bible.AddEntry(BibleEntryCategory.Character, "RIVAL", "Rival", "The rival",
            referenceImageUrl: "data:image/png;base64,iVBORw0KGgo=");
        var line = await fixture.Db.ScriptLines.SingleAsync();
        fixture.Db.ScriptLineBibleLinks.Add(ScriptLineBibleLink.Create(line.Id, second.Id));
        await fixture.Db.SaveChangesAsync();
        fixture.AiClientMock.Setup(c => c.CompareImagesAsync(It.Is<VisionCompareRequest>(r => r.CharacterName == "Rival"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Reply(0.4m, "Lệch"));

        var result = await fixture.CreateService().CheckPanelConsistencyAsync(fixture.Panel.Id, threshold: 0.75m);

        result.Characters.Should().HaveCount(2);
        result.CharacterName.Should().Be("Rival");
        result.Passed.Should().BeFalse();
    }

    [Fact]
    public async Task PanelsController_CheckImageConsistency_ReturnsOkWithResult()
    {
        var panelId = Guid.NewGuid();
        var expectedResult = new ImageConsistencyResultDto(
            PanelId: panelId,
            CharacterId: Guid.NewGuid(),
            CharacterName: "Akira",
            CharacterSheetVersion: 1,
            Score: 0.85m,
            Threshold: 0.75m,
            Passed: true,
            SummaryReason: "Khớp tốt",
            Deviations: Array.Empty<ImageConsistencyDeviationDto>()
        );
        var mediator = new Mock<MediatR.IMediator>();
        mediator.Setup(m => m.Send(It.Is<PanelForge.Application.Features.Consistency.Commands.CheckPanelImageConsistency.CheckPanelImageConsistencyCommand>(c => c.PanelId == panelId), It.IsAny<CancellationToken>()))
            .ReturnsAsync(PanelForge.Application.Common.Result<ImageConsistencyResultDto>.Success(expectedResult));
        var controller = new PanelsController(mediator.Object) { ControllerContext = new ControllerContext { HttpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext() } };

        var actionResult = await controller.CheckImageConsistency(
            panelId, revisionRef: null, threshold: null, CancellationToken.None);

        var okResult = actionResult.Should().BeOfType<OkObjectResult>().Subject;
        okResult.Value.Should().BeEquivalentTo(expectedResult);
    }

    [Fact]
    public async Task Vision_ReservesTokens_AndSettlesThem_TASK524()
    {
        var fixture = new TestFixture(Reply(0.9m));

        await fixture.CreateService().CheckPanelConsistencyAsync(fixture.Panel.Id);

        var reserved = fixture.Settings.VisionReservedTokens;
        reserved.Should().BePositive();
        fixture.UsageServiceMock.Verify(u => u.TryStartRequestAsync(fixture.WorkspaceId, reserved, It.IsAny<CancellationToken>()), Times.Once);
        fixture.UsageServiceMock.Verify(u => u.RecordAsync(It.Is<AiUsageEntry>(e => e.ReservedTokens == reserved && e.ReservedAtUtc != null),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Vision_CancelledDuringCall_ReleasesReservation_TASK524()
    {
        var fixture = new TestFixture(Reply(0.9m));
        fixture.AiClientMock.Setup(c => c.CompareImagesAsync(It.IsAny<VisionCompareRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new OperationCanceledException());

        await FluentActions.Awaiting(() => fixture.CreateService().CheckPanelConsistencyAsync(fixture.Panel.Id))
            .Should().ThrowAsync<OperationCanceledException>();

        fixture.UsageServiceMock.Verify(u => u.ReleaseReservedTokensAsync(fixture.WorkspaceId, fixture.Settings.VisionReservedTokens,
            CancellationToken.None, It.Is<DateTime?>(d => d != null)), Times.Once);
    }
}
