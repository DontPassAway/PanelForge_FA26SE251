using System.Net;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Features.Assignments.Models;
using PanelForge.Application.Features.Consistency.Models;
using PanelForge.Application.Features.ScriptLines.Models;
using PanelForge.Domain.Entities.Bible;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;

namespace PanelForge.UnitTests.Integration.Http.Api;

[Collection(ApiTestCollection.Name)]
public sealed class ScriptAndConsistencyApiTests(ApiTestSuiteFixture fx)
{
    private async Task<(Guid SeriesId, Guid ChapterId, Guid SceneId)> SeedChapterWithPipelineAsync(
        bool addInitialLine = false,
        bool submitScript = false,
        bool freezeScript = false)
    {
        Guid chapterId = Guid.Empty;
        Guid sceneId = Guid.Empty;

        var (_, series) = await fx.SeedStudioAndSeriesAsync(extra: (db, studio, s) =>
        {
            var pipeline = PipelineDefinition.Create(studio.Id, "Manga BW Pipeline", seriesId: s.Id);
            pipeline.InsertStage("Pencil", "pencil", null, null, WorkspaceRole.Artist, true, null);
            pipeline.InsertStage("Ink", "ink", null, null, WorkspaceRole.Artist, false, null);
            pipeline.InsertStage("Lettering", "letter", null, null, WorkspaceRole.Letterer, true, null);
            pipeline.RebuildDefaultTransitions();
            s.SetPipelineDefinition(pipeline.Id);

            var chapter = Chapter.Create(s.Id, 1, "Chương 1");
            var scene = Scene.Create(chapter.Id, 1, "Cảnh mở đầu");
            if (addInitialLine)
            {
                var line = ScriptLine.Create(scene.Id, 1, stageDirection: "Minh bước vào phố cổ.");
                db.ScriptLines.Add(line);
            }

            if (submitScript || freezeScript)
                chapter.SubmitScript(fx.Writer.Id);
            if (freezeScript)
                chapter.StartProduction(fx.Producer.Id, "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef");

            db.PipelineDefinitions.Add(pipeline);
            db.Chapters.Add(chapter);
            db.Scenes.Add(scene);

            chapterId = chapter.Id;
            sceneId = scene.Id;
        });

        return (series.Id, chapterId, sceneId);
    }

    private static ChapterScriptBody ValidScriptBody(string text = "Minh bước vào quán trọ.") => new(
        ExpectedRevisionId: null,
        Pages:
        [
            new ScriptTreePage(
                Id: null,
                Number: 1,
                Panels:
                [
                    new ScriptTreePanel(
                        Id: null,
                        Number: 1,
                        Direction: "Toàn cảnh góc rộng.",
                        CastRevisions: null,
                        Lines:
                        [
                            new ScriptTreeLine(null, ScriptLineKind.Action, null, text)
                        ])
                ])
        ]);

    [Fact]
    public async Task TC_F04_06_SaveScriptWithBibleRefOnDialogue_Returns400_AndRollsBack()
    {
        var (_, chapterId, _) = await SeedChapterWithPipelineAsync();

        var body = new ChapterScriptBody(
            ExpectedRevisionId: null,
            Pages:
            [
                new ScriptTreePage(
                    null, 1,
                    [
                        new ScriptTreePanel(
                            null, 1, "Trung cảnh.", null,
                            [
                                new ScriptTreeLine(
                                    null,
                                    ScriptLineKind.Dialogue,
                                    "Minh",
                                    "Chào bạn!",
                                    [new ScriptLineRefInput("Minh")])
                            ])
                    ])
            ]);

        var response = await ApiTestSuiteFixture.PutJsonAsync(
            fx.WriterClient, $"/api/chapters/{chapterId}/script", body);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync())
            .Should().Contain("Chỉ cho phép gắn tham chiếu Series Bible trên dòng Action, Narration hoặc Sfx");

