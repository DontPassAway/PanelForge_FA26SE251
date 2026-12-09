using FluentAssertions;
using Moq;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiConfig.Common;
using PanelForge.Application.Features.Quotas.Common;
using PanelForge.Application.Features.Translation;
using PanelForge.Domain.Entities.Ai;
using PanelForge.Domain.Entities.Audit;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Identity;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.UnitTests.Common;

namespace PanelForge.UnitTests.Application.Translation;

/// <summary>Plan 24: dịch chạy theo tuyến Dịch (API chính → API dự phòng), tính quota theo token.</summary>
public sealed class TranslationOrchestratorTests
{
    private readonly TranslationText[] _sources = [new(Guid.NewGuid(), "Chào em."), new(Guid.NewGuid(), "Đi nào.")];
    private readonly Mock<ITranslationUsageLedger> _ledger = new(MockBehavior.Strict);
    private readonly Mock<ITranslationProvider> _gemini = Provider(TranslationProvider.Gemini);
    private readonly Mock<ITranslationProvider> _openAi = Provider(TranslationProvider.OpenAI);
    private readonly AiProviderCredential _primaryApi =
        AiProviderCredential.Create("Gemini dịch", AiProviderCredential.Gemini, null, "enc:g", "gemini-2.5-flash", null);
    private readonly AiProviderCredential _fallbackApi =
        AiProviderCredential.Create("OpenAI dịch", AiProviderCredential.OpenAi, null, "enc:o", "gpt-4o-mini", null);
    private readonly List<AiRoute> _routes = [];
    private readonly List<AuditLog> _audit = [];
    private readonly List<Notification> _notifications = [];
    private readonly List<TranslationReservation> _reservations = [];
    private readonly List<(int Attempt, TranslationUsageStatus Status)> _settlements = [];
    private readonly TranslationSettings _settings = new(TranslationStrategy.Ai);
    private readonly Mock<IPanelForgeDbContext> _db = new();
    private readonly Mock<IAiKeyProtector> _protector = new();

