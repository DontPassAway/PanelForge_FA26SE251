using FluentAssertions;
using Moq;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Quotas.Common;
using PanelForge.Application.Features.Translation;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;

namespace PanelForge.UnitTests.Application.Translation;

public sealed class TranslationOrchestratorTests
{
    private readonly TranslationText[] _sources = [new(Guid.NewGuid(), "Chào em."), new(Guid.NewGuid(), "Đi nào.")];
    private readonly Mock<ITranslationUsageLedger> _ledger = new(MockBehavior.Strict);
    private readonly Mock<ITranslationProvider> _primary = Provider(TranslationProvider.Gemini, QuotaResourceType.TranslationTokens);
    private readonly Mock<ITranslationProvider> _fallback = Provider(TranslationProvider.Azure, QuotaResourceType.TranslationCharacters);
    private readonly List<TranslationReservation> _reservations = [];
    private readonly List<(int Attempt, TranslationUsageStatus Status)> _settlements = [];
    private readonly TranslationSettings _settings = new(TranslationStrategy.Ai, TranslationProvider.Gemini,
        TranslationProvider.Azure, AutoFallback: true);
    private TranslateBatchRequest Request => new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), new("vi", "en", _sources));
    private TranslationOrchestrator Orchestrator => new(Mock.Of<IPanelForgeDbContext>(), _ledger.Object,
        [_primary.Object, _fallback.Object]);

    public TranslationOrchestratorTests()
    {
        Reserve(_ => TranslationReservationResult.Acquired);
        _ledger.Setup(l => l.CompleteAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<int>(),
                It.IsAny<TranslationUsageStatus>(), It.IsAny<long>(), It.IsAny<long>(), It.IsAny<int>(), CancellationToken.None))
            .ReturnsAsync((Guid _, Guid _, int attempt, TranslationUsageStatus status, long _, long _, int _, CancellationToken _) =>
            {
                _settlements.Add((attempt, status));
                return true;
            });
    }

    [Fact]
    public async Task PrimarySuccess_ReordersByElementId_AndChargesOnce()
    {
        var translated = Success();
        Respond(_primary, translated with { Elements = translated.Elements!.Reverse().ToArray() });
        var result = await Orchestrator.TranslateAsync(Request, _settings, default);

        result.Value!.Provider.Should().Be(TranslationProvider.Gemini);
        result.Value.Elements.Should().Equal(translated.Elements!);
        _settlements.Should().Equal((1, TranslationUsageStatus.Settled));
        _fallback.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task RateLimit_SwitchesImmediately_AndSettlesInOrder()
    {
        Respond(_primary, new(TranslationProviderOutcome.RateLimited));
        Respond(_fallback, Success());
        var request = Request;
        var result = await Orchestrator.TranslateAsync(request, _settings, default);

        result.Value!.Provider.Should().Be(TranslationProvider.Azure);
        _reservations.Select(r => (r.RequestId, r.Attempt, r.Provider)).Should()
            .Equal((request.RequestId, 1, TranslationProvider.Gemini), (request.RequestId, 2, TranslationProvider.Azure));
        _settlements.Should().Equal((1, TranslationUsageStatus.Failed), (2, TranslationUsageStatus.Settled));
    }

    [Theory]
    [InlineData(false, true, 1)]
    [InlineData(true, false, 1)]
    [InlineData(true, true, 2)]
    public async Task Fallback_RespectsSettingsAndDisabledProvider(bool autoFallback, bool enabled, int attempts)
    {
        _fallback.SetupGet(p => p.IsEnabled).Returns(enabled);
        Respond(_primary, new(TranslationProviderOutcome.Unavailable));
        Respond(_fallback, new(TranslationProviderOutcome.Unavailable));

        var result = await Orchestrator.TranslateAsync(Request, _settings with { AutoFallback = autoFallback }, default);

        result.ErrorCode.Should().Be(TranslationErrors.Unavailable);
        _reservations.Should().HaveCount(attempts);
        _settlements.Should().AllSatisfy(s => s.Status.Should().Be(TranslationUsageStatus.Failed));
    }

    [Fact]
    public async Task ProviderTimeout_ReleasesReservationAndSwitchesToFallback()
    {
        _primary.Setup(p => p.TranslateAsync(It.IsAny<TranslationBatch>(), It.IsAny<CancellationToken>()))
            .Returns(async (TranslationBatch _, CancellationToken ct) =>
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                return new TranslationProviderResult(TranslationProviderOutcome.Unavailable);
            });
        Respond(_fallback, Success());

        var result = await Orchestrator.TranslateAsync(Request, _settings with { TimeoutSeconds = 1, Retries = 0 }, default);

        result.Value!.Provider.Should().Be(TranslationProvider.Azure);
        _settlements.Should().Equal((1, TranslationUsageStatus.Failed), (2, TranslationUsageStatus.Settled));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExhaustedTokenQuota_FallsBackToCharactersOrReturnsQuotaExceeded(bool allExhausted)
    {
        Reserve(r => r.Meter == QuotaResourceType.TranslationTokens || allExhausted
            ? TranslationReservationResult.Exhausted : TranslationReservationResult.Acquired);
        Respond(_fallback, Success());

        var result = await Orchestrator.TranslateAsync(Request, _settings, default);

        if (allExhausted)
        {
            result.ErrorCode.Should().Be(TranslationErrors.QuotaExceeded);
            _settlements.Should().BeEmpty();
        }
        else
        {
            result.Value!.Provider.Should().Be(TranslationProvider.Azure);
            _settlements.Should().Equal((2, TranslationUsageStatus.Settled));
        }
        _primary.Verify(p => p.TranslateAsync(It.IsAny<TranslationBatch>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("excess")]
    [InlineData("duplicate")]
    [InlineData("unexpected")]
    [InlineData("empty")]
    [InlineData("over-budget")]
    [InlineData("source-only")]
    public async Task InvalidBatch_DoesNotReturnOrChargeAnyElements(string issue)
    {
        var good = Success();
        var translations = good.Elements!;
        IReadOnlyList<TranslationText> invalid = issue switch
        {
            "missing" => [translations[0]],
            "excess" => [.. translations, new(Guid.NewGuid(), "Extra")],
            "duplicate" => [translations[0], translations[0]],
            "unexpected" => [translations[0], new(Guid.NewGuid(), "Foreign")],
            "empty" => [translations[0], translations[1] with { Text = " " }],
            "source-only" => _sources,
            _ => translations
        };
        Respond(_primary, good with { Elements = invalid, Tokens = issue == "over-budget" ? 501 : good.Tokens });

        var result = await Orchestrator.TranslateAsync(Request, _settings with { AutoFallback = false }, default);

        result.ErrorCode.Should().Be(TranslationErrors.InvalidOutput);
        result.Value.Should().BeNull();
        _settlements.Should().Equal((1, issue == "source-only" ? TranslationUsageStatus.SourceOnly : TranslationUsageStatus.Failed));
    }

    [Fact]
    public async Task TransientPrimaryFailure_RetriesWithSameRequestId()
    {
        _primary.SetupSequence(p => p.TranslateAsync(It.IsAny<TranslationBatch>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TranslationProviderResult(TranslationProviderOutcome.TransientFailure)).ReturnsAsync(Success());

        var result = await Orchestrator.TranslateAsync(Request, _settings, default);

        result.Value!.Provider.Should().Be(TranslationProvider.Gemini);
        _reservations.Select(r => r.RequestId).Distinct().Should().ContainSingle();
        _settlements.Should().Equal((1, TranslationUsageStatus.Failed), (2, TranslationUsageStatus.Settled));
    }

    [Fact]
    public async Task DuplicateReservation_NeverCallsProvider()
    {
        Reserve(_ => TranslationReservationResult.Duplicate);
        var result = await Orchestrator.TranslateAsync(Request, _settings, default);
        result.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        _settlements.Should().BeEmpty();
    }

    [Fact]
    public async Task CallerCancellation_ReleasesTheReservation()
    {
        using var cancellation = new CancellationTokenSource();
        _primary.Setup(p => p.TranslateAsync(It.IsAny<TranslationBatch>(), It.IsAny<CancellationToken>()))
            .Callback(cancellation.Cancel)
            .ThrowsAsync(new OperationCanceledException());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => Orchestrator.TranslateAsync(Request, _settings, cancellation.Token));
        _settlements.Should().Equal((1, TranslationUsageStatus.Failed));
    }

    [Theory]
    [InlineData("vi", "ja")]
    [InlineData("VI", "JA")]
    public async Task VietnameseToJapanese_IsTranslatedAndCharged(string source, string target)
    {
        TranslationBatch? sent = null;
        _primary.Setup(p => p.TranslateAsync(It.IsAny<TranslationBatch>(), It.IsAny<CancellationToken>()))
            .Callback((TranslationBatch b, CancellationToken _) => sent = b).ReturnsAsync(Success());
        var request = Request with { Batch = new(source, target, _sources) };

        var result = await Orchestrator.TranslateAsync(request, _settings, default);

        result.Value!.Provider.Should().Be(TranslationProvider.Gemini);
        sent!.SourceLanguage.Should().Be("vi");
        sent.TargetLanguage.Should().Be("ja");
        _settlements.Should().Equal((1, TranslationUsageStatus.Settled));
    }

    [Fact]
    public async Task UnsupportedPair_SkipsProviderBeforeReservingQuota()
    {
        _primary.Setup(p => p.IsLanguagePairUnsupported("vi", "ja")).Returns(true);
        Respond(_fallback, Success());

        var result = await Orchestrator.TranslateAsync(Request with { Batch = new("vi", "ja", _sources) }, _settings, default);

        result.Value!.Provider.Should().Be(TranslationProvider.Azure);
        _reservations.Should().ContainSingle().Which.Provider.Should().Be(TranslationProvider.Azure);
    }

    [Fact]
    public async Task NoProviderSupportsPair_ReturnsBusinessError_WithoutCharging()
    {
        _primary.Setup(p => p.IsLanguagePairUnsupported("vi", "ja")).Returns(true);
        _fallback.Setup(p => p.IsLanguagePairUnsupported("vi", "ja")).Returns(true);

        var result = await Orchestrator.TranslateAsync(Request with { Batch = new("vi", "ja", _sources) }, _settings, default);

        result.ErrorCode.Should().Be(TranslationErrors.LanguagePairUnsupported);
        _reservations.Should().BeEmpty();
        _settlements.Should().BeEmpty();
    }

    [Theory]
    [InlineData("vi", "ko")]
    [InlineData("vi", "vi")]
    public async Task LanguageOutsideCatalog_IsRejectedWithoutCharging(string source, string target)
    {
        var result = await Orchestrator.TranslateAsync(Request with { Batch = new(source, target, _sources) }, _settings, default);

        result.ErrorCode.Should().Be(TranslationErrors.SourceUnavailable);
        _reservations.Should().BeEmpty();
    }

    private TranslationProviderResult Success() => new(TranslationProviderOutcome.Success,
        [_sources[0] with { Text = "Hello." }, _sources[1] with { Text = "Let's go." }], Tokens: 50);

    private void Reserve(Func<TranslationReservation, TranslationReservationResult> result) =>
        _ledger.Setup(l => l.ReserveAsync(It.IsAny<TranslationReservation>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((TranslationReservation request, CancellationToken _) =>
            {
                _reservations.Add(request);
                return result(request);
            });

    private static Mock<ITranslationProvider> Provider(TranslationProvider id, QuotaResourceType meter)
    {
        var provider = new Mock<ITranslationProvider>(MockBehavior.Strict);
        provider.SetupGet(p => p.Provider).Returns(id);
        provider.SetupGet(p => p.Meter).Returns(meter);
        provider.SetupGet(p => p.IsEnabled).Returns(true);
        provider.Setup(p => p.IsLanguagePairUnsupported(It.IsAny<string>(), It.IsAny<string>())).Returns(false);
        provider.Setup(p => p.ReserveUnits(It.IsAny<TranslationBatch>(), It.IsAny<long>()))
            .Returns((TranslationBatch _, long characters) => meter == QuotaResourceType.TranslationTokens ? 500 : characters);
        return provider;
    }

    private static void Respond(Mock<ITranslationProvider> provider, TranslationProviderResult result) =>
        provider.Setup(p => p.TranslateAsync(It.IsAny<TranslationBatch>(), It.IsAny<CancellationToken>())).ReturnsAsync(result);
}
