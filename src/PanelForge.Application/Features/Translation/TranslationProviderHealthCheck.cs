using System.Diagnostics;
using Microsoft.Extensions.Logging;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Translation;

public sealed record TranslationProviderHealth(
    TranslationProvider Provider, bool Configured, bool Healthy, int LatencyMs);

public sealed class TranslationProviderHealthCheck(
    IEnumerable<ITranslationProvider> providers, ILogger<TranslationProviderHealthCheck> logger)
{
    public async Task<TranslationProviderHealth> CheckAsync(TranslationProvider id, CancellationToken ct, bool includeDisabled = false)
    {
        var provider = providers.FirstOrDefault(p => p.Provider == id);
        if (provider is null || !(includeDisabled ? provider.IsConfigured : provider.IsEnabled))
            return new(id, false, false, 0);

        var sample = new TranslationBatch(ContentLanguages.Vietnamese, ContentLanguages.English,
            [new(Guid.NewGuid(), "Xin chào.")]);
        var watch = Stopwatch.StartNew();
        var result = await TranslationOrchestrator.CallAsync(provider, sample, TimeSpan.FromSeconds(10), ct);
        ct.ThrowIfCancellationRequested();
        var elements = TranslationOrchestrator.MatchElements(sample.Elements, result.Elements);
        var healthy = result.Outcome == TranslationProviderOutcome.Success && elements is not null
            && elements[0].Text.Trim() != sample.Elements[0].Text
            && (provider.Meter != QuotaResourceType.TranslationTokens || result.Tokens > 0);
        var duration = (int)watch.ElapsedMilliseconds;
        logger.LogInformation("Translation provider probe for {Provider}: {Healthy}, {ElapsedMs}ms", id, healthy, duration);
        return new(id, true, healthy, duration);
    }
}
