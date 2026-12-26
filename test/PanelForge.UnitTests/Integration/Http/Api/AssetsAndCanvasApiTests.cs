using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.TaskGrid.Models;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;

namespace PanelForge.UnitTests.Integration.Http.Api;

[Collection(ApiTestCollection.Name)]
public sealed class AssetsAndCanvasApiTests(ApiTestSuiteFixture fx)
{
    private static byte[] MakePng(byte seed)
    {
        var bytes = new byte[ApiTestSuiteFixture.MinimalPngBytes.Length + 4];
        Buffer.BlockCopy(ApiTestSuiteFixture.MinimalPngBytes, 0, bytes, 0, ApiTestSuiteFixture.MinimalPngBytes.Length);
        bytes[^4] = seed;
        bytes[^3] = (byte)(seed + 1);
        bytes[^2] = (byte)(seed + 2);
        bytes[^1] = (byte)(seed + 3);
        return bytes;
    }

    private static string Sha256Hex(byte[] bytes)
        => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static MultipartFormDataContent BuildArtworkForm(byte[] pngBytes, Guid stageId, string clientSha256)
    {
        var form = new MultipartFormDataContent();
        var fileContent = new ByteArrayContent(pngBytes);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(fileContent, "file", "page.png");
        form.Add(new StringContent(stageId.ToString()), "stageId");
        form.Add(new StringContent(clientSha256), "clientSha256");
        form.Add(new StringContent("ARTWORK_LAYER"), "layerType");
        return form;
    }

    private async Task<Page> SaveDualPageAsync(Guid chapterId, int pageNumber)
    {
        var page = Page.CreateNew(chapterId, pageNumber, LayoutFormat.StandardPage, 1200, 1800, 300);
        await fx.WithDbAsync(async db =>
        {
            db.Pages.Add(page);
            await db.SaveChangesAsync();
        });
        using var scope = fx.Factory.Services.CreateScope();
        var pageRepo = scope.ServiceProvider.GetRequiredService<IPageRepository>();
        await pageRepo.SaveAsync(page, CancellationToken.None);
        return page;
    }

    [Fact]
    public async Task TC_F08_06_UploadArtworkWithHashMismatch_Returns400BR04_NothingStoredOrCharged()
    {
        Guid studioId = Guid.Empty, chapterId = Guid.Empty, pageId = Guid.Empty, pencilStageId = Guid.Empty;

        await fx.WithDbAsync(async db =>
        {
            var s = StudioWorkspace.Create($"Studio F08 {Guid.NewGuid():N}", fx.Producer.Id, storageQuotaBytes: 1000);
            var series = Series.Create(s.Id, $"Manga F08 {Guid.NewGuid():N}", ReadingDirection.RightToLeft);
            db.StudioWorkspaces.Add(s);
            db.Series.Add(series);
            db.WorkspaceMembers.AddRange(
                WorkspaceMember.Create(s.Id, fx.Producer.Id, WorkspaceRole.Producer),
                WorkspaceMember.Create(s.Id, fx.Writer.Id, WorkspaceRole.Writer),
                WorkspaceMember.Create(s.Id, fx.Artist.Id, WorkspaceRole.Artist));
            db.SeriesMembers.AddRange(
                SeriesMember.Create(series.Id, fx.Producer.Id, WorkspaceRole.Producer),
                SeriesMember.Create(series.Id, fx.Writer.Id, WorkspaceRole.Writer),
                SeriesMember.Create(series.Id, fx.Artist.Id, WorkspaceRole.Artist));

            var pipeline = PipelineDefinition.Create(s.Id, "Manga BW", seriesId: series.Id);
            var pencil = pipeline.InsertStage("Pencil", "pencil", null, null, WorkspaceRole.Artist, isApprovalGate: false, null);
            pipeline.RebuildDefaultTransitions();
            series.SetPipelineDefinition(pipeline.Id);

            var chapter = Chapter.Create(series.Id, 1, "Chương 1");
            chapter.SubmitScript(fx.Writer.Id);
            chapter.StartProduction(fx.Producer.Id, "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef");

            var page = Page.CreateNew(chapter.Id, 1, LayoutFormat.StandardPage, 1200, 1800, 300);

            db.PipelineDefinitions.Add(pipeline);
            db.Chapters.Add(chapter);
            db.Pages.Add(page);
            await db.SaveChangesAsync();

            studioId = s.Id;
            chapterId = chapter.Id;
            pageId = page.Id;
            pencilStageId = pencil.Id;
        });

        var pngBytes = MakePng(10);
        var wrongSha = new string('a', 64);
        using var form = BuildArtworkForm(pngBytes, pencilStageId, wrongSha);

        var response = await fx.ArtistClient.PostAsync($"/api/chapters/{chapterId}/pages/{pageId}/artwork", form);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().Contain("Tải lại file");

        var (assets, refs, usedBytes) = await fx.WithDbAsync(async db => (
            await db.Assets.CountAsync(a => a.WorkspaceId == studioId),
            await db.AssetReferences.CountAsync(r => r.WorkspaceId == studioId),
            await db.StudioWorkspaces.AsNoTracking().Where(w => w.Id == studioId).Select(w => w.UsedStorageBytes).SingleAsync()));
        assets.Should().Be(0);
        refs.Should().Be(0);
        usedBytes.Should().Be(0);
    }

