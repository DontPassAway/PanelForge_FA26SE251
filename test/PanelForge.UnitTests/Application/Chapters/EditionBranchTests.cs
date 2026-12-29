using FluentAssertions;
using Moq;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Chapters.Commands.Editions;
using PanelForge.Application.Features.Chapters.Common;
using PanelForge.Application.Features.Chapters.Models;
using PanelForge.Application.Features.Chapters.Queries.GetEditionPages;
using PanelForge.Application.Features.Chapters.Queries.GetEditionReadiness;
using PanelForge.Application.Features.Chapters.Queries.GetMyEditionTasks;
using PanelForge.Application.Features.Chapters.Queries.GetTranslationWorkspace;
using PanelForge.Domain.Entities.Ai;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Identity;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Domain.Events;
using System.Text.Json;
using System.Text.Json.Serialization;
using PanelForge.Infrastructure.Persistence;
using PanelForge.UnitTests.Common;
using Xunit;
using DomainSeries = PanelForge.Domain.Entities.Content.Series;

namespace PanelForge.UnitTests.Application.Chapters;

/// <summary>BR-34: ấn bản dịch rẽ nhánh từ bản gốc — mở/giao việc, lớp bóng riêng, quyền theo người được giao.</summary>
public class EditionBranchTests
{
    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    private readonly Mock<IPageRepository> _pages = new();
    private readonly Guid _producerId = Guid.NewGuid();
    private readonly Guid _lettererId = Guid.NewGuid();
    private readonly Guid _otherLettererId = Guid.NewGuid();
    private readonly Guid _editorId = Guid.NewGuid();
    private readonly DomainSeries _series;
    private readonly Chapter _chapter;
    private readonly Page _page;
    private readonly Guid _balloonId;

    public EditionBranchTests()
    {
        var studio = StudioWorkspace.Create("Studio Moon", _producerId);
        _db.StudioWorkspaces.Add(studio);
        _db.WorkspaceMembers.AddRange(
            WorkspaceMember.Create(studio.Id, _producerId, WorkspaceRole.Producer),
            WorkspaceMember.Create(studio.Id, _lettererId, WorkspaceRole.Member),
            WorkspaceMember.Create(studio.Id, _otherLettererId, WorkspaceRole.Member),
            WorkspaceMember.Create(studio.Id, _editorId, WorkspaceRole.Member));

        _series = DomainSeries.Create(studio.Id, "Moon Blade", ReadingDirection.RightToLeft, genre: "Fantasy");
        _series.SetLanguages("vi", ["vi", "en"]);
        _db.Series.Add(_series);
        _db.SeriesWorkSlots.AddRange(
            TestSlot.Of(_series.Id, _lettererId, WorkspaceRole.Letterer),
            TestSlot.Of(_series.Id, _otherLettererId, WorkspaceRole.Letterer),
            TestSlot.Of(_series.Id, _editorId, WorkspaceRole.Editor));

        _chapter = Chapter.Create(_series.Id, 1, "Khởi đầu").InProduction();
        _chapter.Approve();
        _db.Chapters.Add(_chapter);

        _page = Page.CreateNew(_chapter.Id, 1, default, 1200, 1800, 300);
        _page.AddElement("SPEECH_BALLOON", 50, 50, 200, 100, 1, _producerId, content: "Xin chào");
        _balloonId = _page.Elements.Keys.Single();
        _db.Pages.Add(_page);
        _pages.Setup(p => p.GetAsync(_page.Id, It.IsAny<CancellationToken>())).ReturnsAsync(_page);

        _db.ChapterEditions.Add(ChapterEdition.Create(_chapter.Id, "en"));
        _db.SaveChanges();
    }

    private Task<Result<ChapterEditionDto>> Open(Guid by, Guid assignee) =>
        new OpenEditionCommandHandler(_db, _pages.Object).Handle(new OpenEditionCommand(_chapter.Id, "en", assignee, by), default);

