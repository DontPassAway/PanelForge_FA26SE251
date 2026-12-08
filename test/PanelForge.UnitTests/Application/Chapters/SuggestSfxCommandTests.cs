using FluentAssertions;
using Microsoft.AspNetCore.DataProtection;
using Moq;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Chapters.Commands.Editions;
using PanelForge.Application.Features.Quotas.Common;
using PanelForge.Application.Features.Translation;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Identity;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.Infrastructure.Services;
using PanelForge.UnitTests.Common;
using Xunit;
using DomainSeries = PanelForge.Domain.Entities.Content.Series;

namespace PanelForge.UnitTests.Application.Chapters;

/// <summary>Plan 14 §3.5 (TASK-14.9): kiểm thử handler gợi ý AI dịch SFX qua kịch bản panel.</summary>
public sealed class SuggestSfxCommandTests : IDisposable
{
    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    private readonly Mock<IPageRepository> _pages = new();
    private readonly Mock<ITranslationUsageLedger> _ledger = new(MockBehavior.Strict);
    private readonly TranslationSuggestionTokens _tokens = new(new EphemeralDataProtectionProvider());

    private readonly Guid _producerId;
    private readonly Guid _lettererId = Guid.NewGuid();
    private readonly Guid _editorId = Guid.NewGuid();
    private readonly DomainSeries _series;
    private readonly Chapter _chapter;
    private readonly Page _page;
    private readonly ChapterEdition _edition;
    private readonly Panel _panel;
    private readonly Guid _sfxElementId;
    private readonly Guid _speechElementId;

