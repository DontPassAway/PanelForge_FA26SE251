using Moq;
using PanelForge.AI.Contracts;
using PanelForge.AI.Gateway;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.AiConfig.Common;
using PanelForge.Application.Features.AiImages.Common;
using PanelForge.Domain.Entities.Ai;
using PanelForge.Domain.Enums;
using PanelForge.UnitTests.Common;
using Xunit;

namespace PanelForge.UnitTests.Ai;

public sealed class AiImageModelsTests
{
    private const string Flash = "gemini-2.5-flash-image";
    private const string Nano = "gemini-nano-banana-2.1";
    private const string Gpt = "gpt-image-2";
    private const string Feature = "AiAgents.Copilot.Ink";
    private readonly Guid _workspace = Guid.NewGuid();

    private static AiImageModelChoice Choice(params string[] models) =>
        new(models.Select(model =>
        {
            var provider = model.StartsWith("gpt-", StringComparison.Ordinal) ? ImageProviders.OpenAi : ImageProviders.Gemini;
            var credential = new ResolvedAiCredential(Guid.NewGuid(), provider, "", model, null, null);
            return new AiImageAttempt(credential, model, false);
        }).ToArray(), false);

    [Theory]
    [InlineData("gemini", Flash, Flash, 4, 3000)]
    [InlineData("Gemini", "gemini-3.1-flash-lite-image", "gemini-3.1-flash-lite-image", 4, 3000)]
    [InlineData("Gemini", Nano + "-preview", Nano, 8, 3000)]
    [InlineData("Gemini", "gemini-nano-banana-3", "gemini-nano-banana-3", 8, 3000)]
    [InlineData("Gemini", "gemini-3.1-flash-image", "gemini-3.1-flash-image", 8, 3000)]
    [InlineData("Gemini", "gemini-3-pro-image", "gemini-3-pro-image", 8, 3000)]
    [InlineData("openai", "GPT-IMAGE-1.5-2025", "gpt-image-1.5", 8, 6240)]
    [InlineData("OpenAI", "gpt-image-1", "gpt-image-1", 8, 6240)]
    [InlineData("OpenAI", Gpt, Gpt, 8, 7040)]
    [InlineData("Gemini", "unknown", "", 4, 3000)]
    [InlineData("OpenAI", "unknown", "", 4, 7040)]
    public void LongestPrefixOrProviderDefault(string provider, string model, string prefix, int references, long tokens)
    {
        var row = ImageModelCapabilities.For(provider, model);
        Assert.Equal(prefix, row.ModelPrefix);
        Assert.Equal(references, row.MaxReferences);
        Assert.Equal(tokens, row.DefaultTokens);
    }

    [Fact]
    public void EveryCanvasMapsToItsGatewayRatioOrSize()
    {
        foreach (var row in ImageModelCapabilities.All)
        {
            Assert.InRange(row.MaxReferences, 1, 8);
            Assert.Equal(row.Provider == ImageProviders.Gemini ? 10 : 3, row.Canvases.Count);
            Assert.Equal(row.Canvases.Count, row.Canvases.Select(c => c.NominalRatio).Distinct().Count());
            foreach (var size in row.Canvases)
            {
                var ratio = (double)size.Width / size.Height;
                if (row.Provider == ImageProviders.Gemini)
                    Assert.Equal(size.NominalRatio, ImageAspect.ForGemini(ratio));
                else
                {
                    var parts = size.NominalRatio.Split(':');
                    var nominal = (double)int.Parse(parts[0]) / int.Parse(parts[1]);
                    Assert.Equal(ratio, nominal);
                    Assert.Equal($"{size.Width}x{size.Height}", ImageAspect.ForOpenAi(nominal));
                }
            }
        }
    }

    [Fact]
    public void ChainTakesSmallestSharedCanvasesAndMaxDefaultRegardlessOfPrimary()
    {
        PageCanvas[] expected = [new(1024, 1024), new(832, 1248), new(1248, 832)];
        foreach (var choice in new[] { Choice(Gpt, Nano, Flash), Choice(Flash, Nano, Gpt) })
        {
            var chain = AiImageModels.Capabilities(choice);
            Assert.Equal(choice.Attempts[0].Capabilities.MaxReferences, chain.MaxReferences);
            Assert.Equal(7040, chain.DefaultTokens);
            Assert.Equal(expected.OrderBy(c => c.Width), chain.Canvases.OrderBy(c => c.Width));
        }
    }

    [Fact]
    public void NanoAndFlashShareAllTenNominalRatiosWithTheSmallerCanvasForEach()
    {
        var expected = AiImageModels.Capabilities(Choice(Flash)).Canvases;
        Assert.Equal(10, expected.Count);
        Assert.Contains(new PageCanvas(864, 1184), expected);
        Assert.Contains(new PageCanvas(768, 1344), expected);
        Assert.Equal(expected, AiImageModels.Capabilities(Choice(Nano, Flash)).Canvases);
        Assert.Equal(expected, AiImageModels.Capabilities(Choice(Flash, Nano)).Canvases);
    }

