using System.Net;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Features.Chapters.Models;
using PanelForge.Application.Features.PageComments.Models;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Preview;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;

namespace PanelForge.UnitTests.Integration.Http.Api;

[Collection(ApiTestCollection.Name)]
public sealed class PageCommentsAndChaptersApiTests(ApiTestSuiteFixture fx)
{
    private static Chapter CreateChapterInProduction(Guid seriesId, int number = 1, string title = "Chương 1")
    {
        var chapter = Chapter.Create(seriesId, number, title);
        chapter.SubmitScript(Guid.NewGuid());
        chapter.StartProduction(Guid.NewGuid(), "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef");
        return chapter;
    }

    private async Task<(Guid StudioId, Guid ChapterId, Guid Page1Id, Guid Page2Id, Guid Page1TaskId, Guid Page2TaskId, Guid Comment1Id, Guid Comment2Id)>
        SeedPageCommentsFixtureAsync()
    {
        Guid chapterId = Guid.Empty, page1Id = Guid.Empty, page2Id = Guid.Empty;
        Guid page1TaskId = Guid.Empty, page2TaskId = Guid.Empty;
        Guid comment1Id = Guid.Empty, comment2Id = Guid.Empty;

        var (studio, _) = await fx.SeedStudioAndSeriesAsync(extra: (db, s, series) =>
        {
            var pipeline = PipelineDefinition.Create(s.Id, "Manga BW", seriesId: series.Id);
            var pencil = pipeline.InsertStage("Pencil", "pencil", null, null, WorkspaceRole.Artist, isApprovalGate: false, null);
            pipeline.RebuildDefaultTransitions();
            series.SetPipelineDefinition(pipeline.Id);

            var chapter = CreateChapterInProduction(series.Id);
            var page1 = Page.CreateNew(chapter.Id, 1, LayoutFormat.StandardPage, 1200, 1800, 300);
            var page2 = Page.CreateNew(chapter.Id, 2, LayoutFormat.StandardPage, 1200, 1800, 300);

            var lot = StageTaskLot.Create(series.Id, chapter.Id, pencil.Id, fx.Artist.Id, WorkspaceRole.Artist, fx.Producer.Id, "Lô Pencil", null);

            StageTask CreateApprovedTask(Page page)
            {
                var task = StageTask.Create(series.Id, chapter.Id, pencil.Id, page.Id);
                task.AssignTo(lot.Id);
                task.Start(prerequisitesApproved: true);
                task.Submit(null, isApprovalGate: false);
                return task;
            }

            var task1 = CreateApprovedTask(page1);
            var task2 = CreateApprovedTask(page2);

            var c1 = PageComment.Create(series.Id, chapter.Id, fx.Producer.Id, "Góp ý trang 1", page1.Id);
            var c2 = PageComment.Create(series.Id, chapter.Id, fx.Producer.Id, "Góp ý trang 2", page2.Id);

            db.PipelineDefinitions.Add(pipeline);
            db.Chapters.Add(chapter);
            db.Pages.AddRange(page1, page2);
            db.StageTaskLots.Add(lot);
            db.StageTasks.AddRange(task1, task2);
            db.PageComments.AddRange(c1, c2);

            chapterId = chapter.Id;
            page1Id = page1.Id;
            page2Id = page2.Id;
            page1TaskId = task1.Id;
            page2TaskId = task2.Id;
            comment1Id = c1.Id;
            comment2Id = c2.Id;
        });

        return (studio.Id, chapterId, page1Id, page2Id, page1TaskId, page2TaskId, comment1Id, comment2Id);
    }

