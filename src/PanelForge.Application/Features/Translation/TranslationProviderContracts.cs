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

    /// <summary>Plan 14 §3.5: chỉ provider LLM gợi ý được SFX; dịch máy theo từ cho kết quả vô nghĩa với từ tượng thanh.</summary>
    bool SupportsSfxHints => false;
    long ReserveSfxUnits(SfxHintRequest request) => 0;
    Task<SfxHintProviderResult> SuggestSfxAsync(SfxHintRequest request, CancellationToken ct) =>
        Task.FromResult(new SfxHintProviderResult(TranslationProviderOutcome.Unavailable));
}

/// <summary>Mục kho SFX khớp chữ gốc, viết ở ngôn ngữ đích: ngữ cảnh cho mô hình ưu tiên dùng lại.</summary>
public sealed record SfxHintLibraryMatch(string Text, string? Reading, string? Meaning);

/// <param name="ActionContext">Dòng mô tả hành động của khung chứa SFX (kịch bản), nếu có.</param>
public sealed record SfxHintRequest(
    string SourceLanguage, string TargetLanguage, string SourceText, string? ActionContext,
    IReadOnlyList<SfxHintLibraryMatch> Library);

/// <summary>Phiên âm, nghĩa ngắn, 2–3 chữ tương đương và một chú thích cho phương án giữ gốc.</summary>
public sealed record SfxHint(string? Reading, string? Meaning, IReadOnlyList<string> Options, string? Gloss)
{
    public const int MaxOptionLength = 12;
    public const int MaxOptions = 3;
    public const int MaxGlossLength = 40;
    public const int MaxReadingLength = 40;
    public const int MaxMeaningLength = 120;

    /// <summary>Cắt bớt về đúng hợp đồng; null nếu không còn phương án dùng được.</summary>
    public SfxHint? Normalized()
    {
        static string? Clean(string? s, int max) =>
            string.IsNullOrWhiteSpace(s) ? null : s.Trim() is { } t && t.Length <= max ? t : null;
        var options = Options.Select(o => Clean(o, MaxOptionLength)).OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(MaxOptions).ToArray();
        return options.Length == 0 ? null
            : new(Clean(Reading, MaxReadingLength), Clean(Meaning, MaxMeaningLength), options, Clean(Gloss, MaxGlossLength));
    }
}

public sealed record SfxHintProviderResult(TranslationProviderOutcome Outcome, SfxHint? Hint = null, long Tokens = 0);

public sealed record SfxHintResult(TranslationProvider Provider, SfxHint Hint, bool IsFallbackUsed);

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
