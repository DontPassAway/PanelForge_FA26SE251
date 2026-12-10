using FluentAssertions;
using PanelForge.Application.Common.Interfaces.Services;
using Moq;
using PanelForge.Application.Common;
using PanelForge.Application.Features.Consistency.Commands;
using PanelForge.Application.Features.Consistency.Commands.CheckPageVisualContinuity;
using PanelForge.Application.Features.Consistency.Common;
using PanelForge.Application.Features.Consistency.Models;
using PanelForge.Application.Features.Consistency.Queries;
using PanelForge.Domain.Entities.Assets;
using PanelForge.Domain.Entities.Bible;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Identity;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.UnitTests.Common;
using Xunit;

namespace PanelForge.UnitTests.Application.Consistency;

public class VisualConsistencyTests
{
    private sealed class VisualFixture
    {
        public readonly PanelForgeDbContext Db = InMemoryDb.Create();
        public readonly Guid UserId = Guid.NewGuid();
        public readonly Chapter Chapter;
        public readonly Scene Scene;
        public readonly Page Page;
        public readonly Panel Panel;
        public readonly BibleEntry Akira;
        public readonly User EditorUser;

        public VisualFixture()
        {
            var seriesId = Guid.NewGuid();
            var wsId = Guid.NewGuid();

            EditorUser = User.Create("editor@test.com", "Editor User");
            Db.Users.Add(EditorUser);

            Chapter = Chapter.Create(seriesId, 1, "Chương 1: Mở màn");
            Scene = Scene.Create(Chapter.Id, 1);
            Page = Page.CreateNew(Chapter.Id, 1, LayoutFormat.StandardPage, 1200, 1800, 300);
            Panel = Panel.Create(Page.Id, 1, 1, sceneId: Scene.Id);

            var bible = SeriesBible.Create(seriesId, wsId, "Bible Series");
            Akira = bible.AddEntry(BibleEntryCategory.Character, "AKIRA", "Akira", "Nhân vật chính");
            Akira.AddRevision("v1", "{}", "hash-akira", isInitialVersion: true)
                 .Lock(UserId);

            Db.Chapters.Add(Chapter);
            Db.Scenes.Add(Scene);
            Db.Pages.Add(Page);
            Db.Panels.Add(Panel);
            Db.SeriesBibles.Add(bible);

            var line = ScriptLine.Create(Scene.Id, 1, "Chào mọi người", null);
            line.AssignToPanel(Panel.Id);
            Db.ScriptLines.Add(line);
            Db.ScriptLineBibleLinks.Add(ScriptLineBibleLink.Create(line.Id, Akira.Id));

            var sha = new string('a', 64);
            var asset = Asset.Create(wsId, sha, 1024, "image/png");
            Db.Assets.Add(asset);

            var art = AssetReference.Create(asset.Id, wsId, Chapter.Id, Page.Id, Guid.NewGuid(), 1, "ARTWORK", "akira_panel.png", UserId, Panel.Id);
            Db.AssetReferences.Add(art);

            Db.SaveChanges();
        }

        /// <summary>Vision giả lập: điểm 0.8; dưới ngưỡng thì ghi finding IMAGE_INCONSISTENCY như ImageConsistencyService thật.</summary>
        public readonly Mock<IImageConsistencyService> Vision = new();