    private TranslateBatchRequest Request => new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), new("vi", "en", _sources));
    private TranslationOrchestrator Orchestrator => new(_db.Object, _ledger.Object, [_gemini.Object, _openAi.Object], _protector.Object);

    public TranslationOrchestratorTests()
    {
        _routes.Add(AiRoute.Create(AiCapability.Translation, _primaryApi.Id, _fallbackApi.Id, null, DateTime.UtcNow));
        var admin = User.Create("admin@example.test", "Admin", role: SystemRole.Admin);
        _db.Setup(d => d.AiRoutes).Returns(() => DbSetMockHelper.CreateDbSetMock(_routes));
        _db.Setup(d => d.AiProviderCredentials).Returns(() => DbSetMockHelper.CreateDbSetMock([_primaryApi, _fallbackApi]));
        _db.Setup(d => d.AuditLogs).Returns(() => DbSetMockHelper.CreateDbSetMock(_audit));
        _db.Setup(d => d.Notifications).Returns(() => DbSetMockHelper.CreateDbSetMock(_notifications));
        _db.Setup(d => d.Users).Returns(() => DbSetMockHelper.CreateDbSetMock([admin]));
        _protector.Setup(p => p.Unprotect(It.IsAny<string>())).Returns<string>(k => k.StartsWith("enc:") ? k[4..] : "");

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
    public async Task PrimarySuccess_UsesPrimaryApiKeyAndModel_ReordersByElementId_AndChargesOnce()
    {
        var translated = Success();
        TranslationEndpoint? endpoint = null;
        _gemini.Setup(p => p.TranslateAsync(It.IsAny<TranslationBatch>(), It.IsAny<TranslationEndpoint>(), It.IsAny<CancellationToken>()))
            .Callback((TranslationBatch _, TranslationEndpoint e, CancellationToken _) => endpoint = e)
            .ReturnsAsync(translated with { Elements = translated.Elements!.Reverse().ToArray() });

        var result = await Orchestrator.TranslateAsync(Request, _settings, default);

        result.Value!.Provider.Should().Be(TranslationProvider.Gemini);
        result.Value.IsFallbackUsed.Should().BeFalse();
        result.Value.Elements.Should().Equal(translated.Elements!);
        endpoint.Should().Be(new TranslationEndpoint(_primaryApi.Id, "g", "gemini-2.5-flash"));
        endpoint!.ToString().Should().NotContain("\"g\"").And.Contain("***");
        _reservations.Should().ContainSingle().Which.Should().Match<TranslationReservation>(r =>
            r.Meter == QuotaResourceType.TranslationTokens && r.CredentialId == _primaryApi.Id && !r.IsFallback);
        _settlements.Should().Equal((1, TranslationUsageStatus.Settled));
    }

    [Theory]
    [InlineData(TranslationProviderOutcome.RateLimited)]
    [InlineData(TranslationProviderOutcome.Unavailable)]
    [InlineData(TranslationProviderOutcome.AuthRejected)]
    public async Task PrimaryProviderFailure_SwitchesToFallbackApi_AndMarksTheLedger(TranslationProviderOutcome failure)
    {
        Respond(_gemini, new(failure));
        Respond(_openAi, Success());
        var request = Request;

        var result = await Orchestrator.TranslateAsync(request, _settings, default);

        result.Value!.Provider.Should().Be(TranslationProvider.OpenAI);
        result.Value.IsFallbackUsed.Should().BeTrue();
        _reservations.Select(r => (r.Attempt, r.CredentialId, r.IsFallback)).Should()
            .Equal((1, _primaryApi.Id, false), (2, _fallbackApi.Id, true));
        _settlements.Should().Equal((1, TranslationUsageStatus.Failed), (2, TranslationUsageStatus.Settled));
    }

    [Fact]
    public async Task PrimaryKeyRejected_AlertsAdminsOncePerHour()
    {
        Respond(_gemini, new(TranslationProviderOutcome.AuthRejected));
        Respond(_openAi, Success());

        await Orchestrator.TranslateAsync(Request, _settings, default);
        await Orchestrator.TranslateAsync(Request, _settings, default);

        _audit.Should().ContainSingle(a => a.Action == AiAlerts.AuditAction && a.EntityId == _primaryApi.Id.ToString());
        _notifications.Should().ContainSingle(n => n.Type == NotificationType.AiPrimaryKeyRejected);
    }

    [Fact]
    public async Task BothApisDown_ReturnsProvidersUnavailable_SingleApiReturnsUnavailable()
    {
        Respond(_gemini, new(TranslationProviderOutcome.Unavailable));
        Respond(_openAi, new(TranslationProviderOutcome.Unavailable));

        (await Orchestrator.TranslateAsync(Request, _settings, default)).ErrorCode
            .Should().Be(ResultErrorCodes.AiProvidersUnavailable);

        _routes[0].Change(_primaryApi.Id, null, null, DateTime.UtcNow);
        (await Orchestrator.TranslateAsync(Request, _settings, default)).ErrorCode
            .Should().Be(TranslationErrors.Unavailable);
        _settlements.Should().AllSatisfy(s => s.Status.Should().Be(TranslationUsageStatus.Failed));
    }

    [Fact]
    public async Task NoRoute_IsNotConfigured_WithoutReserving()
    {
        _routes.Clear();

        var result = await Orchestrator.TranslateAsync(Request, _settings, default);

        result.ErrorCode.Should().Be(ResultErrorCodes.AiNotConfigured);
        _reservations.Should().BeEmpty();
    }

    [Fact]
    public async Task ManualStrategy_NeverCallsAnApi()
    {
        var result = await Orchestrator.TranslateAsync(Request, new TranslationSettings(), default);

        result.ErrorCode.Should().Be(TranslationErrors.Unavailable);
        _reservations.Should().BeEmpty();
    }

    [Fact]
    public async Task ExhaustedStudioQuota_StopsWithoutTryingTheFallbackApi()
    {
        Reserve(_ => TranslationReservationResult.Exhausted);

        var result = await Orchestrator.TranslateAsync(Request, _settings, default);

        result.ErrorCode.Should().Be(TranslationErrors.QuotaExceeded);
        _reservations.Should().ContainSingle();
        _settlements.Should().BeEmpty();
        _gemini.Verify(p => p.TranslateAsync(It.IsAny<TranslationBatch>(), It.IsAny<TranslationEndpoint>(), It.IsAny<CancellationToken>()), Times.Never);
        _openAi.Verify(p => p.TranslateAsync(It.IsAny<TranslationBatch>(), It.IsAny<TranslationEndpoint>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("excess")]
    [InlineData("duplicate")]
    [InlineData("unexpected")]
    [InlineData("empty")]
    [InlineData("over-budget")]
    [InlineData("source-only")]
    public async Task InvalidBatch_DoesNotReturnOrChargeAnyElements_AndDoesNotSwitchApi(string issue)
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
        Respond(_gemini, good with { Elements = invalid, Tokens = issue == "over-budget" ? 501 : good.Tokens });

        var result = await Orchestrator.TranslateAsync(Request, _settings, default);

        result.ErrorCode.Should().Be(TranslationErrors.InvalidOutput);
        result.Value.Should().BeNull();
        _settlements.Should().Equal((1, issue == "source-only" ? TranslationUsageStatus.SourceOnly : TranslationUsageStatus.Failed));
        _openAi.Verify(p => p.TranslateAsync(It.IsAny<TranslationBatch>(), It.IsAny<TranslationEndpoint>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task TransientPrimaryFailure_SwitchesToFallbackRightAway_WithSameRequestId()
    {
        _gemini.Setup(p => p.TranslateAsync(It.IsAny<TranslationBatch>(), It.IsAny<TranslationEndpoint>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TranslationProviderResult(TranslationProviderOutcome.TransientFailure));
        _openAi.Setup(p => p.TranslateAsync(It.IsAny<TranslationBatch>(), It.IsAny<TranslationEndpoint>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Success());

        var result = await Orchestrator.TranslateAsync(Request, _settings, default);

        result.Value!.Provider.Should().Be(TranslationProvider.OpenAI);
        result.Value.IsFallbackUsed.Should().BeTrue();
        _gemini.Verify(p => p.TranslateAsync(It.IsAny<TranslationBatch>(), It.IsAny<TranslationEndpoint>(), It.IsAny<CancellationToken>()),
            Times.Once, "còn API dự phòng thì không thử lại API đang lỗi");
        _reservations.Select(r => r.RequestId).Distinct().Should().ContainSingle();
        _settlements.Should().Equal((1, TranslationUsageStatus.Failed), (2, TranslationUsageStatus.Settled));
    }

    [Fact]
    public async Task TransientFailure_WithoutFallback_RetriesOnSameApiWithSameRequestId()
    {
        _routes.Clear();
        _routes.Add(AiRoute.Create(AiCapability.Translation, _primaryApi.Id, null, null, DateTime.UtcNow));
        _gemini.SetupSequence(p => p.TranslateAsync(It.IsAny<TranslationBatch>(), It.IsAny<TranslationEndpoint>(), It.IsAny<CancellationToken>()))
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
        _gemini.Setup(p => p.TranslateAsync(It.IsAny<TranslationBatch>(), It.IsAny<TranslationEndpoint>(), It.IsAny<CancellationToken>()))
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
        _gemini.Setup(p => p.TranslateAsync(It.IsAny<TranslationBatch>(), It.IsAny<TranslationEndpoint>(), It.IsAny<CancellationToken>()))
            .Callback((TranslationBatch b, TranslationEndpoint _, CancellationToken _) => sent = b).ReturnsAsync(Success());
        var request = Request with { Batch = new(source, target, _sources) };

        var result = await Orchestrator.TranslateAsync(request, _settings, default);

        result.Value!.Provider.Should().Be(TranslationProvider.Gemini);
        sent!.SourceLanguage.Should().Be("vi");
        sent.TargetLanguage.Should().Be("ja");
        _settlements.Should().Equal((1, TranslationUsageStatus.Settled));
    }

    [Fact]
    public async Task UnsupportedPair_SkipsApiBeforeReservingQuota()
    {
        _gemini.Setup(p => p.IsLanguagePairUnsupported("vi", "ja")).Returns(true);
        Respond(_openAi, Success());

        var result = await Orchestrator.TranslateAsync(Request with { Batch = new("vi", "ja", _sources) }, _settings, default);

        result.Value!.Provider.Should().Be(TranslationProvider.OpenAI);
        _reservations.Should().ContainSingle().Which.CredentialId.Should().Be(_fallbackApi.Id);
    }

    [Fact]
    public async Task NoApiSupportsPair_ReturnsBusinessError_WithoutCharging()
    {
        _gemini.Setup(p => p.IsLanguagePairUnsupported("vi", "ja")).Returns(true);
        _openAi.Setup(p => p.IsLanguagePairUnsupported("vi", "ja")).Returns(true);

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

    private static Mock<ITranslationProvider> Provider(TranslationProvider id)
    {
        var provider = new Mock<ITranslationProvider>(MockBehavior.Strict);
        provider.SetupGet(p => p.Provider).Returns(id);
        provider.Setup(p => p.IsLanguagePairUnsupported(It.IsAny<string>(), It.IsAny<string>())).Returns(false);
        provider.Setup(p => p.ReserveUnits(It.IsAny<TranslationBatch>(), It.IsAny<long>())).Returns(500);
        return provider;
    }

    private static void Respond(Mock<ITranslationProvider> provider, TranslationProviderResult result) =>
        provider.Setup(p => p.TranslateAsync(It.IsAny<TranslationBatch>(), It.IsAny<TranslationEndpoint>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(result);
}
