using System.Diagnostics;
using System.Text;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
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

        var characters = batch.Elements.Sum(e => (long)e.Text.EnumerateRunes().Count());
        var order = new[] { settings.PrimaryProvider, settings.AutoFallback ? settings.FallbackProvider : null };
        var active = availability is null ? null
            : (await availability.ListAsync(ct)).Where(x => x.Available).Select(x => x.Provider).ToHashSet();
        var attempt = 0;
        var quotaExceeded = false;
        var calledProvider = false;
        var invalidOutput = false;

        foreach (var id in order)
        {
            var provider = providers.FirstOrDefault(p => p.Provider == id && (active?.Contains(p.Provider) ?? p.IsEnabled));
            if (provider is null) continue;
            var units = provider.ReserveUnits(batch, characters);
            var timeout = TimeSpan.FromSeconds(settings.TimeoutSeconds);
            for (var retry = 0; retry <= settings.Retries; retry++)
            {
                ct.ThrowIfCancellationRequested();
                var reservation = new TranslationReservation(request.WorkspaceId, request.SeriesId, request.ChapterId,
                    request.RequestId, ++attempt, provider.Provider, provider.Meter, units, timeout.Add(TimeSpan.FromSeconds(30)));
                var reserved = await ledger.ReserveAsync(reservation, ct);
                if (reserved == TranslationReservationResult.Duplicate)
                    return Fail(ResultErrorCodes.Conflict, "Yêu cầu dịch này đang chạy hoặc đã hoàn tất.");
                if (reserved == TranslationReservationResult.InvalidScope)
                    return Fail(TranslationErrors.SourceUnavailable, "Chương không thuộc Series hoặc Studio yêu cầu.");
                if (reserved == TranslationReservationResult.Exhausted)
                {
                    quotaExceeded = true;
                    break;
                }

                calledProvider = true;
                var watch = Stopwatch.StartNew();
                var outcome = await CallAsync(provider, batch, timeout, ct);
                var elements = outcome.Outcome == TranslationProviderOutcome.Success
                    ? MatchElements(batch.Elements, outcome.Elements)
                    : null;
                var sourceOnly = elements is not null && batch.Elements
                    .Select((source, index) => source.Text.Trim() == elements[index].Text.Trim()).All(equal => equal);
                var measured = provider.Meter == QuotaResourceType.TranslationTokens ? outcome.Tokens : characters;
                var status = sourceOnly ? TranslationUsageStatus.SourceOnly
                    : elements is not null && measured > 0 && measured <= units
                        ? TranslationUsageStatus.Settled
                        : TranslationUsageStatus.Failed;
                // Release a reservation even if the caller disconnects. Never return unaccounted output.
                var completed = await ledger.CompleteAsync(request.WorkspaceId, request.RequestId, attempt,
                    status, characters, Math.Max(0, outcome.Tokens), (int)watch.ElapsedMilliseconds, CancellationToken.None);
                ct.ThrowIfCancellationRequested();
                if (completed && status == TranslationUsageStatus.Settled)
                    return Result<TranslatedBatch>.Success(new(provider.Provider, elements!, provider.Provider != settings.PrimaryProvider));

                invalidOutput |= outcome.Outcome is TranslationProviderOutcome.InvalidOutput or TranslationProviderOutcome.Success;
                // A rate limit moves directly to fallback. Only transient transport/server errors retry.
                if (outcome.Outcome != TranslationProviderOutcome.TransientFailure) break;
                if (retry < settings.Retries)
                    await Task.Delay(TimeSpan.FromMilliseconds(200 * (1 << retry)), ct);
            }
        }

        if (quotaExceeded && !calledProvider)
            return Fail(TranslationErrors.QuotaExceeded, "Studio đã hết hạn mức dịch cho các nhà cung cấp khả dụng.");
        return invalidOutput
            ? Fail(TranslationErrors.InvalidOutput, "Nhà cung cấp chưa trả về lô dịch hợp lệ.")
            : Fail(TranslationErrors.Unavailable, "Các nhà cung cấp dịch hiện không khả dụng.");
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
        return source == target || characters > 5_000 ? null : new(source, target, batch.Elements.ToArray());
    }

    private static Result<TranslatedBatch> Fail(string code, string message) => Result<TranslatedBatch>.Failure(message, code);
}
