using System.Net;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.PreviewLinks.Models;
using PanelForge.Domain.Entities.Assets;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;

namespace PanelForge.UnitTests.Integration.Http.Api;

[Collection(ApiTestCollection.Name)]
public sealed class CatalogAndPreviewApiTests(ApiTestSuiteFixture fx)
{
    private static string HexSha(char ch) => new(ch, 64);

    private async Task<(Guid ChapterId, Guid Page1Id, Guid InkV1RefId, Guid InkV2RefId)> SeedApprovedChapterWithInkAssetsAsync()
    {
        Guid chapterId = Guid.Empty, page1Id = Guid.Empty, inkV1Id = Guid.Empty, inkV2Id = Guid.Empty;

        await fx.SeedStudioAndSeriesAsync(extra: (db, studio, series) =>
        {
            var pipeline = PipelineDefinition.Create(studio.Id, "Manga BW", seriesId: series.Id);
            pipeline.InsertStage("Pencil", "pencil", null, null, WorkspaceRole.Artist, isApprovalGate: true, null);
            var inkStage = pipeline.InsertStage("Ink", "ink", null, null, WorkspaceRole.Artist, isApprovalGate: false, null);
            pipeline.RebuildDefaultTransitions();
            series.SetPipelineDefinition(pipeline.Id);

            var chapter = Chapter.Create(series.Id, 1, "Chương 1");
            chapter.SubmitScript(fx.Writer.Id);
            chapter.StartProduction(fx.Producer.Id, "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef");
            chapter.Approve();

            var page1 = Page.CreateNew(chapter.Id, 1, LayoutFormat.StandardPage, 1200, 1800, 300);

            var asset1 = Asset.Create(studio.Id, HexSha('1'), 128, "image/png");
            var asset2 = Asset.Create(studio.Id, HexSha('2'), 256, "image/png");
            var ref1 = AssetReference.Create(asset1.Id, studio.Id, chapter.Id, page1.Id, inkStage.Id, 1, "artwork", "ink_v1.png", fx.Artist.Id);
            var ref2 = AssetReference.Create(asset2.Id, studio.Id, chapter.Id, page1.Id, inkStage.Id, 2, "artwork", "ink_v2.png", fx.Artist.Id);

            db.PipelineDefinitions.Add(pipeline);
            db.Chapters.Add(chapter);
            db.Pages.Add(page1);
            db.Assets.AddRange(asset1, asset2);
            db.AssetReferences.AddRange(ref1, ref2);

            chapterId = chapter.Id;
            page1Id = page1.Id;
            inkV1Id = ref1.Id;
            inkV2Id = ref2.Id;
        });

        return (chapterId, page1Id, inkV1Id, inkV2Id);
    }