    [Fact]
    public async Task TC_F08_07_UploadArtworkByNonHolder_Returns403_AndStoresNothing()
    {
        Guid studioId = Guid.Empty, chapterId = Guid.Empty, pageId = Guid.Empty, pencilStageId = Guid.Empty;

        await fx.SeedStudioAndSeriesAsync(includeArtist2: true, extra: (db, s, series) =>
        {
            var pipeline = PipelineDefinition.Create(s.Id, "Manga BW", seriesId: series.Id);
            var pencil = pipeline.InsertStage("Pencil", "pencil", null, null, WorkspaceRole.Artist, isApprovalGate: false, null);
            pipeline.RebuildDefaultTransitions();
            series.SetPipelineDefinition(pipeline.Id);

            var chapter = Chapter.Create(series.Id, 1, "Chương 1");
            chapter.SubmitScript(fx.Writer.Id);
            chapter.StartProduction(fx.Producer.Id, "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef");

            var page = Page.CreateNew(chapter.Id, 1, LayoutFormat.StandardPage, 1200, 1800, 300);
            var lot = StageTaskLot.Create(series.Id, chapter.Id, pencil.Id, fx.Artist.Id, WorkspaceRole.Artist, fx.Producer.Id, "Lô Pencil", null);
            var cell = StageTask.Create(series.Id, chapter.Id, pencil.Id, page.Id);
            cell.AssignTo(lot.Id);
            cell.Start(prerequisitesApproved: true);

            db.PipelineDefinitions.Add(pipeline);
            db.Chapters.Add(chapter);
            db.Pages.Add(page);
            db.StageTaskLots.Add(lot);
            db.StageTasks.Add(cell);

            studioId = s.Id;
            chapterId = chapter.Id;
            pageId = page.Id;
            pencilStageId = pencil.Id;
        });

        var pngBytes = MakePng(20);
        using var form = BuildArtworkForm(pngBytes, pencilStageId, Sha256Hex(pngBytes));

        // Artist2 không giữ ô việc của trang -> 403
        var response = await fx.Artist2Client.PostAsync($"/api/chapters/{chapterId}/pages/{pageId}/artwork", form);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var (assets, refs) = await fx.WithDbAsync(async db => (
            await db.Assets.CountAsync(a => a.WorkspaceId == studioId),
            await db.AssetReferences.CountAsync(r => r.WorkspaceId == studioId)));
        assets.Should().Be(0);
        refs.Should().Be(0);
    }

