using System.Text.Json;
using FluentAssertions;
using Moq;
using Microsoft.EntityFrameworkCore;
using PanelForge.AI.Contracts;
using PanelForge.Application.Common;
using PanelForge.Application.Features.AiAgents.Queries.CompareRevisions;
using PanelForge.Application.Features.AiAgents.Queries.GetProvenanceReport;
using PanelForge.Application.Features.AiAgents.Queries.GetRunHistory;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence.Seeders;
using Xunit;

namespace PanelForge.UnitTests.Ai;

/// <summary>CF4: lịch sử AI run, so sánh revision (UC-18), Provenance Report (UC-19, BR-10), quyền xem (BR-07).</summary>
public class HistoryProvenanceTests
{
    private static Task<Result<ProvenanceReportResponse>> Report(AiHarness h, Guid user) =>
        new GetProvenanceReportQueryHandler(h.Db, h.Auth, h.Pages.Object).Handle(
            new GetProvenanceReportQuery(AiDemoSeeder.SeriesId, AiDemoSeeder.ChapterId, user), default);

    private static Task<Result<RevisionDiffResponse>> Compare(AiHarness h, Guid left, Guid right, Guid? user = null) =>
        new CompareRevisionsQueryHandler(h.Db, h.Auth).Handle(
            new CompareRevisionsQuery(AiDemoSeeder.SeriesId, AiDemoSeeder.ChapterId, left, right, user ?? AiHarness.Producer), default);

    private static async Task<ContentRevision> AddRevisionAsync(
        AiHarness h, ContentRevisionKind kind, int version, string payload, Guid? previous = null)
    {
        var revision = ContentRevision.Create(AiDemoSeeder.ChapterId, kind, version,
            $"v{version}", payload, $"hash-{kind}-{version}", previous, null);
        h.Db.ContentRevisions.Add(revision);
        await h.Db.SaveChangesAsync();
        return revision;
    }

    [Fact]
    public async Task Report_TracesRunToApprovedRevision_WithModelPromptAndDecider()
    {
        var h = await AiHarness.CreateAsync();
        var runId = await h.CompleteDemoRunAsync();
        var script = await h.SuggestionAsync(runId, AiSuggestionKind.Script);
        (await h.ReviewAsync(script.Id, AiSuggestionStatus.Accepted, reason: "Đúng ý")).IsSuccess.Should().BeTrue();

        var result = await Report(h, AiHarness.Producer);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var report = result.Value!;
        var revision = await h.Db.ContentRevisions.SingleAsync();
        var decision = await h.Db.AiSuggestionDecisions.SingleAsync();

        // Chuỗi Run → Step → Suggestion → Decision → Revision nối liền (BR-10)
        report.Edges.Should().Contain(e => e.FromId == runId && e.Relationship == "produced");
        report.Edges.Should().Contain(e => e.FromId == script.StepId && e.ToId == script.Id && e.Relationship == "produced");
        report.Edges.Should().Contain(e => e.FromId == script.Id && e.ToId == decision.Id && e.Relationship == "decided");
        report.Edges.Should().Contain(e => e.FromId == decision.Id && e.ToId == revision.Id && e.Relationship == "created");
        report.Edges.Should().Contain(e => e.FromId == script.Id && e.ToId == revision.Id && e.Relationship == "originatedFrom");

        // Step mang model + phiên bản prompt; Decision mang người quyết + mức sửa
        var step = JsonSerializer.SerializeToElement(report.Nodes.First(n => n.NodeType == "Step").Details);
        step.GetProperty("PromptRef").GetString().Should().NotBeNullOrWhiteSpace();
        step.GetProperty("Model").GetString().Should().NotBeNullOrWhiteSpace();
        var dec = JsonSerializer.SerializeToElement(report.Nodes.Single(n => n.NodeType == "Decision").Details);
        dec.GetProperty("decidedByUserId").GetGuid().Should().Be(AiHarness.Writer);
        dec.GetProperty("ModificationLevel").GetString().Should().NotBeNull();

        report.Stats.AcceptedSuggestions.Should().Be(1);
        report.Stats.AiOriginatedRevisions.Should().Be(1);
        report.Timeline.Select(t => t.Timestamp).Should().BeInAscendingOrder();
    }

    [Fact]
    public async Task Report_ForEditorAndWriterAndPublisher_IsAllowed_ButArtistAndLettererAreForbidden()
    {
        var h = await AiHarness.CreateAsync();
        var workspaceId = (await h.Db.Series.AsNoTracking().SingleAsync(s => s.Id == AiDemoSeeder.SeriesId)).WorkspaceId;
        var publisherId = Guid.NewGuid();
        h.Db.WorkspaceMembers.Add(WorkspaceMember.Create(workspaceId, publisherId, WorkspaceRole.Publisher));
        await h.Db.SaveChangesAsync();

        (await Report(h, AiHarness.Editor)).IsSuccess.Should().BeTrue();
        (await Report(h, AiHarness.Writer)).IsSuccess.Should().BeTrue();
        (await Report(h, publisherId)).IsSuccess.Should().BeTrue();
        (await Report(h, AiHarness.Artist)).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        (await Report(h, AiHarness.Letterer)).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        (await Report(h, Guid.NewGuid())).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
    }

