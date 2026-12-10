using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.AiConfig.Models;
using PanelForge.Domain.Entities.Ai;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.AiConfig.Queries.GetAiRoutes;

/// <summary>Ba tuyến Chữ, Ảnh, Dịch kèm số lần dùng API dự phòng trong 24 giờ (plan 24).</summary>
public sealed record GetAiRoutesQuery : IRequest<Result<IReadOnlyList<AiRouteDto>>>;

public sealed class GetAiRoutesQueryHandler(IPanelForgeDbContext db)
    : IRequestHandler<GetAiRoutesQuery, Result<IReadOnlyList<AiRouteDto>>>
{
    public async Task<Result<IReadOnlyList<AiRouteDto>>> Handle(GetAiRoutesQuery request, CancellationToken ct) =>
        Result<IReadOnlyList<AiRouteDto>>.Success(await LoadAsync(db, withStats: true, ct));

    public static async Task<IReadOnlyList<AiRouteDto>> LoadAsync(IPanelForgeDbContext db, bool withStats, CancellationToken ct)
    {
        var routes = await db.AiRoutes.AsNoTracking().ToListAsync(ct);
        var ids = routes.SelectMany(r => new[] { r.PrimaryCredentialId, r.FallbackCredentialId ?? Guid.Empty }).Distinct().ToList();
        var creds = await db.AiProviderCredentials.AsNoTracking().Where(c => ids.Contains(c.Id)).ToDictionaryAsync(c => c.Id, ct);

        var since = DateTime.UtcNow.AddHours(-24);
        var usage = withStats
            ? await db.AiUsageRecords.AsNoTracking().Where(u => u.IsFallback && u.Capability != null)
                .GroupBy(u => u.Capability!.Value)
                .Select(g => new { Capability = g.Key, Last = g.Max(u => u.OccurredAtUtc), Recent = g.Count(u => u.OccurredAtUtc >= since) })
                .ToListAsync(ct)
            : [];
        var translation = withStats
            ? await db.TranslationUsageEntries.AsNoTracking().Where(e => e.IsFallback)
                .GroupBy(_ => 1)
                .Select(g => new { Last = (DateTime?)g.Max(e => e.ReservedAtUtc), Recent = g.Count(e => e.ReservedAtUtc >= since) })
                .FirstOrDefaultAsync(ct)
            : null;

        return Enum.GetValues<AiCapability>().Select(capability =>
        {
            var route = routes.FirstOrDefault(r => r.Capability == capability);
            var (last, recent) = capability == AiCapability.Translation
                ? (translation?.Last, translation?.Recent ?? 0)
                : usage.FirstOrDefault(u => u.Capability == capability) is { } s ? (s.Last, s.Recent) : ((DateTime?)null, 0);
            return new AiRouteDto(capability,
                route is null ? null : Api(creds.GetValueOrDefault(route.PrimaryCredentialId), capability),
                route?.FallbackCredentialId is { } f ? Api(creds.GetValueOrDefault(f), capability) : null,
                last, recent, route?.RowVersion, route?.UpdatedAtUtc, route?.IsEnabled ?? true);
        }).ToList();
    }

    private static AiRouteApiDto? Api(AiProviderCredential? c, AiCapability capability) => c is null ? null
        : new(c.Id, c.Name, c.ProviderType, capability == AiCapability.Image ? c.ImageModel : c.TextModel,
            capability == AiCapability.Image ? c.ImageFallbackModel : null, c.IsEnabled, c.DataUse, c.LogRetentionDays);
}