    [Fact]
    public async Task TC_F09_06_OverflowAckNeedsRealWarningAndReason_UnlocksUntilResized()
    {
        Guid chapterId = Guid.Empty, letteringTaskId = Guid.Empty;

        await fx.SeedStudioAndSeriesAsync(extra: (db, s, series) =>
        {
            var pipeline = PipelineDefinition.Create(s.Id, "Manga BW", seriesId: series.Id);
            var pencil = pipeline.InsertStage("Pencil", "pencil", null, null, WorkspaceRole.Artist, isApprovalGate: false, null);
            // Lettering bật cổng duyệt để nộp -> Submitted rồi Withdraw -> InProgress kiểm resize re-block
            var lettering = pipeline.InsertStage("Lettering", "lettering", null, null, WorkspaceRole.Letterer, isApprovalGate: true, null);
            lettering.SetTrack("B");
            pipeline.RebuildDefaultTransitions();
            series.SetPipelineDefinition(pipeline.Id);

            var chapter = Chapter.Create(series.Id, 1, "Chương 1");
            chapter.SubmitScript(fx.Writer.Id);
            chapter.StartProduction(fx.Producer.Id, "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef");

            db.PipelineDefinitions.Add(pipeline);
            db.Chapters.Add(chapter);
            chapterId = chapter.Id;
        });

        var page = await SaveDualPageAsync(chapterId, 1);

        await fx.WithDbAsync(async db =>
        {
            var stages = await db.PipelineStages
                .Where(st => st.PipelineDefinition!.SeriesId == db.Chapters.Where(c => c.Id == chapterId).Select(c => c.SeriesId).First())
                .ToListAsync();
            var seriesId = await db.Chapters.Where(c => c.Id == chapterId).Select(c => c.SeriesId).SingleAsync();
            var pencilStage = stages.Single(st => st.Slug == "pencil");
            var letterStage = stages.Single(st => st.Slug == "lettering");

            var pencilLot = StageTaskLot.Create(seriesId, chapterId, pencilStage.Id, fx.Artist.Id, WorkspaceRole.Artist, fx.Producer.Id, "Pencil", null);
            var pencilTask = StageTask.Create(seriesId, chapterId, pencilStage.Id, page.Id);
            pencilTask.AssignTo(pencilLot.Id);
            pencilTask.Start(prerequisitesApproved: true);
            pencilTask.Submit(null, isApprovalGate: false);

            var letterLot = StageTaskLot.Create(seriesId, chapterId, letterStage.Id, fx.Letterer.Id, WorkspaceRole.Letterer, fx.Producer.Id, "Lettering", null);
            var letterTask = StageTask.Create(seriesId, chapterId, letterStage.Id, page.Id);
            letterTask.AssignTo(letterLot.Id);
            letterTask.Start(prerequisitesApproved: true);

            db.StageTaskLots.AddRange(pencilLot, letterLot);
            db.StageTasks.AddRange(pencilTask, letterTask);
            await db.SaveChangesAsync();
            letteringTaskId = letterTask.Id;
        });

        // 1. Tạo bóng thoại 200 ký tự trong hộp 80x60 -> tràn chữ
        var addOverflowRes = await ApiTestSuiteFixture.PostJsonAsync(
            fx.LettererClient,
            $"/api/pages/{page.Id}/elements",
            new
            {
                elementType = "SPEECH_BALLOON",
                x = 10.0,
                y = 10.0,
                width = 80.0,
                height = 60.0,
                zIndex = 1,
                content = new string('a', 200),
                assetId = (string?)null
            });
        addOverflowRes.StatusCode.Should().Be(HttpStatusCode.Accepted);
        using var addDoc = JsonDocument.Parse(await addOverflowRes.Content.ReadAsStringAsync());
        var overflowElId = addDoc.RootElement.GetProperty("elementId").GetGuid();

        // 2. Nộp khi chưa xác nhận tràn chữ -> 409 chứa 'tràn chữ'
        var blockedSubmit = await ApiTestSuiteFixture.PostJsonAsync(
            fx.LettererClient,
            $"/api/chapters/{chapterId}/task-grid/tasks/submit",
            new SubmitStageTasksRequest([letteringTaskId]));
        blockedSubmit.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await blockedSubmit.Content.ReadAsStringAsync()).Should().Contain("tràn chữ");

        // 3. Xác nhận với lý do rỗng -> 400
        var blankAck = await ApiTestSuiteFixture.PostJsonAsync(
            fx.LettererClient,
            $"/api/pages/{page.Id}/elements/{overflowElId}/overflow-ack",
            new { reason = "   " });
        blankAck.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // 4. Xác nhận với lý do thật -> 202, mở khóa cổng nộp
        var realAck = await ApiTestSuiteFixture.PostJsonAsync(
            fx.LettererClient,
            $"/api/pages/{page.Id}/elements/{overflowElId}/overflow-ack",
            new { reason = "Cỡ chữ nhỏ có chủ ý cho hiệu ứng thì thầm" });
        realAck.StatusCode.Should().Be(HttpStatusCode.Accepted);
        using var ackDoc = JsonDocument.Parse(await realAck.Content.ReadAsStringAsync());
        var elemVersionAfterAck = ackDoc.RootElement.GetProperty("elementVersion").GetInt32();