        var (pageCount, lineCount) = await fx.WithDbAsync(async db => (
            await db.Pages.CountAsync(p => p.ChapterId == chapterId),
            await db.ScriptLines.CountAsync(l => l.Scene.ChapterId == chapterId)));
        pageCount.Should().Be(0);
        lineCount.Should().Be(0);
    }

    [Fact]
    public async Task TC_F04_07_ProducerSaveChapterScript_Returns403_AndCreatesNoVersion()
    {
        var (_, chapterId, _) = await SeedChapterWithPipelineAsync();

        var response = await ApiTestSuiteFixture.PutJsonAsync(
            fx.ProducerClient, $"/api/chapters/{chapterId}/script", ValidScriptBody());

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var versionCount = await fx.WithDbAsync(db => db.ScriptVersions.CountAsync(v => v.ChapterId == chapterId));
        versionCount.Should().Be(0);
    }

    [Fact]
    public async Task TC_F05_06_TriageIgnoredWithoutReasonReturns400BR21_AndClosedFindingCannotBeTriagedAgain()
    {
        Guid chapterId = Guid.Empty;
        await fx.SeedStudioAndSeriesAsync(extra: (db, studio, s) =>
        {
            var bible = SeriesBible.Create(s.Id, studio.Id, "Bible");
            var mira = bible.AddEntry(BibleEntryCategory.Character, "MIRA", "Mira", "Nhân vật chính");
            mira.AddRevision("v1", "{}", "h1", isInitialVersion: true).Lock(fx.Editor.Id);
            var chapter = Chapter.Create(s.Id, 1, "Chương 1");
            var scene = Scene.Create(chapter.Id, 1, "Cảnh 1");
            var missingSpeakerLine = ScriptLine.Create(scene.Id, 1, dialogueText: "Ai đó?");

            db.SeriesBibles.Add(bible);
            db.Chapters.Add(chapter);
            db.Scenes.Add(scene);
            db.ScriptLines.Add(missingSpeakerLine);
            chapterId = chapter.Id;
        });

        var checkRes = await fx.EditorClient.PostAsync($"/api/chapters/{chapterId}/consistency-check", null);
        checkRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var checkDto = await ApiTestSuiteFixture.ReadJsonAsync<ConsistencyCheckResultDto>(checkRes);
        var finding = checkDto!.Findings.Should().ContainSingle(f => f.RuleCode == "SPEAKER_MISSING").Subject;

        // Step 1: Ignored không có lý do -> 400 có BR-21
        var step1 = await ApiTestSuiteFixture.PostJsonAsync(
            fx.EditorClient,
            $"/api/chapters/{chapterId}/consistency-findings/{finding.Id}/triage",
            new TriageConsistencyFindingRequest(ConsistencyFindingStatus.Ignored, "   "));
        step1.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await step1.Content.ReadAsStringAsync()).Should().Contain("BR-21");

        // Step 2: Rejected -> 200 thành công
        var step2 = await ApiTestSuiteFixture.PostJsonAsync(
            fx.EditorClient,
            $"/api/chapters/{chapterId}/consistency-findings/{finding.Id}/triage",
            new TriageConsistencyFindingRequest(ConsistencyFindingStatus.Rejected, null));
        step2.StatusCode.Should().Be(HttpStatusCode.OK);

        // Step 3: Triage lại finding đã đóng -> 409 Conflict
        var step3 = await ApiTestSuiteFixture.PostJsonAsync(
            fx.EditorClient,
            $"/api/chapters/{chapterId}/consistency-findings/{finding.Id}/triage",
            new TriageConsistencyFindingRequest(ConsistencyFindingStatus.Confirmed, null));
        step3.StatusCode.Should().Be(HttpStatusCode.Conflict);

        var finalStatus = await fx.WithDbAsync(db =>
            db.ConsistencyFindings.AsNoTracking().Where(f => f.Id == finding.Id).Select(f => f.Status).SingleAsync());
        finalStatus.Should().Be(ConsistencyFindingStatus.Rejected);
    }

    [Fact]
    public async Task TC_F12_06_WriterEditsFrozenScript_Returns409WithFrozenMessage()
    {
        var (_, chapterId, _) = await SeedChapterWithPipelineAsync(addInitialLine: true, freezeScript: true);

        var response = await ApiTestSuiteFixture.PutJsonAsync(
            fx.WriterClient, $"/api/chapters/{chapterId}/script", ValidScriptBody("Sửa trái phép sau khi đóng băng."));

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await response.Content.ReadAsStringAsync()).Should().Contain("Kịch bản đã được chốt để sản xuất hình ảnh");

        var chapter = await fx.WithDbAsync(db => db.Chapters.AsNoTracking().SingleAsync(c => c.Id == chapterId));
        chapter.ScriptStatus.Should().Be(ScriptStatus.Frozen);
    }

    [Fact]
    public async Task TC_F12_07_EditorAndProducerCannotSubmitOrRecallScript_Returns403_AndKeepsInReview()
    {
        var (_, chapterId, _) = await SeedChapterWithPipelineAsync(addInitialLine: true);

        // Editor & Producer thử submit -> 403
        foreach (var client in new[] { fx.EditorClient, fx.ProducerClient })
        {
            var submitRes = await ApiTestSuiteFixture.PostJsonAsync(
                client, $"/api/chapters/{chapterId}/script/submit", ValidScriptBody());
            submitRes.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        }

        // Writer nộp kịch bản -> InReview
        var writerSubmit = await ApiTestSuiteFixture.PostJsonAsync(
            fx.WriterClient, $"/api/chapters/{chapterId}/script/submit", ValidScriptBody());
        writerSubmit.StatusCode.Should().Be(HttpStatusCode.OK);

        // Editor & Producer thử recall -> 403; ScriptStatus vẫn InReview
        foreach (var client in new[] { fx.EditorClient, fx.ProducerClient })
        {
            var recallRes = await client.PostAsync($"/api/chapters/{chapterId}/recall-script", null);
            recallRes.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        }

        var status = await fx.WithDbAsync(db =>
            db.Chapters.AsNoTracking().Where(c => c.Id == chapterId).Select(c => c.ScriptStatus).SingleAsync());
        status.Should().Be(ScriptStatus.InReview);
    }

    [Fact]
    public async Task TC_TR21_ProducerStartProductionFreezesSubmittedScript_MovesToFrozen()
    {
        var (_, chapterId, _) = await SeedChapterWithPipelineAsync();

        // Writer lưu & gửi duyệt kịch bản (tạo Trang 1 + Panel 1 + dòng và đưa ScriptStatus -> InReview)
        var submitRes = await ApiTestSuiteFixture.PostJsonAsync(
            fx.WriterClient, $"/api/chapters/{chapterId}/script/submit", ValidScriptBody());
        submitRes.StatusCode.Should().Be(HttpStatusCode.OK);

        // Producer bấm Bắt đầu sản xuất (Gate 1)
        var startRes = await ApiTestSuiteFixture.PostJsonAsync(
            fx.ProducerClient,
            $"/api/chapters/{chapterId}/start-production",
            new StartChapterProductionRequest(
                PageAssignments: [new ProductionPageAssignmentRequest(fx.Artist.Id, 1, 1)],
                LettererAssignments: [new ProductionPageAssignmentRequest(fx.Letterer.Id, 1, 1)]));

        startRes.StatusCode.Should().Be(HttpStatusCode.OK);

        var chapter = await fx.WithDbAsync(db => db.Chapters.AsNoTracking().SingleAsync(c => c.Id == chapterId));
        chapter.ScriptStatus.Should().Be(ScriptStatus.Frozen);
        chapter.Status.Should().Be(ChapterStatus.InProduction);
    }

    [Fact]
    public async Task TC_TR25_WriterEditsFrozenScript_Returns409_AndContentUnchanged()
    {
        var (_, chapterId, sceneId) = await SeedChapterWithPipelineAsync(addInitialLine: true, freezeScript: true);
        var beforeTexts = await fx.WithDbAsync(db =>
            db.ScriptLines.AsNoTracking().Where(l => l.SceneId == sceneId).Select(l => l.StageDirection).ToListAsync());

        var response = await ApiTestSuiteFixture.PutJsonAsync(
            fx.WriterClient, $"/api/chapters/{chapterId}/script", ValidScriptBody("Nội dung sửa bị từ chối."));

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);

        var afterTexts = await fx.WithDbAsync(db =>
            db.ScriptLines.AsNoTracking().Where(l => l.SceneId == sceneId).Select(l => l.StageDirection).ToListAsync());
        afterTexts.Should().Equal(beforeTexts);
    }

    [Fact]
    public async Task TC_TR26_FrozenScriptRejectsRecallAndSubmit_Returns409_AndStaysFrozen()
    {
        var (_, chapterId, _) = await SeedChapterWithPipelineAsync(addInitialLine: true, freezeScript: true);

        var recallRes = await fx.WriterClient.PostAsync($"/api/chapters/{chapterId}/recall-script", null);
        recallRes.StatusCode.Should().Be(HttpStatusCode.Conflict);

        var submitRes = await ApiTestSuiteFixture.PostJsonAsync(
            fx.WriterClient, $"/api/chapters/{chapterId}/script/submit", ValidScriptBody("Thử nộp lại khi đã đóng băng."));
        submitRes.StatusCode.Should().Be(HttpStatusCode.Conflict);

        var status = await fx.WithDbAsync(db =>
            db.Chapters.AsNoTracking().Where(c => c.Id == chapterId).Select(c => c.ScriptStatus).SingleAsync());
        status.Should().Be(ScriptStatus.Frozen);
    }
}