    public SuggestSfxCommandTests()
    {
        var producer = User.Create("sfx-ai-producer@panelforge.local", "SFX AI Producer");
        _producerId = producer.Id;
        _db.Users.Add(producer);

        var studio = StudioWorkspace.Create("Studio SFX AI", _producerId);
        _db.StudioWorkspaces.Add(studio);
        _db.WorkspaceMembers.AddRange(
            WorkspaceMember.Create(studio.Id, _producerId, WorkspaceRole.Producer),
            WorkspaceMember.Create(studio.Id, _lettererId, WorkspaceRole.Letterer),
            WorkspaceMember.Create(studio.Id, _editorId, WorkspaceRole.Editor));

        _series = DomainSeries.Create(studio.Id, "SFX AI Manga", ReadingDirection.RightToLeft, genre: "Action");
        _series.SetLanguages("vi", ["vi", "en"]);
        _db.Series.Add(_series);
        _db.SeriesMembers.AddRange(
            SeriesMember.Create(_series.Id, _lettererId, WorkspaceRole.Letterer),
            SeriesMember.Create(_series.Id, _editorId, WorkspaceRole.Editor));

        var config = SeriesTranslationConfig.Create(_series.Id);
        config.Update(new(TranslationStrategy.Ai));
        _db.SeriesTranslationConfigs.Add(config);
        TranslationRouteFixture.Seed(_db, withFallback: false);

        _chapter = Chapter.Create(_series.Id, 1, "Chương 1").InProduction();
        _db.Chapters.Add(_chapter);

        _page = Page.CreateNew(_chapter.Id, 1, default, 1200, 1800, 300);
        _panel = Panel.Create(_page.Id, 1, 1, "0,0,1200,1800");
        _db.Pages.Add(_page);
        _db.Panels.Add(_panel);

        var scene = Scene.Create(_chapter.Id, 1, "Cảnh 1");
        _db.Scenes.Add(scene);
        var actionLine = ScriptLine.Create(scene.Id, 1, kind: ScriptLineKind.Action, text: "Kaito vung kiếm.");
        actionLine.AssignToPanel(_panel.Id);
        var narrationLine = ScriptLine.Create(scene.Id, 2, kind: ScriptLineKind.Narration, text: "Gió rít qua hành lang.");
        narrationLine.AssignToPanel(_panel.Id);
        var dialogueLine = ScriptLine.Create(scene.Id, 3, kind: ScriptLineKind.Dialogue, speakerLabel: "Kaito", text: "Đứng lại!");
        dialogueLine.AssignToPanel(_panel.Id);
        _db.ScriptLines.AddRange(actionLine, narrationLine, dialogueLine);

        _page.AddElement("SOUND_EFFECT", 100, 100, 220, 120, 1, _producerId, content: "XOẸT", panelId: _panel.Id);
        _sfxElementId = _page.Elements.Keys.Single();
        _page.AddElement("SPEECH_BALLOON", 400, 100, 220, 120, 2, _producerId, content: "Đứng lại!", panelId: _panel.Id);
        _speechElementId = _page.Elements.Keys.Single(id => id != _sfxElementId);
        _page.ClearUncommittedEvents();

        var pipeline = PipelineDefinition.Create(studio.Id, "Standard", seriesId: _series.Id);
        var pencilStage = pipeline.AddStage("Pencil", "pencil", 1, "#3B82F6", WorkspaceRole.Artist, isApprovalGate: true);
        _db.PipelineDefinitions.Add(pipeline);
        _db.PipelineStages.Add(pencilStage);
        _series.SetPipelineDefinition(pipeline.Id);

        var pencilTask = StageTask.Create(_series.Id, _chapter.Id, pencilStage.Id, _page.Id);
        var lot = StageTaskLot.Create(_series.Id, _chapter.Id, pencilStage.Id, Guid.NewGuid(), WorkspaceRole.Artist, _producerId, null, null);
        _db.StageTaskLots.Add(lot);
        pencilTask.AssignTo(lot.Id, true);
        pencilTask.Start(true);
        pencilTask.Submit(Guid.NewGuid(), isApprovalGate: true);
        pencilTask.OpenReview(_editorId);
        pencilTask.Approve();
        _db.StageTasks.Add(pencilTask);

        _edition = ChapterEdition.Create(_chapter.Id, "en", EditionStatus.Draft);
        _edition.Open(_lettererId, null, _producerId);
        _db.ChapterEditions.Add(_edition);
        _db.SaveChanges();

        _pages.Setup(p => p.GetAsync(_page.Id, It.IsAny<CancellationToken>())).ReturnsAsync(_page);

        _ledger.Setup(l => l.ReserveAsync(It.IsAny<TranslationReservation>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(TranslationReservationResult.Acquired);
        _ledger.Setup(l => l.CompleteAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<int>(),
                It.IsAny<TranslationUsageStatus>(), It.IsAny<long>(), It.IsAny<long>(), It.IsAny<int>(), CancellationToken.None))
            .ReturnsAsync(true);
    }

    public void Dispose() => _db.Dispose();

    private SuggestSfxCommandHandler CreateHandler(ITranslationProvider provider) =>
        new(_db, _pages.Object, new TranslationOrchestrator(_db, _ledger.Object, [provider], TranslationRouteFixture.Protector()), _tokens);

    private static Mock<ITranslationProvider> LlmProvider(Action<SfxHintRequest>? capture = null)
    {
        var p = new Mock<ITranslationProvider>();
        p.SetupGet(x => x.Provider).Returns(TranslationProvider.Gemini);
        p.Setup(x => x.ReserveSfxUnits(It.IsAny<SfxHintRequest>())).Returns(500);
        p.Setup(x => x.SuggestSfxAsync(It.IsAny<SfxHintRequest>(), It.IsAny<TranslationEndpoint>(), It.IsAny<CancellationToken>()))
            .Callback<SfxHintRequest, TranslationEndpoint, CancellationToken>((req, _, _) => capture?.Invoke(req))
            .ReturnsAsync(new SfxHintProviderResult(
                TranslationProviderOutcome.Success,
                new SfxHint("xoet", "tiếng kiếm chém", ["SLASH", "SWISH"], "blade slash"),
                Tokens: 200));
        return p;
    }

    [Fact]
    public async Task Handle_ValidSfxWithPanelActionAndNarrationContext_ReturnsOptionsWithTokens_AndDoesNotMutatePage()
    {
        SfxHintRequest? captured = null;
        var handler = CreateHandler(LlmProvider(req => captured = req).Object);

        var result = await handler.Handle(
            new SuggestSfxCommand(_chapter.Id, "en", _page.Id, _sfxElementId, Guid.NewGuid(), _lettererId),
            default);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        captured.Should().NotBeNull();
        captured!.SourceText.Should().Be("XOẸT");
        captured.ActionContext.Should().Be("Kaito vung kiếm. Gió rít qua hành lang.");

        var dto = result.Value!;
        dto.Reading.Should().Be("xoet");
        dto.Meaning.Should().Be("tiếng kiếm chém");
        dto.Gloss.Should().Be("blade slash");
        dto.Options.Select(o => o.Text).Should().Equal("SLASH", "SWISH");

        foreach (var option in dto.Options)
        {
            var ticket = _tokens.Read(option.AcceptanceToken);
            ticket.Should().NotBeNull();
            ticket!.SourceId.Should().Be(_sfxElementId);
            ticket.Text.Should().Be(option.Text);
            ticket.Provider.Should().Be(TranslationProvider.Gemini);
        }

        _page.UncommittedEvents.Should().BeEmpty("chỉ gợi ý AI, chưa ghi vào bóng dịch");
    }

    [Fact]
    public async Task Handle_NonSfxElement_ReturnsSourceUnavailable()
    {
        var provider = LlmProvider();
        var result = await CreateHandler(provider.Object).Handle(
            new SuggestSfxCommand(_chapter.Id, "en", _page.Id, _speechElementId, Guid.NewGuid(), _lettererId),
            default);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(TranslationErrors.SourceUnavailable);
        provider.Verify(x => x.SuggestSfxAsync(It.IsAny<SfxHintRequest>(), It.IsAny<TranslationEndpoint>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_NonLettererUser_ReturnsForbidden()
    {
        var provider = LlmProvider();
        var result = await CreateHandler(provider.Object).Handle(
            new SuggestSfxCommand(_chapter.Id, "en", _page.Id, _sfxElementId, Guid.NewGuid(), _editorId),
            default);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        provider.Verify(x => x.SuggestSfxAsync(It.IsAny<SfxHintRequest>(), It.IsAny<TranslationEndpoint>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_SubmittedPage_ReturnsConflict()
    {
        var review = PageTranslationReview.Create(_edition.Id, _chapter.Id, _page.Id, "en");
        review.Submit(_lettererId);
        _db.PageTranslationReviews.Add(review);
        await _db.SaveChangesAsync();

        var provider = LlmProvider();
        var result = await CreateHandler(provider.Object).Handle(
            new SuggestSfxCommand(_chapter.Id, "en", _page.Id, _sfxElementId, Guid.NewGuid(), _lettererId),
            default);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        provider.Verify(x => x.SuggestSfxAsync(It.IsAny<SfxHintRequest>(), It.IsAny<TranslationEndpoint>(), It.IsAny<CancellationToken>()), Times.Never);
    }
}
