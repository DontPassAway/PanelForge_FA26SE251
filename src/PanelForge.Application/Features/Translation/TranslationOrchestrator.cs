using System.Diagnostics;
using System.Text;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Chapters.Common;
using PanelForge.Application.Features.Quotas.Common;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Translation;

public sealed class TranslationOrchestrator(
    IPanelForgeDbContext db, ITranslationUsageLedger ledger, IEnumerable<ITranslationProvider> providers,
    TranslationProviderAvailability? availability = null)
{
    public async Task<Result<TranslatedBatch>> TranslateAsync(TranslateBatchRequest request, CancellationToken ct)
    {
        var config = await db.SeriesTranslationConfigs.AsNoTracking()
            .SingleOrDefaultAsync(c => c.SeriesId == request.SeriesId, ct);
        return await TranslateAsync(request, config?.ToSettings() ?? new TranslationSettings(), ct);
    }

    internal async Task<Result<TranslatedBatch>> TranslateAsync(
        TranslateBatchRequest request, TranslationSettings settings, CancellationToken ct)
    {
        var batch = Normalize(request.Batch);
        if (batch is null || request.RequestId == Guid.Empty)
            return Fail(TranslationErrors.SourceUnavailable, "Lô thoại hoặc cặp ngôn ngữ dịch không hợp lệ.");
        if (settings.Strategy == TranslationStrategy.Manual || settings.PrimaryProvider is null)
            return Fail(TranslationErrors.Unavailable, "Series chưa bật dịch tự động.");
        batch = await WithBibleTermsAsync(batch, request.SeriesId, settings, ct);

        var characters = batch.Elements.Sum(e => (long)e.Text.EnumerateRunes().Count());
        var run = await RunAsync(request, settings, characters,
            p => true,
            p => p.ReserveUnits(batch, characters),
            async (provider, timeout, token) =>
            {
                var outcome = await CallAsync(provider, batch, timeout, token);
                var elements = outcome.Outcome == TranslationProviderOutcome.Success
                    ? MatchElements(batch.Elements, outcome.Elements)
                    : null;
                var sourceOnly = elements is not null && batch.Elements
                    .Select((source, index) => source.Text.Trim() == elements[index].Text.Trim()).All(equal => equal);
                return new Attempt<List<TranslationText>>(outcome.Outcome, elements, outcome.Tokens, sourceOnly);
            }, ct);
        return run.IsSuccess
            ? Result<TranslatedBatch>.Success(new(run.Value!.Provider, run.Value.Value, run.Value.IsFallbackUsed))
            : Fail(run.ErrorCode!, run.ErrorMessage!);
    }

    /// <summary>
    /// Plan 14 §3.5 (TASK-14.9): gợi ý SFX qua cùng provider, quota và cách giữ/quyết toán như dịch thường.
    /// Chỉ provider LLM (<see cref="ITranslationProvider.SupportsSfxHints"/>); Series chỉ có dịch máy thì báo không khả dụng.
    /// </summary>
    public async Task<Result<SfxHintResult>> SuggestSfxAsync(
        Guid workspaceId, Guid seriesId, Guid chapterId, Guid requestId, SfxHintRequest hint, CancellationToken ct)
    {
        var config = await db.SeriesTranslationConfigs.AsNoTracking()
            .SingleOrDefaultAsync(c => c.SeriesId == seriesId, ct);
        return await SuggestSfxAsync(workspaceId, seriesId, chapterId, requestId, hint,
            config?.ToSettings() ?? new TranslationSettings(), ct);
    }

    internal async Task<Result<SfxHintResult>> SuggestSfxAsync(
        Guid workspaceId, Guid seriesId, Guid chapterId, Guid requestId, SfxHintRequest hint,
        TranslationSettings settings, CancellationToken ct)
    {
        var source = ContentLanguages.Normalize(hint.SourceLanguage);
        var target = ContentLanguages.Normalize(hint.TargetLanguage);
        if (source is null || target is null || source == target || string.IsNullOrWhiteSpace(hint.SourceText)
            || hint.SourceText.Length > 200 || requestId == Guid.Empty)
            return Result<SfxHintResult>.Failure("SFX gốc hoặc cặp ngôn ngữ dịch không hợp lệ.", TranslationErrors.SourceUnavailable);
        hint = hint with { SourceLanguage = source, TargetLanguage = target, SourceText = hint.SourceText.Trim() };

        var characters = (long)hint.SourceText.EnumerateRunes().Count() + (hint.ActionContext?.Length ?? 0);
        var request = new TranslateBatchRequest(workspaceId, seriesId, chapterId, requestId, new(source, target, []));
        var run = await RunAsync(request, settings, characters,
            p => p.SupportsSfxHints,
            p => p.ReserveSfxUnits(hint),
            async (provider, timeout, token) =>
            {
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                deadline.CancelAfter(timeout);
                SfxHintProviderResult outcome;
                try { outcome = await provider.SuggestSfxAsync(hint, deadline.Token); }
                catch (OperationCanceledException) { outcome = new(TranslationProviderOutcome.TransientFailure); }
                var value = outcome.Outcome == TranslationProviderOutcome.Success ? outcome.Hint?.Normalized() : null;
                return new Attempt<SfxHint>(outcome.Outcome, value, outcome.Tokens, false);
            }, ct);
        return run.IsSuccess
            ? Result<SfxHintResult>.Success(new(run.Value!.Provider, run.Value.Value, run.Value.IsFallbackUsed))
            : Result<SfxHintResult>.Failure(run.ErrorMessage!, run.ErrorCode!);
    }

    private sealed record Attempt<T>(TranslationProviderOutcome Outcome, T? Value, long Tokens, bool SourceOnly) where T : class;

    private sealed record Settled<T>(TranslationProvider Provider, T Value, bool IsFallbackUsed);

    /// <summary>
    /// Thứ tự provider chính → dự phòng, giữ quota trước mỗi lần gọi và quyết toán ngay cả khi người gọi ngắt.
    /// Chỉ lỗi truyền tải/máy chủ tạm thời mới thử lại; bị giới hạn tốc độ thì chuyển sang dự phòng.
    /// </summary>
    private async Task<Result<Settled<T>>> RunAsync<T>(
        TranslateBatchRequest request, TranslationSettings settings, long characters,
        Func<ITranslationProvider, bool> supports, Func<ITranslationProvider, long> reserveUnits,
        Func<ITranslationProvider, TimeSpan, CancellationToken, Task<Attempt<T>>> call, CancellationToken ct)
        where T : class
    {
        if (settings.Strategy == TranslationStrategy.Manual || settings.PrimaryProvider is null)
            return Result<Settled<T>>.Failure("Series chưa bật dịch tự động.", TranslationErrors.Unavailable);

        var order = new[] { settings.PrimaryProvider, settings.AutoFallback ? settings.FallbackProvider : null };
        var active = availability is null ? null
            : (await availability.ListAsync(ct)).Where(x => x.Available).Select(x => x.Provider).ToHashSet();
        var attempt = 0;
        var quotaExceeded = false;
        var calledProvider = false;
        var invalidOutput = false;
        var pairUnsupported = false;
        var sourceLanguage = ContentLanguages.Normalize(request.Batch.SourceLanguage)!;
        var targetLanguage = ContentLanguages.Normalize(request.Batch.TargetLanguage)!;

        foreach (var id in order)
        {
            var provider = providers.FirstOrDefault(p => p.Provider == id && (active?.Contains(p.Provider) ?? p.IsEnabled));
            if (provider is null) continue;
            if (provider.IsLanguagePairUnsupported(sourceLanguage, targetLanguage))
            {
                pairUnsupported = true;
                continue;
            }
            if (!supports(provider)) continue;
            var units = reserveUnits(provider);
            var timeout = TimeSpan.FromSeconds(settings.TimeoutSeconds);
            for (var retry = 0; retry <= settings.Retries; retry++)
            {
                ct.ThrowIfCancellationRequested();
                var reservation = new TranslationReservation(request.WorkspaceId, request.SeriesId, request.ChapterId,
                    request.RequestId, ++attempt, provider.Provider, provider.Meter, units, timeout.Add(TimeSpan.FromSeconds(30)));
                var reserved = await ledger.ReserveAsync(reservation, ct);
                if (reserved == TranslationReservationResult.Duplicate)
                    return Result<Settled<T>>.Failure("Yêu cầu dịch này đang chạy hoặc đã hoàn tất.", ResultErrorCodes.Conflict);
                if (reserved == TranslationReservationResult.InvalidScope)
                    return Result<Settled<T>>.Failure("Chương không thuộc Series hoặc Studio yêu cầu.", TranslationErrors.SourceUnavailable);
                if (reserved == TranslationReservationResult.Exhausted)
                {
                    quotaExceeded = true;
                    break;
                }

                calledProvider = true;
                var watch = Stopwatch.StartNew();
                var outcome = await call(provider, timeout, ct);
                var measured = provider.Meter == QuotaResourceType.TranslationTokens ? outcome.Tokens : characters;
                var status = outcome.SourceOnly ? TranslationUsageStatus.SourceOnly
                    : outcome.Value is not null && measured > 0 && measured <= units
                        ? TranslationUsageStatus.Settled
                        : TranslationUsageStatus.Failed;
                // Release a reservation even if the caller disconnects. Never return unaccounted output.
                var completed = await ledger.CompleteAsync(request.WorkspaceId, request.RequestId, attempt,
                    status, characters, Math.Max(0, outcome.Tokens), (int)watch.ElapsedMilliseconds, CancellationToken.None);
                ct.ThrowIfCancellationRequested();
                if (completed && status == TranslationUsageStatus.Settled)
                    return Result<Settled<T>>.Success(new(provider.Provider, outcome.Value!, provider.Provider != settings.PrimaryProvider));

                invalidOutput |= outcome.Outcome is TranslationProviderOutcome.InvalidOutput or TranslationProviderOutcome.Success;
                if (outcome.Outcome != TranslationProviderOutcome.TransientFailure) break;
                if (retry < settings.Retries)
                    await Task.Delay(TimeSpan.FromMilliseconds(200 * (1 << retry)), ct);
            }
        }

        if (pairUnsupported && !quotaExceeded && !calledProvider)
            return Result<Settled<T>>.Failure(
                $"Nhà cung cấp dịch của Series chưa dịch được {sourceLanguage} → {targetLanguage}.",
                TranslationErrors.LanguagePairUnsupported);
        if (quotaExceeded && !calledProvider)
            return Result<Settled<T>>.Failure("Studio đã hết hạn mức dịch cho các nhà cung cấp khả dụng.", TranslationErrors.QuotaExceeded);
        return invalidOutput
            ? Result<Settled<T>>.Failure("Nhà cung cấp chưa trả về lô dịch hợp lệ.", TranslationErrors.InvalidOutput)
            : Result<Settled<T>>.Failure("Các nhà cung cấp dịch hiện không khả dụng.", TranslationErrors.Unavailable);
    }

    internal static async Task<TranslationProviderResult> CallAsync(
        ITranslationProvider provider, TranslationBatch batch, TimeSpan timeout, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(timeout);
        try { return await provider.TranslateAsync(batch, deadline.Token); }
        catch (OperationCanceledException) { return new(TranslationProviderOutcome.TransientFailure); }
    }

    internal static List<TranslationText>? MatchElements(
        IReadOnlyList<TranslationText> input, IReadOnlyList<TranslationText>? output)
    {
        if (output is null || output.Count != input.Count) return null;
        var byId = new Dictionary<Guid, TranslationText>(output.Count);
        foreach (var element in output)
            if (element is null || string.IsNullOrWhiteSpace(element.Text) || element.Text.Trim().Length > 2_000
                || !byId.TryAdd(element.ElementId, element))
                return null;

        var ordered = new List<TranslationText>(input.Count);
        foreach (var element in input)
        {
            if (!byId.TryGetValue(element.ElementId, out var translation)) return null;
            ordered.Add(translation);
        }
        return ordered;
    }

    /// <summary>Plan 16 LTD-21: Series bật "Dùng ngữ cảnh Bible" thì lô dịch mang theo cách viết tên đã chốt.</summary>
    private async Task<TranslationBatch> WithBibleTermsAsync(
        TranslationBatch batch, Guid seriesId, TranslationSettings settings, CancellationToken ct)
    {
        if (!settings.UseBibleContext) return batch with { Glossary = null };
        var glossary = await TranslationGlossaryRules.LoadAsync(db, seriesId, batch.TargetLanguage, ct);
        var terms = TranslationGlossaryRules
            .TermsMentioned(glossary, batch.Elements.Select(e => e.Text).Concat(batch.PageContext ?? []))
            .Select(t => new TranslationTerm(t.Source, t.Target))
            .ToArray();
        return batch with { Glossary = terms.Length == 0 ? null : terms };
    }

    private const int MaxContextLines = 40;
    private const int MaxContextCharacters = 3_000;

    private static TranslationBatch? Normalize(TranslationBatch batch)
    {
        if (!ContentLanguages.IsSupported(batch.SourceLanguage) || !ContentLanguages.IsSupported(batch.TargetLanguage)
            || batch.Elements.Count is < 1 or > 25) return null;
        var source = ContentLanguages.Normalize(batch.SourceLanguage)!;
        var target = ContentLanguages.Normalize(batch.TargetLanguage)!;
        var ids = new HashSet<Guid>();
        var characters = 0L;
        foreach (var e in batch.Elements)
        {
            if (e is null || e.ElementId == Guid.Empty || string.IsNullOrWhiteSpace(e.Text) || !ids.Add(e.ElementId)) return null;
            characters += e.Text.Length;
        }
        if (source == target || characters > 5_000) return null;

        var context = new List<string>();
        var contextCharacters = 0;
        foreach (var line in batch.PageContext ?? [])
        {
            var text = line?.Trim();
            if (string.IsNullOrEmpty(text)) continue;
            if (context.Count == MaxContextLines || contextCharacters + text.Length > MaxContextCharacters) break;
            context.Add(text);
            contextCharacters += text.Length;
        }
        return new(source, target, batch.Elements.ToArray(), Glossary: null, PageContext: context.Count == 0 ? null : context);
    }

    private static Result<TranslatedBatch> Fail(string code, string message) => Result<TranslatedBatch>.Failure(message, code);
}
