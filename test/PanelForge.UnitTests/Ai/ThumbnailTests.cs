using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;
using PanelForge.AI.Contracts;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiAgents.Commands.RunThumbnail;
using PanelForge.Infrastructure.Persistence.Seeders;
using Xunit;

namespace PanelForge.UnitTests.Ai;

/// <summary>Q45: công cụ sinh thumbnail cho Artist đã gỡ; endpoint cũ luôn từ chối mà không tạo dữ liệu hay gọi AI.</summary>
public sealed class ThumbnailTests
{
    [Fact]
    public async Task EveryRole_IsForbiddenBeforeAnyWriteOrAiCall()
    {
        var h = await AiHarness.CreateAsync();
        var storage = new Mock<IAssetStorage>();
        var panelId = Guid.NewGuid();
        var handler = new RunThumbnailCommandHandler(
            h.Db, h.Auth, h.Usage.Object, h.KeyProtector.Object, h.AiClient.Object, storage.Object, h.Settings);

        foreach (var user in new[]
                 {
                     AiHarness.Producer, AiHarness.Writer, AiHarness.Artist, AiHarness.Letterer, AiHarness.Editor, AiHarness.Reader
                 })
        {
            var result = await handler.Handle(new RunThumbnailCommand(AiDemoSeeder.SeriesId, panelId, user, null), default);

            result.ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
            result.ErrorMessage.Should().Be("Sinh thumbnail cho Artist đã gỡ (Q45); ảnh AI do Editor sinh ở AI Studio.");
        }

        (await h.Db.AiWorkflowRuns.CountAsync()).Should().Be(0);
        (await h.Db.AiUsageRecords.CountAsync()).Should().Be(0);
        h.Usage.VerifyNoOtherCalls();
        h.AiClient.VerifyNoOtherCalls();
        storage.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("A young man searching for herbs", "Manga style. A young man searching for herbs")]
    [InlineData("Manga comic panel, a young man", "Manga comic panel, a young man")]
    [InlineData("Full-color webtoon, a young man", "Full-color webtoon, a young man")]
    public void WithStyle_AddsComicStyleOnlyWhenPromptHasNone(string prompt, string expected) =>
        ThumbnailRules.WithStyle(prompt, "Manga style.").Should().Be(expected);

    [Fact]
    public void WithStyle_EmptyPrefix_LeavesPromptUnchanged() =>
        ThumbnailRules.WithStyle("A young man", "  ").Should().Be("A young man");
}
