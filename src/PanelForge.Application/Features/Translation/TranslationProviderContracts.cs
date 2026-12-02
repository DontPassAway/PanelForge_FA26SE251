using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Translation;

public sealed record TranslationText(Guid ElementId, string Text);

public sealed record TranslationBatch(
    string SourceLanguage, string TargetLanguage, IReadOnlyList<TranslationText> Elements);

public enum TranslationProviderOutcome { Success, RateLimited, TransientFailure, Unavailable, InvalidOutput }

public sealed record TranslationProviderResult(
    TranslationProviderOutcome Outcome, IReadOnlyList<TranslationText>? Elements = null, long Tokens = 0);

public interface ITranslationProvider
{
    TranslationProvider Provider { get; }
    QuotaResourceType Meter { get; }
    bool IsEnabled { get; }
    bool HasSecret => IsEnabled;
    bool IsConfigured => IsEnabled;
    long ReserveUnits(TranslationBatch batch, long characters);
    Task<TranslationProviderResult> TranslateAsync(TranslationBatch batch, CancellationToken ct);
}

public sealed record TranslateBatchRequest(
    Guid WorkspaceId, Guid SeriesId, Guid ChapterId, Guid RequestId, TranslationBatch Batch);

public sealed record TranslatedBatch(
    TranslationProvider Provider, IReadOnlyList<TranslationText> Elements, bool IsFallbackUsed = false);

public static class TranslationErrors
{
    public const string QuotaExceeded = "QUOTA_EXCEEDED";
    public const string Unavailable = "TRANSLATION_PROVIDER_UNAVAILABLE";
    public const string InvalidOutput = "TRANSLATION_INVALID_OUTPUT";
    public const string SourceUnavailable = "TRANSLATION_SOURCE_UNAVAILABLE";
}
