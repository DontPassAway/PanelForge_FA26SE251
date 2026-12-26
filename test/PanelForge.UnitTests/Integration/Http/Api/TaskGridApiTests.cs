using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Assignments.Models;
using PanelForge.Application.Features.TaskGrid.Models;
using PanelForge.Domain.Entities.Assets;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;

namespace PanelForge.UnitTests.Integration.Http.Api;

[Collection(ApiTestCollection.Name)]
public sealed class TaskGridApiTests(ApiTestSuiteFixture fx)
{
    private sealed record BwGridContext(
        Guid StudioId,
        Guid SeriesId,
        Guid ChapterId,
        Guid PencilStageId,
        Guid InkStageId,
        Guid ToneStageId,
        Guid LetterStageId,
        IReadOnlyList<Guid> PageIds,
        IReadOnlyList<Guid> FirstPanelIds);

    private static byte[] MakePng(byte seed)
    {
        var bytes = new byte[ApiTestSuiteFixture.MinimalPngBytes.Length + 4];
        Buffer.BlockCopy(ApiTestSuiteFixture.MinimalPngBytes, 0, bytes, 0, ApiTestSuiteFixture.MinimalPngBytes.Length);
        bytes[^4] = seed;
        bytes[^3] = (byte)(seed ^ 0x5A);
        bytes[^2] = (byte)(seed + 7);
        bytes[^1] = (byte)(seed + 13);
        return bytes;
    }

    private static string Sha256Hex(byte[] bytes)
        => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    /// <summary>
    /// Dựng pipeline đen trắng 5 công đoạn (KHÔNG dùng Color):
    /// Pencil (Artist, no-gate) → Track A: Ink (Artist, no-gate) → Tone (Artist, gated)
    ///                         → Track B: Lettering (Letterer, no-gate)
    ///                         → Review (Editor, gated, terminal)
    /// </summary>
    private async Task<BwGridContext> SeedBwGridAsync(
        int pageCount = 1,
        bool inProduction = true,
        bool artistCanReachReviewHandlerForBr06 = false,
        bool seedPanels = true,
        bool seedArtworksForAllArtistStages = true,
        bool dualMartenPages = false,
        bool includePublisher = false,
        int panelsPerPage = 1)
    {
        Guid studioId = Guid.Empty, seriesId = Guid.Empty, chapterId = Guid.Empty;
        Guid pencilId = Guid.Empty, inkId = Guid.Empty, toneId = Guid.Empty, letterId = Guid.Empty;
        var pageEntities = new List<Page>();
        var firstPanelIds = new List<Guid>();

        await fx.WithDbAsync(async db =>
        {
            var studio = StudioWorkspace.Create($"Studio TG {Guid.NewGuid():N}", fx.Producer.Id);
            var series = Series.Create(studio.Id, $"Manga BW {Guid.NewGuid():N}", ReadingDirection.RightToLeft);

            db.StudioWorkspaces.Add(studio);
            db.Series.Add(series);

            // Để test BR-06 self-approval qua HTTP filter [RequireWorkspaceRole(Editor, Producer)],
            // cấp WorkspaceRole.Producer + SeriesRole.Artist cho fx.Artist trong Studio cô lập này.
            var artistWsRole = artistCanReachReviewHandlerForBr06 ? WorkspaceRole.Producer : WorkspaceRole.Artist;
            db.WorkspaceMembers.AddRange(
                WorkspaceMember.Create(studio.Id, fx.Producer.Id, WorkspaceRole.Producer),
                WorkspaceMember.Create(studio.Id, fx.Writer.Id, WorkspaceRole.Writer),
                WorkspaceMember.Create(studio.Id, fx.Artist.Id, artistWsRole),
                WorkspaceMember.Create(studio.Id, fx.Artist2.Id, WorkspaceRole.Artist),
                WorkspaceMember.Create(studio.Id, fx.Letterer.Id, WorkspaceRole.Letterer),
                WorkspaceMember.Create(studio.Id, fx.Editor.Id, WorkspaceRole.Editor));
            if (includePublisher)
                db.WorkspaceMembers.Add(WorkspaceMember.Create(studio.Id, fx.Publisher.Id, WorkspaceRole.Publisher));

            db.SeriesMembers.AddRange(
                SeriesMember.Create(series.Id, fx.Producer.Id, WorkspaceRole.Producer),
                SeriesMember.Create(series.Id, fx.Writer.Id, WorkspaceRole.Writer),
                SeriesMember.Create(series.Id, fx.Artist.Id, WorkspaceRole.Artist),
                SeriesMember.Create(series.Id, fx.Artist2.Id, WorkspaceRole.Artist),
                SeriesMember.Create(series.Id, fx.Letterer.Id, WorkspaceRole.Letterer),
                SeriesMember.Create(series.Id, fx.Editor.Id, WorkspaceRole.Editor));

            var pipeline = PipelineDefinition.Create(studio.Id, "Manga BW 5 Stages", seriesId: series.Id);
            var pencil = pipeline.InsertStage("Pencil", "pencil", null, null, WorkspaceRole.Artist, isApprovalGate: false, null);
            var ink = pipeline.InsertStage("Ink", "ink", null, null, WorkspaceRole.Artist, isApprovalGate: false, null);
            ink.SetTrack("A");
            var tone = pipeline.InsertStage("Tone", "tone", null, null, WorkspaceRole.Artist, isApprovalGate: true, null);
            tone.SetTrack("A");
            var letter = pipeline.InsertStage("Lettering", "lettering", null, null, WorkspaceRole.Letterer, isApprovalGate: false, null);
            letter.SetTrack("B");
            pipeline.InsertStage("Review", "review", null, null, WorkspaceRole.Editor, isApprovalGate: true, null);
            pipeline.RebuildDefaultTransitions();
            series.SetPipelineDefinition(pipeline.Id);

            var chapter = Chapter.Create(series.Id, 1, "Chương 1");
            if (inProduction)
            {
                chapter.SubmitScript(fx.Writer.Id);
                chapter.StartProduction(fx.Producer.Id, "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef");
            }

            db.PipelineDefinitions.Add(pipeline);
            db.Chapters.Add(chapter);

            var stageSeed = 0;
            for (var p = 1; p <= pageCount; p++)
            {
                var page = Page.CreateNew(chapter.Id, p, LayoutFormat.StandardPage, 1200, 1800, 300);
                db.Pages.Add(page);
                pageEntities.Add(page);

                if (seedPanels)
                {
                    for (var k = 1; k <= panelsPerPage; k++)
                    {
                        var panel = Panel.Create(page.Id, k, k, $"{{\"x\":{(k - 1) * 500},\"y\":0,\"width\":500,\"height\":800}}");
                        db.Panels.Add(panel);
                        if (k == 1) firstPanelIds.Add(panel.Id);
                    }
                }

                if (seedArtworksForAllArtistStages)
                {
                    foreach (var stId in new[] { pencil.Id, ink.Id, tone.Id })
                    {
                        stageSeed++;
                        var sha = $"{stageSeed:x64}";
                        var asset = Asset.Create(studio.Id, sha, 128, "image/png");
                        db.Assets.Add(asset);
                        db.AssetReferences.Add(AssetReference.Create(
                            asset.Id, studio.Id, chapter.Id, page.Id, stId, 1, "ARTWORK_LAYER", $"p{p}_s{stageSeed}.png", fx.Artist.Id));
                    }
                }
            }

            await db.SaveChangesAsync();

            studioId = studio.Id;
            seriesId = series.Id;
            chapterId = chapter.Id;
            pencilId = pencil.Id;
            inkId = ink.Id;
            toneId = tone.Id;
            letterId = letter.Id;
        });

        if (dualMartenPages)
        {
            using var scope = fx.Factory.Services.CreateScope();
            var pageRepo = scope.ServiceProvider.GetRequiredService<IPageRepository>();
            foreach (var p in pageEntities)
                await pageRepo.SaveAsync(p, CancellationToken.None);
        }

        return new BwGridContext(
            studioId, seriesId, chapterId, pencilId, inkId, toneId, letterId,
            pageEntities.Select(p => p.Id).ToList(), firstPanelIds);
    }