    [Fact]
    public async Task Report_WithChapterOutsideSeries_IsNotFound()
    {
        var h = await AiHarness.CreateAsync();
        (await new GetProvenanceReportQueryHandler(h.Db, h.Auth, h.Pages.Object).Handle(
            new GetProvenanceReportQuery(AiDemoSeeder.SeriesId, Guid.NewGuid(), AiHarness.Producer), default))
            .ErrorCode.Should().Be(ResultErrorCodes.NotFound);
    }

    [Fact]
    public async Task Compare_AiObjectPayload_WithManualArrayPayload_DiffsByLineId()
    {
        var h = await AiHarness.CreateAsync();
        Guid a = Guid.NewGuid(), b = Guid.NewGuid(), c = Guid.NewGuid();
        // v1 dạng đề xuất AI: object có "lines"; v2 dạng sửa tay: mảng dòng
        var v1 = await AddRevisionAsync(h, ContentRevisionKind.Script, 1, AiJson.Serialize(new
        {
            lines = new[]
            {
                new BaselineScriptLine(a, 1, null, "Xin chào", null),
                new BaselineScriptLine(b, 2, null, "Đi thôi", null)
            }
        }));
        var v2 = await AddRevisionAsync(h, ContentRevisionKind.Script, 2, AiJson.Serialize(new[]
        {
            new BaselineScriptLine(a, 1, null, "Chào cậu", null),
            new BaselineScriptLine(c, 2, null, "Dòng mới", null),
            new BaselineScriptLine(b, 3, null, "Đi thôi", null)
        }), v1.Id);

        var result = await Compare(h, v1.Id, v2.Id);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value!.Differences.Select(d => (d.Path, d.ChangeType)).Should().BeEquivalentTo(new[]
        {
            ($"line:{a}", "Modified"),
            ($"line:{c}", "Added"),
            ($"line:{b}", "Moved")
        });
        result.Value.LeftPayload.Should().NotBeNull();
    }

    [Fact]
    public async Task Compare_DifferentKinds_IsValidationError()
    {
        var h = await AiHarness.CreateAsync();
        var script = await AddRevisionAsync(h, ContentRevisionKind.Script, 1, "[]");
        var layout = await AddRevisionAsync(h, ContentRevisionKind.Layout, 1, "{}");

        (await Compare(h, script.Id, layout.Id)).ErrorCode.Should().Be(ResultErrorCodes.Validation);
    }

    [Fact]
    public async Task Compare_ByNonMember_IsForbidden()
    {
        var h = await AiHarness.CreateAsync();
        var v1 = await AddRevisionAsync(h, ContentRevisionKind.Script, 1, "[]");

        (await Compare(h, v1.Id, v1.Id, Guid.NewGuid())).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
    }

    [Fact]
    public async Task RunHistory_FiltersByChapter_AndCountsDecisions()
    {
        var h = await AiHarness.CreateAsync();
        var runId = await h.CompleteDemoRunAsync();
        var script = await h.SuggestionAsync(runId, AiSuggestionKind.Script);
        await h.ReviewAsync(script.Id, AiSuggestionStatus.Rejected, reason: "Chưa đạt");

        var history = await new GetAiRunHistoryQueryHandler(h.Db, h.Auth).Handle(
            new GetAiRunHistoryQuery(AiDemoSeeder.SeriesId, AiHarness.Producer, ChapterId: AiDemoSeeder.ChapterId), default);
        var otherChapter = await new GetAiRunHistoryQueryHandler(h.Db, h.Auth).Handle(
            new GetAiRunHistoryQuery(AiDemoSeeder.SeriesId, AiHarness.Producer, ChapterId: Guid.NewGuid()), default);

        history.Value!.Items.Should().ContainSingle(r => r.Id == runId && r.RejectedCount == 1 && r.StepCount > 0);
        otherChapter.Value!.TotalCount.Should().Be(0);
    }

