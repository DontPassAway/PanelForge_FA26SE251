using FluentAssertions;
using Moq;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Quotas.Common;
using PanelForge.Application.Features.Translation;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.ExternalServices.Translation;

namespace PanelForge.UnitTests.Application.Translation;

/// <summary>Plan 14 §3.5 (TASK-14.9): gợi ý SFX đi cùng quota dịch và chỉ chạy với provider LLM.</summary>
public sealed class SfxHintTests
{
    private readonly Mock<ITranslationUsageLedger> _ledger = new(MockBehavior.Strict);
    private readonly List<TranslationReservation> _reservations = [];
    private readonly List<TranslationUsageStatus> _settlements = [];
    private readonly SfxHintRequest _hint = new("vi", "en", "BỤP", "Kaito đấm vào tường.", [new("THUD", null, "a punch")]);

    public SfxHintTests()
    {
        _ledger.Setup(l => l.ReserveAsync(It.IsAny<TranslationReservation>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((TranslationReservation r, CancellationToken _) =>
            {
                _reservations.Add(r);
                return TranslationReservationResult.Acquired;
            });
        _ledger.Setup(l => l.CompleteAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<int>(),
                It.IsAny<TranslationUsageStatus>(), It.IsAny<long>(), It.IsAny<long>(), It.IsAny<int>(), CancellationToken.None))
            .ReturnsAsync((Guid _, Guid _, int _, TranslationUsageStatus status, long _, long _, int _, CancellationToken _) =>
            {
                _settlements.Add(status);
                return true;
            });
    }

    private static Mock<ITranslationProvider> Provider(TranslationProvider id, bool llm, SfxHintProviderResult? result = null)
    {
        var p = new Mock<ITranslationProvider>();
        p.SetupGet(x => x.Provider).Returns(id);
        p.SetupGet(x => x.Meter).Returns(QuotaResourceType.TranslationTokens);
        p.SetupGet(x => x.IsEnabled).Returns(true);
        p.SetupGet(x => x.SupportsSfxHints).Returns(llm);
        p.Setup(x => x.ReserveSfxUnits(It.IsAny<SfxHintRequest>())).Returns(800);
        if (result is not null)
            p.Setup(x => x.SuggestSfxAsync(It.IsAny<SfxHintRequest>(), It.IsAny<CancellationToken>())).ReturnsAsync(result);
        return p;
    }

    private Task<PanelForge.Application.Common.Result<SfxHintResult>> Suggest(
        TranslationSettings settings, params ITranslationProvider[] providers) =>
        new TranslationOrchestrator(Mock.Of<IPanelForgeDbContext>(), _ledger.Object, providers)
            .SuggestSfxAsync(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), _hint, settings, default);

    [Fact]
    public async Task LlmProvider_ReturnsNormalizedHint_AndSettlesQuota()
    {
        var gemini = Provider(TranslationProvider.Gemini, llm: true, new(TranslationProviderOutcome.Success,
            new SfxHint("don", "tiếng đấm mạnh", ["BỤP", " RẦM ", "bụp", "QUÁ DÀI ĐỂ VỪA SFX"], "tiếng đấm"), Tokens: 300));

        var result = await Suggest(new(TranslationStrategy.Ai, TranslationProvider.Gemini), gemini.Object);

        result.IsSuccess.Should().BeTrue();
        result.Value!.Hint.Options.Should().Equal("BỤP", "RẦM");
        result.Value.Hint.Gloss.Should().Be("tiếng đấm");
        _settlements.Should().Equal(TranslationUsageStatus.Settled);
        _reservations.Should().ContainSingle(r => r.Units == 800);
    }

    [Fact]
    public async Task MachineTranslationOnly_IsUnavailable_WithoutChargingQuota()
    {
        var azure = Provider(TranslationProvider.Azure, llm: false);

        var result = await Suggest(new(TranslationStrategy.Machine, TranslationProvider.Azure), azure.Object);

        result.ErrorCode.Should().Be(TranslationErrors.Unavailable);
        _reservations.Should().BeEmpty();
        azure.Verify(x => x.SuggestSfxAsync(It.IsAny<SfxHintRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task NonLlmPrimary_FallsBackToLlm()
    {
        var azure = Provider(TranslationProvider.Azure, llm: false);
        var openAi = Provider(TranslationProvider.OpenAI, llm: true, new(TranslationProviderOutcome.Success,
            new SfxHint(null, null, ["BÙM"], null), Tokens: 100));

        var result = await Suggest(new(TranslationStrategy.Ai, TranslationProvider.Azure, TranslationProvider.OpenAI,
            AutoFallback: true), azure.Object, openAi.Object);

        result.Value!.Provider.Should().Be(TranslationProvider.OpenAI);
        result.Value.IsFallbackUsed.Should().BeTrue();
    }

    [Fact]
    public async Task OutputWithoutUsableOption_IsInvalid_AndReleasesQuota()
    {
        var gemini = Provider(TranslationProvider.Gemini, llm: true, new(TranslationProviderOutcome.Success,
            new SfxHint("don", "đấm", ["MỘT CHỮ RẤT RẤT DÀI"], null), Tokens: 120));

        var result = await Suggest(new(TranslationStrategy.Ai, TranslationProvider.Gemini), gemini.Object);

        result.ErrorCode.Should().Be(TranslationErrors.InvalidOutput);
        _settlements.Should().Equal(TranslationUsageStatus.Failed);
    }

    [Fact]
    public async Task SameLanguage_IsRejectedBeforeAnyCall()
    {
        var gemini = Provider(TranslationProvider.Gemini, llm: true);
        var result = await new TranslationOrchestrator(Mock.Of<IPanelForgeDbContext>(), _ledger.Object, [gemini.Object])
            .SuggestSfxAsync(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), _hint with { TargetLanguage = "vi" },
                new(TranslationStrategy.Ai, TranslationProvider.Gemini), default);

        result.ErrorCode.Should().Be(TranslationErrors.SourceUnavailable);
        _reservations.Should().BeEmpty();
    }

    [Theory]
    [InlineData("""{"reading":"don","meaning":"đấm","options":["BỤP","RẦM"],"gloss":"tiếng đấm"}""", true)]
    [InlineData("""{"reading":"don","meaning":"đấm","options":[],"gloss":""}""", false)]
    [InlineData("""{"options":["BỤP"]}""", false)]
    [InlineData("not json", false)]
    public void ProviderOutput_IsParsedAgainstContract(string json, bool ok)
    {
        var parsed = StructuredTranslationProvider.ParseSfxHint(json, 42);
        parsed.Outcome.Should().Be(ok ? TranslationProviderOutcome.Success : TranslationProviderOutcome.InvalidOutput);
        parsed.Tokens.Should().Be(42);
    }
}