        public Task<Result<VisualConsistencyReportDto>> RunCheck(decimal? threshold = null)
        {
            Vision.Setup(v => v.CheckPanelConsistencyAsync(It.IsAny<Guid>(), null, It.IsAny<decimal?>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
                .Returns(async (Guid panelId, string? _, decimal? t, Guid? _, CancellationToken ct) =>
                {
                    var limit = t ?? ConsistencyChecker.DefaultVisualSimilarityThreshold;
                    Guid? findingId = null;
                    if (0.8m < limit)
                    {
                        var finding = ConsistencyFinding.Create(Chapter.Id, ConsistencyChecker.ImageInconsistency,
                            ConsistencyFindingSeverity.Warning, "Lệch tóc", $"fp-{panelId}",
                            $"{{\"panelId\":\"{panelId}\",\"similarityScore\":0.8,\"characterName\":\"Akira\"}}", bibleEntryId: Akira.Id);
                        Db.ConsistencyFindings.Add(finding);
                        await Db.SaveChangesAsync(ct);
                        findingId = finding.Id;
                    }
                    return new ImageConsistencyResultDto(panelId, Akira.Id, "Akira", 1, 0.8m, limit, 0.8m >= limit, "ok",
                        Array.Empty<ImageConsistencyDeviationDto>(), findingId);
                });
            var handler = new RunVisualConsistencyCheckCommandHandler(Db, Vision.Object);
            return handler.Handle(new RunVisualConsistencyCheckCommand(Chapter.Id, UserId, threshold), default);
        }

        public Task<Result<VisualConsistencyReportDto>> GetReport(decimal? threshold = null) =>
            new GetVisualConsistencyReportQueryHandler(Db).Handle(new GetVisualConsistencyReportQuery(Chapter.Id, threshold), default);

        public Task<Result<ConsistencyFindingDto>> Triage(Guid findingId, ConsistencyFindingStatus decision, string? note)
        {
            var handler = new TriageConsistencyFindingCommandHandler(Db);
            return handler.Handle(new TriageConsistencyFindingCommand(Chapter.Id, findingId, EditorUser.Id, decision, note), default);
        }
    }

    [Fact]
    public async Task RunVisualConsistencyCheck_CallsVisionPerPanel_AndReportsRealCounts()
    {
        var f = new VisualFixture();

        var result = await f.RunCheck();

        result.IsSuccess.Should().BeTrue();
        var report = result.Value!;
        report.ChapterId.Should().Be(f.Chapter.Id);
        report.Threshold.Should().Be(ConsistencyChecker.DefaultVisualSimilarityThreshold);
        report.TotalEvaluated.Should().Be(1);
        report.PassedCount.Should().Be(1);
        report.DeviationCount.Should().Be(0);
        f.Vision.Verify(v => v.CheckPanelConsistencyAsync(f.Panel.Id, null, It.IsAny<decimal?>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task RunVisualConsistencyCheck_SkippedPanel_IsNotCountedAsPassed_AndIsListedWithReason()
    {
        // TASK-400: panel không xác định được mục Bible trước đây lặng lẽ biến mất khỏi báo cáo, chương trông như "đạt hết"
        var f = new VisualFixture();
        var bare = Panel.Create(f.Page.Id, 2, 2, "{}", f.Scene.Id);
        f.Db.Panels.Add(bare);
        f.Db.SaveChanges();
        f.Vision.Setup(v => v.CheckPanelConsistencyAsync(It.IsAny<Guid>(), null, It.IsAny<decimal?>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid id, string? _, decimal? _, Guid? _, CancellationToken _) => id == bare.Id
                ? new ImageConsistencyResultDto(id, null, null, null, 0m, 0.75m, false, "Panel chưa xác định nhân vật", [], Skipped: true)
                : new ImageConsistencyResultDto(id, f.Akira.Id, "Akira", 1, 0.9m, 0.75m, true, "ok", []));

        var result = await new RunVisualConsistencyCheckCommandHandler(f.Db, f.Vision.Object)
            .Handle(new RunVisualConsistencyCheckCommand(f.Chapter.Id, f.UserId, null), default);

        var report = result.Value!;
        report.TotalEvaluated.Should().Be(1);
        report.PassedCount.Should().Be(1);
        report.SkippedCount.Should().Be(1);
        report.SkippedPanels.Should().ContainSingle(p => p.PanelId == bare.Id && p.PanelNumber == 2
            && p.PageNumber == f.Page.PageNumber && p.Reason.Contains("chưa xác định"));
    }

    [Fact]
    public async Task RunVisualConsistencyCheck_RetiresLegacyHashFindings_AndGetReportDoesNotRunAi()
    {
        var f = new VisualFixture();
        var legacy = ConsistencyFinding.Create(f.Chapter.Id, ConsistencyChecker.VisualCharacterDeviation,
            ConsistencyFindingSeverity.Blocking, "Điểm giả", "fp-legacy", "{}");
        f.Db.ConsistencyFindings.Add(legacy);
        f.Db.SaveChanges();

        (await f.GetReport()).Value!.DeviationCount.Should().Be(0, "GET chỉ đọc finding thật, không tự chạy kiểm");
        f.Vision.Verify(v => v.CheckPanelConsistencyAsync(It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<decimal?>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()), Times.Never);

        (await f.RunCheck()).IsSuccess.Should().BeTrue();
        legacy.Status.Should().NotBe(ConsistencyFindingStatus.Open);
    }

    [Fact]
    public async Task RunVisualConsistencyCheck_FlagsDeviations_WhenThresholdIsHigh()
    {
        var f = new VisualFixture();

        // Đặt ngưỡng cao 0.99 để đảm bảo mọi điểm dưới 0.99 đều bị gắn cờ là deviation
        var result = await f.RunCheck(0.99m);

        result.IsSuccess.Should().BeTrue();
        var report = result.Value!;
        report.DeviationCount.Should().BeGreaterThan(0);
        report.Deviations.Should().Contain(d => d.IsDeviation && d.SimilarityScore == 0.8m);
        report.Deviations.First().Threshold.Should().Be(0.99m);
    }

    [Fact]
    public async Task TriageVisualDeviation_UpdatesFindingStatus_AndRecordsEditorDecision()
    {
        var f = new VisualFixture();
        var checkResult = await f.RunCheck(0.99m);
        checkResult.IsSuccess.Should().BeTrue();

        var findingId = checkResult.Value!.Deviations.First().FindingId;

        // Editor xác nhận lỗi (Confirmed)
        var triageResult = await f.Triage(findingId, ConsistencyFindingStatus.Confirmed, "Đúng là vẽ lệch so với Character Sheet khóa v1.");

        triageResult.IsSuccess.Should().BeTrue();
        triageResult.Value!.Status.Should().Be(ConsistencyFindingStatus.Confirmed);
        triageResult.Value!.TriageNote.Should().Be("Đúng là vẽ lệch so với Character Sheet khóa v1.");
        triageResult.Value!.TriagedByUserId.Should().Be(f.EditorUser.Id);

        // Đọc lại report kiểm tra trạng thái
        var reportResult = await f.GetReport(0.99m);
        reportResult.IsSuccess.Should().BeTrue();
        var deviation = reportResult.Value!.Deviations.First(d => d.FindingId == findingId);
        deviation.Status.Should().Be(ConsistencyFindingStatus.Confirmed);
        deviation.TriageNote.Should().Be("Đúng là vẽ lệch so với Character Sheet khóa v1.");
    }

    [Fact]
    public async Task TriageVisualDeviation_RequiresNote_WhenIgnoredOrNeedsClarification()
    {
        var f = new VisualFixture();
        var checkResult = await f.RunCheck(0.99m);
        var findingId = checkResult.Value!.Deviations.First().FindingId;

        // Bỏ qua nhưng không ghi lý do -> lỗi validation BR-21
        var failResult = await f.Triage(findingId, ConsistencyFindingStatus.Ignored, null);
        failResult.IsSuccess.Should().BeFalse();
        failResult.ErrorCode.Should().Be(ResultErrorCodes.Validation);

        // Bỏ qua có ghi lý do -> thành công
        var successResult = await f.Triage(findingId, ConsistencyFindingStatus.Ignored, "Chấp nhận góc vẽ nghiêng 45 độ theo phong cách cảnh.");
        successResult.IsSuccess.Should().BeTrue();
        successResult.Value!.Status.Should().Be(ConsistencyFindingStatus.Ignored);
    }

    [Fact]
    public async Task VisualConsistency_BlocksNonEditableChapter_AndPassesUserId()
    {
        var f = new VisualFixture();
        f.Vision.Setup(v => v.CheckPanelConsistencyAsync(It.IsAny<Guid>(), null, It.IsAny<decimal?>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ImageConsistencyResultDto(f.Panel.Id, f.Akira.Id, "Akira", 1, 0.9m, 0.75m, true, "ok", []));

        var pageRes = await new CheckPageVisualContinuityCommandHandler(f.Db, f.Vision.Object)
            .Handle(new CheckPageVisualContinuityCommand(f.Page.Id, f.UserId), default);
        pageRes.IsSuccess.Should().BeTrue();
        f.Vision.Verify(v => v.CheckPanelConsistencyAsync(f.Panel.Id, null, null, f.UserId, It.IsAny<CancellationToken>()), Times.Once);

        typeof(Chapter).GetProperty(nameof(Chapter.Status))!.SetValue(f.Chapter, ChapterStatus.ChapterApproved);
        await f.Db.SaveChangesAsync();

        var blockedChapter = await f.RunCheck();
        blockedChapter.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        var blockedPage = await new CheckPageVisualContinuityCommandHandler(f.Db, f.Vision.Object)
            .Handle(new CheckPageVisualContinuityCommand(f.Page.Id, f.UserId), default);
        blockedPage.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
    }
}