    [Fact]
    public async Task Report_IncludesArtistArtwork_LettererHistory_AndEditorReviews_FromExistingData()
    {
        var h = await AiHarness.CreateAsync();
        var chapterId = AiDemoSeeder.ChapterId;
        var page = Page.CreateNew(chapterId, 99, LayoutFormat.StandardPage, 1200, 1800, 300);
        h.Db.Pages.Add(page);
        var def = PanelForge.Domain.Entities.Workflow.PipelineDefinition.Create(Guid.NewGuid(), "P");
        var ink = PanelForge.Domain.Entities.Workflow.PipelineStage.Create(def.Id, "Ink", "ink", 1, allowedRole: WorkspaceRole.Artist, isInitial: true);
        h.Db.PipelineStages.Add(ink);
        // Artist: 2 phiên bản artwork của cùng trang/stage
        var art1 = PanelForge.Domain.Entities.Assets.AssetReference.Create(Guid.NewGuid(), Guid.NewGuid(), chapterId, page.Id, ink.Id, 1, null, "ink-v1.png", AiHarness.Artist);
        var art2 = PanelForge.Domain.Entities.Assets.AssetReference.Create(Guid.NewGuid(), Guid.NewGuid(), chapterId, page.Id, ink.Id, 2, null, "ink-v2.png", AiHarness.Artist);
        h.Db.AssetReferences.AddRange(art1, art2);
        // Editor: lần 1 trả về, lần 2 duyệt
        var cell = PanelForge.Domain.Entities.Workflow.StageTask.Create(AiDemoSeeder.SeriesId, chapterId, ink.Id, page.Id);
        h.Db.StageTasks.Add(cell);
        var s1 = PanelForge.Domain.Entities.Workflow.StageTaskSubmission.Create(cell.Id, chapterId, AiHarness.Artist, 1, [art1.Id], autoApproved: false);
        s1.Reject(AiHarness.Editor, "Thiếu nền");
        var s2 = PanelForge.Domain.Entities.Workflow.StageTaskSubmission.Create(cell.Id, chapterId, AiHarness.Artist, 2, [art2.Id], autoApproved: false);
        s2.Approve(AiHarness.Editor);
        h.Db.StageTaskSubmissions.AddRange(s1, s2);
        await h.Db.SaveChangesAsync();

        // Letterer: đặt bóng, 3 lần kéo liên tiếp (gộp làm 1), đổi kiểu; layer ảnh không tính
        page.AddElement("SPEECH_BALLOON", 10, 10, 300, 200, 1, AiHarness.Letterer, "Chạy đi!");
        page.AddElement("ARTWORK_LAYER", 0, 0, 1200, 1800, 0, AiHarness.Artist);
        var balloon = page.Elements.Values.Single(e => e.ElementType == "SPEECH_BALLOON").ElementId;
        var art = page.Elements.Values.Single(e => e.ElementType == "ARTWORK_LAYER").ElementId;
        page.MoveElement(balloon, 20, 10, 300, 200, AiHarness.Letterer);
        page.MoveElement(balloon, 30, 10, 300, 200, AiHarness.Letterer);
        page.MoveElement(balloon, 40, 10, 300, 200, AiHarness.Letterer);
        page.MoveElement(art, 5, 5, 1200, 1800, AiHarness.Artist);
        page.UpdateElementStyle(balloon, new TextStyle("Mali", 30, BalloonShape: "none"), AiHarness.Letterer);
        h.Pages.Setup(p => p.GetEventsAsync(page.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(page.UncommittedEvents.ToList());

        var report = (await Report(h, AiHarness.Editor)).Value!;

        string Kind(ProvenanceNode n) => JsonSerializer.SerializeToElement(n.Details).GetProperty("kind").ToString();
        var revisions = report.Nodes.Where(n => n.NodeType == "Revision").ToList();

        var artwork = revisions.Where(n => Kind(n) == "Artwork").ToList();
        artwork.Select(n => n.Id).Should().Contain([art1.Id, art2.Id]);
        report.Edges.Should().Contain(new ProvenanceEdge(art1.Id, art2.Id, "previousVersion"));

        var lettering = revisions.Where(n => Kind(n) == "Lettering").ToList();
        lettering.Should().HaveCount(3); // đặt bóng, kéo ×3 (gộp), đổi kiểu — không có layer ảnh
        lettering.Should().Contain(n => n.Summary.Contains("(3 lần)"));
        lettering.Should().Contain(n => n.Summary.Contains("bóng none"));

        var reviews = revisions.Where(n => Kind(n) == "Review").ToList();
        reviews.Should().Contain(n => n.Id == s1.Id && n.Summary.Contains("trả về") && n.Summary.Contains("Thiếu nền"));
        reviews.Should().Contain(n => n.Id == s2.Id && n.Summary.Contains("đã duyệt"));
        report.Edges.Should().Contain(new ProvenanceEdge(s1.Id, s2.Id, "previousVersion"));
        report.Timeline.Should().Contain(t => t.EventType == "ReviewDecided" && t.EntityId == s1.Id);

    }

    [Fact]
    public async Task Report_TracesAiImageDraftsIntoArtworkVersions()
    {
        // TASK-431: nháp ảnh AI → version artwork (dùng nguyên / tải PNG gốc rồi tải lên), sinh lại, gỡ dấu
        var h = await AiHarness.CreateAsync();
        var chapterId = AiDemoSeeder.ChapterId;
        var page = Page.CreateNew(chapterId, 98, LayoutFormat.StandardPage, 1200, 1800, 300);
        var panel = Panel.Create(page.Id, 2, 1);
        h.Db.Pages.Add(page);
        h.Db.Panels.Add(panel);
        var def = PanelForge.Domain.Entities.Workflow.PipelineDefinition.Create(Guid.NewGuid(), "P");
        var pencil = PanelForge.Domain.Entities.Workflow.PipelineStage.Create(def.Id, "Pencil", "pencil", 1, allowedRole: WorkspaceRole.Artist, isInitial: true);
        h.Db.PipelineStages.Add(pencil);

        PanelForge.Domain.Entities.Ai.AiImageDraft Draft(Guid? parent = null)
        {
            var d = PanelForge.Domain.Entities.Ai.AiImageDraft.Create(Guid.NewGuid(), AiDemoSeeder.SeriesId, chapterId, page.Id, panel.Id,
                pencil.Id, AiImageTool.TextToImage, AiImageDraftPurpose.Draft, false, AiHarness.Artist, "trời mưa",
                "lớp học lúc mưa", "text-to-image@1", "[]", "[]", null, parent, "gemini", "imagen-x", seed: 42);
            d.Start(Guid.NewGuid());
            d.MarkReady(Guid.NewGuid(), "sha-" + Guid.NewGuid().ToString("N")[..6], "gemini", "imagen-x");
            return d;
        }
        var first = Draft();
        var regenerated = Draft(first.Id);
        var failed = PanelForge.Domain.Entities.Ai.AiImageDraft.Create(Guid.NewGuid(), AiDemoSeeder.SeriesId, chapterId, page.Id, panel.Id,
            pencil.Id, AiImageTool.TextToImage, AiImageDraftPurpose.Draft, false, AiHarness.Artist, null,
            "x", "text-to-image@1", "[]", "[]", null, null, "gemini", "imagen-x");
        failed.MarkFailed("TIMEOUT", null);

        var used = PanelForge.Domain.Entities.Assets.AssetReference.Create(Guid.NewGuid(), Guid.NewGuid(), chapterId, page.Id, pencil.Id, 1,
            null, "ai.png", AiHarness.Artist, panel.Id, sourceAiImageDraftId: regenerated.Id);
        regenerated.MarkUsed(used.Id, AiHarness.Artist);
        first.Discard(AiHarness.Artist);
        var redrawn = PanelForge.Domain.Entities.Assets.AssetReference.Create(Guid.NewGuid(), Guid.NewGuid(), chapterId, page.Id, pencil.Id, 2,
            null, "ve-lai.png", AiHarness.Artist, panel.Id, aiDownloadDraftIds: [regenerated.Id]);
        redrawn.ClearAiMark(AiHarness.Editor);
        var checkedManual = PanelForge.Domain.Entities.Assets.AssetReference.Create(Guid.NewGuid(), Guid.NewGuid(), chapterId, page.Id, pencil.Id, 3,
            null, "ve-tay.png", AiHarness.Artist, panel.Id);
        checkedManual.MarkAiDraftHashChecked();
        h.Db.AiImageDrafts.AddRange(first, regenerated, failed);
        h.Db.AssetReferences.AddRange(used, redrawn, checkedManual);
        await h.Db.SaveChangesAsync();

        var report = (await Report(h, AiHarness.Producer)).Value!;

        // Nháp có ảnh là Suggestion Kind=AiImage mang prompt/model/seed/người quyết; nháp lỗi không vào báo cáo
        var draftNode = report.Nodes.Single(n => n.Id == regenerated.Id);
        draftNode.NodeType.Should().Be("Suggestion");
        var d = JsonSerializer.SerializeToElement(draftNode.Details);
        d.GetProperty("Kind").GetString().Should().Be("AiImage");
        d.GetProperty("Prompt").GetString().Should().Be("lớp học lúc mưa");
        d.GetProperty("Model").GetString().Should().Be("imagen-x");
        d.GetProperty("Seed").GetInt32().Should().Be(42);
        d.GetProperty("decidedByUserId").GetGuid().Should().Be(AiHarness.Artist);
        draftNode.Summary.Should().Contain("khung 2");
        report.Nodes.Should().NotContain(n => n.Id == failed.Id);

        // Chuỗi: nháp đầu → sinh lại → version dùng nguyên; tải PNG gốc → version vẽ lại
        report.Edges.Should().Contain(new ProvenanceEdge(first.Id, regenerated.Id, "dependsOn"));
        report.Edges.Should().Contain(new ProvenanceEdge(regenerated.Id, used.Id, "originatedFrom"));
        report.Edges.Should().Contain(new ProvenanceEdge(regenerated.Id, redrawn.Id, "aiDownload"));

        // Artwork dùng nguyên là AI; bản vẽ lại chưa kiểm hash là Unassessed, bản đã kiểm hash là NoAiDetected (giữ người gỡ)
        string Origin(Guid id) => JsonSerializer.SerializeToElement(report.Nodes.Single(n => n.Id == id).Details)
            .GetProperty("origin").GetString()!;
        Origin(used.Id).Should().Be("AI");
        Origin(redrawn.Id).Should().Be("Unassessed");
        Origin(checkedManual.Id).Should().Be("NoAiDetected");
        var production = JsonSerializer.SerializeToElement(report.Nodes.Single(n => n.Id == redrawn.Id).Details).GetProperty("production");
        production.GetProperty("aiSource").GetString().Should().Be("Unassessed");
        production.GetProperty("AiMarkClearedByUserId").GetGuid().Should().Be(AiHarness.Editor);
        var checkedProduction = JsonSerializer.SerializeToElement(report.Nodes.Single(n => n.Id == checkedManual.Id).Details).GetProperty("production");
        checkedProduction.GetProperty("aiSource").GetString().Should().Be("NoAiDetected");

        report.Timeline.Should().Contain(t => t.EventType == "DecisionMade" && t.EntityId == regenerated.Id);
        report.Timeline.Should().Contain(t => t.EventType == "DecisionMade" && t.EntityId == first.Id && t.Summary.Contains("bỏ"));
        report.Stats.AiImageDrafts.Should().Be(2);
        report.Stats.UsedAiImageDrafts.Should().Be(1);
        report.Stats.AiArtworkVersions.Should().Be(1);
    }

    [Fact]
    public async Task Report_AiBackgroundKeptArtwork_IsAiOrigin_AndProductionCarriesStageOrder()
    {
        // TASK-456.25: artwork không có dòng AI nhưng khai báo giữ nền AI là origin AI / aiSource AiBackground; ca cũ giữ nguyên; thêm stageOrder
        var h = await AiHarness.CreateAsync();
        var chapterId = AiDemoSeeder.ChapterId;
        var page = Page.CreateNew(chapterId, 97, LayoutFormat.StandardPage, 1200, 1800, 300);
        h.Db.Pages.Add(page);
        var def = PanelForge.Domain.Entities.Workflow.PipelineDefinition.Create(Guid.NewGuid(), "P");
        var ink = PanelForge.Domain.Entities.Workflow.PipelineStage.Create(def.Id, "Ink", "ink", 3, allowedRole: WorkspaceRole.Artist, isInitial: true);
        h.Db.PipelineStages.Add(ink);

        PanelForge.Domain.Entities.Assets.AssetReference Art(int version, string file) =>
            PanelForge.Domain.Entities.Assets.AssetReference.Create(Guid.NewGuid(), Guid.NewGuid(), chapterId, page.Id, ink.Id, version,
                null, file, AiHarness.Artist);
        var kept = Art(1, "giu-nen.png");
        kept.AnswerAiBackground(true, AiHarness.Artist);
        var notKept = Art(2, "bo-nen.png");
        notKept.AnswerAiBackground(false, AiHarness.Artist);
        var unanswered = Art(3, "chua-tra-loi.png");
        h.Db.AssetReferences.AddRange(kept, notKept, unanswered);
        await h.Db.SaveChangesAsync();

        var report = (await Report(h, AiHarness.Producer)).Value!;

        JsonElement Node(Guid id) => JsonSerializer.SerializeToElement(report.Nodes.Single(n => n.Id == id).Details);
        Node(kept.Id).GetProperty("origin").GetString().Should().Be("AI");
        Node(kept.Id).GetProperty("production").GetProperty("aiSource").GetString().Should().Be("AiBackground");
        report.Nodes.Single(n => n.Id == kept.Id).Summary.Should().Contain("(giữ nền AI)");
        Node(notKept.Id).GetProperty("origin").GetString().Should().Be("Unassessed");
        Node(notKept.Id).GetProperty("production").GetProperty("aiSource").GetString().Should().Be("Unassessed");
        report.Nodes.Single(n => n.Id == notKept.Id).Summary.Should().NotContain("giữ nền AI");
        Node(unanswered.Id).GetProperty("origin").GetString().Should().Be("Unassessed");
        foreach (var id in new[] { kept.Id, notKept.Id, unanswered.Id })
            Node(id).GetProperty("production").GetProperty("stageOrder").GetInt32().Should().Be(3);
        report.Stats.AiArtworkVersions.Should().Be(1, "chỉ bản giữ nền AI được tính là version AI");
    }

    [Fact]
    public async Task Report_AssignsEvidenceLevels_System_SelfDeclared_AndEditorApproved()
    {
        // TASK-455: kiểm tra đủ 3 mức bằng chứng (System / SelfDeclared / EditorApproved) cho các dòng báo cáo,
        // phân biệt duyệt thật của Editor với tự duyệt (autoApproved) và trả về (Rejected).
        var h = await AiHarness.CreateAsync();
        var chapterId = AiDemoSeeder.ChapterId;
        var page = Page.CreateNew(chapterId, 96, LayoutFormat.StandardPage, 1200, 1800, 300);
        var panel = Panel.Create(page.Id, 1, 1);
        h.Db.Pages.Add(page);
        h.Db.Panels.Add(panel);
        var def = PanelForge.Domain.Entities.Workflow.PipelineDefinition.Create(Guid.NewGuid(), "P");
        var pencil = PanelForge.Domain.Entities.Workflow.PipelineStage.Create(def.Id, "Pencil", "pencil", 1, allowedRole: WorkspaceRole.Artist, isInitial: true);
        var ink = PanelForge.Domain.Entities.Workflow.PipelineStage.Create(def.Id, "Ink", "ink", 2, allowedRole: WorkspaceRole.Artist, isApprovalGate: false);
        var color = PanelForge.Domain.Entities.Workflow.PipelineStage.Create(def.Id, "Color", "color", 3, allowedRole: WorkspaceRole.Artist, isApprovalGate: true);
        h.Db.PipelineStages.AddRange(pencil, ink, color);

        var draft = PanelForge.Domain.Entities.Ai.AiImageDraft.Create(Guid.NewGuid(), AiDemoSeeder.SeriesId, chapterId, page.Id, panel.Id,
            pencil.Id, AiImageTool.TextToImage, AiImageDraftPurpose.Draft, false, AiHarness.Artist, null,
            "prompt", "text-to-image@1", "[]", "[]", null, null, "gemini", "imagen-x");
        draft.Start(Guid.NewGuid());
        draft.MarkReady(Guid.NewGuid(), new string('a', 64), "gemini", "imagen-x");
        h.Db.AiImageDrafts.Add(draft);

        PanelForge.Domain.Entities.Assets.AssetReference Art(
            Guid stageId, int version, string file,
            Guid? sourceDraftId = null, IReadOnlyCollection<Guid>? downloads = null, bool declined = false)
        {
            var r = PanelForge.Domain.Entities.Assets.AssetReference.Create(
                Guid.NewGuid(), Guid.NewGuid(), chapterId, page.Id, stageId, version,
                null, file, AiHarness.Artist, panel.Id,
                sourceAiImageDraftId: sourceDraftId, aiDownloadDraftIds: downloads, aiDownloadDeclined: declined);
            r.MarkAiDraftHashChecked();
            return r;
        }

        // System: dùng trực tiếp nháp AI chưa duyệt, bản tự duyệt không cổng, và bản bị trả về
        var directAiUnreviewed = Art(pencil.Id, 1, "ai-direct.png", sourceDraftId: draft.Id);
        var autoApprovedArt = Art(ink.Id, 1, "auto-approved.png");
        var rejectedArt = Art(color.Id, 1, "rejected.png");

        // SelfDeclared: khai giữ nền AI, khai không giữ nền AI, và khai không dùng nháp AI đã tải
        var selfBgKept = Art(color.Id, 2, "bg-kept.png");
        selfBgKept.AnswerAiBackground(true, AiHarness.Artist);
        var selfBgNotKept = Art(color.Id, 3, "bg-not-kept.png");
        selfBgNotKept.AnswerAiBackground(false, AiHarness.Artist);
        var selfDeclinedDownload = Art(color.Id, 4, "declined-dl.png", downloads: [draft.Id], declined: true);

        // EditorApproved: được Editor duyệt submission, được Editor gỡ dấu tải AI, hoặc Editor xác nhận dấu PassWithMark
        var editorApprovedArt = Art(color.Id, 5, "editor-approved.png");
        var editorClearedArt = Art(color.Id, 6, "editor-cleared.png", downloads: [draft.Id]);
        editorClearedArt.ClearAiMark(AiHarness.Editor);
        var editorAckArt = Art(ink.Id, 2, "editor-ack.png", sourceDraftId: draft.Id);

        h.Db.AssetReferences.AddRange(
            directAiUnreviewed, autoApprovedArt, rejectedArt,
            selfBgKept, selfBgNotKept, selfDeclinedDownload,
            editorApprovedArt, editorClearedArt, editorAckArt);

        var inkCell = PanelForge.Domain.Entities.Workflow.StageTask.Create(AiDemoSeeder.SeriesId, chapterId, ink.Id, page.Id);
        var colorCell = PanelForge.Domain.Entities.Workflow.StageTask.Create(AiDemoSeeder.SeriesId, chapterId, color.Id, page.Id);
        h.Db.StageTasks.AddRange(inkCell, colorCell);

        var autoSub = PanelForge.Domain.Entities.Workflow.StageTaskSubmission.Create(
            inkCell.Id, chapterId, AiHarness.Artist, 1, [autoApprovedArt.Id], autoApproved: true);
        var ackSub = PanelForge.Domain.Entities.Workflow.StageTaskSubmission.Create(
            inkCell.Id, chapterId, AiHarness.Artist, 2, [editorAckArt.Id], autoApproved: true, aiMarked: true);
        ackSub.AcknowledgeAi(AiHarness.Editor);
        var rejectedSub = PanelForge.Domain.Entities.Workflow.StageTaskSubmission.Create(
            colorCell.Id, chapterId, AiHarness.Artist, 1, [rejectedArt.Id], autoApproved: false);
        rejectedSub.Reject(AiHarness.Editor, "Chỉnh lại bóng");
        var approvedSub = PanelForge.Domain.Entities.Workflow.StageTaskSubmission.Create(
            colorCell.Id, chapterId, AiHarness.Artist, 2, [editorApprovedArt.Id], autoApproved: false);
        approvedSub.Approve(AiHarness.Editor);
        h.Db.StageTaskSubmissions.AddRange(autoSub, ackSub, rejectedSub, approvedSub);

        // Script revision: bản chưa chốt là System, bản nằm trong Snapshot là EditorApproved
        var scriptV1 = await AddRevisionAsync(h, ContentRevisionKind.Script, 1, "[]");
        var scriptV2 = await AddRevisionAsync(h, ContentRevisionKind.Script, 2, "[]", scriptV1.Id);
        var snapJson = AiJson.Serialize(new PanelForge.Application.Features.Chapters.Common.SnapshotManifest(
            chapterId, 1, [], null, [], [], [scriptV2.Id], []));
        h.Db.ChapterSnapshots.Add(ChapterSnapshot.Create(chapterId, 1, 1, AiHarness.Editor, snapJson, "snap-hash"));
        await h.Db.SaveChangesAsync();

        // Lettering event -> System
        page.AddElement("SPEECH_BALLOON", 10, 10, 200, 100, 1, AiHarness.Letterer, "Xin chào");
        h.Pages.Setup(p => p.GetEventsAsync(page.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(page.UncommittedEvents.ToList());

        var report = (await Report(h, AiHarness.Editor)).Value!;

        JsonElement Details(Guid id) => JsonSerializer.SerializeToElement(report.Nodes.Single(n => n.Id == id).Details);
        string Evidence(Guid id) => Details(id).GetProperty("evidenceLevel").GetString()!;
        string ProdEvidence(Guid id) => Details(id).GetProperty("production").GetProperty("evidenceLevel").GetString()!;

        // System
        Evidence(directAiUnreviewed.Id).Should().Be(ProvenanceEvidenceLevel.System);
        ProdEvidence(directAiUnreviewed.Id).Should().Be(ProvenanceEvidenceLevel.System);
        Evidence(autoApprovedArt.Id).Should().Be(ProvenanceEvidenceLevel.System, "tự duyệt không có Editor xem");
        Evidence(rejectedArt.Id).Should().Be(ProvenanceEvidenceLevel.System, "bị trả về không phải Editor duyệt");
        Evidence(autoSub.Id).Should().Be(ProvenanceEvidenceLevel.System);
        Evidence(rejectedSub.Id).Should().Be(ProvenanceEvidenceLevel.System);
        Evidence(scriptV1.Id).Should().Be(ProvenanceEvidenceLevel.System);
        var letteringNode = report.Nodes.Single(n => n.NodeType == "Revision" &&
            JsonSerializer.SerializeToElement(n.Details).TryGetProperty("kind", out var k) && k.GetString() == "Lettering");
        JsonSerializer.SerializeToElement(letteringNode.Details).GetProperty("evidenceLevel").GetString()
            .Should().Be(ProvenanceEvidenceLevel.System);

        // SelfDeclared
        Evidence(selfBgKept.Id).Should().Be(ProvenanceEvidenceLevel.SelfDeclared);
        ProdEvidence(selfBgKept.Id).Should().Be(ProvenanceEvidenceLevel.SelfDeclared);
        Evidence(selfBgNotKept.Id).Should().Be(ProvenanceEvidenceLevel.SelfDeclared);
        Evidence(selfDeclinedDownload.Id).Should().Be(ProvenanceEvidenceLevel.SelfDeclared);

        // EditorApproved
        Evidence(editorApprovedArt.Id).Should().Be(ProvenanceEvidenceLevel.EditorApproved);
        ProdEvidence(editorApprovedArt.Id).Should().Be(ProvenanceEvidenceLevel.EditorApproved);
        Evidence(editorClearedArt.Id).Should().Be(ProvenanceEvidenceLevel.EditorApproved);
        Evidence(editorAckArt.Id).Should().Be(ProvenanceEvidenceLevel.EditorApproved);
        Evidence(approvedSub.Id).Should().Be(ProvenanceEvidenceLevel.EditorApproved);
        Evidence(ackSub.Id).Should().Be(ProvenanceEvidenceLevel.EditorApproved);
        Evidence(scriptV2.Id).Should().Be(ProvenanceEvidenceLevel.EditorApproved);
    }

    [Fact]
    public async Task Report_DownloadOnlyArtwork_IsDisplayedAsCandidate_NotAssertedAsAi()
    {
        // TASK-455: artwork chỉ có AiDownloadDraftIds (không có bằng chứng AI khác) hiện là "ứng viên" (AiCandidate),
        // không khẳng định là AI và không cộng vào AiArtworkVersions.
        var h = await AiHarness.CreateAsync();
        var chapterId = AiDemoSeeder.ChapterId;
        var page = Page.CreateNew(chapterId, 95, LayoutFormat.StandardPage, 1200, 1800, 300);
        var panel = Panel.Create(page.Id, 1, 1);
        h.Db.Pages.Add(page);
        h.Db.Panels.Add(panel);
        var def = PanelForge.Domain.Entities.Workflow.PipelineDefinition.Create(Guid.NewGuid(), "P");
        var ink = PanelForge.Domain.Entities.Workflow.PipelineStage.Create(def.Id, "Ink", "ink", 2, allowedRole: WorkspaceRole.Artist, isApprovalGate: true);
        h.Db.PipelineStages.Add(ink);

        var draft = PanelForge.Domain.Entities.Ai.AiImageDraft.Create(Guid.NewGuid(), AiDemoSeeder.SeriesId, chapterId, page.Id, panel.Id,
            ink.Id, AiImageTool.LineArt, AiImageDraftPurpose.Draft, false, AiHarness.Artist, null,
            "ink prompt", "line-art@1", "[]", "[]", null, null, "gemini", "imagen-x");
        draft.Start(Guid.NewGuid());
        draft.MarkReady(Guid.NewGuid(), new string('b', 64), "gemini", "imagen-x");
        h.Db.AiImageDrafts.Add(draft);

        // 1. Chỉ có lượt tải nháp AI -> ứng viên, không khẳng định là AI
        var candidateOnly = PanelForge.Domain.Entities.Assets.AssetReference.Create(
            Guid.NewGuid(), Guid.NewGuid(), chapterId, page.Id, ink.Id, 1,
            null, "after-download.png", AiHarness.Artist, panel.Id, aiDownloadDraftIds: [draft.Id]);
        candidateOnly.MarkAiDraftHashChecked();

        // 2. Có lượt tải nháp AI VÀ được Editor duyệt submission -> vẫn là ứng viên, mức bằng chứng nâng lên EditorApproved
        var approvedCandidate = PanelForge.Domain.Entities.Assets.AssetReference.Create(
            Guid.NewGuid(), Guid.NewGuid(), chapterId, page.Id, ink.Id, 2,
            null, "after-download-approved.png", AiHarness.Artist, panel.Id, aiDownloadDraftIds: [draft.Id]);
        approvedCandidate.MarkAiDraftHashChecked();

        // 3. Có lượt tải nháp AI nhưng tự khai giữ nền AI -> có bằng chứng AI khác, là AI (AiBackground), không còn là ứng viên
        var downloadPlusBg = PanelForge.Domain.Entities.Assets.AssetReference.Create(
            Guid.NewGuid(), Guid.NewGuid(), chapterId, page.Id, ink.Id, 3,
            null, "download-plus-bg.png", AiHarness.Artist, panel.Id, aiDownloadDraftIds: [draft.Id]);
        downloadPlusBg.AnswerAiBackground(true, AiHarness.Artist);

        // 4. Có lượt tải nháp AI nhưng tự khai không dùng -> không phải ứng viên, không phải AI, SelfDeclared
        var declined = PanelForge.Domain.Entities.Assets.AssetReference.Create(
            Guid.NewGuid(), Guid.NewGuid(), chapterId, page.Id, ink.Id, 4,
            null, "declined.png", AiHarness.Artist, panel.Id, aiDownloadDraftIds: [draft.Id], aiDownloadDeclined: true);
        declined.MarkAiDraftHashChecked();

        h.Db.AssetReferences.AddRange(candidateOnly, approvedCandidate, downloadPlusBg, declined);

        var cell = PanelForge.Domain.Entities.Workflow.StageTask.Create(AiDemoSeeder.SeriesId, chapterId, ink.Id, page.Id);
        h.Db.StageTasks.Add(cell);
        var sub = PanelForge.Domain.Entities.Workflow.StageTaskSubmission.Create(
            cell.Id, chapterId, AiHarness.Artist, 1, [approvedCandidate.Id], autoApproved: false);
        sub.Approve(AiHarness.Editor);
        h.Db.StageTaskSubmissions.Add(sub);
        await h.Db.SaveChangesAsync();

        var report = (await Report(h, AiHarness.Producer)).Value!;

        ProvenanceNode RawNode(Guid id) => report.Nodes.Single(n => n.Id == id);
        JsonElement Details(Guid id) => JsonSerializer.SerializeToElement(RawNode(id).Details);

        // Ứng viên chưa duyệt
        Details(candidateOnly.Id).GetProperty("origin").GetString().Should().Be(ProvenanceOrigin.AiCandidate);
        Details(candidateOnly.Id).GetProperty("origin").GetString().Should().NotBe(ProvenanceOrigin.Ai);
        Details(candidateOnly.Id).GetProperty("evidenceLevel").GetString().Should().Be(ProvenanceEvidenceLevel.System);
        Details(candidateOnly.Id).GetProperty("production").GetProperty("aiSource").GetString().Should().Be("AiDownload");
        Details(candidateOnly.Id).GetProperty("production").GetProperty("isAiCandidate").GetBoolean().Should().BeTrue();
        RawNode(candidateOnly.Id).Summary.Should().Contain("ứng viên");
        report.Edges.Should().Contain(new ProvenanceEdge(draft.Id, candidateOnly.Id, "aiDownload"));

        // Ứng viên đã được Editor duyệt
        Details(approvedCandidate.Id).GetProperty("origin").GetString().Should().Be(ProvenanceOrigin.AiCandidate);
        Details(approvedCandidate.Id).GetProperty("evidenceLevel").GetString().Should().Be(ProvenanceEvidenceLevel.EditorApproved);
        Details(approvedCandidate.Id).GetProperty("production").GetProperty("isAiCandidate").GetBoolean().Should().BeTrue();

        // Có thêm bằng chứng giữ nền AI -> AI thật, không phải ứng viên
        Details(downloadPlusBg.Id).GetProperty("origin").GetString().Should().Be(ProvenanceOrigin.Ai);
        Details(downloadPlusBg.Id).GetProperty("evidenceLevel").GetString().Should().Be(ProvenanceEvidenceLevel.SelfDeclared);
        Details(downloadPlusBg.Id).GetProperty("production").GetProperty("aiSource").GetString().Should().Be("AiBackground");
        Details(downloadPlusBg.Id).GetProperty("production").GetProperty("isAiCandidate").GetBoolean().Should().BeFalse();

        // Khai không dùng nháp đã tải -> NoAiDetected, SelfDeclared, không phải ứng viên
        Details(declined.Id).GetProperty("origin").GetString().Should().Be(ProvenanceOrigin.NoAiDetected);
        Details(declined.Id).GetProperty("evidenceLevel").GetString().Should().Be(ProvenanceEvidenceLevel.SelfDeclared);
        Details(declined.Id).GetProperty("production").GetProperty("isAiCandidate").GetBoolean().Should().BeFalse();

        // Thống kê tách riêng AI khẳng định và ứng viên
        report.Stats.AiArtworkVersions.Should().Be(1, "chỉ bản khai giữ nền AI được khẳng định là AI");
        report.Stats.AiCandidateArtworkVersions.Should().Be(2, "hai bản chỉ có lượt tải nháp được đếm là ứng viên");
    }
}