    private Task<Result<TranslationElementDto>> Upsert(Guid by, Guid? elementId, string? text, int? expected = null) =>
        new UpsertTranslationElementCommandHandler(_db, _pages.Object).Handle(new UpsertTranslationElementCommand(
            _page.Id, "en", elementId, "SPEECH_BALLOON", 60, 60, 220, 110, 0, 2, text, null, null, expected, by), default);

    [Fact]
    public void Domain_Branch_CopiesTextBalloonsAndLegacyTranslation_Once()
    {
        _page.UpdateElementTranslation(_balloonId, "en", "Hello", _producerId);

        _page.BranchTranslationLayer("en", _producerId).Should().Be(1);
        _page.BranchTranslationLayer("en", _producerId).Should().Be(0);

        var copy = _page.ActiveTranslationLayer("en").Single();
        copy.SourceElementId.Should().Be(_balloonId);
        copy.SourceText.Should().Be("Xin chào");
        copy.Content.Should().Be("Hello");
        copy.X.Should().Be(50);
        _page.Elements.Should().HaveCount(1, "lớp bản dịch tách khỏi bóng gốc");
    }

    [Theory]
    [InlineData(null, TranslationDisposition.Pending)]
    [InlineData("Hello", TranslationDisposition.Translated)]
    public void Domain_ReplaysEventsWithoutDisposition(string? text, TranslationDisposition expected)
    {
        var id = Guid.NewGuid();
        var originalEvent = new TranslationElementUpsertedEvent(
            Guid.NewGuid(), DateTimeOffset.UtcNow, _page.Id, "en", id, _balloonId,
            "SPEECH_BALLOON", 1, 50, 50, 200, 100, 0, text, null, null, null,
            "Xin chào", null, _lettererId);
        var json = JsonSerializer.Serialize(originalEvent, new JsonSerializerOptions
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        });
        json.Should().NotContain("Disposition");
        _page.Apply(JsonSerializer.Deserialize<TranslationElementUpsertedEvent>(json)!);

