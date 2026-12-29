using FluentAssertions;
using Microsoft.AspNetCore.DataProtection;
using PanelForge.Application.Features.Quotas.Common;
using PanelForge.Application.Features.Translation;
using PanelForge.Infrastructure.Services;
using Moq;
using PanelForge.AI.Contracts;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiAgents.Models;
using PanelForge.Application.Features.CanvasElements.Commands.AddElement;
using PanelForge.Application.Features.CanvasElements.Commands.RemoveElement;
using PanelForge.Application.Features.CanvasElements.Commands.UpdateElementText;
using PanelForge.Application.Features.CanvasElements.Common;
using PanelForge.Application.Features.Catalog;
using PanelForge.Application.Features.Chapters.Commands.ApproveChapter;
using PanelForge.Application.Features.Chapters.Commands.Editions;
using PanelForge.Application.Features.Chapters.Commands.PublishChapter;
using PanelForge.Application.Features.Chapters.Commands.ReopenChapter;
using PanelForge.Application.Features.Chapters.Models;
using PanelForge.Application.Features.Chapters.Queries.GetEditionPages;
using PanelForge.Application.Features.Chapters.Queries.GetTranslationWorkspace;
using PanelForge.Application.Features.Publisher.Monetization;
using PanelForge.Application.Features.ScriptLines.Common;
using PanelForge.Application.Features.Workspaces.Models;
using PanelForge.Domain.Common;
using PanelForge.Domain.Entities.Ai;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Identity;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.UnitTests.Common;
using Xunit;
using DomainSeries = PanelForge.Domain.Entities.Content.Series;

namespace PanelForge.UnitTests.Application.Chapters;

/// <summary>
/// TASK-10.6: Kiểm thử duyệt cuốn chiếu theo từng trang: Letterer nộp trang, Editor duyệt trang, Producer duyệt Edition.
/// Kiểm thử các mã phản hồi 200, 403, 409 theo AC #1 -> #6.
/// </summary>
public class PageTranslationReviewTests
{
    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    private readonly Mock<IPageRepository> _pages = new();
    private readonly Guid _producerId;
    private readonly Guid _editorId = Guid.NewGuid();
    private readonly Guid _lettererId = Guid.NewGuid();
    private readonly Guid _otherLettererId = Guid.NewGuid();
    private readonly Guid _writerId = Guid.NewGuid();
    private readonly DomainSeries _series;
    private readonly Chapter _chapter;
    private readonly Page _page1;
    private readonly Page _page2;
    private readonly ChapterEdition _edition;
    private readonly PipelineStage _stage;
    private readonly PipelineStage _pencilStage;