    private async Task<TaskGridDto> GenerateAndAssignAllAsync(BwGridContext ctx)
    {
        (await fx.ProducerClient.PostAsync($"/api/chapters/{ctx.ChapterId}/task-grid/generate", null))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        var grid = await GetGridAsync(ctx.ChapterId);

        var pencilTasks = grid.Tasks.Where(t => t.PipelineStageId == ctx.PencilStageId).Select(t => t.Id).ToList();
        var inkTasks = grid.Tasks.Where(t => t.PipelineStageId == ctx.InkStageId).Select(t => t.Id).ToList();
        var toneTasks = grid.Tasks.Where(t => t.PipelineStageId == ctx.ToneStageId).Select(t => t.Id).ToList();
        var letterTasks = grid.Tasks.Where(t => t.PipelineStageId == ctx.LetterStageId).Select(t => t.Id).ToList();

        var assignRes = await ApiTestSuiteFixture.PostJsonAsync(
            fx.ProducerClient,
            $"/api/chapters/{ctx.ChapterId}/task-grid/lots",
            new AssignStageTaskLotsRequest(
            [
                new StageTaskLotRequest(ctx.PencilStageId, fx.Artist.Id, pencilTasks),
                new StageTaskLotRequest(ctx.InkStageId, fx.Artist.Id, inkTasks),
                new StageTaskLotRequest(ctx.ToneStageId, fx.Artist.Id, toneTasks),
                new StageTaskLotRequest(ctx.LetterStageId, fx.Letterer.Id, letterTasks)
            ]));
        assignRes.StatusCode.Should().Be(HttpStatusCode.OK);
        return await GetGridAsync(ctx.ChapterId);
    }