        _page.ActiveTranslationLayer("en").Single(e => e.ElementId == id)
            .EffectiveDisposition.Should().Be(expected);
    }

    [Fact]
    public void Domain_Upsert_KeepsOverflowAckOnlyWhileTextAndBoxUnchanged()
    {
        _page.BranchTranslationLayer("en", _producerId);
        var id = _page.ActiveTranslationLayer("en").Single().ElementId;

        _page.UpsertTranslationElement("en", id, "SPEECH_BALLOON", 50, 50, 200, 100, 0, 1, "Hi", null, "Tên riêng dài", _lettererId);
        _page.UpsertTranslationElement("en", id, "SPEECH_BALLOON", 70, 50, 200, 100, 0, 1, "Hi", null, null, _lettererId);
        _page.TranslationLayers["en"][id].OverflowAckReason.Should().Be("Tên riêng dài", "chỉ dời vị trí");

        _page.UpsertTranslationElement("en", id, "SPEECH_BALLOON", 70, 50, 200, 100, 0, 1, "Hello", null, null, _lettererId);
        _page.TranslationLayers["en"][id].OverflowAckReason.Should().BeNull("đổi chữ thì xác nhận cũ hết hiệu lực");
    }

    [Fact]
    public void Domain_Upsert_BySourceIdAddedAfterBranch_CreatesLinkedBalloonOnce()
    {
        _page.BranchTranslationLayer("en", _producerId);
        _page.AddElement("SPEECH_BALLOON", 300, 300, 200, 100, 2, _producerId, content: "Tạm biệt");
        var lateSourceId = _page.Elements.Keys.Single(k => k != _balloonId);

        var id = _page.UpsertTranslationElement("en", lateSourceId, "SPEECH_BALLOON", 300, 300, 200, 100, 0, 2, "Bye", null, null, _lettererId);
        var again = _page.UpsertTranslationElement("en", lateSourceId, "SPEECH_BALLOON", 300, 300, 200, 100, 0, 2, "Goodbye", null, null, _lettererId);

        again.Should().Be(id);
        var created = _page.TranslationLayers["en"][id];
        created.SourceElementId.Should().Be(lateSourceId);
        created.SourceText.Should().Be("Tạm biệt");
        created.Content.Should().Be("Goodbye");
        _page.ActiveTranslationLayer("en").Should().HaveCount(2);
    }

    [Fact]
    public async Task Open_ByNonProducer_IsForbidden()
    {
        var result = await Open(_lettererId, _lettererId);

        result.ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        _page.TranslationLayers.Should().BeEmpty();
    }

    [Fact]
    public async Task PlatformAdmin_CannotOpenEdition_OrChangeAssignee()
    {
        var admin = User.Create("admin@test.com", "Admin", role: SystemRole.Admin);
        _db.Users.Add(admin);
        _db.SaveChanges();

        (await Open(admin.Id, _lettererId)).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        _page.TranslationLayers.Should().BeEmpty();

        await Open(_producerId, _lettererId);
        var reassign = await new AssignEditionCommandHandler(_db).Handle(
            new AssignEditionCommand(_chapter.Id, "en", _otherLettererId, admin.Id), default);
        reassign.ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        _db.ChapterEditions.Single(e => e.LanguageCode == "en").AssigneeUserId.Should().Be(_lettererId);
    }

    /// <summary>Plan 41: ai trong Studio cũng nhận dịch được, trừ người đã Duyệt ở Series (REVIEWER_LOCKED).</summary>
    [Theory]
    [InlineData(WorkspaceRole.Editor, false)]
    [InlineData(WorkspaceRole.Writer, true)]
    [InlineData(WorkspaceRole.Artist, true)]
    public async Task OpenAndReassign_AssigneeBlockedOnlyByWorkConflict(WorkspaceRole role, bool allowed)
    {
        var assignee = Guid.NewGuid();
        _db.WorkspaceMembers.Add(WorkspaceMember.Create(_series.WorkspaceId, assignee, WorkspaceRole.Member));
        _db.SeriesWorkSlots.Add(TestSlot.Of(_series.Id, assignee, role));
        await _db.SaveChangesAsync();
        var result = await Open(_producerId, assignee);

        result.IsSuccess.Should().Be(allowed, result.ErrorMessage);
        if (allowed) return;
        result.ErrorCode.Should().Be(ResultErrorCodes.WorkConflict);
        (await Open(_producerId, _lettererId)).IsSuccess.Should().BeTrue();
        var reassigned = await new AssignEditionCommandHandler(_db).Handle(
            new AssignEditionCommand(_chapter.Id, "en", assignee, _producerId), default);
        reassigned.ErrorCode.Should().Be(ResultErrorCodes.WorkConflict);
    }

    [Fact]
    public async Task OpenAndAssign_StoreDueDate_KeepItWhenOmitted_AndRejectPastDue()
    {
        var past = await new OpenEditionCommandHandler(_db, _pages.Object).Handle(
            new OpenEditionCommand(_chapter.Id, "en", _lettererId, _producerId, DateTime.UtcNow.AddDays(-1)), default);
        past.ErrorCode.Should().Be(ResultErrorCodes.Validation);

        var due = DateTime.UtcNow.AddDays(5);
        var opened = await new OpenEditionCommandHandler(_db, _pages.Object).Handle(
            new OpenEditionCommand(_chapter.Id, "en", _lettererId, _producerId, due), default);
        opened.Value!.DueDate.Should().BeCloseTo(due, TimeSpan.FromSeconds(1));

        var assign = new AssignEditionCommandHandler(_db);
        var reassigned = await assign.Handle(new AssignEditionCommand(_chapter.Id, "en", _otherLettererId, _producerId), default);
        reassigned.Value!.DueDate.Should().BeCloseTo(due, TimeSpan.FromSeconds(1), "bỏ trống hạn thì giữ hạn cũ");

        var later = DateTime.UtcNow.AddDays(9);
        var moved = await assign.Handle(new AssignEditionCommand(_chapter.Id, "en", _otherLettererId, _producerId, later), default);
        moved.Value!.DueDate.Should().BeCloseTo(later, TimeSpan.FromSeconds(1), "cùng người, chỉ đổi hạn");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Open_AndAssignBeforeAnyPageIsReady(bool inProduction)
    {
        var chapter = Chapter.Create(_series.Id, 10, "Chương mới");
        if (inProduction) chapter.InProduction();
        _db.Chapters.Add(chapter);
        await _db.SaveChangesAsync();

        var result = await new OpenEditionCommandHandler(_db, _pages.Object)
            .Handle(new OpenEditionCommand(chapter.Id, "en", _lettererId, _producerId), default);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value!.IsOpened.Should().BeTrue();
        result.Value.AssigneeUserId.Should().Be(_lettererId);
    }

    /// <summary>Chương AI cũ chưa có lưới: bản dịch vẫn mở khi Editor đang sửa và khoá khi đã nộp, như trước.</summary>
    [Fact]
    public async Task AiChapterWithoutGrid_KeepsOldTranslationLock()
    {
        _series.SetAiImageLevel(AiImageLevel.DraftPerStep);
        var chapter = Chapter.Create(_series.Id, 12, "Chương AI cũ").InProduction();
        var page = Page.CreateNew(chapter.Id, 1, default, 1200, 1800, 300);
        _db.Chapters.Add(chapter);
        _db.Pages.Add(page);
        await _db.SaveChangesAsync();

        (await EditionWorkGuard.PageTranslationLocksAsync(_db, chapter, [page.Id], default))[page.Id].Should().BeNull();

        _db.AiChapterSubmissions.Add(AiChapterSubmission.Create(_series.WorkspaceId, _series.Id, chapter.Id,
            AiChapterSubmissionAction.Submitted, _editorId));
        await _db.SaveChangesAsync();
        (await EditionWorkGuard.PageTranslationLocksAsync(_db, chapter, [page.Id], default))[page.Id]
            .Should().Be(EditionWorkGuard.AiSubmittedLock);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task TranslationOpensOnEditorPencil_WithoutWaitingForOriginalLetter(bool pencilApprovedByEditor, bool aiSeries)
    {
        var chapter = Chapter.Create(_series.Id, 11, "Đang sản xuất").InProduction();
        var page = Page.CreateNew(chapter.Id, 1, default, 1200, 1800, 300);
        _db.Chapters.Add(chapter);
        _db.Pages.Add(page);
        if (aiSeries)
        {
            // Chương AI có lưới chỉ theo ô Pencil. Đã duyệt: dòng nộp cũ không khoá lại. Chưa duyệt: "chưa nộp" không mở sớm.
            _series.SetAiImageLevel(AiImageLevel.DraftPerStep);
            if (pencilApprovedByEditor) _db.AiChapterSubmissions.Add(AiChapterSubmission.Create(_series.WorkspaceId, _series.Id, chapter.Id,
                AiChapterSubmissionAction.Submitted, _editorId));
        }
        _pages.Setup(p => p.GetAsync(page.Id, It.IsAny<CancellationToken>())).ReturnsAsync(page);
        var pipeline = PipelineDefinition.Create(Guid.NewGuid(), "Quy trình", seriesId: _series.Id);
        var pencilStage = pipeline.AddStage("Phác hoạ", "sketch", 1, "#3B82F6", WorkspaceRole.Artist);
        var letterStage = pipeline.AddStage("Đặt chữ", "letter", 2, "#EC4899", WorkspaceRole.Letterer);
        _db.PipelineDefinitions.Add(pipeline);
        _db.PipelineStages.AddRange(pencilStage, letterStage);
        _series.SetPipelineDefinition(pipeline.Id);
        var pencil = StageTask.Create(_series.Id, chapter.Id, pencilStage.Id, page.Id);
        pencil.AssignTo(Guid.NewGuid(), true);
        pencil.Start(true);
        pencil.Submit(Guid.NewGuid(), isApprovalGate: true);
        pencil.OpenReview(pencilApprovedByEditor ? _editorId : _producerId);
        pencil.Approve();
        var letter = StageTask.Create(_series.Id, chapter.Id, letterStage.Id, page.Id);
        letter.AssignTo(Guid.NewGuid(), true);
        letter.Start(true);
        _db.StageTasks.AddRange(pencil, letter);
        await _db.SaveChangesAsync();

        var opened = await new OpenEditionCommandHandler(_db, _pages.Object)
            .Handle(new OpenEditionCommand(chapter.Id, "en", _lettererId, _producerId), default);
        opened.IsSuccess.Should().BeTrue(opened.ErrorMessage);

        var workspace = new GetTranslationWorkspaceQueryHandler(_db, _pages.Object);
        var writer = new UpsertTranslationElementCommandHandler(_db, _pages.Object);
        var edit = new UpsertTranslationElementCommand(page.Id, "en", null, "SPEECH_BALLOON",
            60, 60, 220, 110, 0, 2, "Hi", null, null, null, _lettererId);

        // Letter bản gốc mới InProgress: bản dịch vẫn mở ngay khi Editor duyệt Pencil.
        var after = await workspace.Handle(new GetTranslationWorkspaceQuery(chapter.Id, "en", _lettererId), default);
        after.Value!.Pages.Should().ContainSingle().Which.EditLockReason
            .Should().Be(pencilApprovedByEditor ? null : "waitingForPencil");
        after.Value.Pages.Single().CanEdit.Should().Be(pencilApprovedByEditor);
        var other = await workspace.Handle(new GetTranslationWorkspaceQuery(chapter.Id, "en", _otherLettererId), default);
        other.Value!.Pages.Should().ContainSingle().Which.CanEdit.Should().BeFalse();
        var edited = await writer.Handle(edit, default);
        edited.IsSuccess.Should().Be(pencilApprovedByEditor, edited.ErrorMessage);
        page.Elements.Should().BeEmpty("bóng dịch riêng không sửa Original");
    }

    [Fact]
    public async Task Readiness_CountsPencilAutoApprovedBeforeGate_AndNamesAwaitedStage()
    {
        var chapter = Chapter.Create(_series.Id, 12, "Pencil tự duyệt").InProduction();
        var page1 = Page.CreateNew(chapter.Id, 1, default, 1200, 1800, 300);
        var page2 = Page.CreateNew(chapter.Id, 2, default, 1200, 1800, 300);
        _db.Chapters.Add(chapter);
        _db.Pages.AddRange(page1, page2);
        var pipeline = PipelineDefinition.Create(Guid.NewGuid(), "Quy trình", seriesId: _series.Id);
        var pencilStage = pipeline.AddStage("Phác hoạ", "sketch", 1, "#3B82F6", WorkspaceRole.Artist);
        var letterStage = pipeline.AddStage("Đặt chữ", "letter", 2, "#EC4899", WorkspaceRole.Letterer);
        _db.PipelineDefinitions.Add(pipeline);
        _db.PipelineStages.AddRange(pencilStage, letterStage);
        _series.SetPipelineDefinition(pipeline.Id);

        StageTask Task(Guid stageId, Guid pageId)
        {
            var t = StageTask.Create(_series.Id, chapter.Id, stageId, pageId);
            t.AssignTo(Guid.NewGuid(), true);
            t.Start(true);
            return t;
        }
        // Series cũ tắt cổng Pencil: nộp là tự duyệt, không có người duyệt.
        var pencil1 = Task(pencilStage.Id, page1.Id);
        pencil1.Submit(Guid.NewGuid(), isApprovalGate: false);
        var pencil2 = Task(pencilStage.Id, page2.Id);
        var letter1 = Task(letterStage.Id, page1.Id);
        var letter2 = Task(letterStage.Id, page2.Id);
        _db.StageTasks.AddRange(pencil1, pencil2, letter1, letter2);
        await _db.SaveChangesAsync();

        var result = await new GetEditionReadinessQueryHandler(_db)
            .Handle(new GetEditionReadinessQuery(chapter.Id), default);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value!.Pages.Select(p => (p.PageNumber, p.LockReason, p.AwaitingStageName)).Should().Equal(
            (1, (string?)null, (string?)null),
            (2, "waitingForPencil", "Phác hoạ"));
    }

    [Fact]
    public async Task Open_BranchesLayer_AssignsAndNotifies()
    {
        var result = await Open(_producerId, _lettererId);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value!.IsOpened.Should().BeTrue();
        result.Value.AssigneeUserId.Should().Be(_lettererId);
        result.Value.Status.Should().Be(EditionStatus.Draft);
        _page.ActiveTranslationLayer("en").Should().ContainSingle(e => e.SourceElementId == _balloonId);
        _db.Notifications.Should().ContainSingle(n => n.UserId == _lettererId);
        _chapter.Status.Should().Be(ChapterStatus.ChapterApproved, "mở ấn bản không mở lại giai đoạn nào");

        (await Open(_producerId, _lettererId)).ErrorCode.Should().Be(ResultErrorCodes.Conflict);
    }

    [Fact]
    public async Task Upsert_BeforeOpen_IsConflict()
    {
        var result = await Upsert(_lettererId, null, "Hello");

        result.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
    }

    [Fact]
    public async Task Upsert_OnlyAssignee_CanWrite_ProducerAndOtherLettererAreForbidden()
    {
        await Open(_producerId, _lettererId);
        var copyId = _page.ActiveTranslationLayer("en").Single().ElementId;

        // Quyết định 15: Người khác (Letterer khác) bị cấm (403)
        (await Upsert(_otherLettererId, copyId, "Hey")).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);

        // Quyết định 15: Producer ghi bóng dịch cũng bị cấm (403)
        (await Upsert(_producerId, null, "BOOM")).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);

        // Chỉ người đang được giao (_lettererId) ghi được
        var mine = await Upsert(_lettererId, copyId, "Hello", expected: 1);
        mine.IsSuccess.Should().BeTrue(mine.ErrorMessage);
        mine.Value!.Text.Should().Be("Hello");

        (await Upsert(_lettererId, copyId, "Stale", expected: 1)).ErrorCode.Should().Be(ResultErrorCodes.StaleData);
    }

    private Task<Result<bool>> AssignPages(Guid by, Guid? assignee, params Guid[] pageIds) =>
        new AssignEditionPagesCommandHandler(_db).Handle(
            new AssignEditionPagesCommand(_chapter.Id, "en", pageIds, assignee, by), default);

    [Fact]
    public async Task AssignPages_MovesPageToOtherLetterer_OnlyNewTranslatorWrites_AndBothNotified()
    {
        await Open(_producerId, _lettererId);
        _db.Notifications.RemoveRange(_db.Notifications);
        _db.SaveChanges();

        (await AssignPages(_producerId, _otherLettererId, _page.Id)).IsSuccess.Should().BeTrue();

        (await Upsert(_lettererId, _balloonId, "Hi")).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        (await Upsert(_otherLettererId, _balloonId, "Hi")).IsSuccess.Should().BeTrue();
        _db.Notifications.Should().ContainSingle(n => n.UserId == _otherLettererId && n.Type == NotificationType.AssignmentAssigned);
        _db.Notifications.Should().ContainSingle(n => n.UserId == _lettererId && n.Type == NotificationType.AssignmentUnassigned);

        var pages = await new GetEditionPagesQueryHandler(_db, _pages.Object)
            .Handle(new GetEditionPagesQuery(_chapter.Id, "en", _producerId), default);
        pages.Value!.Single().AssigneeUserId.Should().Be(_otherLettererId);
        pages.Value!.Single().IsLeadAssignee.Should().BeFalse();

        var otherTasks = await new GetMyEditionTasksQueryHandler(_db).Handle(new GetMyEditionTasksQuery(_otherLettererId), default);
        otherTasks.Value!.Single().IsLead.Should().BeFalse();
        otherTasks.Value!.Single().MyPageNumbers.Should().Equal(1);
        var leadTasks = await new GetMyEditionTasksQueryHandler(_db).Handle(new GetMyEditionTasksQuery(_lettererId), default);
        leadTasks.Value!.Single().IsLead.Should().BeTrue();
        leadTasks.Value!.Single().MyPageNumbers.Should().BeEmpty();
    }

    [Fact]
    public async Task AssignPages_NullReturnsPageToLead()
    {
        await Open(_producerId, _lettererId);
        await AssignPages(_producerId, _otherLettererId, _page.Id);

        (await AssignPages(_producerId, null, _page.Id)).IsSuccess.Should().BeTrue();

        (await Upsert(_lettererId, _balloonId, "Hi")).IsSuccess.Should().BeTrue();
        (await Upsert(_otherLettererId, _balloonId, "Hey")).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
    }

    [Fact]
    public async Task AssignPages_SubmittedPage_IsConflict_AndNothingChanges()
    {
        await Open(_producerId, _lettererId);
        var edition = _db.ChapterEditions.Single(e => e.ChapterId == _chapter.Id && e.LanguageCode == "en");
        _db.PageTranslationReviews.Add(PageTranslationReview.Create(
            edition.Id, _chapter.Id, _page.Id, "en", PageTranslationStatus.Submitted));
        _db.SaveChanges();

        var result = await AssignPages(_producerId, _otherLettererId, _page.Id);

        result.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        _db.PageTranslationReviews.Single().AssigneeUserId.Should().BeNull();
    }

    [Fact]
    public async Task AssignPages_ByNonProducer_IsForbidden_AndNonLettererIsRejected()
    {
        await Open(_producerId, _lettererId);

        (await AssignPages(_lettererId, _otherLettererId, _page.Id)).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        (await AssignPages(_producerId, _editorId, _page.Id)).ErrorCode.Should().Be(ResultErrorCodes.WorkConflict, "plan 41: người Duyệt không nhận dịch");
    }

    [Fact]
    public async Task VirtualLayer_IdIsStable_AndUpsertBySourceId_WritesOneBalloonPerSource()
    {
        await Open(_producerId, _lettererId);
        var late = Page.CreateNew(_chapter.Id, 2, default, 1200, 1800, 300);
        late.AddElement("SPEECH_BALLOON", 40, 40, 180, 90, 1, _producerId, content: "Trang thêm sau");
        var sourceId = late.Elements.Keys.Single();
        _db.Pages.Add(late);
        _db.SaveChanges();
        _pages.Setup(p => p.GetAsync(late.Id, It.IsAny<CancellationToken>())).ReturnsAsync(late);

        var query = new GetTranslationWorkspaceQueryHandler(_db, _pages.Object);
        var first = await query.Handle(new GetTranslationWorkspaceQuery(_chapter.Id, "en", _lettererId), default);
        var second = await query.Handle(new GetTranslationWorkspaceQuery(_chapter.Id, "en", _lettererId), default);
        var virtualId = first.Value!.Pages.Single(p => p.PageId == late.Id).Elements.Single().ElementId;
        second.Value!.Pages.Single(p => p.PageId == late.Id).Elements.Single().ElementId.Should().Be(virtualId);
        virtualId.Should().Be(sourceId);
        late.TranslationLayers.Should().NotContainKey("en", "query không được rẽ nhánh lớp dịch");

        var handler = new UpsertTranslationElementCommandHandler(_db, _pages.Object);
        UpsertTranslationElementCommand Write(string text) => new(
            late.Id, "en", virtualId, "SPEECH_BALLOON", 40, 40, 180, 90, 0, 1, text, null, null, null, _lettererId);

        (await handler.Handle(Write("Added later"), default)).IsSuccess.Should().BeTrue();
        (await handler.Handle(Write("Added later, edited"), default)).IsSuccess.Should().BeTrue();

        var layer = late.ActiveTranslationLayer("en");
        layer.Should().ContainSingle("ghi hai lần bằng khoá lớp ảo không được sinh bóng trùng");
        layer.Single().SourceElementId.Should().Be(sourceId);
        layer.Single().Content.Should().Be("Added later, edited");
    }

    [Fact]
    public async Task Reassign_ChangesAssignee_NewAssigneeCanWrite_OldAssigneeForbidden_AndNotifiesBoth()
    {
        await Open(_producerId, _lettererId);
        var copyId = _page.ActiveTranslationLayer("en").Single().ElementId;

        // Đổi người làm sang _otherLettererId
        var reassignCmd = new AssignEditionCommand(_chapter.Id, "en", _otherLettererId, _producerId);
        var reassignRes = await new AssignEditionCommandHandler(_db).Handle(reassignCmd, default);
        reassignRes.IsSuccess.Should().BeTrue();
        reassignRes.Value!.AssigneeUserId.Should().Be(_otherLettererId);

        // Thông báo cho cả người mới (AssignmentAssigned) và người cũ (AssignmentUnassigned)
        _db.Notifications.Should().Contain(n => n.UserId == _otherLettererId && n.Type == NotificationType.AssignmentAssigned);
        _db.Notifications.Should().Contain(n => n.UserId == _lettererId && n.Type == NotificationType.AssignmentUnassigned);

        // Người mới ghi được
        var newWrite = await Upsert(_otherLettererId, copyId, "Bonjour");
        newWrite.IsSuccess.Should().BeTrue(newWrite.ErrorMessage);

        // Người cũ bị 403 Forbidden
        var oldWrite = await Upsert(_lettererId, copyId, "Fail");
        oldWrite.ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
    }

    [Fact]
    public async Task Submit_ThenAssigneeCannotReviewOwnEdition_BR06()
    {
        await Open(_producerId, _lettererId);
        var copyId = _page.ActiveTranslationLayer("en").Single().ElementId;

        await Upsert(_lettererId, copyId, "Hi");
        _db.ChapterEditions.Single(e => e.ChapterId == _chapter.Id && e.LanguageCode == "en").SubmitTranslation(_lettererId);
        await _db.SaveChangesAsync();

        var review = await new ReviewEditionCommandHandler(_db, _pages.Object)
            .Handle(new ReviewEditionCommand(_chapter.Id, "en", _lettererId, ReviewEditionAction.Approve), default);
        review.ErrorCode.Should().Be(ResultErrorCodes.Forbidden);

        var edition = _db.ChapterEditions.Single(e => e.ChapterId == _chapter.Id && e.LanguageCode == "en");
        _db.PageTranslationReviews.Add(PageTranslationReview.Create(
            edition.Id, _chapter.Id, _page.Id, "en", PageTranslationStatus.Submitted));
        await _db.SaveChangesAsync();
        var back = await new ReviewEditionCommandHandler(_db, _pages.Object)
            .Handle(new ReviewEditionCommand(_chapter.Id, "en", _editorId, ReviewEditionAction.RequestChange, "Sai giọng",
                [new EditionBalloonRequestItem(_page.Id, copyId, null, "Ngắn hơn")]), default);
        back.IsSuccess.Should().BeTrue(back.ErrorMessage);
        back.Value!.Status.Should().Be(EditionStatus.Draft);
        back.Value.LastReviewComment.Should().Be("Sai giọng");
    }
}