    private async Task<(Guid StudioId, Guid SeriesId, Guid ChapterId)> SeedChapterWithStatusAsync(
        ChapterStatus targetStatus,
        bool handedOff = false)
    {
        Guid chapterId = Guid.Empty;
        var (studio, series) = await fx.SeedStudioAndSeriesAsync(includePublisher: true, extra: (db, s, ser) =>
        {
            var pipeline = PipelineDefinition.Create(s.Id, "Manga BW", seriesId: ser.Id);
            var pencil = pipeline.InsertStage("Pencil", "pencil", null, null, WorkspaceRole.Artist, isApprovalGate: false, null);
            pipeline.RebuildDefaultTransitions();
            ser.SetPipelineDefinition(pipeline.Id);

            var chapter = CreateChapterInProduction(ser.Id);
            var page1 = Page.CreateNew(chapter.Id, 1, LayoutFormat.StandardPage, 1200, 1800, 300);

            var lot = StageTaskLot.Create(ser.Id, chapter.Id, pencil.Id, fx.Artist.Id, WorkspaceRole.Artist, fx.Producer.Id, "Lô Pencil", null);
            var task = StageTask.Create(ser.Id, chapter.Id, pencil.Id, page1.Id);
            task.AssignTo(lot.Id);
            task.Start(prerequisitesApproved: true);
            task.Submit(null, isApprovalGate: false); // Approved

            if (targetStatus is ChapterStatus.ChapterApproved or ChapterStatus.HandedOffAndPublished)
            {
                chapter.Approve();
                if (handedOff || targetStatus == ChapterStatus.HandedOffAndPublished)
                    chapter.HandOff(fx.Producer.Id);
                if (targetStatus == ChapterStatus.HandedOffAndPublished)
                    chapter.Publish(DateTime.UtcNow);
            }

            db.PipelineDefinitions.Add(pipeline);
            db.Chapters.Add(chapter);
            db.Pages.Add(page1);
            db.StageTaskLots.Add(lot);
            db.StageTasks.Add(task);
            chapterId = chapter.Id;
        });

        return (studio.Id, series.Id, chapterId);
    }

    [Fact]
    public async Task TC_F13_06_ConvertCommentToReworkOnTaskOfAnotherPage_Returns400_AndLeavesTaskApproved()
    {
        var (_, chapterId, _, _, _, page2TaskId, comment1Id, _) = await SeedPageCommentsFixtureAsync();

        var response = await ApiTestSuiteFixture.PostJsonAsync(
            fx.ProducerClient,
            $"/api/chapters/{chapterId}/page-comments/{comment1Id}/rework",
            new ConvertPageCommentToReworkRequest(page2TaskId, "Sửa lại bố cục"));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var (taskStatus, comment) = await fx.WithDbAsync(async db => (
            await db.StageTasks.AsNoTracking().Where(t => t.Id == page2TaskId).Select(t => t.Status).SingleAsync(),
            await db.PageComments.AsNoTracking().SingleAsync(c => c.Id == comment1Id)));

        taskStatus.Should().Be(StageTaskStatus.Approved);
        comment.Status.Should().Be(PageCommentStatus.Open);
        comment.StageTaskId.Should().BeNull();
    }

    [Fact]
    public async Task TC_F13_07_ConvertCommentToRework_AllowsEditorAndProducerOnly_WriterReturns403()
    {
        var (_, chapterId, _, _, page1TaskId, page2TaskId, comment1Id, comment2Id) = await SeedPageCommentsFixtureAsync();

        // Writer bị từ chối 403
        var writerRes = await ApiTestSuiteFixture.PostJsonAsync(
            fx.WriterClient,
            $"/api/chapters/{chapterId}/page-comments/{comment1Id}/rework",
            new ConvertPageCommentToReworkRequest(page1TaskId, "Writer thử tạo rework"));
        writerRes.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var task1AfterWriter = await fx.WithDbAsync(db =>
            db.StageTasks.AsNoTracking().Where(t => t.Id == page1TaskId).Select(t => t.Status).SingleAsync());
        task1AfterWriter.Should().Be(StageTaskStatus.Approved);

        // Editor được phép -> 200
        var editorRes = await ApiTestSuiteFixture.PostJsonAsync(
            fx.EditorClient,
            $"/api/chapters/{chapterId}/page-comments/{comment1Id}/rework",
            new ConvertPageCommentToReworkRequest(page1TaskId, "Editor yêu cầu sửa nét"));
        editorRes.StatusCode.Should().Be(HttpStatusCode.OK);

        // Producer được phép -> 200
        var producerRes = await ApiTestSuiteFixture.PostJsonAsync(
            fx.ProducerClient,
            $"/api/chapters/{chapterId}/page-comments/{comment2Id}/rework",
            new ConvertPageCommentToReworkRequest(page2TaskId, "Producer yêu cầu sửa khung"));
        producerRes.StatusCode.Should().Be(HttpStatusCode.OK);

        var statuses = await fx.WithDbAsync(db =>
            db.StageTasks.AsNoTracking().Where(t => t.Id == page1TaskId || t.Id == page2TaskId)
                .Select(t => t.Status).ToListAsync());
        statuses.Should().OnlyContain(s => s == StageTaskStatus.ReworkRequired);
    }