        var okSubmit = await ApiTestSuiteFixture.PostJsonAsync(
            fx.LettererClient,
            $"/api/chapters/{chapterId}/task-grid/tasks/submit",
            new SubmitStageTasksRequest([letteringTaskId]));
        okSubmit.StatusCode.Should().Be(HttpStatusCode.OK);

        // 5. Rút bài về InProgress, đổi kích thước hộp -> xóa ack, nộp lại bị chặn 'tràn chữ'
        var withdrawRes = await fx.LettererClient.PostAsync(
            $"/api/chapters/{chapterId}/task-grid/tasks/{letteringTaskId}/withdraw", null);
        withdrawRes.StatusCode.Should().Be(HttpStatusCode.OK);

        var resizeRes = await ApiTestSuiteFixture.PutJsonAsync(
            fx.LettererClient,
            $"/api/pages/{page.Id}/elements/{overflowElId}/position",
            new
            {
                newX = 10.0,
                newY = 10.0,
                newWidth = 90.0,
                newHeight = 60.0,
                expectedElementVersion = elemVersionAfterAck
            });
        resizeRes.StatusCode.Should().Be(HttpStatusCode.Accepted);

        var reblockedSubmit = await ApiTestSuiteFixture.PostJsonAsync(
            fx.LettererClient,
            $"/api/chapters/{chapterId}/task-grid/tasks/submit",
            new SubmitStageTasksRequest([letteringTaskId]));
        reblockedSubmit.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await reblockedSubmit.Content.ReadAsStringAsync()).Should().Contain("tràn chữ");

        // 6. Bóng thoại không tràn chữ -> xác nhận tràn chữ bị từ chối 400
        var addFineRes = await ApiTestSuiteFixture.PostJsonAsync(
            fx.LettererClient,
            $"/api/pages/{page.Id}/elements",
            new
            {
                elementType = "SPEECH_BALLOON",
                x = 120.0,
                y = 10.0,
                width = 400.0,
                height = 300.0,
                zIndex = 2,
                content = "Ngắn gọn",
                assetId = (string?)null
            });
        addFineRes.StatusCode.Should().Be(HttpStatusCode.Accepted);
        using var fineDoc = JsonDocument.Parse(await addFineRes.Content.ReadAsStringAsync());
        var fineElId = fineDoc.RootElement.GetProperty("elementId").GetGuid();

        var ackFineRes = await ApiTestSuiteFixture.PostJsonAsync(
            fx.LettererClient,
            $"/api/pages/{page.Id}/elements/{fineElId}/overflow-ack",
            new { reason = "Không có cảnh báo thật" });
        ackFineRes.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task TC_F09_07_CanvasWriteGuardFollowsGridCells_BlocksUnstartedOtherUserAndUnassigned()
    {
        Guid chapterId = Guid.Empty, pencilStageId = Guid.Empty, inkStageId = Guid.Empty, letterStageId = Guid.Empty;

        await fx.SeedStudioAndSeriesAsync(includeArtist2: true, extra: (db, s, series) =>
        {
            var pipeline = PipelineDefinition.Create(s.Id, "Manga BW", seriesId: series.Id);
            var pencil = pipeline.InsertStage("Pencil", "pencil", null, null, WorkspaceRole.Artist, isApprovalGate: false, null);
            var ink = pipeline.InsertStage("Ink", "ink", null, null, WorkspaceRole.Artist, isApprovalGate: false, null);
            ink.SetTrack("A");
            var letter = pipeline.InsertStage("Lettering", "lettering", null, null, WorkspaceRole.Letterer, isApprovalGate: false, null);
            letter.SetTrack("B");
            pipeline.InsertStage("Review", "review", null, null, WorkspaceRole.Editor, isApprovalGate: true, null);
            pipeline.RebuildDefaultTransitions();
            series.SetPipelineDefinition(pipeline.Id);

            var chapter = Chapter.Create(series.Id, 1, "Chương 1");
            chapter.SubmitScript(fx.Writer.Id);
            chapter.StartProduction(fx.Producer.Id, "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef");

            db.PipelineDefinitions.Add(pipeline);
            db.Chapters.Add(chapter);
            chapterId = chapter.Id;
            pencilStageId = pencil.Id;
            inkStageId = ink.Id;
            letterStageId = letter.Id;
        });

        var page1 = await SaveDualPageAsync(chapterId, 1);
        var page2 = await SaveDualPageAsync(chapterId, 2);

        // Sinh lưới và giao Trang 1 (Pencil/Ink -> Artist, Lettering -> Letterer); Trang 2 để Unassigned
        (await fx.ProducerClient.PostAsync($"/api/chapters/{chapterId}/task-grid/generate", null))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        var grid = await ApiTestSuiteFixture.ReadJsonAsync<TaskGridDto>(
            await fx.ProducerClient.GetAsync($"/api/chapters/{chapterId}/task-grid"));
        var p1Pencil = grid!.Tasks.Single(t => t.PageId == page1.Id && t.PipelineStageId == pencilStageId);
        var p1Ink = grid.Tasks.Single(t => t.PageId == page1.Id && t.PipelineStageId == inkStageId);
        var p1Letter = grid.Tasks.Single(t => t.PageId == page1.Id && t.PipelineStageId == letterStageId);

        var assignRes = await ApiTestSuiteFixture.PostJsonAsync(
            fx.ProducerClient,
            $"/api/chapters/{chapterId}/task-grid/lots",
            new AssignStageTaskLotsRequest(
            [
                new StageTaskLotRequest(pencilStageId, fx.Artist.Id, [p1Pencil.Id]),
                new StageTaskLotRequest(inkStageId, fx.Artist.Id, [p1Ink.Id]),
                new StageTaskLotRequest(letterStageId, fx.Letterer.Id, [p1Letter.Id])
            ]));
        assignRes.StatusCode.Should().Be(HttpStatusCode.OK);

        static object BalloonPayload() => new
        {
            elementType = "SPEECH_BALLOON",
            x = 20.0,
            y = 20.0,
            width = 200.0,
            height = 100.0,
            zIndex = 1,
            content = "Xin chào",
            assetId = (string?)null
        };

        // 1. Artist chưa bấm Bắt đầu -> 403 chứa 'Bắt đầu'
        var beforeStart = await ApiTestSuiteFixture.PostJsonAsync(fx.ArtistClient, $"/api/pages/{page1.Id}/elements", BalloonPayload());
        beforeStart.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await beforeStart.Content.ReadAsStringAsync()).Should().Contain("Bắt đầu");

        // 2. Artist bấm Bắt đầu Pencil -> được ghi lên canvas trang 1 (202)
        (await fx.ArtistClient.PostAsync($"/api/chapters/{chapterId}/task-grid/tasks/{p1Pencil.Id}/start", null))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        var holderWrite = await ApiTestSuiteFixture.PostJsonAsync(fx.ArtistClient, $"/api/pages/{page1.Id}/elements", BalloonPayload());
        holderWrite.StatusCode.Should().Be(HttpStatusCode.Accepted);

        // 3. Artist2 không giữ ô của trang 1 -> 403 chứa 'người khác'
        var otherUserWrite = await ApiTestSuiteFixture.PostJsonAsync(fx.Artist2Client, $"/api/pages/{page1.Id}/elements", BalloonPayload());
        otherUserWrite.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await otherUserWrite.Content.ReadAsStringAsync()).Should().Contain("người khác");

        // 4. Letterer chưa bấm Bắt đầu Lettering -> 403 chứa 'Bắt đầu'
        var lettererBeforeStart = await ApiTestSuiteFixture.PostJsonAsync(fx.LettererClient, $"/api/pages/{page1.Id}/elements", BalloonPayload());
        lettererBeforeStart.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await lettererBeforeStart.Content.ReadAsStringAsync()).Should().Contain("Bắt đầu");

        // 5. Trang 2 chưa giao ai -> Artist2 bị từ chối 403
        var unassignedWrite = await ApiTestSuiteFixture.PostJsonAsync(fx.Artist2Client, $"/api/pages/{page2.Id}/elements", BalloonPayload());
        unassignedWrite.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }
}