    [Theory]
    [InlineData(0, 4)]
    [InlineData(2, 2)]
    [InlineData(3, 1)]
    [InlineData(5, 0)]
    public void WorkerBudgetsKeepLocalLimitsAndDeductPriorInputs(int existing, int remaining)
    {
        var chain = AiImageModels.Capabilities(Choice(Flash, Nano));
        Assert.Equal(remaining, chain.PanelSheetLimit(existing));
        Assert.Equal(1, chain.BibleSheetLimit);
        Assert.Equal(5, AiImageModels.Capabilities(Choice(Nano)).PanelSheetLimit(0));
        Assert.Equal(5, AiImageModels.Capabilities(Choice(Nano)).PanelSheetLimit(3));
        Assert.Equal(4, AiImageModels.Capabilities(Choice(Nano)).PanelSheetLimit(4));
    }

    [Fact]
    public void WeakFallbackKeepsPrimaryLimitAndIsSkippedOnlyWhenSheetsDoNotFit()
    {
        var choice = Choice(Nano, Flash, Gpt);
        Assert.Equal(6, AiImageModels.Capabilities(choice).PageSheetLimit(AiImageTool.LineArt));
        Assert.Equal([Nano, Flash, Gpt], AiImageModels.Usable(choice, 4).Select(a => a.Model));
        Assert.Equal([Nano, Gpt], AiImageModels.Usable(choice, 5).Select(a => a.Model));
        Assert.Equal([Flash], AiImageModels.Usable(Choice(Flash), 9).Select(a => a.Model));
    }

    [Fact]
    public void DefaultGeminiImageModel_IsNonDeprecated_AndLegacyModelRemainsInCapabilities()
    {
        var settings = new PanelForge.Application.Features.AiAgents.Models.AiAgentSettings();
        Assert.NotEqual(Flash, settings.GeminiImageModel);
        Assert.Equal(Nano, settings.GeminiImageModel);

        var current = ImageModelCapabilities.For(ImageProviders.Gemini, settings.GeminiImageModel);
        Assert.Equal(Nano, current.ModelPrefix);
        Assert.Equal(8, current.MaxReferences);

        var legacy = ImageModelCapabilities.For(ImageProviders.Gemini, Flash);
        Assert.Equal(Flash, legacy.ModelPrefix);
        Assert.Equal(4, legacy.MaxReferences);

        Assert.Equal(8, ImageGenRequest.MaxReferences);
        Assert.Equal(5, AiImageDraftRules.MaxReferences);
        Assert.Equal(3, AiDraftVision.MaxReferences);
    }

    private AiUsageRecord Usage(long tokens, int minute, string model = Flash, Guid? workspace = null,
        string feature = Feature, AiUsageStatus status = AiUsageStatus.Succeeded)
    {
        var provider = model == Gpt ? ImageProviders.OpenAi : ImageProviders.Gemini;
        var row = AiUsageRecord.Create(workspace ?? _workspace, feature, provider, status,
            model: model, promptTokens: tokens / 2, completionTokens: tokens - tokens / 2);
        typeof(AiUsageRecord).GetProperty(nameof(AiUsageRecord.OccurredAtUtc))!
            .SetValue(row, DateTime.UnixEpoch.AddMinutes(minute));
        return row;
    }

    private static IPanelForgeDbContext Db(List<AiUsageRecord> records)
    {
        var db = new Mock<IPanelForgeDbContext>();
        db.Setup(d => d.AiUsageRecords).Returns(DbSetMockHelper.CreateDbSetMock(records));
        return db.Object;
    }

    [Fact]
    public async Task EstimateFiltersBeforeTakingTenMostRecentAndRoundsTwice()
    {
        var db = Db([
            Usage(9000, 0), Usage(9000, 12, workspace: Guid.NewGuid()), Usage(9000, 13, feature: "Pencil"),
            Usage(9000, 14, Nano), Usage(9000, 15, status: AiUsageStatus.Failed), Usage(0, 16),
            .. Enumerable.Range(1, 9).Select(i => Usage(100, i)), Usage(101, 10)
        ]);
        var result = await AiImageModels.EstimateAsync(db, _workspace, Choice(Flash), Feature, default);
        Assert.Equal((101L, 152L), result);
    }

    [Fact]
    public async Task EstimateUsesEachModelsOwnHistoryOrDefaultThenTakesLargest()
    {
        var choice = Choice(Flash, Nano, Gpt);
        var none = await AiImageModels.EstimateAsync(Db([]), _workspace, choice, Feature, default);
        Assert.Equal((7040L, 10560L), none);
        var partial = await AiImageModels.EstimateAsync(Db([Usage(900, 1, Gpt)]), _workspace, choice, Feature, default);
        Assert.Equal((3000L, 4500L), partial);
        var db = Db([Usage(100, 1), Usage(800, 2, Nano), Usage(400, 3, Nano), Usage(200, 4, Gpt)]);
        Assert.Equal((600L, 900L), await AiImageModels.EstimateAsync(db, _workspace, choice, Feature, default));
    }
}