    [Fact]
    public async Task TC_F14_06_ReopenChapterWithoutReason_Returns400_AndStaysApproved()
    {
        var (_, _, chapterId) = await SeedChapterWithStatusAsync(ChapterStatus.ChapterApproved);

        var response = await ApiTestSuiteFixture.PostJsonAsync(
            fx.ProducerClient,
            $"/api/chapters/{chapterId}/reopen",
            new ReopenChapterRequest("   "));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var (status, reopenReviews) = await fx.WithDbAsync(async db => (
            await db.Chapters.AsNoTracking().Where(c => c.Id == chapterId).Select(c => c.Status).SingleAsync(),
            await db.ChapterReviews.CountAsync(r => r.ChapterId == chapterId && r.Action == ChapterReviewAction.ProducerReopened)));
        status.Should().Be(ChapterStatus.ChapterApproved);
        reopenReviews.Should().Be(0);
    }

    [Fact]
    public async Task TC_F14_07_PublisherReopenApprovedChapter_Returns403_AndStaysApproved()
    {
        var (_, _, chapterId) = await SeedChapterWithStatusAsync(ChapterStatus.ChapterApproved);

        var response = await ApiTestSuiteFixture.PostJsonAsync(
            fx.PublisherClient,
            $"/api/chapters/{chapterId}/reopen",
            new ReopenChapterRequest("Trang 3 thiếu chữ"));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var body = await response.Content.ReadAsStringAsync();
        body.Should().Contain("Publisher");

        var status = await fx.WithDbAsync(db =>
            db.Chapters.AsNoTracking().Where(c => c.Id == chapterId).Select(c => c.Status).SingleAsync());
        status.Should().Be(ChapterStatus.ChapterApproved);
    }

    [Fact]
    public async Task TC_F15_06_PublisherPublishBeforeHandOff_Returns409_AndStaysChapterApproved()
    {
        var (_, _, chapterId) = await SeedChapterWithStatusAsync(ChapterStatus.ChapterApproved, handedOff: false);

        var response = await ApiTestSuiteFixture.PostJsonAsync(
            fx.PublisherClient,
            $"/api/chapters/{chapterId}/publish",
            new PublishChapterRequest(null));

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await response.Content.ReadAsStringAsync()).Should().Contain("chưa được Producer bàn giao");

