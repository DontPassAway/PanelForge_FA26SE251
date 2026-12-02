using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Quotas.Models;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Quotas.Common;

public sealed record TranslationReservation(
    Guid WorkspaceId, Guid SeriesId, Guid ChapterId, Guid RequestId, int Attempt,
    TranslationProvider Provider, QuotaResourceType Meter, long Units, TimeSpan Lease);

public enum TranslationReservationResult { Acquired, Duplicate, Exhausted, InvalidScope }

/// <summary>Keep reservation transactions short. Call the provider only after Acquired has committed.</summary>
public interface ITranslationUsageLedger
{
    Task<TranslationReservationResult> ReserveAsync(TranslationReservation request, CancellationToken ct = default);
    Task<bool> CompleteAsync(Guid workspaceId, Guid requestId, int attempt, TranslationUsageStatus status,
        long characters, long tokens, int latencyMs, CancellationToken ct = default);
}

public sealed class TranslationUsageLedger(IPanelForgeDbContext db, IUnitOfWork unitOfWork, TimeProvider clock)
    : ITranslationUsageLedger
{
    public Task<TranslationReservationResult> ReserveAsync(TranslationReservation request, CancellationToken ct = default)
    {
        if (request.RequestId == Guid.Empty || request.Attempt < 1 || request.Units <= 0
            || request.Lease <= TimeSpan.Zero || request.Lease > TimeSpan.FromMinutes(10)
            || !IsValidMeter(request.Provider, request.Meter))
            throw new ArgumentException("Lượt giữ chỗ dịch không hợp lệ.", nameof(request));

        return unitOfWork.ExecuteInTransactionAsync(async token =>
        {
            await db.LockWorkspaceAsync(request.WorkspaceId, token);
            if (!await db.Chapters.AsNoTracking().AnyAsync(c => c.Id == request.ChapterId
                    && c.SeriesId == request.SeriesId && c.Series.WorkspaceId == request.WorkspaceId, token))
                return TranslationReservationResult.InvalidScope;

            var now = clock.GetUtcNow().UtcDateTime;
            var previous = await db.TranslationUsageEntries.AsNoTracking()
                .Where(e => e.WorkspaceId == request.WorkspaceId && e.RequestId == request.RequestId)
                .ToListAsync(token);
            if (previous.Any(e => e.SeriesId != request.SeriesId || e.ChapterId != request.ChapterId))
                return TranslationReservationResult.InvalidScope;
            if (previous.Any(e => e.Attempt >= request.Attempt || e.Status == TranslationUsageStatus.Settled
                    || (e.Status == TranslationUsageStatus.Reserved && e.ExpiresAtUtc > now)))
                return TranslationReservationResult.Duplicate;

            var ai = await db.WorkspaceAiConfigs.AsNoTracking()
                .SingleOrDefaultAsync(c => c.WorkspaceId == request.WorkspaceId, token);
            var limit = request.Meter == QuotaResourceType.TranslationCharacters
                ? ai?.MonthlyTranslationCharacterQuota : ai?.MonthlyTranslationTokenQuota;
            if (limit is null)
                return TranslationReservationResult.Exhausted;
            if (limit > 0)
            {
                var meters = await ReadUsageAsync(db, [request.WorkspaceId], now, token);
                var meter = Meter(limit, SumMeter(meters[request.WorkspaceId], request.Meter));
                if (request.Units > meter.Remaining!.Value)
                    return TranslationReservationResult.Exhausted;
            }

            db.TranslationUsageEntries.Add(TranslationUsageEntry.Reserve(request.WorkspaceId, request.RequestId,
                request.Attempt, request.SeriesId, request.ChapterId, request.Provider, request.Meter, request.Units, now,
                now.Add(request.Lease)));
            await db.SaveChangesAsync(token);
            return TranslationReservationResult.Acquired;
        }, ct);
    }

    public Task<bool> CompleteAsync(Guid workspaceId, Guid requestId, int attempt, TranslationUsageStatus status,
        long characters, long tokens, int latencyMs, CancellationToken ct = default) =>
        unitOfWork.ExecuteInTransactionAsync(async token =>
        {
            await db.LockWorkspaceAsync(workspaceId, token);
            var entry = await db.TranslationUsageEntries.SingleOrDefaultAsync(e => e.WorkspaceId == workspaceId
                && e.RequestId == requestId && e.Attempt == attempt, token);
            if (entry is null) return false;
            if (entry.Status != TranslationUsageStatus.Reserved)
                return entry.Status == status && entry.Characters == characters && entry.Tokens == tokens;

            var now = clock.GetUtcNow().UtcDateTime;
            if (entry.ExpiresAtUtc <= now) return false;
            entry.Complete(status, characters, tokens, latencyMs, now);
            await db.SaveChangesAsync(token);
            return true;
        }, ct);

    internal static async Task<ILookup<Guid, TranslationProviderUsageDto>> ReadUsageAsync(
        IPanelForgeDbContext db, IReadOnlyCollection<Guid> workspaceIds, DateTime now, CancellationToken ct)
    {
        var period = TranslationPeriod.Start(now);
        var rows = await db.TranslationUsageEntries.AsNoTracking()
            .Where(e => workspaceIds.Contains(e.WorkspaceId) && e.PeriodStartUtc == period)
            .GroupBy(e => new { e.WorkspaceId, e.Provider, e.Meter })
            .Select(g => new
            {
                g.Key.WorkspaceId, g.Key.Provider, g.Key.Meter,
                Used = g.Sum(e => e.ChargedUnits),
                Reserved = g.Sum(e => e.Status == TranslationUsageStatus.Reserved && e.ExpiresAtUtc > now ? e.ReservedUnits : 0)
            }).ToListAsync(ct);
        return rows.ToLookup(r => r.WorkspaceId,
            r => new TranslationProviderUsageDto(r.Provider, r.Meter, r.Used, r.Reserved));
    }

    internal static (long Used, long Reserved) SumMeter(
        IEnumerable<TranslationProviderUsageDto> usage, QuotaResourceType meter)
    {
        var rows = usage.Where(r => r.Meter == meter).ToList();
        return (rows.Sum(r => r.Used), rows.Sum(r => r.Reserved));
    }

    internal static TranslationMeterDto Meter(long? quota, (long Used, long Reserved) counts)
    {
        long? remaining = quota switch
        {
            null => 0,
            0 => null,
            _ => Math.Max(0, quota.Value - counts.Used - counts.Reserved)
        };
        return new(counts.Used, counts.Reserved, quota, remaining, remaining == 0);
    }

    private static bool IsValidMeter(TranslationProvider provider, QuotaResourceType meter) => provider switch
    {
        TranslationProvider.Azure => meter == QuotaResourceType.TranslationCharacters,
        TranslationProvider.Gemini => meter == QuotaResourceType.TranslationTokens,
        TranslationProvider.OpenAI => meter is QuotaResourceType.TranslationCharacters or QuotaResourceType.TranslationTokens,
        _ => false
    };
}