    public PageTranslationReviewTests()
    {
        var producer = User.Create("translation-producer@panelforge.local", "Translation Producer");
        _producerId = producer.Id;
        _db.Users.Add(producer);
        var studio = StudioWorkspace.Create("Studio Translation", _producerId);
        _db.StudioWorkspaces.Add(studio);
        _db.WorkspaceMembers.AddRange(
            WorkspaceMember.Create(studio.Id, _producerId, WorkspaceRole.Producer),
            WorkspaceMember.Create(studio.Id, _editorId, WorkspaceRole.Editor),
            WorkspaceMember.Create(studio.Id, _lettererId, WorkspaceRole.Letterer),
            WorkspaceMember.Create(studio.Id, _otherLettererId, WorkspaceRole.Letterer),
            WorkspaceMember.Create(studio.Id, _writerId, WorkspaceRole.Writer));

        _series = DomainSeries.Create(studio.Id, "Rolling Translation Manga", ReadingDirection.RightToLeft, genre: "Fantasy");
        _series.SetLanguages("vi", ["vi", "en"]);
        _db.Series.Add(_series);
        _db.SeriesMembers.AddRange(
            SeriesMember.Create(_series.Id, _lettererId, WorkspaceRole.Letterer),
            SeriesMember.Create(_series.Id, _otherLettererId, WorkspaceRole.Letterer),
            SeriesMember.Create(_series.Id, _editorId, WorkspaceRole.Editor),
            SeriesMember.Create(_series.Id, _writerId, WorkspaceRole.Writer));

        // Chapter đang InProduction (chưa duyệt Gate 3 của toàn chương)
        _chapter = Chapter.Create(_series.Id, 1, "Chương 1").InProduction();
        _db.Chapters.Add(_chapter);

        // Tạo 2 trang cho chương
        _page1 = Page.CreateNew(_chapter.Id, 1, default, 1200, 1800, 300);
        _page1.AddElement("SPEECH_BALLOON", 50, 50, 200, 100, 1, _producerId, content: "Xin chào");
        _page1.BranchTranslationLayer("en", _producerId);
        _page1.SetVersion(4);
        _db.Pages.Add(_page1);

        _page2 = Page.CreateNew(_chapter.Id, 2, default, 1200, 1800, 300);
        _page2.AddElement("SPEECH_BALLOON", 60, 60, 200, 100, 1, _producerId, content: "Tạm biệt");
        _page2.BranchTranslationLayer("en", _producerId);
        _page2.SetVersion(4);
        _db.Pages.Add(_page2);

        // Pipeline stage
        var pipeline = PipelineDefinition.Create(studio.Id, "Standard", seriesId: _series.Id);
        _pencilStage = pipeline.AddStage("Pencil", "pencil", 1, "#3B82F6", WorkspaceRole.Artist, isApprovalGate: true);
        _stage = pipeline.AddStage("Lettering", "lettering", 2, "#6B7280", WorkspaceRole.Letterer, isApprovalGate: true);
        _db.PipelineDefinitions.Add(pipeline);
        _db.PipelineStages.AddRange(_pencilStage, _stage);
        _series.SetPipelineDefinition(pipeline.Id);
        AddTranslationReadyTasks(_page1.Id);
        AddTranslationReadyTasks(_page2.Id);

        _pages.Setup(p => p.GetAsync(_page1.Id, It.IsAny<CancellationToken>())).ReturnsAsync(_page1);
        _pages.Setup(p => p.GetAsync(_page2.Id, It.IsAny<CancellationToken>())).ReturnsAsync(_page2);
        _pages.Setup(p => p.GetStreamVersionAsync(_page1.Id, It.IsAny<CancellationToken>())).ReturnsAsync(4);
        _pages.Setup(p => p.GetStreamVersionAsync(_page2.Id, It.IsAny<CancellationToken>())).ReturnsAsync(4);
        _pages.Setup(p => p.GetAtVersionAsync(_page1.Id, 4, It.IsAny<CancellationToken>())).ReturnsAsync(_page1);
        _pages.Setup(p => p.GetAtVersionAsync(_page2.Id, 4, It.IsAny<CancellationToken>())).ReturnsAsync(_page2);
        _pages.Setup(p => p.SaveAsync(It.IsAny<Page>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);

        // Tạo ấn bản EN đã mở và giao cho _lettererId
        _edition = ChapterEdition.Create(_chapter.Id, "en", EditionStatus.Draft);
        _edition.Open(_lettererId, null, _producerId);
        _db.ChapterEditions.Add(_edition);

        _db.SaveChanges();
    }

    private void MarkPageGate2Approved(Guid pageId)
    {
        var letter = _db.StageTasks.Local.FirstOrDefault(t => t.PageId == pageId && t.PipelineStageId == _stage.Id)
            ?? AddTranslationReadyTasks(pageId);
        if (letter.Status == StageTaskStatus.Submitted)
        {
            letter.OpenReview(_editorId);
            letter.Approve();
        }
        _db.SaveChanges();
    }

    private StageTask AddTranslationReadyTasks(Guid pageId)
    {
        StageTask Submit(PipelineStage stage)
        {
            var task = StageTask.Create(_series.Id, _chapter.Id, stage.Id, pageId);
            var role = stage.AllowedRole!.Value;
            var lot = StageTaskLot.Create(_series.Id, _chapter.Id, stage.Id,
                role == WorkspaceRole.Letterer ? _lettererId : Guid.NewGuid(),
                role, _producerId, null, null);
            _db.StageTaskLots.Add(lot);
            task.AssignTo(lot.Id, true);
            task.Start(true);
            task.Submit(Guid.NewGuid(), isApprovalGate: true);
            _db.StageTasks.Add(task);
            return task;
        }

        var pencil = Submit(_pencilStage);
        pencil.OpenReview(_editorId);
        pencil.Approve();
        return Submit(_stage);
    }

    private void SetPageTranslation(Page page, string text)
    {
        var el = page.ActiveTranslationLayer("en").First();
        page.UpsertTranslationElement("en", el.ElementId, el.ElementType, el.X, el.Y, el.Width, el.Height, el.Rotation, el.ZIndex, text, el.Style, el.OverflowAckReason, _lettererId);
    }

    [Theory]
    [InlineData(TranslationDisposition.KeepOriginal, "Xin chào")]
    [InlineData(TranslationDisposition.NotApplicable, null)]
    public async Task SubmitPage_AcceptsExplicitDispositionWithReason(TranslationDisposition disposition, string? expectedText)
    {
        var element = _page1.ActiveTranslationLayer("en").Single();
        var writer = new UpsertTranslationElementCommandHandler(_db, _pages.Object);
        var edit = new UpsertTranslationElementCommand(_page1.Id, "en", element.ElementId, element.ElementType,
            element.X, element.Y, element.Width, element.Height, element.Rotation, element.ZIndex,
            null, element.Style, null, element.Version, _lettererId, disposition);

        (await writer.Handle(edit, default)).ErrorCode.Should().Be(ResultErrorCodes.Validation);
        var updated = await writer.Handle(edit with { DispositionReason = "Giữ nhịp của trang" }, default);
        updated.IsSuccess.Should().BeTrue(updated.ErrorMessage);
        updated.Value!.Disposition.Should().Be(disposition);
        updated.Value.DispositionReason.Should().Be("Giữ nhịp của trang");
        updated.Value.Text.Should().Be(expectedText);
        _page1.Elements.Values.Single().Content.Should().Be("Xin chào");

        var submitted = await new SubmitPageTranslationCommandHandler(_db, _pages.Object)
            .Handle(new SubmitPageTranslationCommand(_chapter.Id, "en", _page1.Id, _lettererId), default);
        submitted.IsSuccess.Should().BeTrue(submitted.ErrorMessage);
    }

    #region AC #1: Rolling Gate 2

    [Fact]
    public async Task AutoTranslate_OnlyAssignedLettererCanSuggestAndAccept()
    {
        var first = _page1.Elements.Values.Single();
        _page1.AddElement("SPEECH_BALLOON", 150, 150, 200, 100, 2, _lettererId, content: "Vé đâu rồi?");
        var second = _page1.Elements.Values.Single(e => e.ElementId != first.ElementId);
        var target = _page1.ActiveTranslationLayer("en").Single();
        TranslationRouteFixture.Seed(_db);
        await _db.SaveChangesAsync();

        var ai = TranslationRouteFixture.Ai(r => TranslationRouteFixture.Ok(AiProviderCredential.OpenAi, true,
            [new(second.ElementId, "Where is the ticket?"), new(first.ElementId, "Hello.")]));
        var tokens = new TranslationSuggestionTokens(new EphemeralDataProtectionProvider());
        var handler = new AutoTranslateCommandHandler(_db, _pages.Object, tokens, ai.Usage.Object, ai.Settings, ai.Protector,
            ai.Client.Object);
        var cmd = new AutoTranslateCommand(_chapter.Id, "en", _page1.Id, Guid.NewGuid(), [first.ElementId, second.ElementId], _lettererId);

        foreach (var denied in new[] { _otherLettererId, _producerId, _writerId })
            (await handler.Handle(cmd with { UserId = denied }, default)).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        (await handler.Handle(cmd with { ElementIds = [_page2.Elements.Values.Single().ElementId] }, default))
            .ErrorCode.Should().Be(TranslationErrors.SourceUnavailable);
        ai.Requests.Should().BeEmpty();

        var result = await handler.Handle(cmd, default);
        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value!.Provider.Should().Be(TranslationProvider.OpenAI);
        result.Value.IsFallbackUsed.Should().BeTrue();
        result.Value.Elements.Select(e => e.ElementId).Should().Equal(first.ElementId, second.ElementId);
        ai.Requests.Should().ContainSingle().Which.Task.Should().Be(CopilotTasks.TranslationBatch);
        ai.Usage.Verify(u => u.TryStartRequestAsync(_series.WorkspaceId, It.IsAny<long>(), It.IsAny<CancellationToken>()), Times.Once);
        _pages.Verify(p => p.SaveAsync(It.IsAny<Page>(), It.IsAny<CancellationToken>()), Times.Never);
        target.Content.Should().BeNull();

        var accept = new UpsertTranslationElementCommand(_page1.Id, "en", target.ElementId, target.ElementType,
            target.X, target.Y, target.Width, target.Height, target.Rotation, target.ZIndex, "Hello.", target.Style,
            null, target.Version, _lettererId, AcceptanceToken: result.Value.Elements[0].AcceptanceToken);
        var writer = new UpsertTranslationElementCommandHandler(_db, _pages.Object, tokens);
        (await writer.Handle(accept with { UserId = _otherLettererId }, default)).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        (await writer.Handle(accept with { AcceptanceToken = "modified" }, default)).ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        (await writer.Handle(accept with { ExpectedVersion = target.Version + 1 }, default)).ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        _pages.Verify(p => p.SaveAsync(It.IsAny<Page>(), It.IsAny<CancellationToken>()), Times.Never);

        var accepted = await writer.Handle(accept, default);
        accepted.IsSuccess.Should().BeTrue(accepted.ErrorMessage);
        accepted.Value!.Text.Should().Be("Hello.");
        accepted.Value.ProviderUsed.Should().Be(TranslationProvider.OpenAI);
        accepted.Value.IsFallbackUsed.Should().BeTrue();
        accepted.Value.IsHumanEdited.Should().BeFalse();
        _page1.ActiveTranslationLayer("en").Should().ContainSingle();
        first.Content.Should().Be("Xin chào");
        second.Content.Should().Be("Vé đâu rồi?");
        (await writer.Handle(accept, default)).ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        _pages.Verify(p => p.SaveAsync(It.IsAny<Page>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    /// <summary>"Dùng tất cả" trên trang chưa có lớp dịch: câu đầu rẽ nhánh cả trang, vé của các câu sau vẫn phải dùng được.</summary>
    [Fact]
    public async Task AcceptAll_OnPageWithoutLayer_SavesEveryLine_ButNotOverManualEdit()
    {
        var page = Page.CreateNew(_chapter.Id, 3, default, 1200, 1800, 300);
        foreach (var (text, i) in new[] { "Một", "Hai", "Ba", "Bốn" }.Select((t, i) => (t, i)))
            page.AddElement("SPEECH_BALLOON", 50, 50 + i * 200, 200, 100, i + 1, _producerId, content: text);
        page.SetVersion(4);
        _db.Pages.Add(page);
        AddTranslationReadyTasks(page.Id);
        _pages.Setup(p => p.GetAsync(page.Id, It.IsAny<CancellationToken>())).ReturnsAsync(page);
        TranslationRouteFixture.Seed(_db);
        await _db.SaveChangesAsync();

        var sources = page.Elements.Values.OrderBy(e => e.ZIndex).ToArray();
        var ai = TranslationRouteFixture.Ai(TranslationRouteFixture.Translate(t => "EN " + t));
        var tokens = new TranslationSuggestionTokens(new EphemeralDataProtectionProvider());
        var batch = await new AutoTranslateCommandHandler(_db, _pages.Object, tokens, ai.Usage.Object, ai.Settings, ai.Protector,
            ai.Client.Object).Handle(new(_chapter.Id, "en", page.Id, Guid.NewGuid(), sources.Select(s => s.ElementId).ToArray(), _lettererId), default);
        batch.IsSuccess.Should().BeTrue(batch.ErrorMessage);
        var token = batch.Value!.Elements.ToDictionary(e => e.ElementId, e => e.AcceptanceToken);

        var writer = new UpsertTranslationElementCommandHandler(_db, _pages.Object, tokens);
        UpsertTranslationElementCommand Write(ElementState s, Guid elementId, int? version, string? acceptanceToken) =>
            new(page.Id, "en", elementId, s.ElementType, s.X, s.Y, s.Width, s.Height, 0, s.ZIndex, "EN " + s.Content, null,
                null, version, _lettererId, AcceptanceToken: acceptanceToken);
        ElementState Target(ElementState s) => page.ActiveTranslationLayer("en").Single(e => e.SourceElementId == s.ElementId);

        // Vé phải đi kèm id ô, nếu không sẽ thành thêm bóng mới
        (await writer.Handle(Write(sources[0], sources[0].ElementId, null, token[sources[0].ElementId]) with { ElementId = null }, default))
            .ErrorCode.Should().Be(ResultErrorCodes.Conflict);

        // Màn hình còn giữ id bóng gốc (câu 1, 2) hoặc đã tải lại và gửi id bóng dịch mới (câu 3)
        foreach (var write in new[]
        {
            () => Write(sources[0], sources[0].ElementId, null, token[sources[0].ElementId]),
            () => Write(sources[1], sources[1].ElementId, null, token[sources[1].ElementId]),
            () => Write(sources[2], Target(sources[2]).ElementId, 1, token[sources[2].ElementId]),
        })
        {
            var saved = await writer.Handle(write(), default);
            saved.IsSuccess.Should().BeTrue(saved.ErrorMessage);
        }
        page.ActiveTranslationLayer("en").Should().HaveCount(4);
        sources.Take(3).Select(s => Target(s).Content).Should().Equal("EN Một", "EN Hai", "EN Ba");

        // Vé đã dùng, vé của câu khác và ô đã được gõ tay đều bị từ chối
        (await writer.Handle(Write(sources[1], sources[1].ElementId, null, token[sources[1].ElementId]), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        (await writer.Handle(Write(sources[3], sources[3].ElementId, null, token[sources[1].ElementId]), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        var manual = await writer.Handle(Write(sources[3], Target(sources[3]).ElementId, 1, null) with { Text = "Gõ tay" }, default);
        manual.IsSuccess.Should().BeTrue(manual.ErrorMessage);
        (await writer.Handle(Write(sources[3], sources[3].ElementId, null, token[sources[3].ElementId]), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        Target(sources[3]).Content.Should().Be("Gõ tay");
    }

    [Fact]
    public async Task TranslationLifecycle_FallbackThroughReviewPricingAndReader()
    {
        var adminId = Guid.NewGuid();
        var publisherId = Guid.NewGuid();
        var ai = TranslationRouteFixture.Ai(TranslationRouteFixture.Translate(t => t == "Xin chào" ? "Hello." : "Goodbye."));
        TranslationRouteFixture.Seed(_db);

        // Start with an unopened EN edition. Pencil is approved and original lettering is submitted on both pages.
        _db.ChapterEditions.Remove(_edition);
        _db.ChapterEditions.Add(ChapterEdition.Create(_chapter.Id, "en", EditionStatus.Draft));
        await _db.SaveChangesAsync();
        var opened = await new OpenEditionCommandHandler(_db, _pages.Object)
            .Handle(new(_chapter.Id, "en", _lettererId, _producerId), default);
        opened.IsSuccess.Should().BeTrue(opened.ErrorMessage);

        var tokens = new TranslationSuggestionTokens(new EphemeralDataProtectionProvider());
        var suggestion = new AutoTranslateCommandHandler(_db, _pages.Object, tokens, ai.Usage.Object, ai.Settings, ai.Protector,
            ai.Client.Object);
        var write = new UpsertTranslationElementCommandHandler(_db, _pages.Object, tokens);
        var submit = new SubmitPageTranslationCommandHandler(_db, _pages.Object);
        var review = new ReviewPageTranslationCommandHandler(_db, _pages.Object);

        foreach (var page in new[] { _page1, _page2 })
        {
            var source = page.Elements.Values.Single();
            var target = page.ActiveTranslationLayer("en").Single();
            var batch = await suggestion.Handle(new(_chapter.Id, "en", page.Id, Guid.NewGuid(),
                [source.ElementId], _lettererId), default);
            batch.IsSuccess.Should().BeTrue(batch.ErrorMessage);
            batch.Value!.Provider.Should().Be(TranslationProvider.OpenAI);
            batch.Value.IsFallbackUsed.Should().BeTrue();
            target.Content.Should().BeNull();
            var proposed = batch.Value.Elements.Single();
            var saved = await write.Handle(new(page.Id, "en", target.ElementId, target.ElementType,
                target.X, target.Y, target.Width, target.Height, target.Rotation, target.ZIndex, proposed.Text,
                target.Style, null, target.Version, _lettererId, AcceptanceToken: proposed.AcceptanceToken), default);
            saved.IsSuccess.Should().BeTrue(saved.ErrorMessage);
            var submission = new SubmitPageTranslationCommand(_chapter.Id, "en", page.Id, _lettererId);
            (await submit.Handle(submission, default)).IsSuccess.Should().BeTrue();
            if (page.Id == _page1.Id)
            {
                (await review.Handle(new(_chapter.Id, "en", page.Id, _editorId,
                    PageTranslationReviewAction.ReworkRequired, null,
                    [new EditionBalloonRequestItem(page.Id, page.ActiveTranslationLayer("en").Single().ElementId, null, "Use a shorter greeting")]), default)).IsSuccess.Should().BeTrue();
                var edited = page.ActiveTranslationLayer("en").Single();
                var corrected = await write.Handle(new(page.Id, "en", edited.ElementId, edited.ElementType,
                    edited.X, edited.Y, edited.Width, edited.Height, edited.Rotation, edited.ZIndex, "Hi.",
                    edited.Style, null, edited.Version, _lettererId), default);
                corrected.IsSuccess.Should().BeTrue(corrected.ErrorMessage);
                (await submit.Handle(submission, default)).IsSuccess.Should().BeTrue();
            }
            (await review.Handle(new(_chapter.Id, "en", page.Id, _editorId, PageTranslationReviewAction.Approve), default))
                .IsSuccess.Should().BeTrue();
        }

        // Plan 28: mỗi lượt dịch là một lượt AI chung, tính vào kho token của Studio
        ai.Usage.Verify(u => u.TryStartRequestAsync(_series.WorkspaceId, It.IsAny<long>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
        ai.Usage.Verify(u => u.RecordAsync(It.Is<AiUsageEntry>(e => e.Feature == "AiAgents.Copilot.translation.batch"
            && e.Capability == AiCapability.Text && e.IsFallback), It.IsAny<CancellationToken>()), Times.Exactly(2));
        _page1.Elements.Values.Single().Content.Should().Be("Xin chào");

        MarkPageGate2Approved(_page1.Id);
        MarkPageGate2Approved(_page2.Id);
        _chapter.Approve();
        var original = ChapterEdition.Create(_chapter.Id, "vi", EditionStatus.Approved);
        original.SetMonetization(false, 0m, 0, publisherId);
        _db.ChapterEditions.Add(original);
        await _db.SaveChangesAsync();
        var approved = await new ApproveEditionCommandHandler(_db, _pages.Object)
            .Handle(new(_chapter.Id, "en", _producerId), default);
        approved.IsSuccess.Should().BeTrue(approved.ErrorMessage);
        (await new HandOverEditionCommandHandler(_db).Handle(new(_chapter.Id, "en", _producerId), default))
            .IsSuccess.Should().BeTrue();
        _chapter.HandOff(_producerId);
        await _db.SaveChangesAsync();
        (await new PublishChapterCommandHandler(_db).Handle(new(_chapter.Id, publisherId, null), default))
            .IsSuccess.Should().BeTrue();

        var reader = new GetPublicChapterQueryHandler(_db, new FakeCurrentUser());
        var catalog = new GetPublicCatalogQueryHandler(_db);
        (await reader.Handle(new(_chapter.Id, "en"), default)).ErrorCode.Should().Be(ResultErrorCodes.EditionNotPublished);
        (await catalog.Handle(new(Language: "en"), default)).Value!.TotalCount.Should().Be(0);
        var monetization = await new SetEditionMonetizationCommandHandler(_db)
            .Handle(new(_chapter.Id, "en", true, 2000m, 1, null, publisherId), default);
        monetization.IsSuccess.Should().BeTrue(monetization.ErrorMessage);
        (await new PublishEditionCommandHandler(_db).Handle(new(_chapter.Id, "en", publisherId), default))
            .IsSuccess.Should().BeTrue();
        (await catalog.Handle(new(Language: "en"), default)).Value!.TotalCount.Should().Be(1);
        var chapter = (await reader.Handle(new(_chapter.Id, "en"), default)).Value!;
        chapter.Language.Should().Be("en");
        chapter.PriceVnd.Should().Be(2000m);
        chapter.Pages.Select(p => (p.IsPreview, p.IsUnlocked)).Should().Equal((true, true), (false, false));
    }

    private sealed class InMemoryUnitOfWork : IUnitOfWork
    {
        public Task<TResult> ExecuteInTransactionAsync<TResult>(Func<CancellationToken, Task<TResult>> operation,
            CancellationToken cancellationToken = default) => operation(cancellationToken);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SubmitEmptyPage_OnlyBlocksWhenScriptHasDialogue(bool hasDialogue)
    {
        var panel = Panel.Create(_page1.Id, 1, 1);
        var line = hasDialogue
            ? ScriptLine.Create(_chapter.Id, 1, dialogueText: "Ai đó?")
            : ScriptLine.Create(_chapter.Id, 1, stageDirection: "Cửa mở.");
        line.AssignToPanel(panel.Id);
        _db.AddRange(panel, line);
        await _db.SaveChangesAsync();

        _page1.RemoveElement(_page1.Elements.Values.Single().ElementId, "test", _lettererId);
        _page1.RemoveTranslationElement("en", _page1.ActiveTranslationLayer("en").Single().ElementId, _lettererId);
        var handler = new SubmitPageTranslationCommandHandler(_db, _pages.Object);

        var result = await handler.Handle(
            new SubmitPageTranslationCommand(_chapter.Id, "en", _page1.Id, _lettererId), default);

        result.IsSuccess.Should().Be(!hasDialogue, result.ErrorMessage);
        if (hasDialogue)
        {
            result.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
            result.ErrorMessage.Should().Contain("chưa đặt bóng thoại gốc");
            _db.PageTranslationReviews.Should().BeEmpty();
        }
    }

    [Fact]
    public async Task SubmitPage_WhenOriginalLetterSubmittedBeforeGate2_ReturnsSuccess_200()
    {
        SetPageTranslation(_page1, "Hello");

        var handler = new SubmitPageTranslationCommandHandler(_db, _pages.Object);
        var result = await handler.Handle(
            new SubmitPageTranslationCommand(_chapter.Id, "en", _page1.Id, _lettererId), default);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value.Status.Should().Be(PageTranslationStatus.Submitted);
        result.Value.SubmittedByUserId.Should().Be(_lettererId);

        _edition.Status.Should().Be(EditionStatus.InReview);
    }

    [Fact]
    public async Task SubmitPage_WhenPagePassedGate2AndChapterInProduction_ReturnsSuccess_200()
    {
        // AC #1: Trang qua Gate 2 bản gốc dịch và nộp được khi chương gốc chưa duyệt
        MarkPageGate2Approved(_page1.Id);
        SetPageTranslation(_page1, "Hello");

        var handler = new SubmitPageTranslationCommandHandler(_db, _pages.Object);
        var result = await handler.Handle(
            new SubmitPageTranslationCommand(_chapter.Id, "en", _page1.Id, _lettererId), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Status.Should().Be(PageTranslationStatus.Submitted);
        result.Value.SubmittedByUserId.Should().Be(_lettererId);

        // Edition Draft -> InReview khi trang đầu được nộp
        _edition.Status.Should().Be(EditionStatus.InReview);
    }

    [Fact]
    public async Task SubmitPage_ByNonAssignee_ReturnsForbidden_403()
    {
        MarkPageGate2Approved(_page1.Id);
        SetPageTranslation(_page1, "Hello");

        var handler = new SubmitPageTranslationCommandHandler(_db, _pages.Object);
        var result = await handler.Handle(
            new SubmitPageTranslationCommand(_chapter.Id, "en", _page1.Id, _otherLettererId), default);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
    }

    [Fact]
    public async Task SubmitPage_WhenAssigneeIsWriter_ReturnsForbidden_403()
    {
        _edition.Reassign(_writerId);
        _db.SaveChanges();

        MarkPageGate2Approved(_page1.Id);
        SetPageTranslation(_page1, "Hello");

        var handler = new SubmitPageTranslationCommandHandler(_db, _pages.Object);
        var result = await handler.Handle(
            new SubmitPageTranslationCommand(_chapter.Id, "en", _page1.Id, _writerId), default);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        result.ErrorMessage.Should().Contain("Letterer");
    }

    #endregion

    #region AC #2: Validation on Submit

    [Fact]
    public async Task SubmitPage_WhenBalloonPending_ReturnsConflict_409()
    {
        MarkPageGate2Approved(_page1.Id);
        // Chưa điền chữ dịch (content rỗng)
        SetPageTranslation(_page1, "   ");

        var handler = new SubmitPageTranslationCommandHandler(_db, _pages.Object);
        var result = await handler.Handle(
            new SubmitPageTranslationCommand(_chapter.Id, "en", _page1.Id, _lettererId), default);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        result.ErrorMessage.Should().Contain("chưa có bản dịch");
    }

    [Fact]
    public async Task SubmitPage_WhenSourceTextChanged_StillSubmits_BecauseTranslationIsIndependent()
    {
        MarkPageGate2Approved(_page1.Id);
        SetPageTranslation(_page1, "Hello");

        // Gốc thay đổi nội dung: bản dịch làm độc lập nên vẫn nộp được (Kiên chốt 01/12)
        var sourceBalloonId = _page1.Elements.Keys.First();
        _page1.UpdateElementText(sourceBalloonId, "Xin chào bạn mới", _producerId, null, null, "Xin chào bạn mới");

        var handler = new SubmitPageTranslationCommandHandler(_db, _pages.Object);
        var result = await handler.Handle(
            new SubmitPageTranslationCommand(_chapter.Id, "en", _page1.Id, _lettererId), default);

        result.IsSuccess.Should().BeTrue();
        var review = _db.PageTranslationReviews.Single(r => r.PageId == _page1.Id);
        review.SubmittedPageStreamVersion.Should().Be(4);
        review.SubmittedLayerFingerprint.Should().HaveLength(64);
    }

    [Fact]
    public async Task SubmitPage_WhenHardOverflow_Succeeds_AsAdvisoryOnly()
    {
        MarkPageGate2Approved(_page1.Id);
        // Đặt nội dung dài vượt quá dung lượng bóng (200x100 chứa tối đa ~100 ký tự): chỉ cảnh báo, không chặn nộp
        var longText = new string('A', 300);
        SetPageTranslation(_page1, longText);

        var handler = new SubmitPageTranslationCommandHandler(_db, _pages.Object);
        var result = await handler.Handle(
            new SubmitPageTranslationCommand(_chapter.Id, "en", _page1.Id, _lettererId), default);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
    }

    [Fact]
    public async Task SubmitPage_AtBalloonCapacityWithAdvisoryWarning_Succeeds()
    {
        var element = _page1.ActiveTranslationLayer("en").Single();
        var shape = element.Style?.BalloonShape ?? LetteringLimits.DefaultShape(element.ElementType);
        var limit = LetteringLimits.ForElement(element.Width, element.Height, shape,
            LetteringLimits.MinFontPx, element.Style?.LineHeight ?? LetteringLimits.LineHeightEm);
        SetPageTranslation(_page1, new string('a', limit));
        _page1.AddElement(LetteringWarningRules.KeyRegionType, element.X, element.Y,
            element.Width, element.Height, 2, _producerId);

        var result = await new SubmitPageTranslationCommandHandler(_db, _pages.Object).Handle(
            new SubmitPageTranslationCommand(_chapter.Id, "en", _page1.Id, _lettererId), default);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
    }

    [Fact]
    public async Task UpsertTranslation_RejectsTranslatedDispositionWithoutText()
    {
        var element = _page1.ActiveTranslationLayer("en").Single();
        var edit = new UpsertTranslationElementCommand(_page1.Id, "en", element.ElementId, element.ElementType,
            element.X, element.Y, element.Width, element.Height, element.Rotation, element.ZIndex,
            null, element.Style, null, element.Version, _lettererId, TranslationDisposition.Translated);

        var result = await new UpsertTranslationElementCommandHandler(_db, _pages.Object).Handle(edit, default);

        result.ErrorCode.Should().Be(ResultErrorCodes.Validation);
    }

    #endregion

    #region AC #3: Editor Review & 4-Eyes Rule

    [Fact]
    public async Task ReviewPage_WhenEditorIsSubmitter_ReturnsForbidden_403()
    {
        MarkPageGate2Approved(_page1.Id);
        SetPageTranslation(_page1, "Hello");

        var review = PageTranslationReview.Create(_edition.Id, _chapter.Id, _page1.Id, "en");
        review.Submit(_editorId);
        _db.PageTranslationReviews.Add(review);
        _db.SaveChanges();

        // Editor tự duyệt trang do chính mình nộp (người duyệt là Editor) -> 403
        var handler = new ReviewPageTranslationCommandHandler(_db, _pages.Object);
        var result = await handler.Handle(
            new ReviewPageTranslationCommand(_chapter.Id, "en", _page1.Id, _editorId, PageTranslationReviewAction.Approve), default);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        result.ErrorMessage.Should().Contain("không tự duyệt được");
    }

    [Fact]
    public async Task ReviewPage_ReworkRequired_WithoutNote_ReturnsValidation_400()
    {
        MarkPageGate2Approved(_page1.Id);
        SetPageTranslation(_page1, "Hello");

        await new SubmitPageTranslationCommandHandler(_db, _pages.Object).Handle(
            new SubmitPageTranslationCommand(_chapter.Id, "en", _page1.Id, _lettererId), default);

        var handler = new ReviewPageTranslationCommandHandler(_db, _pages.Object);
        var result = await handler.Handle(
            new ReviewPageTranslationCommand(_chapter.Id, "en", _page1.Id, _editorId, PageTranslationReviewAction.ReworkRequired, "   "), default);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(ResultErrorCodes.Validation);
        result.ErrorMessage.Should().Contain("ít nhất một bóng", "IMP-8.5: trả sửa phải chỉ ra bóng cần sửa");
    }

    [Fact]
    public async Task ReviewPage_Approve_ReturnsSuccess_200()
    {
        MarkPageGate2Approved(_page1.Id);
        SetPageTranslation(_page1, "Hello");

        await new SubmitPageTranslationCommandHandler(_db, _pages.Object).Handle(
            new SubmitPageTranslationCommand(_chapter.Id, "en", _page1.Id, _lettererId), default);

        var handler = new ReviewPageTranslationCommandHandler(_db, _pages.Object);
        var result = await handler.Handle(
            new ReviewPageTranslationCommand(_chapter.Id, "en", _page1.Id, _editorId, PageTranslationReviewAction.Approve, "Dịch tốt"), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Status.Should().Be(PageTranslationStatus.Approved);
        result.Value.ReviewedByUserId.Should().Be(_editorId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Review_RejectsLayerChangedAfterSubmit_ButAllowsOriginalChange(bool reviewWholeEdition)
    {
        SetPageTranslation(_page1, "Hello");
        SetPageTranslation(_page2, "Goodbye");
        var submit = new SubmitPageTranslationCommandHandler(_db, _pages.Object);
        (await submit.Handle(new SubmitPageTranslationCommand(_chapter.Id, "en", _page1.Id, _lettererId), default))
            .IsSuccess.Should().BeTrue();
        (await submit.Handle(new SubmitPageTranslationCommand(_chapter.Id, "en", _page2.Id, _lettererId), default))
            .IsSuccess.Should().BeTrue();
        var sourceBalloonId = _page1.Elements.Keys.First();
        _page1.UpdateElementText(sourceBalloonId, "Nguồn đã đổi", _producerId, null, null, "Nguồn đã đổi");
        SetPageTranslation(_page2, "See you tomorrow");

        if (reviewWholeEdition)
        {
            var result = await new ReviewEditionCommandHandler(_db, _pages.Object).Handle(
                new ReviewEditionCommand(_chapter.Id, "en", _editorId, ReviewEditionAction.Approve), default);
            result.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
            _db.PageTranslationReviews.Should().OnlyContain(review => review.Status == PageTranslationStatus.Submitted);
        }

        var reviewPage = new ReviewPageTranslationCommandHandler(_db, _pages.Object);
        var changedSource = await reviewPage.Handle(
            new ReviewPageTranslationCommand(_chapter.Id, "en", _page1.Id, _editorId, PageTranslationReviewAction.Approve), default);
        changedSource.IsSuccess.Should().BeTrue(changedSource.ErrorMessage);
        var changedTranslation = await reviewPage.Handle(
            new ReviewPageTranslationCommand(_chapter.Id, "en", _page2.Id, _editorId, PageTranslationReviewAction.Approve), default);
        changedTranslation.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        _edition.Status.Should().Be(EditionStatus.InReview);
    }

    [Fact]
    public async Task RecallPage_WhenSubmitted_ReturnsInProgress_200()
    {
        MarkPageGate2Approved(_page1.Id);
        SetPageTranslation(_page1, "Hello");

        await new SubmitPageTranslationCommandHandler(_db, _pages.Object).Handle(
            new SubmitPageTranslationCommand(_chapter.Id, "en", _page1.Id, _lettererId), default);

        var recallHandler = new RecallPageTranslationCommandHandler(_db);
        var result = await recallHandler.Handle(
            new RecallPageTranslationCommand(_chapter.Id, "en", _page1.Id, _lettererId), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Status.Should().Be(PageTranslationStatus.InProgress);
    }

    [Fact]
    public async Task RecallPage_WhenNoRemainingSubmitted_RevertsEditionToDraft_200()
    {
        MarkPageGate2Approved(_page1.Id);
        SetPageTranslation(_page1, "Hello");

        await new SubmitPageTranslationCommandHandler(_db, _pages.Object).Handle(
            new SubmitPageTranslationCommand(_chapter.Id, "en", _page1.Id, _lettererId), default);

        _edition.Status.Should().Be(EditionStatus.InReview);

        var recallHandler = new RecallPageTranslationCommandHandler(_db);
        var result = await recallHandler.Handle(
            new RecallPageTranslationCommand(_chapter.Id, "en", _page1.Id, _lettererId), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Status.Should().Be(PageTranslationStatus.InProgress);
        _edition.Status.Should().Be(EditionStatus.Draft);
    }

    #endregion

    #region AC #4: Producer Approve Edition

    [Fact]
    public async Task ApproveEdition_WhenNoReviewsExist_ReturnsConflict_409()
    {
        _chapter.Approve();
        _edition.ReviewApprove(); // EditorApproved nhưng chưa có review của bất kỳ trang nào
        _db.SaveChanges();

        var handler = new ApproveEditionCommandHandler(_db, _pages.Object);
        var result = await handler.Handle(new ApproveEditionCommand(_chapter.Id, "en", _producerId), default);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        result.ErrorMessage.Should().Contain("chưa được duyệt");
    }

    [Fact]
    public async Task ApproveEdition_WhenPagesNotAllApproved_ReturnsConflict_409()
    {
        // Cả chương gốc đã ChapterApproved
        _chapter.Approve();
        _db.SaveChanges();

        // Chỉ mới duyệt trang 1, trang 2 chưa duyệt
        MarkPageGate2Approved(_page1.Id);
        SetPageTranslation(_page1, "Hello");
        await new SubmitPageTranslationCommandHandler(_db, _pages.Object).Handle(
            new SubmitPageTranslationCommand(_chapter.Id, "en", _page1.Id, _lettererId), default);
        await new ReviewPageTranslationCommandHandler(_db, _pages.Object).Handle(
            new ReviewPageTranslationCommand(_chapter.Id, "en", _page1.Id, _editorId, PageTranslationReviewAction.Approve), default);

        _edition.ReviewApprove();
        _db.SaveChanges();

        var handler = new ApproveEditionCommandHandler(_db, _pages.Object);
        var result = await handler.Handle(new ApproveEditionCommand(_chapter.Id, "en", _producerId), default);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        result.ErrorMessage.Should().Contain("chưa được duyệt");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ApproveEdition_OnlySnapshotsTheApprovedTranslation(bool layerChanged)
    {
        _chapter.Approve();
        _db.SaveChanges();

        MarkPageGate2Approved(_page1.Id);
        SetPageTranslation(_page1, "Hello");
        await new SubmitPageTranslationCommandHandler(_db, _pages.Object).Handle(
            new SubmitPageTranslationCommand(_chapter.Id, "en", _page1.Id, _lettererId), default);
        await new ReviewPageTranslationCommandHandler(_db, _pages.Object).Handle(
            new ReviewPageTranslationCommand(_chapter.Id, "en", _page1.Id, _editorId, PageTranslationReviewAction.Approve), default);

        MarkPageGate2Approved(_page2.Id);
        SetPageTranslation(_page2, "Goodbye");
        await new SubmitPageTranslationCommandHandler(_db, _pages.Object).Handle(
            new SubmitPageTranslationCommand(_chapter.Id, "en", _page2.Id, _lettererId), default);
        await new ReviewPageTranslationCommandHandler(_db, _pages.Object).Handle(
            new ReviewPageTranslationCommand(_chapter.Id, "en", _page2.Id, _editorId, PageTranslationReviewAction.Approve), default);

        _db.SaveChanges();
        if (layerChanged) SetPageTranslation(_page1, "Changed after approval");

        var handler = new ApproveEditionCommandHandler(_db, _pages.Object);
        var result = await handler.Handle(new ApproveEditionCommand(_chapter.Id, "en", _producerId), default);

        if (layerChanged)
        {
            result.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
            _db.ChapterSnapshots.Should().BeEmpty();
            _edition.Status.Should().Be(EditionStatus.EditorApproved);
            return;
        }
        result.IsSuccess.Should().BeTrue();
        result.Value.Status.Should().Be(EditionStatus.Approved);
        result.Value.CurrentSnapshotId.Should().NotBeNull();
    }

    #endregion

    #region Bản dịch độc lập: sửa bóng gốc không hạ duyệt trang dịch (Kiên chốt 01/12)

    // BC-03 (e5bdae71): trang đã qua Gate 2 thì Producer không sửa thẳng bóng gốc (409, phải mở lại trang),
    // và lần bị chặn đó cũng không đụng tới duyệt của bản dịch.
    [Fact]
    public async Task UpdateElementText_WhenPageApproved_Conflict409_KeepsTranslationApproved()
    {
        MarkPageGate2Approved(_page1.Id);
        SetPageTranslation(_page1, "Hello");
        await new SubmitPageTranslationCommandHandler(_db, _pages.Object).Handle(
            new SubmitPageTranslationCommand(_chapter.Id, "en", _page1.Id, _lettererId), default);
        await new ReviewPageTranslationCommandHandler(_db, _pages.Object).Handle(
            new ReviewPageTranslationCommand(_chapter.Id, "en", _page1.Id, _editorId, PageTranslationReviewAction.Approve), default);

        // Trang 1 đang Approved
        var review = _db.PageTranslationReviews.First(r => r.PageId == _page1.Id && r.EditionId == _edition.Id);
        review.Status.Should().Be(PageTranslationStatus.Approved);

        var sourceId = _page1.Elements.Keys.First();
        var updateHandler = new UpdateElementTextCommandHandler(_pages.Object, _db);
        var updateResult = await updateHandler.Handle(new UpdateElementTextCommand(_page1.Id, sourceId, "Chữ mới sửa", null, _producerId), default);

        updateResult.ErrorCode.Should().Be(ResultErrorCodes.PageApproved);

        review = _db.PageTranslationReviews.First(r => r.PageId == _page1.Id && r.EditionId == _edition.Id);
        review.Status.Should().Be(PageTranslationStatus.Approved);
    }

    [Fact]
    public async Task UpdateElementText_WhenEditionEditorApproved_Conflict409_KeepsPageAndEditionApproved()
    {
        MarkPageGate2Approved(_page1.Id);
        SetPageTranslation(_page1, "Hello");
        await new SubmitPageTranslationCommandHandler(_db, _pages.Object).Handle(
            new SubmitPageTranslationCommand(_chapter.Id, "en", _page1.Id, _lettererId), default);
        await new ReviewPageTranslationCommandHandler(_db, _pages.Object).Handle(
            new ReviewPageTranslationCommand(_chapter.Id, "en", _page1.Id, _editorId, PageTranslationReviewAction.Approve), default);

        _edition.ReviewApprove(); // EditorApproved
        _db.SaveChanges();
        _edition.Status.Should().Be(EditionStatus.EditorApproved);

        var sourceId = _page1.Elements.Keys.First();
        var updateHandler = new UpdateElementTextCommandHandler(_pages.Object, _db);
        var res = await updateHandler.Handle(new UpdateElementTextCommand(_page1.Id, sourceId, "Chữ mới sửa", null, _producerId), default);

        res.ErrorCode.Should().Be(ResultErrorCodes.PageApproved);
        var review = _db.PageTranslationReviews.First(r => r.PageId == _page1.Id && r.EditionId == _edition.Id);
        review.Status.Should().Be(PageTranslationStatus.Approved);
        _edition.Status.Should().Be(EditionStatus.EditorApproved);
    }

    [Fact]
    public async Task RemoveElement_WhenEditionEditorApproved_Conflict409_KeepsPageAndEditionApproved()
    {
        MarkPageGate2Approved(_page1.Id);
        SetPageTranslation(_page1, "Hello");
        await new SubmitPageTranslationCommandHandler(_db, _pages.Object).Handle(
            new SubmitPageTranslationCommand(_chapter.Id, "en", _page1.Id, _lettererId), default);
        await new ReviewPageTranslationCommandHandler(_db, _pages.Object).Handle(
            new ReviewPageTranslationCommand(_chapter.Id, "en", _page1.Id, _editorId, PageTranslationReviewAction.Approve), default);

        _edition.ReviewApprove(); // EditorApproved
        _db.SaveChanges();
        _edition.Status.Should().Be(EditionStatus.EditorApproved);

        var sourceId = _page1.Elements.Keys.First();
        var removeHandler = new RemoveElementCommandHandler(_pages.Object, _db);
        var res = await removeHandler.Handle(new RemoveElementCommand(_page1.Id, sourceId, "Xóa bóng", _producerId), default);

        res.ErrorCode.Should().Be(ResultErrorCodes.PageApproved);
        _page1.Elements.Should().ContainKey(sourceId);
        var review = _db.PageTranslationReviews.First(r => r.PageId == _page1.Id && r.EditionId == _edition.Id);
        review.Status.Should().Be(PageTranslationStatus.Approved);
        _edition.Status.Should().Be(EditionStatus.EditorApproved);
    }

    [Fact]
    public async Task ReopenChapter_WhenPageSubmittedOrApproved_InvalidatesStatusToReworkRequired()
    {
        MarkPageGate2Approved(_page1.Id);
        SetPageTranslation(_page1, "Hello");
        await new SubmitPageTranslationCommandHandler(_db, _pages.Object).Handle(
            new SubmitPageTranslationCommand(_chapter.Id, "en", _page1.Id, _lettererId), default);
        await new ReviewPageTranslationCommandHandler(_db, _pages.Object).Handle(
            new ReviewPageTranslationCommand(_chapter.Id, "en", _page1.Id, _editorId, PageTranslationReviewAction.Approve), default);

        MarkPageGate2Approved(_page2.Id);
        SetPageTranslation(_page2, "Goodbye");
        await new SubmitPageTranslationCommandHandler(_db, _pages.Object).Handle(
            new SubmitPageTranslationCommand(_chapter.Id, "en", _page2.Id, _lettererId), default);

        // Page 1 is Approved, Page 2 is Submitted. Chương được duyệt trước khi mở lại.
        _chapter.Approve();
        _db.SaveChanges();

        var reopenHandler = new ReopenChapterCommandHandler(_db);
        var res = await reopenHandler.Handle(new ReopenChapterCommand(_chapter.Id, _producerId, "Sửa lại kịch bản"), default);

        res.IsSuccess.Should().BeTrue();
        var r1 = _db.PageTranslationReviews.First(r => r.PageId == _page1.Id && r.EditionId == _edition.Id);
        var r2 = _db.PageTranslationReviews.First(r => r.PageId == _page2.Id && r.EditionId == _edition.Id);
        r1.Status.Should().Be(PageTranslationStatus.ReworkRequired);
        r2.Status.Should().Be(PageTranslationStatus.ReworkRequired);
        _edition.Status.Should().Be(EditionStatus.Draft);
    }

    #endregion

    #region Old Endpoints Safety & Page Writing Guards

    [Fact]
    public async Task OldEndpoint_Review_WithApprovedPageAndInReviewEdition_DoesNotThrow500()
    {
        MarkPageGate2Approved(_page1.Id);
        SetPageTranslation(_page1, "Hello");
        await new SubmitPageTranslationCommandHandler(_db, _pages.Object).Handle(
            new SubmitPageTranslationCommand(_chapter.Id, "en", _page1.Id, _lettererId), default);
        await new ReviewPageTranslationCommandHandler(_db, _pages.Object).Handle(
            new ReviewPageTranslationCommand(_chapter.Id, "en", _page1.Id, _editorId, PageTranslationReviewAction.Approve), default);

        // Luồng cũ: Review cả ấn bản khi đã có trang 1 Approved nhưng trang 2 chưa duyệt -> ấn bản giữ InReview, trang 2 giữ nguyên
        var reviewEditionHandler = new ReviewEditionCommandHandler(_db, _pages.Object);
        var reviewRes = await reviewEditionHandler.Handle(new ReviewEditionCommand(_chapter.Id, "en", _editorId, ReviewEditionAction.Approve), default);
        reviewRes.IsSuccess.Should().BeTrue();
        _edition.Status.Should().Be(EditionStatus.InReview);
        _db.PageTranslationReviews.First(r => r.PageId == _page1.Id && r.EditionId == _edition.Id).Status.Should().Be(PageTranslationStatus.Approved);
        _db.PageTranslationReviews.FirstOrDefault(r => r.PageId == _page2.Id && r.EditionId == _edition.Id).Should().BeNull();
    }

    [Fact]
    public async Task WriteTranslation_WhenPageWithoutTasks_ReturnsConflict_409()
    {
        foreach (var task in _db.StageTasks.Where(t => t.PageId == _page2.Id)) task.Cancel();
        await _db.SaveChangesAsync();
        var upsertHandler = new UpsertTranslationElementCommandHandler(_db, _pages.Object);
        var res = await upsertHandler.Handle(new UpsertTranslationElementCommand(
            _page2.Id, "en", null, "SPEECH_BALLOON", 50, 50, 200, 100, 0, 1, "Dịch", null, null, null, _lettererId), default);

        res.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
    }

    [Fact]
    public async Task WriteTranslation_WhenPageSubmitted_ReturnsConflict_409()
    {
        MarkPageGate2Approved(_page1.Id);
        SetPageTranslation(_page1, "Hello");
        await new SubmitPageTranslationCommandHandler(_db, _pages.Object).Handle(
            new SubmitPageTranslationCommand(_chapter.Id, "en", _page1.Id, _lettererId), default);

        // Page 1 đang ở Submitted -> ghi bóng dịch bị 409 (phải Recall trước)
        var upsertHandler = new UpsertTranslationElementCommandHandler(_db, _pages.Object);
        var res = await upsertHandler.Handle(new UpsertTranslationElementCommand(
            _page1.Id, "en", null, "SPEECH_BALLOON", 50, 50, 200, 100, 0, 1, "Sửa khi đang submitted", null, null, null, _lettererId), default);

        res.IsSuccess.Should().BeFalse();
        res.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        res.ErrorMessage.Should().Contain("Recall");

        var removeHandler = new RemoveTranslationElementCommandHandler(_db, _pages.Object);
        var remRes = await removeHandler.Handle(new RemoveTranslationElementCommand(
            _page1.Id, "en", _page1.Elements.Keys.First(), null, _lettererId), default);
        remRes.IsSuccess.Should().BeFalse();
        remRes.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        remRes.ErrorMessage.Should().Contain("Recall");
    }

    [Fact]
    public async Task PageAddedAfterOpen_CanBeSubmitted_WhenGate2Approved()
    {
        var page3 = Page.CreateNew(_chapter.Id, 3, default, 1200, 1800, 300);
        page3.AddElement("SPEECH_BALLOON", 50, 50, 200, 100, 1, _producerId, content: "Trang 3 mới");
        _db.Pages.Add(page3);
        _pages.Setup(p => p.GetAsync(page3.Id, It.IsAny<CancellationToken>())).ReturnsAsync(page3);
        _db.SaveChanges();

        MarkPageGate2Approved(page3.Id);

        // Rẽ nhánh lười khi nộp hoặc thao tác
        page3.BranchTranslationLayer("en", _producerId);
        SetPageTranslation(page3, "Page 3 translated");

        var handler = new SubmitPageTranslationCommandHandler(_db, _pages.Object);
        var res = await handler.Handle(new SubmitPageTranslationCommand(_chapter.Id, "en", page3.Id, _lettererId), default);
        res.IsSuccess.Should().BeTrue();
        res.Value.Status.Should().Be(PageTranslationStatus.Submitted);
    }

    #endregion

    #region AC #6: Get Pages Status

    [Fact]
    public async Task GetEditionPages_ReturnsPerStatusList()
    {
        MarkPageGate2Approved(_page1.Id);
        SetPageTranslation(_page1, "Hello");

        var handler = new GetEditionPagesQueryHandler(_db, _pages.Object);
        var result = await handler.Handle(new GetEditionPagesQuery(_chapter.Id, "en", _lettererId), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().HaveCount(2);

        var p1 = result.Value.First(p => p.PageNumber == 1);
        p1.IsGate2Approved.Should().BeTrue();
        p1.TranslatedBalloons.Should().Be(1);
        p1.TotalBalloons.Should().Be(1);

        var p2 = result.Value.First(p => p.PageNumber == 2);
        p2.IsGate2Approved.Should().BeFalse();
        p2.TranslatedBalloons.Should().Be(0);
        p2.Status.Should().Be(PageTranslationStatus.NotStarted);
    }

    [Fact]
    public async Task GetEditionPages_And_Workspace_DoNotAppendEvents_Or_ChangePageVersion()
    {
        MarkPageGate2Approved(_page1.Id);
        var eventsBefore = _page1.UncommittedEvents.Count;
        var versionBefore = _page1.Version;

        // Query pages status
        var pagesHandler = new GetEditionPagesQueryHandler(_db, _pages.Object);
        var pagesResult = await pagesHandler.Handle(new GetEditionPagesQuery(_chapter.Id, "en", _lettererId), default);
        pagesResult.IsSuccess.Should().BeTrue();

        _page1.UncommittedEvents.Count.Should().Be(eventsBefore);
        _page1.Version.Should().Be(versionBefore);

        // Query workspace
        var wsHandler = new GetTranslationWorkspaceQueryHandler(_db, _pages.Object);
        var wsResult = await wsHandler.Handle(new GetTranslationWorkspaceQuery(_chapter.Id, "en", _lettererId), default);
        wsResult.IsSuccess.Should().BeTrue();

        _page1.UncommittedEvents.Count.Should().Be(eventsBefore);
        _page1.Version.Should().Be(versionBefore);

        // Workspace shows virtual layer for Gate 2 approved page without persisting events
        var wsPage = wsResult.Value.Pages.First(p => p.PageId == _page1.Id);
        wsPage.Elements.Should().NotBeEmpty();
        wsPage.Elements.First().SourceText.Should().Be("Xin chào");
        wsPage.Elements.First().IsSourceChanged.Should().BeFalse();
    }

    [Fact]
    public async Task AddElement_SourceBalloonOrFrame_KeepsTranslationApproved()
    {
        // Duyệt bản dịch khi Original mới nộp, rồi Letterer rút bản Original để sửa.
        SetPageTranslation(_page1, "Hello");
        await new SubmitPageTranslationCommandHandler(_db, _pages.Object).Handle(
            new SubmitPageTranslationCommand(_chapter.Id, "en", _page1.Id, _lettererId), default);
        await new ReviewPageTranslationCommandHandler(_db, _pages.Object).Handle(
            new ReviewPageTranslationCommand(_chapter.Id, "en", _page1.Id, _editorId, PageTranslationReviewAction.Approve), default);

        var review = _db.PageTranslationReviews.First(r => r.PageId == _page1.Id && r.EditionId == _edition.Id);
        review.Status.Should().Be(PageTranslationStatus.Approved);

        _db.StageTasks.Local.Single(t => t.PageId == _page1.Id && t.PipelineStageId == _stage.Id).Withdraw();
        await _db.SaveChangesAsync();

        var addHandler = new AddElementCommandHandler(_pages.Object, _db);

        // Add non-text element ("FRAME") -> review keeps Approved
        var nonTextCmd = new AddElementCommand(
            PageId: _page1.Id,
            ElementType: "FRAME",
            X: 10, Y: 10, Width: 100, Height: 100,
            ZIndex: 1, Content: null, AssetId: null,
            AddedByUserId: _lettererId, ScriptLineId: null,
            ClientElementId: null, PanelId: null, Rotation: 0, BibleEntryId: null
        );
        var nonTextRes = await addHandler.Handle(nonTextCmd, default);
        nonTextRes.IsSuccess.Should().BeTrue();

        review = _db.PageTranslationReviews.First(r => r.PageId == _page1.Id && r.EditionId == _edition.Id);
        review.Status.Should().Be(PageTranslationStatus.Approved);

        // Thêm bóng gốc: bản dịch làm độc lập nên trang dịch vẫn Approved
        var textCmd = new AddElementCommand(
            PageId: _page1.Id,
            ElementType: "SPEECH_BALLOON",
            X: 20, Y: 20, Width: 150, Height: 80,
            ZIndex: 2, Content: "New balloon", AssetId: null,
            AddedByUserId: _lettererId, ScriptLineId: null,
            ClientElementId: null, PanelId: null, Rotation: 0, BibleEntryId: null
        );
        var textRes = await addHandler.Handle(textCmd, default);
        textRes.IsSuccess.Should().BeTrue();

        review = _db.PageTranslationReviews.First(r => r.PageId == _page1.Id && r.EditionId == _edition.Id);
        review.Status.Should().Be(PageTranslationStatus.Approved);
    }

    [Fact]
    public async Task ScriptLineTextChange_DoesNotCommitEarly_IfHandlerFailsAfter()
    {
        // Trang 1 có bóng gắn scriptLine
        var line = ScriptLine.Create(_chapter.Id, 1, "Thoại gốc");
        _db.ScriptLines.Add(line);
        _db.SaveChanges();

        _page1.AddElement("SPEECH_BALLOON", 10, 10, 100, 50, 1, _lettererId, "Thoại gốc", null, line.Id);

        MarkPageGate2Approved(_page1.Id);
        SetPageTranslation(_page1, "Hello");
        await new SubmitPageTranslationCommandHandler(_db, _pages.Object).Handle(
            new SubmitPageTranslationCommand(_chapter.Id, "en", _page1.Id, _lettererId), default);
        await new ReviewPageTranslationCommandHandler(_db, _pages.Object).Handle(
            new ReviewPageTranslationCommand(_chapter.Id, "en", _page1.Id, _editorId, PageTranslationReviewAction.Approve), default);

        var review = _db.PageTranslationReviews.First(r => r.PageId == _page1.Id && r.EditionId == _edition.Id);
        review.Status.Should().Be(PageTranslationStatus.Approved);

        // Gọi ReworkApprovedLetteringAsync: InvalidatePagesAsync chỉ track thay đổi, không tự SaveChanges
        await ScriptLineRules.ReworkApprovedLetteringAsync(_db, _pages.Object, _chapter.Id, line, "Sửa thoại", default);

        // Mô phỏng handler gặp lỗi trước khi SaveChanges: discard change tracker
        _db.Entry(review).State = Microsoft.EntityFrameworkCore.EntityState.Unchanged;
        _db.Entry(review).Reload();

        review.Status.Should().Be(PageTranslationStatus.Approved);
    }

    [Fact]
    public async Task UpsertTranslationElement_VersionConflict_DoesNotDemoteApprovedReview()
    {
        MarkPageGate2Approved(_page1.Id);
        SetPageTranslation(_page1, "Hello");
        await new SubmitPageTranslationCommandHandler(_db, _pages.Object).Handle(
            new SubmitPageTranslationCommand(_chapter.Id, "en", _page1.Id, _lettererId), default);
        await new ReviewPageTranslationCommandHandler(_db, _pages.Object).Handle(
            new ReviewPageTranslationCommand(_chapter.Id, "en", _page1.Id, _editorId, PageTranslationReviewAction.Approve), default);

        var review = _db.PageTranslationReviews.First(r => r.PageId == _page1.Id && r.EditionId == _edition.Id);
        review.Status.Should().Be(PageTranslationStatus.Approved);

        var elementId = _page1.ActiveTranslationLayer("en").First().ElementId;

        // Upsert với ExpectedVersion sai (version conflict -> 409)
        var upsertHandler = new UpsertTranslationElementCommandHandler(_db, _pages.Object);
        var res = await upsertHandler.Handle(new UpsertTranslationElementCommand(
            _page1.Id, "en", elementId, "SPEECH_BALLOON", 50, 50, 200, 100, 0, 1, "Sửa mới", null, null, ExpectedVersion: 999, _lettererId), default);

        res.IsSuccess.Should().BeFalse();
        res.ErrorCode.Should().Be(ResultErrorCodes.StaleData);

        // Review vẫn giữ Approved (không bị demote khi gặp version conflict)
        review = _db.PageTranslationReviews.First(r => r.PageId == _page1.Id && r.EditionId == _edition.Id);
        review.Status.Should().Be(PageTranslationStatus.Approved);
    }

    [Fact]
    public async Task OldReviewEdition_Approve_WhenUnapprovedPagesRemain_KeepsEditionInReview()
    {
        MarkPageGate2Approved(_page1.Id);
        SetPageTranslation(_page1, "Hello");
        await new SubmitPageTranslationCommandHandler(_db, _pages.Object).Handle(
            new SubmitPageTranslationCommand(_chapter.Id, "en", _page1.Id, _lettererId), default);

        _edition.Status.Should().Be(EditionStatus.InReview);

        // Trang 1 Submitted, Trang 2 chưa submit
        var reviewEditionHandler = new ReviewEditionCommandHandler(_db, _pages.Object);
        var res = await reviewEditionHandler.Handle(
            new ReviewEditionCommand(_chapter.Id, "en", _editorId, ReviewEditionAction.Approve), default);

        res.IsSuccess.Should().BeTrue();

        // Trang 1 được duyệt lên Approved
        var r1 = _db.PageTranslationReviews.First(r => r.PageId == _page1.Id && r.EditionId == _edition.Id);
        r1.Status.Should().Be(PageTranslationStatus.Approved);

        // Trang 2 giữ nguyên (chưa có review)
        var r2 = _db.PageTranslationReviews.FirstOrDefault(r => r.PageId == _page2.Id && r.EditionId == _edition.Id);
        r2.Should().BeNull();

        // Ấn bản VẪN InReview (chưa đủ 100% trang Approved)
        _edition.Status.Should().Be(EditionStatus.InReview);
    }

    [Fact]
    public async Task Letterer_EditOnApprovedPage_DemotesToInProgress_AndNotifiesProducerAndEditorOnce()
    {
        // 1. Duyệt trang 1 lên Approved
        SetPageTranslation(_page1, "Hello");
        await new SubmitPageTranslationCommandHandler(_db, _pages.Object).Handle(
            new SubmitPageTranslationCommand(_chapter.Id, "en", _page1.Id, _lettererId), default);
        await new ReviewPageTranslationCommandHandler(_db, _pages.Object).Handle(
            new ReviewPageTranslationCommand(_chapter.Id, "en", _page1.Id, _editorId, PageTranslationReviewAction.Approve), default);

        var review = _db.PageTranslationReviews.First(r => r.PageId == _page1.Id && r.EditionId == _edition.Id);
        review.Status.Should().Be(PageTranslationStatus.Approved);

        var initialNotificationCount = _db.Notifications.Count();
        var elementId = _page1.ActiveTranslationLayer("en").First().ElementId;

        // 2. Letterer sửa bóng dịch trên trang đã duyệt
        var upsertHandler = new UpsertTranslationElementCommandHandler(_db, _pages.Object);
        var res = await upsertHandler.Handle(new UpsertTranslationElementCommand(
            _page1.Id, "en", elementId, "SPEECH_BALLOON", 50, 50, 200, 100, 0, 1, "Sửa lại chữ", null, null, null, _lettererId), default);

        res.IsSuccess.Should().BeTrue();

        // Trang bị hạ về InProgress
        review = _db.PageTranslationReviews.First(r => r.PageId == _page1.Id && r.EditionId == _edition.Id);
        review.Status.Should().Be(PageTranslationStatus.InProgress);

        // Quyết định 12: Gửi thông báo cho Producer và Editor của series, không gửi cho Letterer sửa
        var demoteNotifs = _db.Notifications
            .Where(n => n.Type == NotificationType.PageTranslationDemoted && n.ChapterId == _chapter.Id)
            .ToList();

        demoteNotifs.Should().HaveCount(2, "Đúng 1 thông báo cho Producer và 1 cho Editor");
        demoteNotifs.Should().Contain(n => n.UserId == _producerId);
        demoteNotifs.Should().Contain(n => n.UserId == _editorId);
        demoteNotifs.Should().NotContain(n => n.UserId == _lettererId, "Không gửi cho chính người sửa");
        demoteNotifs.First().Message.Should().Contain("Trang 1");
        demoteNotifs.First().Message.Should().Contain("EN");
    }

    [Fact]
    public async Task Letterer_SubsequentEditOnInProgressPage_DoesNotSendExtraNotifications()
    {
        // 1. Duyệt trang 1 lên Approved và hạ về InProgress
        SetPageTranslation(_page1, "Hello");
        await new SubmitPageTranslationCommandHandler(_db, _pages.Object).Handle(
            new SubmitPageTranslationCommand(_chapter.Id, "en", _page1.Id, _lettererId), default);
        await new ReviewPageTranslationCommandHandler(_db, _pages.Object).Handle(
            new ReviewPageTranslationCommand(_chapter.Id, "en", _page1.Id, _editorId, PageTranslationReviewAction.Approve), default);

        var elementId = _page1.ActiveTranslationLayer("en").First().ElementId;
        var upsertHandler = new UpsertTranslationElementCommandHandler(_db, _pages.Object);
        await upsertHandler.Handle(new UpsertTranslationElementCommand(
            _page1.Id, "en", elementId, "SPEECH_BALLOON", 50, 50, 200, 100, 0, 1, "Sửa lần 1", null, null, null, _lettererId), default);

        var notifsAfterFirstEdit = _db.Notifications.Count(n => n.Type == NotificationType.PageTranslationDemoted);
        notifsAfterFirstEdit.Should().Be(2);

        // 2. Sửa tiếp lần 2 khi trang ĐÃ ở InProgress -> không gửi thêm thông báo
        var res2 = await upsertHandler.Handle(new UpsertTranslationElementCommand(
            _page1.Id, "en", elementId, "SPEECH_BALLOON", 50, 50, 200, 100, 0, 1, "Sửa lần 2 gõ tiếp", null, null, null, _lettererId), default);
        res2.IsSuccess.Should().BeTrue();

        var notifsAfterSecondEdit = _db.Notifications.Count(n => n.Type == NotificationType.PageTranslationDemoted);
        notifsAfterSecondEdit.Should().Be(notifsAfterFirstEdit, "Không gửi lặp mỗi lần gõ khi trang đã ở InProgress");
    }

    [Fact]
    public async Task UpsertTranslationElement_CannotUseOrChangeNonTextElementType()
    {
        var upsertHandler = new UpsertTranslationElementCommandHandler(_db, _pages.Object);

        // 1. Thêm element loại không phải chữ/bóng (IMAGE / PANEL_FRAME) -> 400 Validation
        var resImage = await upsertHandler.Handle(new UpsertTranslationElementCommand(
            _page1.Id, "en", null, "IMAGE", 50, 50, 200, 100, 0, 1, null, null, null, null, _lettererId), default);
        resImage.IsSuccess.Should().BeFalse();
        resImage.ErrorCode.Should().Be(ResultErrorCodes.Validation);
        resImage.ErrorMessage.Should().Contain("chỉ cho phép bóng thoại/chữ");

        // 2. Đổi element chữ thành loại không phải chữ -> 400 Validation
        var elementId = _page1.ActiveTranslationLayer("en").First().ElementId;
        var resChange = await upsertHandler.Handle(new UpsertTranslationElementCommand(
            _page1.Id, "en", elementId, "PANEL_FRAME", 50, 50, 200, 100, 0, 1, null, null, null, null, _lettererId), default);
        resChange.IsSuccess.Should().BeFalse();
        resChange.ErrorCode.Should().Be(ResultErrorCodes.Validation);
    }

    [Fact]
    public async Task ApproveEdition_RequiresOriginalFinal_ButNotChapterApproved_TASK168()
    {
        // 100% trang Approved, nhưng _chapter đang InProduction (chưa ChapterApproved)
        SetPageTranslation(_page1, "Hello");
        SetPageTranslation(_page2, "Goodbye");

        var submitHandler = new SubmitPageTranslationCommandHandler(_db, _pages.Object);
        await submitHandler.Handle(new SubmitPageTranslationCommand(_chapter.Id, "en", _page1.Id, _lettererId), default);
        await submitHandler.Handle(new SubmitPageTranslationCommand(_chapter.Id, "en", _page2.Id, _lettererId), default);

        var reviewHandler = new ReviewPageTranslationCommandHandler(_db, _pages.Object);
        await reviewHandler.Handle(new ReviewPageTranslationCommand(_chapter.Id, "en", _page1.Id, _editorId, PageTranslationReviewAction.Approve), default);
        await reviewHandler.Handle(new ReviewPageTranslationCommand(_chapter.Id, "en", _page2.Id, _editorId, PageTranslationReviewAction.Approve), default);

        _edition.Status.Should().Be(EditionStatus.EditorApproved);
        _chapter.Status.Should().Be(ChapterStatus.InProduction);

        // Kiên chốt 04/12: trang gốc phải qua duyệt Final trước khi nghiệm thu ấn bản dịch
        var approveHandler = new ApproveEditionCommandHandler(_db, _pages.Object);
        var blocked = await approveHandler.Handle(new ApproveEditionCommand(_chapter.Id, "en", _producerId), default);
        blocked.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        blocked.ErrorMessage.Should().Contain("Final");

        // TASK-16.8: không đòi chương ChapterApproved, chỉ cần Final từng trang gốc
        MarkPageGate2Approved(_page1.Id);
        MarkPageGate2Approved(_page2.Id);
        var res = await approveHandler.Handle(new ApproveEditionCommand(_chapter.Id, "en", _producerId), default);

        res.IsSuccess.Should().BeTrue(res.ErrorMessage);
        res.Value!.Status.Should().Be(EditionStatus.Approved);
    }

    #endregion
}
