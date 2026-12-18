using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Moq;
using PanelForge.AI.Agents;
using PanelForge.AI.Contracts;
using PanelForge.AI.Demo;
using PanelForge.AI.Gateway;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiAgents.Commands.RunChapterRecap;
using PanelForge.Application.Features.Story.Commands.ChapterSummaries;
using PanelForge.Domain.Entities.Story;
using PanelForge.Domain.Entities.Bible;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence.Seeders;
using Xunit;

namespace PanelForge.UnitTests.Ai;

public sealed class ChapterSummaryAiSuggestionTests
{
    [Fact]
    public async Task AcceptRecordsDecision_ExplicitSaveWritesEditedText()
    {
        var h = await AiHarness.CreateAsync();
        var chapter = Chapter.Create(AiDemoSeeder.SeriesId, 99);
        const string rows = """[{"stageDirection":"An mở cửa."}]""";
        var version = ScriptVersion.Create(chapter.Id, 1, null, AiHarness.Writer, "hash", rows, 1);
        chapter.SubmitScript(AiHarness.Writer, version.Id);
        chapter.StartProduction(AiHarness.Producer, null, version.Id);
        h.Db.Chapters.Add(chapter);
        h.Db.ScriptVersions.Add(version);
        await h.Db.SaveChangesAsync();
        h.AiClient.Setup(c => c.RunCopilotAsync(It.Is<CopilotRequest>(r => r.RecapRows == rows), It.IsAny<CancellationToken>()))
            .Returns((CopilotRequest r, CancellationToken ct) =>
                new CopilotAgent(new AgentRunner(new MockChatClient(), Options.Create(new ProviderOptions()))).RunAsync(r, ct));
        var handler = new RunChapterRecapCommandHandler(h.Db, h.Auth, h.Usage.Object, h.KeyProtector.Object, h.AiClient.Object, h.Settings);
        var draft = await handler.Handle(new(AiDemoSeeder.SeriesId, chapter.Id, AiHarness.Writer), default);
        draft.IsSuccess.Should().BeTrue(draft.ErrorMessage);
        var suggestion = draft.Value!;
        suggestion.Kind.Should().Be(AiSuggestionKind.ChapterRecap);
        suggestion.Payload!.Value.GetProperty("text").GetString().Should().Be("An mở cửa.");
        (await h.ReviewAsync(suggestion.Id, AiSuggestionStatus.Accepted, AiHarness.Writer, null)).IsSuccess.Should().BeTrue();
        (await h.Db.ChapterSummaries.AnyAsync()).Should().BeFalse();
        var save = await new SaveChapterSummaryCommandHandler(h.Db, h.Auth).Handle(new(AiDemoSeeder.SeriesId,
            chapter.Id, AiHarness.Writer, "Edited", ChapterSummarySource.AiAccepted, suggestion.Id, null), default);
        save.IsSuccess.Should().BeTrue(save.ErrorMessage);
        save.Value!.Text.Should().Be("Edited");
    }
}
