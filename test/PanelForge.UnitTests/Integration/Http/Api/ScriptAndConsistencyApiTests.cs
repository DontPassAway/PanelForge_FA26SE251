using System.Net;
using System.Net.Http.Json;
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
    private async Task<(Guid SeriesId, Guid ChapterId)> SeedChapterWithPipelineAsync(
        bool addInitialLine = false,
        bool submitScript = false,
        bool freezeScript = false)
    {
        Guid chapterId = Guid.Empty;

        var (_, series) = await fx.SeedStudioAndSeriesAsync(extra: (db, studio, s) =>
        {
            var pipeline = PipelineDefinition.Create(studio.Id, "Manga BW Pipeline", seriesId: s.Id);
            pipeline.InsertStage("Pencil", "pencil", null, null, WorkspaceRole.Artist, true, null);
            pipeline.InsertStage("Ink", "ink", null, null, WorkspaceRole.Artist, false, null);
            pipeline.InsertStage("Lettering", "letter", null, null, WorkspaceRole.Letterer, true, null);
            pipeline.RebuildDefaultTransitions();
            s.SetPipelineDefinition(pipeline.Id);

            var chapter = Chapter.Create(s.Id, 1, "Chương 1");
            if (addInitialLine)
            {
                var line = ScriptLine.Create(chapter.Id, 1, stageDirection: "Minh bước vào phố cổ.");
                db.ScriptLines.Add(line);
            }

            if (submitScript || freezeScript)
                chapter.SubmitScript(fx.Writer.Id);
            if (freezeScript)
                chapter.StartProduction(fx.Producer.Id, "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef");

            db.PipelineDefinitions.Add(pipeline);
            db.Chapters.Add(chapter);

            chapterId = chapter.Id;
        });

        return (series.Id, chapterId);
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
        var (_, chapterId) = await SeedChapterWithPipelineAsync();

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
            await db.ScriptLines.CountAsync(l => l.ChapterId == chapterId)));
        pageCount.Should().Be(0);
        lineCount.Should().Be(0);
    }

    [Fact]
    public async Task TC_F04_07_ProducerSaveChapterScript_Returns403_AndCreatesNoVersion()
    {
        var (_, chapterId) = await SeedChapterWithPipelineAsync();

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
            var missingSpeakerLine = ScriptLine.Create(chapter.Id, 1, dialogueText: "Ai đó?");

            db.SeriesBibles.Add(bible);
            db.Chapters.Add(chapter);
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
        (await step1.Content.ReadAsStringAsync()).Should().Contain("ghi lý do");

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
    public async Task TC_F05_07_UserWithoutRequiredRoleRunsConsistencyCheck_Returns403_AndCreatesNoFinding()
    {
        Guid chapterId = Guid.Empty;
        await fx.SeedStudioAndSeriesAsync(extra: (db, studio, s) =>
        {
            var chapter = Chapter.Create(s.Id, 1, "Chương 1");
            // Thoại thiếu người nói: nếu check chạy thật thì chắc chắn sinh finding SPEAKER_MISSING
            db.ScriptLines.Add(ScriptLine.Create(chapter.Id, 1, dialogueText: "Ai đó?"));
            chapter.SubmitScript(fx.Writer.Id);
            chapter.StartProduction(fx.Producer.Id, "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef");
            db.Chapters.Add(chapter);
            chapterId = chapter.Id;
        });
        var url = $"/api/chapters/{chapterId}/consistency-check";
        Task<int> CountFindingsAsync() => fx.WithDbAsync(db => db.ConsistencyFindings.CountAsync(f => f.ChapterId == chapterId));

        // Người ngoài studio, rồi thành viên sai vai trò (Artist)
        foreach (var client in new[] { fx.OutsiderClient, fx.ArtistClient })
            (await client.PostAsync(url, null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await CountFindingsAsync()).Should().Be(0);

        // Đối chứng: đúng chương đó, Editor chạy được và có finding
        (await fx.EditorClient.PostAsync(url, null)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await CountFindingsAsync()).Should().BePositive();
    }

    [Fact]
    public async Task TC_F12_06_WriterEditsFrozenScript_Returns409WithFrozenMessage()
    {
        var (_, chapterId) = await SeedChapterWithPipelineAsync(addInitialLine: true, freezeScript: true);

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
        var (_, chapterId) = await SeedChapterWithPipelineAsync(addInitialLine: true);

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
        var (_, chapterId) = await SeedChapterWithPipelineAsync();

        // Writer lưu & gửi duyệt kịch bản (tạo Trang 1 + Panel 1 + dòng và đưa ScriptStatus -> InReview)
        var submitRes = await ApiTestSuiteFixture.PostJsonAsync(
            fx.WriterClient, $"/api/chapters/{chapterId}/script/submit", ValidScriptBody());
        submitRes.StatusCode.Should().Be(HttpStatusCode.OK);

        // Producer bấm Bắt đầu sản xuất (Gate 1)
        var startRes = await ApiTestSuiteFixture.PostJsonAsync(
            fx.ProducerClient,
            $"/api/chapters/{chapterId}/start-production",
            await StartProductionBodyAsync(chapterId));

        startRes.StatusCode.Should().Be(HttpStatusCode.OK);

        var chapter = await fx.WithDbAsync(db => db.Chapters.AsNoTracking().SingleAsync(c => c.Id == chapterId));
        chapter.ScriptStatus.Should().Be(ScriptStatus.Frozen);
        chapter.Status.Should().Be(ChapterStatus.InProduction);
    }

    [Fact]
    public async Task TC_TR25_WriterEditsFrozenScript_Returns409_AndContentUnchanged()
    {
        var (_, chapterId) = await SeedChapterWithPipelineAsync(addInitialLine: true, freezeScript: true);
        var beforeTexts = await fx.WithDbAsync(db =>
            db.ScriptLines.AsNoTracking().Where(l => l.ChapterId == chapterId).Select(l => l.StageDirection).ToListAsync());

        var response = await ApiTestSuiteFixture.PutJsonAsync(
            fx.WriterClient, $"/api/chapters/{chapterId}/script", ValidScriptBody("Nội dung sửa bị từ chối."));

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);

        var afterTexts = await fx.WithDbAsync(db =>
            db.ScriptLines.AsNoTracking().Where(l => l.ChapterId == chapterId).Select(l => l.StageDirection).ToListAsync());
        afterTexts.Should().Equal(beforeTexts);
    }

    [Fact]
    public async Task TC_TR26_FrozenScriptRejectsRecallAndSubmit_Returns409_AndStaysFrozen()
    {
        var (_, chapterId) = await SeedChapterWithPipelineAsync(addInitialLine: true, freezeScript: true);

        var recallRes = await fx.WriterClient.PostAsync($"/api/chapters/{chapterId}/recall-script", null);
        recallRes.StatusCode.Should().Be(HttpStatusCode.Conflict);

        var submitRes = await ApiTestSuiteFixture.PostJsonAsync(
            fx.WriterClient, $"/api/chapters/{chapterId}/script/submit", ValidScriptBody("Thử nộp lại khi đã đóng băng."));
        submitRes.StatusCode.Should().Be(HttpStatusCode.Conflict);

        var status = await fx.WithDbAsync(db =>
            db.Chapters.AsNoTracking().Where(c => c.Id == chapterId).Select(c => c.ScriptStatus).SingleAsync());
        status.Should().Be(ScriptStatus.Frozen);
    }

    /// <summary>Writer nộp kịch bản qua API rồi Producer bắt đầu sản xuất (Gate 1): kịch bản Frozen, có ScriptVersion thật.</summary>
    private async Task<Guid> SubmitAndStartProductionViaApiAsync(Guid chapterId, Guid? expectedRevisionId = null)
    {
        var submitRes = await ApiTestSuiteFixture.PostJsonAsync(
            fx.WriterClient, $"/api/chapters/{chapterId}/script/submit",
            ValidScriptBody() with { ExpectedRevisionId = expectedRevisionId });
        submitRes.StatusCode.Should().Be(HttpStatusCode.OK);

        var startRes = await ApiTestSuiteFixture.PostJsonAsync(
            fx.ProducerClient, $"/api/chapters/{chapterId}/start-production", await StartProductionBodyAsync(chapterId));
        startRes.StatusCode.Should().Be(HttpStatusCode.OK);
        return chapterId;
    }

    /// <summary>Q26: Producer chốt đúng bản Writer đã nộp (ExpectedSubmittedVersionId là bắt buộc).</summary>
    private async Task<StartChapterProductionRequest> StartProductionBodyAsync(Guid chapterId)
    {
        var submitted = await fx.WithDbAsync(db => db.Chapters.AsNoTracking()
            .Where(c => c.Id == chapterId).Select(c => c.LastSubmittedVersionId).SingleAsync());
        return new(
            ExpectedSubmittedVersionId: submitted);
    }

    /// <summary>Q32 (Master Spec V2.6): Frozen là vĩnh viễn, không có "chốt lại" (refreeze); bấm Bắt đầu sản xuất lần hai bị từ chối.</summary>
    [Fact]
    public async Task TC_TR22_SecondStartProductionOnFrozenScript_Returns409_AndKeepsFreezeUnchanged()
    {
        var (_, chapterId) = await SeedChapterWithPipelineAsync();
        await SubmitAndStartProductionViaApiAsync(chapterId);
        var before = await fx.WithDbAsync(db => db.Chapters.AsNoTracking().SingleAsync(c => c.Id == chapterId));

        var again = await ApiTestSuiteFixture.PostJsonAsync(
            fx.ProducerClient, $"/api/chapters/{chapterId}/start-production", await StartProductionBodyAsync(chapterId));

        again.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var after = await fx.WithDbAsync(db => db.Chapters.AsNoTracking().SingleAsync(c => c.Id == chapterId));
        after.ScriptStatus.Should().Be(ScriptStatus.Frozen);
        after.Status.Should().Be(ChapterStatus.InProduction);
        after.ScriptContentHash.Should().Be(before.ScriptContentHash);
        after.ScriptFrozenAt.Should().Be(before.ScriptFrozenAt);
    }

    /// <summary>Q32: không có đường ra khỏi Frozen; Writer khôi phục một phiên bản cũ cũng bị từ chối và không thêm phiên bản.</summary>
    [Fact]
    public async Task TC_TR23_WriterRestoresOldVersionOfFrozenScript_Returns409_AndAddsNoVersion()
    {
        var (_, chapterId) = await SeedChapterWithPipelineAsync();
        // Bản nháp đầu khác bản nộp để có phiên bản cũ thật sự khác kịch bản đã chốt
        var draft = await ApiTestSuiteFixture.PutJsonAsync(
            fx.WriterClient, $"/api/chapters/{chapterId}/script", ValidScriptBody("Bản nháp đầu tiên."));
        draft.StatusCode.Should().Be(HttpStatusCode.OK);
        var draftRevision = (await draft.Content.ReadFromJsonAsync<SaveChapterScriptResult>())!.RevisionId;
        await SubmitAndStartProductionViaApiAsync(chapterId, draftRevision);
        var versions = await fx.WithDbAsync(db => db.ScriptVersions.AsNoTracking()
            .Where(v => v.ChapterId == chapterId).OrderBy(v => v.VersionNumber).Select(v => v.Id).ToListAsync());
        versions.Should().HaveCountGreaterThan(1);

        var res = await ApiTestSuiteFixture.PostJsonAsync(
            fx.WriterClient, $"/api/chapters/{chapterId}/script-versions/{versions[0]}/restore",
            new { expectedRevisionId = (Guid?)versions[^1] }); // đúng revision mới nhất: 409 chỉ có thể do Frozen

        res.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var after = await fx.WithDbAsync(db => db.ScriptVersions.AsNoTracking().CountAsync(v => v.ChapterId == chapterId));
        after.Should().Be(versions.Count);
        var status = await fx.WithDbAsync(db =>
            db.Chapters.AsNoTracking().Where(c => c.Id == chapterId).Select(c => c.ScriptStatus).SingleAsync());
        status.Should().Be(ScriptStatus.Frozen);
    }
}