    private async Task<TaskGridDto> GetGridAsync(Guid chapterId)
    {
        var res = await fx.ProducerClient.GetAsync($"/api/chapters/{chapterId}/task-grid");
        res.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await ApiTestSuiteFixture.ReadJsonAsync<TaskGridDto>(res))!;
    }

    private async Task StartAndSubmitAsync(HttpClient client, Guid chapterId, Guid taskId)
    {
        (await client.PostAsync($"/api/chapters/{chapterId}/task-grid/tasks/{taskId}/start", null))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await ApiTestSuiteFixture.PostJsonAsync(client, $"/api/chapters/{chapterId}/task-grid/tasks/submit", new SubmitStageTasksRequest([taskId])))
            .StatusCode.Should().Be(HttpStatusCode.OK);
    }

    private async Task UploadNewArtworkAsync(HttpClient client, Guid chapterId, Guid pageId, Guid stageId, byte seed)
    {
        var png = MakePng(seed);
        using var form = new MultipartFormDataContent();
        var content = new ByteArrayContent(png);
        content.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(content, "file", $"art_{seed}.png");
        form.Add(new StringContent(stageId.ToString()), "stageId");
        form.Add(new StringContent(Sha256Hex(png)), "clientSha256");
        form.Add(new StringContent("ARTWORK_LAYER"), "layerType");

        var res = await client.PostAsync($"/api/chapters/{chapterId}/pages/{pageId}/artwork", form);
        res.StatusCode.Should().Be(HttpStatusCode.Created);
    }

    /// <summary>Duyệt phải gửi kèm lần nộp mới nhất của ô (bản Editor đang xem).</summary>
    private static async Task<ApproveStageTaskRequest> ApproveLatestAsync(ApiTestSuiteFixture fx, Guid taskId) =>
        new(await fx.WithDbAsync(db => db.StageTasks.AsNoTracking()
            .Where(t => t.Id == taskId).Select(t => t.CurrentSubmissionId ?? Guid.Empty).SingleAsync()));

    private static StageTaskDto Cell(TaskGridDto grid, Guid pageId, Guid stageId)
        => grid.Tasks.Single(t => t.PageId == pageId && t.PipelineStageId == stageId);

    [Fact]
    public async Task TC_F06_06_AssignLotsBeforeGate1_Returns409_EvenOnDryRun_AndChangesNothing()
    {
        var ctx = await SeedBwGridAsync(pageCount: 1, inProduction: false);
        (await fx.ProducerClient.PostAsync($"/api/chapters/{ctx.ChapterId}/task-grid/generate", null))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        var grid = await GetGridAsync(ctx.ChapterId);
        var pencilCell = Cell(grid, ctx.PageIds[0], ctx.PencilStageId);

        var lotReq = new StageTaskLotRequest(ctx.PencilStageId, fx.Artist.Id, [pencilCell.Id]);

        var dryRunRes = await ApiTestSuiteFixture.PostJsonAsync(
            fx.ProducerClient,
            $"/api/chapters/{ctx.ChapterId}/task-grid/lots",
            new AssignStageTaskLotsRequest([lotReq], DryRun: true));
        dryRunRes.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await dryRunRes.Content.ReadAsStringAsync()).Should().Contain("chưa bắt đầu sản xuất");

        var realRes = await ApiTestSuiteFixture.PostJsonAsync(
            fx.ProducerClient,
            $"/api/chapters/{ctx.ChapterId}/task-grid/lots",
            new AssignStageTaskLotsRequest([lotReq], DryRun: false));
        realRes.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await realRes.Content.ReadAsStringAsync()).Should().Contain("chưa bắt đầu sản xuất");

        var (lotCount, statuses) = await fx.WithDbAsync(async db => (
            await db.StageTaskLots.CountAsync(l => l.ChapterId == ctx.ChapterId),
            await db.StageTasks.AsNoTracking().Where(t => t.ChapterId == ctx.ChapterId).Select(t => t.Status).ToListAsync()));
        lotCount.Should().Be(0);
        statuses.Should().OnlyContain(s => s == StageTaskStatus.Unassigned);
    }

    [Fact]
    public async Task TC_F06_07_NonProducerOnProducerOnlyTaskGridGenerate_Returns403_AndCreatesNoCells()
    {
        var ctx = await SeedBwGridAsync(pageCount: 1, inProduction: true, includePublisher: true);

        var response = await fx.PublisherClient.PostAsync($"/api/chapters/{ctx.ChapterId}/task-grid/generate", null);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var cellCount = await fx.WithDbAsync(db => db.StageTasks.CountAsync(t => t.ChapterId == ctx.ChapterId));
        cellCount.Should().Be(0);
    }

    [Fact]
    public async Task TC_F07_06_StartStageBeforePrerequisiteApproved_Returns409_PencilOpensInkAndLettering_ToneWaitsForInk()
    {
        var ctx = await SeedBwGridAsync(pageCount: 1);
        var grid = await GenerateAndAssignAllAsync(ctx);
        var p1 = ctx.PageIds[0];
        var pencil = Cell(grid, p1, ctx.PencilStageId);
        var ink = Cell(grid, p1, ctx.InkStageId);
        var tone = Cell(grid, p1, ctx.ToneStageId);
        var letter = Cell(grid, p1, ctx.LetterStageId);

        // Step 1: Chưa duyệt Pencil -> Ink và Lettering trả 409
        (await fx.ArtistClient.PostAsync($"/api/chapters/{ctx.ChapterId}/task-grid/tasks/{ink.Id}/start", null))
            .StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await fx.LettererClient.PostAsync($"/api/chapters/{ctx.ChapterId}/task-grid/tasks/{letter.Id}/start", null))
            .StatusCode.Should().Be(HttpStatusCode.Conflict);

        // Step 2: Pencil start & submit -> tự duyệt (Approved)
        (await fx.ArtistClient.PostAsync($"/api/chapters/{ctx.ChapterId}/task-grid/tasks/{pencil.Id}/start", null))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        var pencilSub = await ApiTestSuiteFixture.PostJsonAsync(
            fx.ArtistClient, $"/api/chapters/{ctx.ChapterId}/task-grid/tasks/submit", new SubmitStageTasksRequest([pencil.Id]));
        pencilSub.StatusCode.Should().Be(HttpStatusCode.OK);
        (await ApiTestSuiteFixture.ReadJsonAsync<List<StageTaskDto>>(pencilSub))!
            .Single().Status.Should().Be(StageTaskStatus.Approved);

        // Step 3: Ink và Lettering chạy song song; Tone vẫn bị chặn 409 vì Ink chưa duyệt
        (await fx.ArtistClient.PostAsync($"/api/chapters/{ctx.ChapterId}/task-grid/tasks/{ink.Id}/start", null))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await fx.LettererClient.PostAsync($"/api/chapters/{ctx.ChapterId}/task-grid/tasks/{letter.Id}/start", null))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await fx.ArtistClient.PostAsync($"/api/chapters/{ctx.ChapterId}/task-grid/tasks/{tone.Id}/start", null))
            .StatusCode.Should().Be(HttpStatusCode.Conflict);

        // Step 4: Nộp Ink -> duyệt -> Tone bắt đầu được (200)
        (await ApiTestSuiteFixture.PostJsonAsync(
                fx.ArtistClient, $"/api/chapters/{ctx.ChapterId}/task-grid/tasks/submit", new SubmitStageTasksRequest([ink.Id])))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        var toneStart = await fx.ArtistClient.PostAsync($"/api/chapters/{ctx.ChapterId}/task-grid/tasks/{tone.Id}/start", null);
        toneStart.StatusCode.Should().Be(HttpStatusCode.OK);
        (await ApiTestSuiteFixture.ReadJsonAsync<StageTaskDto>(toneStart))!.Status.Should().Be(StageTaskStatus.InProgress);
    }

    [Fact]
    public async Task TC_F07_07_NonHolderStartOrSubmitCell_Returns403()
    {
        var ctx = await SeedBwGridAsync(pageCount: 1);
        var grid = await GenerateAndAssignAllAsync(ctx);
        var pencil = Cell(grid, ctx.PageIds[0], ctx.PencilStageId);

        // Step 1: Letterer thử start ô Pencil của Artist -> 403
        (await fx.LettererClient.PostAsync($"/api/chapters/{ctx.ChapterId}/task-grid/tasks/{pencil.Id}/start", null))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // Step 2: Artist start thành công
        (await fx.ArtistClient.PostAsync($"/api/chapters/{ctx.ChapterId}/task-grid/tasks/{pencil.Id}/start", null))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        // Step 3: Letterer thử submit ô Pencil của Artist -> 403; ô vẫn InProgress
        (await ApiTestSuiteFixture.PostJsonAsync(
                fx.LettererClient, $"/api/chapters/{ctx.ChapterId}/task-grid/tasks/submit", new SubmitStageTasksRequest([pencil.Id])))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var status = await fx.WithDbAsync(db =>
            db.StageTasks.AsNoTracking().Where(t => t.Id == pencil.Id).Select(t => t.Status).SingleAsync());
        status.Should().Be(StageTaskStatus.InProgress);
    }

    [Fact]
    public async Task TC_F10_06_SelfApproveReturns403_Gate2WaitsForLettering_EditorApprovesAndCompletesLot()
    {
        var ctx = await SeedBwGridAsync(pageCount: 1, artistCanReachReviewHandlerForBr06: true);
        var grid = await GenerateAndAssignAllAsync(ctx);
        var p1 = ctx.PageIds[0];
        var pencil = Cell(grid, p1, ctx.PencilStageId);
        var ink = Cell(grid, p1, ctx.InkStageId);
        var tone = Cell(grid, p1, ctx.ToneStageId);
        var letter = Cell(grid, p1, ctx.LetterStageId);

        await StartAndSubmitAsync(fx.ArtistClient, ctx.ChapterId, pencil.Id);
        await StartAndSubmitAsync(fx.ArtistClient, ctx.ChapterId, ink.Id);
        await StartAndSubmitAsync(fx.ArtistClient, ctx.ChapterId, tone.Id); // Tone -> Submitted; Lettering chưa nộp

        // Step 1: Artist tự duyệt ô mình nộp -> 403 (BR-06), ô vẫn Submitted
        var selfApprove = await ApiTestSuiteFixture.PostJsonAsync(
            fx.ArtistClient, $"/api/chapters/{ctx.ChapterId}/task-grid/tasks/{tone.Id}/approve", await ApproveLatestAsync(fx, tone.Id));
        selfApprove.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await selfApprove.Content.ReadAsStringAsync()).Should().Contain("không tự duyệt được");

        // Step 2: Editor duyệt khi Lettering chưa nộp -> 409 nhắc tên Lettering, ô vẫn Submitted
        var beforeLettering = await ApiTestSuiteFixture.PostJsonAsync(
            fx.EditorClient, $"/api/chapters/{ctx.ChapterId}/task-grid/tasks/{tone.Id}/approve", await ApproveLatestAsync(fx, tone.Id));
        beforeLettering.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await beforeLettering.Content.ReadAsStringAsync()).Should().Contain("Lettering");

        var stillSubmitted = await fx.WithDbAsync(db =>
            db.StageTasks.AsNoTracking().Where(t => t.Id == tone.Id).Select(t => t.Status).SingleAsync());
        stillSubmitted.Should().Be(StageTaskStatus.Submitted);

        // Step 3: Letterer nộp Lettering
        await StartAndSubmitAsync(fx.LettererClient, ctx.ChapterId, letter.Id);

        // Step 4: Editor duyệt -> 200 Approved và Lot hoàn tất (Completed)
        var editorApprove = await ApiTestSuiteFixture.PostJsonAsync(
            fx.EditorClient, $"/api/chapters/{ctx.ChapterId}/task-grid/tasks/{tone.Id}/approve", await ApproveLatestAsync(fx, tone.Id));
        editorApprove.StatusCode.Should().Be(HttpStatusCode.OK);

        var afterGrid = await GetGridAsync(ctx.ChapterId);
        Cell(afterGrid, p1, ctx.ToneStageId).Status.Should().Be(StageTaskStatus.Approved);
        afterGrid.Lots.Single(l => l.PipelineStageId == ctx.ToneStageId).Status.Should().Be(StageTaskLotStatus.Completed);
    }

    [Fact]
    public async Task TC_F10_07_UserWithoutRequiredWorkspaceRole_RefusedByRoleFilterOnApprove()
    {
        var ctx = await SeedBwGridAsync(pageCount: 1, artistCanReachReviewHandlerForBr06: false);
        var grid = await GenerateAndAssignAllAsync(ctx);
        var p1 = ctx.PageIds[0];

        await StartAndSubmitAsync(fx.ArtistClient, ctx.ChapterId, Cell(grid, p1, ctx.PencilStageId).Id);
        await StartAndSubmitAsync(fx.ArtistClient, ctx.ChapterId, Cell(grid, p1, ctx.InkStageId).Id);
        await StartAndSubmitAsync(fx.LettererClient, ctx.ChapterId, Cell(grid, p1, ctx.LetterStageId).Id);
        var tone = Cell(grid, p1, ctx.ToneStageId);
        await StartAndSubmitAsync(fx.ArtistClient, ctx.ChapterId, tone.Id);

        // Letterer không có vai Editor/Producer -> RequireWorkspaceRoleFilter chặn 403
        var res = await ApiTestSuiteFixture.PostJsonAsync(
            fx.LettererClient, $"/api/chapters/{ctx.ChapterId}/task-grid/tasks/{tone.Id}/approve", await ApproveLatestAsync(fx, tone.Id));
        res.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var status = await fx.WithDbAsync(db =>
            db.StageTasks.AsNoTracking().Where(t => t.Id == tone.Id).Select(t => t.Status).SingleAsync());
        status.Should().Be(StageTaskStatus.Submitted);
    }

    [Fact]
    public async Task TC_F11_06_ReopenWithRegionOutsidePage_Returns400_AndCreatesNoChangeRequest()
    {
        var ctx = await SeedBwGridAsync(pageCount: 1);
        var grid = await GenerateAndAssignAllAsync(ctx);
        var p1 = ctx.PageIds[0];
        var pencil = Cell(grid, p1, ctx.PencilStageId);
        var ink = Cell(grid, p1, ctx.InkStageId);
        var letter = Cell(grid, p1, ctx.LetterStageId);

        await StartAndSubmitAsync(fx.ArtistClient, ctx.ChapterId, pencil.Id);
        (await fx.ArtistClient.PostAsync($"/api/chapters/{ctx.ChapterId}/task-grid/tasks/{ink.Id}/start", null))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await fx.LettererClient.PostAsync($"/api/chapters/{ctx.ChapterId}/task-grid/tasks/{letter.Id}/start", null))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        var response = await ApiTestSuiteFixture.PostJsonAsync(
            fx.EditorClient,
            $"/api/chapters/{ctx.ChapterId}/task-grid/tasks/{pencil.Id}/reopen",
            new ReopenStageTaskRequest(
                "Sửa bố cục",
                Items:
                [
                    new StageTaskChangeItemRequest(
                        ctx.FirstPanelIds[0],
                        ChangeRequestLayer.Artwork,
                        "Vùng đánh dấu vượt khung",
                        new RegionCoordinateDto(0.5, 0.5, 1.4, 0.2))
                ]));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var (pencilStatus, crCount) = await fx.WithDbAsync(async db => (
            await db.StageTasks.AsNoTracking().Where(t => t.Id == pencil.Id).Select(t => t.Status).SingleAsync(),
            await db.ChangeRequests.CountAsync(cr => cr.ChapterId == ctx.ChapterId)));
        pencilStatus.Should().Be(StageTaskStatus.Approved);
        crCount.Should().Be(0);
    }

    [Fact]
    public async Task TC_F11_07_NonHolderObjectToChangeRequest_Returns403_AndKeepsDisputeUnchanged()
    {
        var ctx = await SeedBwGridAsync(pageCount: 1);
        var grid = await GenerateAndAssignAllAsync(ctx);
        var pencil = Cell(grid, ctx.PageIds[0], ctx.PencilStageId);

        var crId = await fx.WithDbAsync(async db =>
        {
            var cr = ChangeRequest.CreateForStageTask(
                pencil.Id, ctx.ChapterId, fx.Artist.Id, fx.Editor.Id, "Sửa tỷ lệ khung 1");
            db.ChangeRequests.Add(cr);
            await db.SaveChangesAsync();
            return cr.Id;
        });

        // Artist2 không phải người chịu trách nhiệm -> 403
        var response = await ApiTestSuiteFixture.PostJsonAsync(
            fx.Artist2Client,
            $"/api/chapters/{ctx.ChapterId}/change-requests/{crId}/object",
            new { reason = "Tôi không phải người vẽ ô này" });

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var crAfter = await fx.WithDbAsync(db => db.ChangeRequests.AsNoTracking().SingleAsync(c => c.Id == crId));
        crAfter.ObjectedAt.Should().BeNull();
        crAfter.DisputeRound.Should().Be(0);
    }

    [Fact]
    public async Task TC_TR10_CellMovesAssignedToInProgress_OnlyAfterPrerequisiteApproved()
    {
        var ctx = await SeedBwGridAsync(pageCount: 1);
        var grid = await GenerateAndAssignAllAsync(ctx);
        var p1 = ctx.PageIds[0];
        var pencil = Cell(grid, p1, ctx.PencilStageId);
        var ink = Cell(grid, p1, ctx.InkStageId);
        var tone = Cell(grid, p1, ctx.ToneStageId);
        var letter = Cell(grid, p1, ctx.LetterStageId);

        // Step 1: Ink & Lettering trước khi Pencil duyệt -> 409
        (await fx.ArtistClient.PostAsync($"/api/chapters/{ctx.ChapterId}/task-grid/tasks/{ink.Id}/start", null))
            .StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await fx.LettererClient.PostAsync($"/api/chapters/{ctx.ChapterId}/task-grid/tasks/{letter.Id}/start", null))
            .StatusCode.Should().Be(HttpStatusCode.Conflict);

        // Step 2: Start + submit Pencil -> Approved
        await StartAndSubmitAsync(fx.ArtistClient, ctx.ChapterId, pencil.Id);

        // Step 3: Start Ink & Lettering -> InProgress
        (await fx.ArtistClient.PostAsync($"/api/chapters/{ctx.ChapterId}/task-grid/tasks/{ink.Id}/start", null))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await fx.LettererClient.PostAsync($"/api/chapters/{ctx.ChapterId}/task-grid/tasks/{letter.Id}/start", null))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        // Step 4: Start Tone trước khi Ink duyệt -> 409
        (await fx.ArtistClient.PostAsync($"/api/chapters/{ctx.ChapterId}/task-grid/tasks/{tone.Id}/start", null))
            .StatusCode.Should().Be(HttpStatusCode.Conflict);

        // Step 5: Submit Ink -> Start Tone thành công (InProgress)
        (await ApiTestSuiteFixture.PostJsonAsync(
                fx.ArtistClient, $"/api/chapters/{ctx.ChapterId}/task-grid/tasks/submit", new SubmitStageTasksRequest([ink.Id])))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        var toneRes = await fx.ArtistClient.PostAsync($"/api/chapters/{ctx.ChapterId}/task-grid/tasks/{tone.Id}/start", null);
        toneRes.StatusCode.Should().Be(HttpStatusCode.OK);

        var statuses = await fx.WithDbAsync(db =>
            db.StageTasks.AsNoTracking()
                .Where(t => t.Id == ink.Id || t.Id == letter.Id || t.Id == tone.Id)
                .ToDictionaryAsync(t => t.Id, t => t.Status));
        statuses[ink.Id].Should().Be(StageTaskStatus.Approved);
        statuses[letter.Id].Should().Be(StageTaskStatus.InProgress);
        statuses[tone.Id].Should().Be(StageTaskStatus.InProgress);
    }

    [Fact]
    public async Task TC_TR11_SubmitGatedCell_MovesToSubmitted_SnapshotsScriptAndCanvas_AndNotifiesEditor()
    {
        var ctx = await SeedBwGridAsync(pageCount: 2, dualMartenPages: true);
        var grid = await GenerateAndAssignAllAsync(ctx);
        var p1 = ctx.PageIds[0];
        var p2 = ctx.PageIds[1];

        var scriptVersionId = await fx.WithDbAsync(async db =>
        {
            var sv = ScriptVersion.Create(ctx.ChapterId, 1, "v1", fx.Producer.Id, new string('a', 64), "[]", 0);
            db.ScriptVersions.Add(sv);
            await db.SaveChangesAsync();
            return sv.Id;
        });

        // Start Pencil, thêm 1 element lên canvas Trang 1 để Marten stream có version >= 1, rồi nộp Pencil & Ink
        var p1Pencil = Cell(grid, p1, ctx.PencilStageId);
        (await fx.ArtistClient.PostAsync($"/api/chapters/{ctx.ChapterId}/task-grid/tasks/{p1Pencil.Id}/start", null))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await ApiTestSuiteFixture.PostJsonAsync(
                fx.ArtistClient,
                $"/api/pages/{p1}/elements",
                new { elementType = "SPEECH_BALLOON", x = 10.0, y = 10.0, width = 120.0, height = 80.0, zIndex = 1, content = "Lời thoại", assetId = (string?)null }))
            .StatusCode.Should().Be(HttpStatusCode.Accepted);
        (await ApiTestSuiteFixture.PostJsonAsync(
                fx.ArtistClient, $"/api/chapters/{ctx.ChapterId}/task-grid/tasks/submit", new SubmitStageTasksRequest([p1Pencil.Id])))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        await StartAndSubmitAsync(fx.ArtistClient, ctx.ChapterId, Cell(grid, p1, ctx.InkStageId).Id);

        // Pencil & Ink không gửi thông báo duyệt
        var notifsBeforeGated = await fx.WithDbAsync(db =>
            db.Notifications.CountAsync(n => n.ChapterId == ctx.ChapterId && n.Type == NotificationType.AssignmentSubmitted));
        notifsBeforeGated.Should().Be(0);

        // Nộp Tone (gated) -> Submitted + ghi snapshot scriptVersion + canvasVersions + 1 notification cho Editor
        var tone = Cell(grid, p1, ctx.ToneStageId);
        await StartAndSubmitAsync(fx.ArtistClient, ctx.ChapterId, tone.Id);

        var subsRes = await fx.EditorClient.GetAsync($"/api/chapters/{ctx.ChapterId}/task-grid/tasks/{tone.Id}/submissions");
        subsRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var sub = (await ApiTestSuiteFixture.ReadJsonAsync<List<StageTaskSubmissionDto>>(subsRes))!.Should().ContainSingle().Subject;
        sub.Status.Should().Be("Pending");
        sub.ScriptVersionId.Should().Be(scriptVersionId);
        sub.CanvasVersionsJson.Should().Contain(p1.ToString());
        sub.CanvasVersionsJson.Should().NotContain(p2.ToString());

        var editorNotifs = await fx.WithDbAsync(db =>
            db.Notifications.AsNoTracking()
                .Where(n => n.ChapterId == ctx.ChapterId && n.Type == NotificationType.AssignmentSubmitted && n.UserId == fx.Editor.Id)
                .ToListAsync());
        editorNotifs.Should().ContainSingle();
    }

    [Fact]
    public async Task TC_TR12_ClaimReviewMovesSubmittedToUnderReview_AndReleaseReturnsToSubmitted()
    {
        var ctx = await SeedBwGridAsync(pageCount: 1, artistCanReachReviewHandlerForBr06: true);
        var grid = await GenerateAndAssignAllAsync(ctx);
        var p1 = ctx.PageIds[0];

        await StartAndSubmitAsync(fx.ArtistClient, ctx.ChapterId, Cell(grid, p1, ctx.PencilStageId).Id);
        await StartAndSubmitAsync(fx.ArtistClient, ctx.ChapterId, Cell(grid, p1, ctx.InkStageId).Id);
        var tone = Cell(grid, p1, ctx.ToneStageId);
        await StartAndSubmitAsync(fx.ArtistClient, ctx.ChapterId, tone.Id);

        // Step 4: Artist tự nhận duyệt ô mình nộp -> 403
        (await fx.ArtistClient.PostAsync($"/api/chapters/{ctx.ChapterId}/task-grid/tasks/{tone.Id}/open-review", null))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // Step 5: Editor nhận duyệt -> UnderReview
        var openRes = await fx.EditorClient.PostAsync($"/api/chapters/{ctx.ChapterId}/task-grid/tasks/{tone.Id}/open-review", null);
        openRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var opened = await ApiTestSuiteFixture.ReadJsonAsync<StageTaskDto>(openRes);
        opened!.Status.Should().Be(StageTaskStatus.UnderReview);
        opened.ReviewerUserId.Should().Be(fx.Editor.Id);

        // Step 6: Artist rút bài khi đang UnderReview -> 409
        (await fx.ArtistClient.PostAsync($"/api/chapters/{ctx.ChapterId}/task-grid/tasks/{tone.Id}/withdraw", null))
            .StatusCode.Should().Be(HttpStatusCode.Conflict);

        // Step 7: Editor nhả duyệt -> quay về Submitted
        var releaseRes = await fx.EditorClient.PostAsync($"/api/chapters/{ctx.ChapterId}/task-grid/tasks/{tone.Id}/release-review", null);
        releaseRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var released = await ApiTestSuiteFixture.ReadJsonAsync<StageTaskDto>(releaseRes);
        released!.Status.Should().Be(StageTaskStatus.Submitted);
        released.ReviewerUserId.Should().BeNull();

        var dbStatus = await fx.WithDbAsync(db =>
            db.StageTasks.AsNoTracking().Where(t => t.Id == tone.Id).Select(t => t.Status).SingleAsync());
        dbStatus.Should().Be(StageTaskStatus.Submitted);
    }

    [Fact]
    public async Task TC_TR13_EditorApprovesBatch_MovesCellsAndSubmissionsToApproved_AndSendsGroupedNotification()
    {
        var ctx = await SeedBwGridAsync(pageCount: 2);
        var grid = await GenerateAndAssignAllAsync(ctx);
        var p1 = ctx.PageIds[0];
        var p2 = ctx.PageIds[1];

        foreach (var p in new[] { p1, p2 })
        {
            await StartAndSubmitAsync(fx.ArtistClient, ctx.ChapterId, Cell(grid, p, ctx.PencilStageId).Id);
            await StartAndSubmitAsync(fx.ArtistClient, ctx.ChapterId, Cell(grid, p, ctx.InkStageId).Id);
            await StartAndSubmitAsync(fx.LettererClient, ctx.ChapterId, Cell(grid, p, ctx.LetterStageId).Id);
            await StartAndSubmitAsync(fx.ArtistClient, ctx.ChapterId, Cell(grid, p, ctx.ToneStageId).Id);
        }

        var tone1 = Cell(grid, p1, ctx.ToneStageId).Id;
        var tone2 = Cell(grid, p2, ctx.ToneStageId).Id;

        var approveRes = await ApiTestSuiteFixture.PostJsonAsync(
            fx.EditorClient,
            $"/api/chapters/{ctx.ChapterId}/task-grid/tasks/approve",
            new ApproveStageTasksRequest([tone1, tone2]));
        approveRes.StatusCode.Should().Be(HttpStatusCode.OK);

        var (taskStatuses, subStatuses, approvedNotifs) = await fx.WithDbAsync(async db => (
            await db.StageTasks.AsNoTracking().Where(t => t.Id == tone1 || t.Id == tone2).Select(t => t.Status).ToListAsync(),
            await db.StageTaskSubmissions.AsNoTracking().Where(s => s.StageTaskId == tone1 || s.StageTaskId == tone2).Select(s => s.Status).ToListAsync(),
            await db.Notifications.AsNoTracking()
                .Where(n => n.ChapterId == ctx.ChapterId && n.Type == NotificationType.AssignmentApproved && n.UserId == fx.Artist.Id)
                .ToListAsync()));

        taskStatuses.Should().OnlyContain(s => s == StageTaskStatus.Approved);
        subStatuses.Should().OnlyContain(s => s == SubmissionStatus.Approved);
        approvedNotifs.Should().ContainSingle().Which.Message.Should().Contain("2 trang Tone đã duyệt");
    }

    [Fact]
    public async Task TC_TR14_RequestChangesFromUnderReviewWithOutdatedInput_ClearsOutdatedSoRestartSucceeds()
    {
        var ctx = await SeedBwGridAsync(pageCount: 1);
        var grid = await GenerateAndAssignAllAsync(ctx);
        var p1 = ctx.PageIds[0];
        var ink = Cell(grid, p1, ctx.InkStageId);
        var tone = Cell(grid, p1, ctx.ToneStageId);

        await StartAndSubmitAsync(fx.ArtistClient, ctx.ChapterId, Cell(grid, p1, ctx.PencilStageId).Id);
        await StartAndSubmitAsync(fx.ArtistClient, ctx.ChapterId, ink.Id);
        await StartAndSubmitAsync(fx.ArtistClient, ctx.ChapterId, tone.Id);

        // Editor mở duyệt Tone -> UnderReview
        (await fx.EditorClient.PostAsync($"/api/chapters/{ctx.ChapterId}/task-grid/tasks/{tone.Id}/open-review", null))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        // Producer mở lại Ink -> gắn cờ IsInputOutdated cho Tone đang UnderReview; Artist sửa & nộp lại Ink
        (await ApiTestSuiteFixture.PostJsonAsync(
                fx.ProducerClient, $"/api/chapters/{ctx.ChapterId}/task-grid/tasks/{ink.Id}/reopen", new ReopenStageTaskRequest("Sửa lại nét Ink")))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        await StartAndSubmitAsync(fx.ArtistClient, ctx.ChapterId, ink.Id);

        var outdatedBefore = await fx.WithDbAsync(db =>
            db.StageTasks.AsNoTracking().Where(t => t.Id == tone.Id).Select(t => t.IsInputOutdated).SingleAsync());
        outdatedBefore.Should().BeTrue();

        // Editor trả bài (UnderReview -> ReworkRequired) -> xóa cờ outdated
        var rcRes = await ApiTestSuiteFixture.PostJsonAsync(
            fx.EditorClient,
            $"/api/chapters/{ctx.ChapterId}/task-grid/tasks/{tone.Id}/request-changes",
            new RequestStageTaskChangesRequest([new StageTaskChangeItemRequest(ctx.FirstPanelIds[0], ChangeRequestLayer.Artwork, "Cập nhật lại theo nét Ink mới")]));
        rcRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var returned = await ApiTestSuiteFixture.ReadJsonAsync<StageTaskDto>(rcRes);
        returned!.Status.Should().Be(StageTaskStatus.ReworkRequired);
        returned.IsInputOutdated.Should().BeFalse();

        // Artist bấm Bắt đầu lại -> 200 InProgress
        var restartRes = await fx.ArtistClient.PostAsync($"/api/chapters/{ctx.ChapterId}/task-grid/tasks/{tone.Id}/start", null);
        restartRes.StatusCode.Should().Be(HttpStatusCode.OK);
        (await ApiTestSuiteFixture.ReadJsonAsync<StageTaskDto>(restartRes))!.Status.Should().Be(StageTaskStatus.InProgress);
    }

    [Fact]
    public async Task TC_TR15_RequestChangesSelf403_EditorReturnsToRework_HolderRestarts_BlankComment400()
    {
        var ctx = await SeedBwGridAsync(pageCount: 1, artistCanReachReviewHandlerForBr06: true);
        var grid = await GenerateAndAssignAllAsync(ctx);
        var p1 = ctx.PageIds[0];
        var tone = Cell(grid, p1, ctx.ToneStageId);

        await StartAndSubmitAsync(fx.ArtistClient, ctx.ChapterId, Cell(grid, p1, ctx.PencilStageId).Id);
        await StartAndSubmitAsync(fx.ArtistClient, ctx.ChapterId, Cell(grid, p1, ctx.InkStageId).Id);
        await StartAndSubmitAsync(fx.ArtistClient, ctx.ChapterId, tone.Id);

        // Step 1: Artist tự trả bài ô mình nộp -> 403
        (await ApiTestSuiteFixture.PostJsonAsync(
                fx.ArtistClient,
                $"/api/chapters/{ctx.ChapterId}/task-grid/tasks/{tone.Id}/request-changes",
                new RequestStageTaskChangesRequest([new StageTaskChangeItemRequest(ctx.FirstPanelIds[0], ChangeRequestLayer.Artwork, "Tự trả")])))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // Step 2: Editor trả bài -> ReworkRequired
        var rcRes = await ApiTestSuiteFixture.PostJsonAsync(
            fx.EditorClient,
            $"/api/chapters/{ctx.ChapterId}/task-grid/tasks/{tone.Id}/request-changes",
            new RequestStageTaskChangesRequest([new StageTaskChangeItemRequest(ctx.FirstPanelIds[0], ChangeRequestLayer.Artwork, "Đổ bóng chưa đều")]));
        rcRes.StatusCode.Should().Be(HttpStatusCode.OK);
        (await ApiTestSuiteFixture.ReadJsonAsync<StageTaskDto>(rcRes))!.Status.Should().Be(StageTaskStatus.ReworkRequired);

        // Step 3: Artist restart -> InProgress
        var startRes = await fx.ArtistClient.PostAsync($"/api/chapters/{ctx.ChapterId}/task-grid/tasks/{tone.Id}/start", null);
        startRes.StatusCode.Should().Be(HttpStatusCode.OK);
        (await ApiTestSuiteFixture.ReadJsonAsync<StageTaskDto>(startRes))!.Status.Should().Be(StageTaskStatus.InProgress);

        // Step 4: Submission attempt 1 Rejected kèm comment
        var subs = await ApiTestSuiteFixture.ReadJsonAsync<List<StageTaskSubmissionDto>>(
            await fx.EditorClient.GetAsync($"/api/chapters/{ctx.ChapterId}/task-grid/tasks/{tone.Id}/submissions"));
        var attempt1 = subs!.Single(s => s.AttemptNumber == 1);
        attempt1.Status.Should().Be("Rejected");
        attempt1.DecisionComment.Should().Contain("Đổ bóng chưa đều");

        // Step 5: Comment trắng -> 400 Validation
        var blankRes = await ApiTestSuiteFixture.PostJsonAsync(
            fx.EditorClient,
            $"/api/chapters/{ctx.ChapterId}/task-grid/tasks/{tone.Id}/request-changes",
            new RequestStageTaskChangesRequest([new StageTaskChangeItemRequest(ctx.FirstPanelIds[0], ChangeRequestLayer.Artwork, "   ")]));
        blankRes.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task TC_TR16_BatchApproveSelfApproval403ListingPages_AndMixedBatch409AllOrNothing()
    {
        var ctx = await SeedBwGridAsync(pageCount: 2, artistCanReachReviewHandlerForBr06: true);
        var grid = await GenerateAndAssignAllAsync(ctx);
        var p1 = ctx.PageIds[0];
        var p2 = ctx.PageIds[1];

        foreach (var p in new[] { p1, p2 })
        {
            await StartAndSubmitAsync(fx.ArtistClient, ctx.ChapterId, Cell(grid, p, ctx.PencilStageId).Id);
            await StartAndSubmitAsync(fx.ArtistClient, ctx.ChapterId, Cell(grid, p, ctx.InkStageId).Id);
            await StartAndSubmitAsync(fx.LettererClient, ctx.ChapterId, Cell(grid, p, ctx.LetterStageId).Id);
            await StartAndSubmitAsync(fx.ArtistClient, ctx.ChapterId, Cell(grid, p, ctx.ToneStageId).Id);
        }

        var tone1 = Cell(grid, p1, ctx.ToneStageId).Id;
        var tone2 = Cell(grid, p2, ctx.ToneStageId).Id;

        // Step 1: Artist tự duyệt lô 2 trang -> 403 liệt kê cả 'Trang 1' và 'Trang 2'
        var selfBatch = await ApiTestSuiteFixture.PostJsonAsync(
            fx.ArtistClient, $"/api/chapters/{ctx.ChapterId}/task-grid/tasks/approve", new ApproveStageTasksRequest([tone1, tone2]));
        selfBatch.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var selfBody = await selfBatch.Content.ReadAsStringAsync();
        selfBody.Should().Contain("Trang 1").And.Contain("Trang 2");

        // Step 2: Editor duyệt riêng Trang 2
        (await ApiTestSuiteFixture.PostJsonAsync(
                fx.EditorClient, $"/api/chapters/{ctx.ChapterId}/task-grid/tasks/{tone2}/approve", await ApproveLatestAsync(fx, tone2)))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        // Step 3: Editor duyệt lô gồm Trang 1 + Trang 2 (đã duyệt) -> 409 nhắc 'Trang 2', Trang 1 giữ nguyên Submitted
        var mixedBatch = await ApiTestSuiteFixture.PostJsonAsync(
            fx.EditorClient, $"/api/chapters/{ctx.ChapterId}/task-grid/tasks/approve", new ApproveStageTasksRequest([tone1, tone2]));
        mixedBatch.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await mixedBatch.Content.ReadAsStringAsync()).Should().Contain("Trang 2");

        var tone1Status = await fx.WithDbAsync(db =>
            db.StageTasks.AsNoTracking().Where(t => t.Id == tone1).Select(t => t.Status).SingleAsync());
        tone1Status.Should().Be(StageTaskStatus.Submitted);
    }

    [Fact]
    public async Task TC_TR17_ChangeRequestsMoveOpenToResolved_WhenHolderResubmitsCell()
    {
        var ctx = await SeedBwGridAsync(pageCount: 1, dualMartenPages: true, panelsPerPage: 2);
        var grid = await GenerateAndAssignAllAsync(ctx);
        var p1 = ctx.PageIds[0];

        var panels = await fx.WithDbAsync(db =>
            db.Panels.AsNoTracking().Where(p => p.PageId == p1).OrderBy(p => p.PanelNumber).ToListAsync());
        var leftPanel = panels[0];
        var rightPanel = panels[1];

        await StartAndSubmitAsync(fx.ArtistClient, ctx.ChapterId, Cell(grid, p1, ctx.PencilStageId).Id);
        await StartAndSubmitAsync(fx.ArtistClient, ctx.ChapterId, Cell(grid, p1, ctx.InkStageId).Id);

        // Letterer đặt 1 bóng thoại vào panel trái rồi nộp Lettering
        var letter = Cell(grid, p1, ctx.LetterStageId);
        (await fx.LettererClient.PostAsync($"/api/chapters/{ctx.ChapterId}/task-grid/tasks/{letter.Id}/start", null))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await ApiTestSuiteFixture.PostJsonAsync(
                fx.LettererClient,
                $"/api/pages/{p1}/elements",
                new { elementType = "SPEECH_BALLOON", x = 10.0, y = 10.0, width = 120.0, height = 80.0, zIndex = 1, content = "Lời thoại", assetId = (string?)null, panelId = leftPanel.Id }))
            .StatusCode.Should().Be(HttpStatusCode.Accepted);
        (await ApiTestSuiteFixture.PostJsonAsync(
                fx.LettererClient, $"/api/chapters/{ctx.ChapterId}/task-grid/tasks/submit", new SubmitStageTasksRequest([letter.Id])))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        var tone = Cell(grid, p1, ctx.ToneStageId);
        await StartAndSubmitAsync(fx.ArtistClient, ctx.ChapterId, tone.Id);

        // Editor trả bài 2 panel -> 2 ChangeRequest Open, Tone -> ReworkRequired
        var rcRes = await ApiTestSuiteFixture.PostJsonAsync(
            fx.EditorClient,
            $"/api/chapters/{ctx.ChapterId}/task-grid/tasks/{tone.Id}/request-changes",
            new RequestStageTaskChangesRequest(
            [
                new StageTaskChangeItemRequest(leftPanel.Id, ChangeRequestLayer.Artwork, "Chỉnh tương phản khung trái"),
                new StageTaskChangeItemRequest(rightPanel.Id, ChangeRequestLayer.Artwork, "Chỉnh nét khung phải")
            ]));
        rcRes.StatusCode.Should().Be(HttpStatusCode.OK);

        var crsOpen = await ApiTestSuiteFixture.ReadJsonAsync<List<ChangeRequestDto>>(
            await fx.EditorClient.GetAsync($"/api/chapters/{ctx.ChapterId}/change-requests"));
        crsOpen!.Should().HaveCount(2);
        crsOpen.Should().OnlyContain(c => c.Status == ChangeRequestStatus.Open);

        // Artist mở lại, tải bản vẽ mới, rồi nộp lại -> cả 2 CR chuyển sang Resolved
        (await fx.ArtistClient.PostAsync($"/api/chapters/{ctx.ChapterId}/task-grid/tasks/{tone.Id}/start", null))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        await UploadNewArtworkAsync(fx.ArtistClient, ctx.ChapterId, p1, ctx.ToneStageId, seed: 71);
        (await ApiTestSuiteFixture.PostJsonAsync(
                fx.ArtistClient, $"/api/chapters/{ctx.ChapterId}/task-grid/tasks/submit", new SubmitStageTasksRequest([tone.Id])))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        var crsResolved = await ApiTestSuiteFixture.ReadJsonAsync<List<ChangeRequestDto>>(
            await fx.EditorClient.GetAsync($"/api/chapters/{ctx.ChapterId}/change-requests"));
        crsResolved!.Should().HaveCount(2);
        crsResolved.Should().OnlyContain(c => c.Status == ChangeRequestStatus.Resolved);
    }

    [Fact]
    public async Task TC_TR18_ChangeRequestMovesResolvedToVerified_WhenEditorApprovesAfterLetteringResubmit()
    {
        var ctx = await SeedBwGridAsync(pageCount: 1);
        var grid = await GenerateAndAssignAllAsync(ctx);
        var p1 = ctx.PageIds[0];
        var letter = Cell(grid, p1, ctx.LetterStageId);
        var tone = Cell(grid, p1, ctx.ToneStageId);

        await StartAndSubmitAsync(fx.ArtistClient, ctx.ChapterId, Cell(grid, p1, ctx.PencilStageId).Id);
        await StartAndSubmitAsync(fx.ArtistClient, ctx.ChapterId, Cell(grid, p1, ctx.InkStageId).Id);
        await StartAndSubmitAsync(fx.LettererClient, ctx.ChapterId, letter.Id);
        await StartAndSubmitAsync(fx.ArtistClient, ctx.ChapterId, tone.Id);

        // Step 1: Editor trả lỗi lớp Lettering -> chỉ Lettering về ReworkRequired, Tone giữ Submitted
        var rcRes = await ApiTestSuiteFixture.PostJsonAsync(
            fx.EditorClient,
            $"/api/chapters/{ctx.ChapterId}/task-grid/tasks/{tone.Id}/request-changes",
            new RequestStageTaskChangesRequest(
            [
                new StageTaskChangeItemRequest(ctx.FirstPanelIds[0], ChangeRequestLayer.Lettering, "Chỉnh vị trí bóng thoại")
            ]));
        rcRes.StatusCode.Should().Be(HttpStatusCode.OK);

        // Step 2: Editor thử duyệt Tone trước khi Letterer nộp lại -> 409 (Gate 2)
        (await ApiTestSuiteFixture.PostJsonAsync(
                fx.EditorClient, $"/api/chapters/{ctx.ChapterId}/task-grid/tasks/{tone.Id}/approve", await ApproveLatestAsync(fx, tone.Id)))
            .StatusCode.Should().Be(HttpStatusCode.Conflict);

        // Step 3 & 4: Letterer sửa & nộp lại -> CR thành Resolved (không tự Verified)
        await StartAndSubmitAsync(fx.LettererClient, ctx.ChapterId, letter.Id);
        var crsMid = await ApiTestSuiteFixture.ReadJsonAsync<List<ChangeRequestDto>>(
            await fx.EditorClient.GetAsync($"/api/chapters/{ctx.ChapterId}/change-requests"));
        crsMid!.Should().ContainSingle().Which.Status.Should().Be(ChangeRequestStatus.Resolved);

        // Step 5 & 6: Editor duyệt Tone -> Tone Approved và CR thành Verified
        var approveRes = await ApiTestSuiteFixture.PostJsonAsync(
            fx.EditorClient, $"/api/chapters/{ctx.ChapterId}/task-grid/tasks/{tone.Id}/approve", await ApproveLatestAsync(fx, tone.Id));
        approveRes.StatusCode.Should().Be(HttpStatusCode.OK);

        var crsFinal = await ApiTestSuiteFixture.ReadJsonAsync<List<ChangeRequestDto>>(
            await fx.EditorClient.GetAsync($"/api/chapters/{ctx.ChapterId}/change-requests"));
        crsFinal!.Should().ContainSingle().Which.Status.Should().Be(ChangeRequestStatus.Verified);

        var toneStatus = await fx.WithDbAsync(db =>
            db.StageTasks.AsNoTracking().Where(t => t.Id == tone.Id).Select(t => t.Status).SingleAsync());
        toneStatus.Should().Be(StageTaskStatus.Approved);
    }

    [Fact]
    public async Task TC_TR19_ResubmitWhileSubmitted_SupersedesAttempt1_AndOnlyNewestCanBeApproved()
    {
        var ctx = await SeedBwGridAsync(pageCount: 1, dualMartenPages: true);
        var grid = await GenerateAndAssignAllAsync(ctx);
        var p1 = ctx.PageIds[0];
        var tone = Cell(grid, p1, ctx.ToneStageId);

        await StartAndSubmitAsync(fx.ArtistClient, ctx.ChapterId, Cell(grid, p1, ctx.PencilStageId).Id);
        await StartAndSubmitAsync(fx.ArtistClient, ctx.ChapterId, Cell(grid, p1, ctx.InkStageId).Id);
        await StartAndSubmitAsync(fx.LettererClient, ctx.ChapterId, Cell(grid, p1, ctx.LetterStageId).Id);
        await StartAndSubmitAsync(fx.ArtistClient, ctx.ChapterId, tone.Id);

        var subs1 = await ApiTestSuiteFixture.ReadJsonAsync<List<StageTaskSubmissionDto>>(
            await fx.EditorClient.GetAsync($"/api/chapters/{ctx.ChapterId}/task-grid/tasks/{tone.Id}/submissions"));
        var oldSubId = subs1!.Single().Id;

        // Step 1: Nộp đè khi chưa có bản vẽ mới -> 409
        (await ApiTestSuiteFixture.PostJsonAsync(
                fx.ArtistClient, $"/api/chapters/{ctx.ChapterId}/task-grid/tasks/submit", new SubmitStageTasksRequest([tone.Id])))
            .StatusCode.Should().Be(HttpStatusCode.Conflict);

        // Step 2: Tải bản vẽ mới rồi nộp lại -> bản cũ Superseded, bản mới Pending (attempt 2)
        await UploadNewArtworkAsync(fx.ArtistClient, ctx.ChapterId, p1, ctx.ToneStageId, seed: 82);
        var resubmitRes = await ApiTestSuiteFixture.PostJsonAsync(
            fx.ArtistClient, $"/api/chapters/{ctx.ChapterId}/task-grid/tasks/submit", new SubmitStageTasksRequest([tone.Id]));
        resubmitRes.StatusCode.Should().Be(HttpStatusCode.OK);

        var subs2 = await ApiTestSuiteFixture.ReadJsonAsync<List<StageTaskSubmissionDto>>(
            await fx.EditorClient.GetAsync($"/api/chapters/{ctx.ChapterId}/task-grid/tasks/{tone.Id}/submissions"));
        subs2!.Should().HaveCount(2);
        subs2.Single(s => s.AttemptNumber == 1).Status.Should().Be("Superseded");
        var newSub = subs2.Single(s => s.AttemptNumber == 2);
        newSub.Status.Should().Be("Pending");

        // Step 3: Editor duyệt với submissionId cũ (stale) -> 409
        (await ApiTestSuiteFixture.PostJsonAsync(
                fx.EditorClient, $"/api/chapters/{ctx.ChapterId}/task-grid/tasks/{tone.Id}/approve", new ApproveStageTaskRequest(oldSubId)))
            .StatusCode.Should().Be(HttpStatusCode.Conflict);

        // Step 4: Editor duyệt với submissionId mới -> 200 Approved
        var approveNew = await ApiTestSuiteFixture.PostJsonAsync(
            fx.EditorClient, $"/api/chapters/{ctx.ChapterId}/task-grid/tasks/{tone.Id}/approve", new ApproveStageTaskRequest(newSub.Id));
        approveNew.StatusCode.Should().Be(HttpStatusCode.OK);

        var subsFinal = await ApiTestSuiteFixture.ReadJsonAsync<List<StageTaskSubmissionDto>>(
            await fx.EditorClient.GetAsync($"/api/chapters/{ctx.ChapterId}/task-grid/tasks/{tone.Id}/submissions"));
        subsFinal!.Single(s => s.Id == newSub.Id).Status.Should().Be("Approved");
        subsFinal!.Single(s => s.Id == oldSubId).Status.Should().Be("Superseded");
    }

    [Fact]
    public async Task TC_TR20_ResubmitWhileUnderReview_Returns409WithMessage_AndKeepsPendingSubmission()
    {
        var ctx = await SeedBwGridAsync(pageCount: 1, dualMartenPages: true);
        var grid = await GenerateAndAssignAllAsync(ctx);
        var p1 = ctx.PageIds[0];
        var tone = Cell(grid, p1, ctx.ToneStageId);

        await StartAndSubmitAsync(fx.ArtistClient, ctx.ChapterId, Cell(grid, p1, ctx.PencilStageId).Id);
        await StartAndSubmitAsync(fx.ArtistClient, ctx.ChapterId, Cell(grid, p1, ctx.InkStageId).Id);
        await StartAndSubmitAsync(fx.ArtistClient, ctx.ChapterId, tone.Id);

        var pendingSubId = (await ApiTestSuiteFixture.ReadJsonAsync<List<StageTaskSubmissionDto>>(
            await fx.EditorClient.GetAsync($"/api/chapters/{ctx.ChapterId}/task-grid/tasks/{tone.Id}/submissions")))!.Single().Id;

        // Tải bản vẽ mới trước khi Editor khóa duyệt, rồi Editor mở duyệt -> UnderReview
        await UploadNewArtworkAsync(fx.ArtistClient, ctx.ChapterId, p1, ctx.ToneStageId, seed: 93);
        (await fx.EditorClient.PostAsync($"/api/chapters/{ctx.ChapterId}/task-grid/tasks/{tone.Id}/open-review", null))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        // Artist nộp lại khi đang UnderReview -> 409 đúng thông báo StageTask.ResubmitUnderReviewMessage
        var resubmitRes = await ApiTestSuiteFixture.PostJsonAsync(
            fx.ArtistClient, $"/api/chapters/{ctx.ChapterId}/task-grid/tasks/submit", new SubmitStageTasksRequest([tone.Id]));
        resubmitRes.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await resubmitRes.Content.ReadAsStringAsync()).Should().Contain(StageTask.ResubmitUnderReviewMessage);

        var (dbTask, subCount) = await fx.WithDbAsync(async db => (
            await db.StageTasks.AsNoTracking().SingleAsync(t => t.Id == tone.Id),
            await db.StageTaskSubmissions.CountAsync(s => s.StageTaskId == tone.Id)));
        dbTask.Status.Should().Be(StageTaskStatus.UnderReview);
        dbTask.CurrentSubmissionId.Should().Be(pendingSubId);
        subCount.Should().Be(1);
    }

    [Fact]
    public async Task TC_TR27_ReopenApprovedTask_KeepsTrimmedReason_UntilResubmitted()
    {
        var ctx = await SeedBwGridAsync(pageCount: 1);
        var grid = await GenerateAndAssignAllAsync(ctx);
        var pencil = Cell(grid, ctx.PageIds[0], ctx.PencilStageId);

        await StartAndSubmitAsync(fx.ArtistClient, ctx.ChapterId, pencil.Id);

        var reopenRes = await ApiTestSuiteFixture.PostJsonAsync(
            fx.EditorClient,
            $"/api/chapters/{ctx.ChapterId}/task-grid/tasks/{pencil.Id}/reopen",
            new ReopenStageTaskRequest("  Sai bố cục  "));
        reopenRes.StatusCode.Should().Be(HttpStatusCode.OK);

        var afterReopen = await fx.WithDbAsync(db => db.StageTasks.AsNoTracking().SingleAsync(t => t.Id == pencil.Id));
        afterReopen.Status.Should().Be(StageTaskStatus.ReworkRequired);
        afterReopen.ReopenReason.Should().Be("Sai bố cục");

        // Artist làm lại và nộp lại -> ReopenReason được xóa về null
        await StartAndSubmitAsync(fx.ArtistClient, ctx.ChapterId, pencil.Id);

        var afterResubmit = await fx.WithDbAsync(db => db.StageTasks.AsNoTracking().SingleAsync(t => t.Id == pencil.Id));
        afterResubmit.Status.Should().Be(StageTaskStatus.Approved);
        afterResubmit.ReopenReason.Should().BeNull();
    }
}