        var chapter = await fx.WithDbAsync(db => db.Chapters.AsNoTracking().SingleAsync(c => c.Id == chapterId));
        chapter.Status.Should().Be(ChapterStatus.ChapterApproved);
        chapter.PublishedAt.Should().BeNull();
    }

    [Fact]
    public async Task TC_F15_07_HandOffReopenPublishScheduleAndPaymentApproval_EnforceRoleBoundaries()
    {
        var (studioId, _, chapterId) = await SeedChapterWithStatusAsync(ChapterStatus.ChapterApproved, handedOff: true);

        // Publisher không được hand-off hoặc reopen (chỉ Producer)
        (await fx.PublisherClient.PostAsync($"/api/chapters/{chapterId}/hand-off", null))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await ApiTestSuiteFixture.PostJsonAsync(fx.PublisherClient, $"/api/chapters/{chapterId}/reopen", new ReopenChapterRequest("test")))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // Producer không được publish hoặc schedule (chỉ Publisher)
        (await ApiTestSuiteFixture.PostJsonAsync(fx.ProducerClient, $"/api/chapters/{chapterId}/publish", new PublishChapterRequest(null)))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await ApiTestSuiteFixture.PostJsonAsync(fx.ProducerClient, $"/api/chapters/{chapterId}/schedule", new PublishChapterRequest(DateTime.UtcNow.AddDays(1))))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // Payment approve/reject chỉ dành cho Admin (không cần dữ liệu trả phí — kiểm qua [Authorize(Roles="Admin")])
        var dummyTxId = Guid.NewGuid();
        foreach (var nonAdmin in new[] { fx.ProducerClient, fx.PublisherClient })
        {
            (await nonAdmin.PostAsync($"/api/workspaces/{studioId}/payments/{dummyTxId}/approve", null))
                .StatusCode.Should().Be(HttpStatusCode.Forbidden);
            (await ApiTestSuiteFixture.PostJsonAsync(nonAdmin, $"/api/workspaces/{studioId}/payments/{dummyTxId}/reject", new { reason = "test" }))
                .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        }

        var status = await fx.WithDbAsync(db =>
            db.Chapters.AsNoTracking().Where(c => c.Id == chapterId).Select(c => c.Status).SingleAsync());
        status.Should().Be(ChapterStatus.ChapterApproved);
    }

    [Fact]
    public async Task TC_TR36_ProducerApprovesChapter_MovesToChapterApproved_NotifiesCrewOnlyUntilHandOff()
    {
        var (_, _, chapterId) = await SeedChapterWithStatusAsync(ChapterStatus.InProduction);

        var approveRes = await fx.ProducerClient.PostAsync($"/api/chapters/{chapterId}/approve", null);
        approveRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var reviewDto = await ApiTestSuiteFixture.ReadJsonAsync<ChapterReviewDto>(approveRes);
        reviewDto!.Action.Should().Be(ChapterReviewAction.ProducerApproved);

        var (status, hasApprovedReview, crewNotified, publisherNotifiedBeforeHandOff) = await fx.WithDbAsync(async db => (
            await db.Chapters.AsNoTracking().Where(c => c.Id == chapterId).Select(c => c.Status).SingleAsync(),
            await db.ChapterReviews.AnyAsync(r => r.ChapterId == chapterId && r.Action == ChapterReviewAction.ProducerApproved),
            await db.Notifications.AnyAsync(n => n.ChapterId == chapterId && n.UserId == fx.Artist.Id),
            await db.Notifications.AnyAsync(n => n.ChapterId == chapterId && n.UserId == fx.Publisher.Id)));

        status.Should().Be(ChapterStatus.ChapterApproved);
        hasApprovedReview.Should().BeTrue();
        crewNotified.Should().BeTrue();
        publisherNotifiedBeforeHandOff.Should().BeFalse("Publisher chỉ nhận thông báo sau khi Producer hand-off");

        var handOffRes = await fx.ProducerClient.PostAsync($"/api/chapters/{chapterId}/hand-off", null);
        handOffRes.StatusCode.Should().Be(HttpStatusCode.OK);

        var publisherNotifiedAfterHandOff = await fx.WithDbAsync(db =>
            db.Notifications.AnyAsync(n =>
                n.ChapterId == chapterId && n.UserId == fx.Publisher.Id && n.Type == NotificationType.ChapterHandedOff));
        publisherNotifiedAfterHandOff.Should().BeTrue();
    }

    [Fact]
    public async Task TC_TR37_PublisherPublishesFreeOriginalEdition_MovesToHandedOffAndPublished()
    {
        var (_, _, chapterId) = await SeedChapterWithStatusAsync(ChapterStatus.InProduction);

        // Producer duyệt và bàn giao chương (tạo snapshot + bản gốc "vi" tự động)
        (await fx.ProducerClient.PostAsync($"/api/chapters/{chapterId}/approve", null))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await fx.ProducerClient.PostAsync($"/api/chapters/{chapterId}/hand-off", null))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        // Đặt giá Miễn phí (không dùng tính năng trả phí hay bản dịch)
        var editionId = await fx.WithDbAsync(async db =>
        {
            var edition = await db.ChapterEditions.SingleAsync(e => e.ChapterId == chapterId && e.LanguageCode == ContentLanguages.Original);
            edition.SetMonetization(isPaid: false, priceVnd: 0m, freePreviewPages: 0, fx.Publisher.Id);
            await db.SaveChangesAsync();
            return edition.Id;
        });

        var publishRes = await ApiTestSuiteFixture.PostJsonAsync(
            fx.PublisherClient,
            $"/api/editions/{editionId}/publish",
            new PublishChapterRequest(null));

        publishRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var dto = await ApiTestSuiteFixture.ReadJsonAsync<ChapterReviewDto>(publishRes);
        dto!.Action.Should().Be(ChapterReviewAction.PublisherPublished);

        var (chapterStatus, editionStatus) = await fx.WithDbAsync(async db => (
            await db.Chapters.AsNoTracking().Where(c => c.Id == chapterId).Select(c => c.Status).SingleAsync(),
            await db.ChapterEditions.AsNoTracking().Where(e => e.Id == editionId).Select(e => e.Status).SingleAsync()));
        chapterStatus.Should().Be(ChapterStatus.HandedOffAndPublished);
        editionStatus.Should().Be(EditionStatus.Published);
    }

    [Fact]
    public async Task TC_TR38_ProducerReopensHandedOffChapter_ResetsHandOff_AndReturnsToInProduction()
    {
        var (_, _, chapterId) = await SeedChapterWithStatusAsync(ChapterStatus.ChapterApproved, handedOff: true);

        var response = await ApiTestSuiteFixture.PostJsonAsync(
            fx.ProducerClient,
            $"/api/chapters/{chapterId}/reopen",
            new ReopenChapterRequest("Cần chỉnh lại nét trang 1"));

        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var chapter = await fx.WithDbAsync(db => db.Chapters.AsNoTracking().SingleAsync(c => c.Id == chapterId));
        chapter.Status.Should().Be(ChapterStatus.InProduction);
        chapter.IsHandedOff.Should().BeFalse();
        chapter.HandedOffAt.Should().BeNull();
    }

    /// <summary>Q32 (Master Spec V2.6): mở lại chương đã duyệt để sửa tranh không mở lại kịch bản; kịch bản vẫn Frozen, hash giữ nguyên.</summary>
    [Fact]
    public async Task TC_TR24_ReopenApprovedChapter_KeepsScriptFrozen_AndContentHashUnchanged()
    {
        var (_, _, chapterId) = await SeedChapterWithStatusAsync(ChapterStatus.ChapterApproved);
        var before = await fx.WithDbAsync(db => db.Chapters.AsNoTracking().SingleAsync(c => c.Id == chapterId));
        before.ScriptStatus.Should().Be(ScriptStatus.Frozen);

        var response = await ApiTestSuiteFixture.PostJsonAsync(
            fx.ProducerClient, $"/api/chapters/{chapterId}/reopen", new ReopenChapterRequest("Sửa lại nét trang 1"));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var after = await fx.WithDbAsync(db => db.Chapters.AsNoTracking().SingleAsync(c => c.Id == chapterId));
        after.Status.Should().Be(ChapterStatus.InProduction);
        after.ScriptStatus.Should().Be(ScriptStatus.Frozen);
        after.IsScriptFrozen.Should().BeTrue();
        after.ScriptContentHash.Should().Be(before.ScriptContentHash);
    }

    [Fact]
    public async Task TC_TR41_PublisherPublishInProductionChapter_Returns409_AndStaysInProduction()
    {
        var (_, _, chapterId) = await SeedChapterWithStatusAsync(ChapterStatus.InProduction);

        var response = await ApiTestSuiteFixture.PostJsonAsync(
            fx.PublisherClient,
            $"/api/chapters/{chapterId}/publish",
            new PublishChapterRequest(null));

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);

        var status = await fx.WithDbAsync(db =>
            db.Chapters.AsNoTracking().Where(c => c.Id == chapterId).Select(c => c.Status).SingleAsync());
        status.Should().Be(ChapterStatus.InProduction);
    }

    [Fact]
    public async Task TC_TR43_ProducerReopenPublishedChapter_Returns409_AndStaysPublished()
    {
        var (_, _, chapterId) = await SeedChapterWithStatusAsync(ChapterStatus.HandedOffAndPublished, handedOff: true);

        var response = await ApiTestSuiteFixture.PostJsonAsync(
            fx.ProducerClient,
            $"/api/chapters/{chapterId}/reopen",
            new ReopenChapterRequest("Thử mở lại chương đã xuất bản"));

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);

        var status = await fx.WithDbAsync(db =>
            db.Chapters.AsNoTracking().Where(c => c.Id == chapterId).Select(c => c.Status).SingleAsync());
        status.Should().Be(ChapterStatus.HandedOffAndPublished);
    }
}