    [Fact]
    public async Task TC_F20_07_SeriesCoverWithoutPublishedChapter_Returns404()
    {
        var (_, series) = await fx.SeedStudioAndSeriesAsync(extra: (db, _, s) =>
        {
            s.SetCover(HexSha('b'));
            db.Chapters.Add(Chapter.Create(s.Id, 1, "Chương nháp"));
        });

        var response = await fx.AnonymousClient.GetAsync($"/api/catalog/series/{series.Id}/cover");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task TC_F21_06_SeriesDetailWithoutPublishedChapters_Returns404()
    {
        var (_, series) = await fx.SeedStudioAndSeriesAsync(extra: (db, _, s) =>
        {
            db.Chapters.Add(Chapter.Create(s.Id, 1, "Chương chưa phát hành"));
        });

        var response = await fx.AnonymousClient.GetAsync($"/api/catalog/series/{series.Id}");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task TC_F22_06_CreatePreviewLinkWithInvalidEmailOrDuration_Returns400_AndCreatesNoLink()
    {
        var (chapterId, _, _, _) = await SeedApprovedChapterWithInkAssetsAsync();

        var invalidEmail = await ApiTestSuiteFixture.PostJsonAsync(
            fx.ProducerClient,
            $"/api/chapters/{chapterId}/preview-links",
            new CreatePreviewLinkRequest("khong-phai-email", null));
        invalidEmail.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var zeroHours = await ApiTestSuiteFixture.PostJsonAsync(
            fx.ProducerClient,
            $"/api/chapters/{chapterId}/preview-links",
            new CreatePreviewLinkRequest("editor@publisher.test", 0));
        zeroHours.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var overLimitHours = await ApiTestSuiteFixture.PostJsonAsync(
            fx.ProducerClient,
            $"/api/chapters/{chapterId}/preview-links",
            new CreatePreviewLinkRequest("editor@publisher.test", 721));
        overLimitHours.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var linkCount = await fx.WithDbAsync(db => db.PreviewLinks.CountAsync(l => l.ChapterId == chapterId));
        linkCount.Should().Be(0);
    }

    [Fact]
    public async Task TC_F22_07_PreviewImageOutsideSnapshotOrAfterRevoke_Returns403_AndLogsDenyReasons()
    {
        var (chapterId, _, inkV1RefId, _) = await SeedApprovedChapterWithInkAssetsAsync();

        // Tạo link (snapshot chứa ink v2, không chứa ink v1)
        var createRes = await ApiTestSuiteFixture.PostJsonAsync(
            fx.ProducerClient,
            $"/api/chapters/{chapterId}/preview-links",
            new CreatePreviewLinkRequest("reviewer@publisher.test", 24));
        createRes.StatusCode.Should().Be(HttpStatusCode.Created);
        var created = await ApiTestSuiteFixture.ReadJsonAsync<CreatedPreviewLinkDto>(createRes);

        // Mở link để lấy imageUrl hợp lệ cho ink v2
        var openRes = await ApiTestSuiteFixture.PostJsonAsync(
            fx.AnonymousClient, "/api/preview/open", new PreviewTokenRequest(created!.Token));
        openRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var opened = await ApiTestSuiteFixture.ReadJsonAsync<PreviewChapterDto>(openRes);
        var inkV2ImageUrl = opened!.Pages.Should().ContainSingle().Subject.ImageUrl;
        inkV2ImageUrl.Should().NotBeNullOrWhiteSpace();

        // 1. Token hợp lệ về mặt chữ ký nhưng trỏ tới ink v1 nằm ngoài snapshot -> 403 NotInSnapshot
        var signer = fx.Factory.Services.GetRequiredService<IAssetLinkSigner>();
        var outsideToken = signer.Create(inkV1RefId, created.Id, TimeSpan.FromMinutes(10));
        var outsideRes = await fx.AnonymousClient.GetAsync($"/api/preview/images?token={Uri.EscapeDataString(outsideToken)}");
        outsideRes.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // 2. Thu hồi link rồi truy cập ảnh ink v2 -> 403 Revoked
        var revokeRes = await fx.ProducerClient.PostAsync($"/api/chapters/{chapterId}/preview-links/{created.Id}/revoke", null);
        revokeRes.StatusCode.Should().Be(HttpStatusCode.NoContent);

        var afterRevokeRes = await fx.AnonymousClient.GetAsync(inkV2ImageUrl!);
        afterRevokeRes.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var denyReasons = await fx.WithDbAsync(db =>
            db.PreviewLinkAccessLogs.AsNoTracking()
                .Where(l => l.PreviewLinkId == created.Id && l.Action == "Image" && !l.Allowed)
                .Select(l => l.DenyReason)
                .ToListAsync());
        denyReasons.Should().Contain("NotInSnapshot");
        denyReasons.Should().Contain("Revoked");
    }

    [Fact]
    public async Task TC_TR39_ProducerTriagesPreviewFeedbackToNoted_SetsNotedWithoutNote_AndKeepsChapterStatus()
    {
        var (chapterId, page1Id, _, _) = await SeedApprovedChapterWithInkAssetsAsync();

        var createLinkRes = await ApiTestSuiteFixture.PostJsonAsync(
            fx.ProducerClient,
            $"/api/chapters/{chapterId}/preview-links",
            new CreatePreviewLinkRequest("guest@publisher.test", 24));
        createLinkRes.StatusCode.Should().Be(HttpStatusCode.Created);
        var link = await ApiTestSuiteFixture.ReadJsonAsync<CreatedPreviewLinkDto>(createLinkRes);

        var feedbackRes = await ApiTestSuiteFixture.PostJsonAsync(
            fx.AnonymousClient,
            "/api/preview/feedback",
            new SubmitPreviewFeedbackRequest(link!.Token, "Góp ý nhỏ để ghi nhận", page1Id));
        feedbackRes.StatusCode.Should().Be(HttpStatusCode.Created);
        var feedback = await ApiTestSuiteFixture.ReadJsonAsync<PreviewFeedbackDto>(feedbackRes);
        feedback!.Status.Should().Be(PreviewFeedbackStatus.New);

        var triageRes = await ApiTestSuiteFixture.PostJsonAsync(
            fx.ProducerClient,
            $"/api/chapters/{chapterId}/preview-feedback/{feedback.Id}/triage",
            new TriagePreviewFeedbackRequest(PreviewFeedbackStatus.Noted, null));

        triageRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var triaged = await ApiTestSuiteFixture.ReadJsonAsync<PreviewFeedbackDto>(triageRes);
        triaged!.Status.Should().Be(PreviewFeedbackStatus.Noted);
        triaged.TriagedByUserId.Should().Be(fx.Producer.Id);
        triaged.TriagedAt.Should().NotBeNull();

        var (dbFeedback, chapterStatus) = await fx.WithDbAsync(async db => (
            await db.PreviewFeedback.AsNoTracking().SingleAsync(f => f.Id == feedback.Id),
            await db.Chapters.AsNoTracking().Where(c => c.Id == chapterId).Select(c => c.Status).SingleAsync()));
        dbFeedback.Status.Should().Be(PreviewFeedbackStatus.Noted);
        dbFeedback.TriagedByUserId.Should().Be(fx.Producer.Id);
        dbFeedback.TriagedAt.Should().NotBeNull();
        chapterStatus.Should().Be(ChapterStatus.ChapterApproved);
    }

    [Fact]
    public async Task TC_TR40_TriagePreviewFeedbackToNeedsChange_RequiresNote_AndAcceptsWithNote()
    {
        var (chapterId, page1Id, _, _) = await SeedApprovedChapterWithInkAssetsAsync();

        var createLinkRes = await ApiTestSuiteFixture.PostJsonAsync(
            fx.ProducerClient,
            $"/api/chapters/{chapterId}/preview-links",
            new CreatePreviewLinkRequest("guest@publisher.test", 24));
        var link = await ApiTestSuiteFixture.ReadJsonAsync<CreatedPreviewLinkDto>(createLinkRes);

        var feedbackRes = await ApiTestSuiteFixture.PostJsonAsync(
            fx.AnonymousClient,
            "/api/preview/feedback",
            new SubmitPreviewFeedbackRequest(link!.Token, "Khung 2 hơi tối", page1Id));
        var feedback = await ApiTestSuiteFixture.ReadJsonAsync<PreviewFeedbackDto>(feedbackRes);

        // Ghi chú trống -> 400 Validation, trạng thái vẫn New
        var blankRes = await ApiTestSuiteFixture.PostJsonAsync(
            fx.ProducerClient,
            $"/api/chapters/{chapterId}/preview-feedback/{feedback!.Id}/triage",
            new TriagePreviewFeedbackRequest(PreviewFeedbackStatus.NeedsChange, "   "));
        blankRes.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var statusAfterBlank = await fx.WithDbAsync(db =>
            db.PreviewFeedback.AsNoTracking().Where(f => f.Id == feedback.Id).Select(f => f.Status).SingleAsync());
        statusAfterBlank.Should().Be(PreviewFeedbackStatus.New);

        // Có ghi chú -> 200 OK, trạng thái NeedsChange
        var okRes = await ApiTestSuiteFixture.PostJsonAsync(
            fx.ProducerClient,
            $"/api/chapters/{chapterId}/preview-feedback/{feedback.Id}/triage",
            new TriagePreviewFeedbackRequest(PreviewFeedbackStatus.NeedsChange, "Sửa lại thoại trang 1"));
        okRes.StatusCode.Should().Be(HttpStatusCode.OK);

        var dbFeedback = await fx.WithDbAsync(db => db.PreviewFeedback.AsNoTracking().SingleAsync(f => f.Id == feedback.Id));
        dbFeedback.Status.Should().Be(PreviewFeedbackStatus.NeedsChange);
        dbFeedback.TriageNote.Should().Be("Sửa lại thoại trang 1");
    }

    [Fact]
    public async Task TC_TR42_OpenInvalidExpiredOrRevokedPreviewLink_Returns403_AndLogsAllDenyReasons()
    {
        var (chapterId, _, _, _) = await SeedApprovedChapterWithInkAssetsAsync();

        var createLinkRes = await ApiTestSuiteFixture.PostJsonAsync(
            fx.ProducerClient,
            $"/api/chapters/{chapterId}/preview-links",
            new CreatePreviewLinkRequest("reviewer@publisher.test", 24));
        createLinkRes.StatusCode.Should().Be(HttpStatusCode.Created);
        var link = await ApiTestSuiteFixture.ReadJsonAsync<CreatedPreviewLinkDto>(createLinkRes);

        // 1. Token sai -> 403 InvalidToken
        var invalidRes = await ApiTestSuiteFixture.PostJsonAsync(
            fx.AnonymousClient, "/api/preview/open", new PreviewTokenRequest("sai-token-khong-hop-le"));
        invalidRes.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // 2. Link hết hạn -> 403 với thông báo 'hết hạn' và không gia hạn ExpiresAt
        var expiredAt = DateTime.UtcNow.AddMinutes(-5);
        await fx.WithDbAsync(db =>
            db.PreviewLinks.Where(l => l.Id == link!.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(l => l.ExpiresAt, expiredAt)));

        var expiredRes = await ApiTestSuiteFixture.PostJsonAsync(
            fx.AnonymousClient, "/api/preview/open", new PreviewTokenRequest(link!.Token));
        expiredRes.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await expiredRes.Content.ReadAsStringAsync()).Should().Contain("hết hạn");

        var expiresAtAfter = await fx.WithDbAsync(db =>
            db.PreviewLinks.AsNoTracking().Where(l => l.Id == link.Id).Select(l => l.ExpiresAt).SingleAsync());
        expiresAtAfter.Should().BeCloseTo(expiredAt, TimeSpan.FromSeconds(1), "link hết hạn không được tự gia hạn");

        // 3. Khôi phục thời hạn rồi thu hồi link -> 403 với thông báo 'thu hồi'
        await fx.WithDbAsync(db =>
            db.PreviewLinks.Where(l => l.Id == link.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(l => l.ExpiresAt, DateTime.UtcNow.AddHours(12))));
        var revokeRes = await fx.ProducerClient.PostAsync($"/api/chapters/{chapterId}/preview-links/{link.Id}/revoke", null);
        revokeRes.StatusCode.Should().Be(HttpStatusCode.NoContent);

        var revokedRes = await ApiTestSuiteFixture.PostJsonAsync(
            fx.AnonymousClient, "/api/preview/open", new PreviewTokenRequest(link.Token));
        revokedRes.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await revokedRes.Content.ReadAsStringAsync()).Should().Contain("thu hồi");

        var (hasInvalidLog, linkDenyReasons) = await fx.WithDbAsync(async db => (
            await db.PreviewLinkAccessLogs.AnyAsync(l => l.PreviewLinkId == null && !l.Allowed && l.DenyReason == "InvalidToken"),
            await db.PreviewLinkAccessLogs.AsNoTracking()
                .Where(l => l.PreviewLinkId == link.Id && !l.Allowed)
                .Select(l => l.DenyReason)
                .ToListAsync()));

        hasInvalidLog.Should().BeTrue();
        linkDenyReasons.Should().Contain("Expired");
        linkDenyReasons.Should().Contain("Revoked");
    }
}
