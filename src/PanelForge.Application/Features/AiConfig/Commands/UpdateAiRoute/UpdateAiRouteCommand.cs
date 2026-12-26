using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.AiConfig.Common;
using PanelForge.Application.Features.AiConfig.Models;
using PanelForge.Application.Features.AiConfig.Queries.GetAiRoutes;
using PanelForge.Domain.Entities.Ai;
using PanelForge.Domain.Entities.Audit;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.AiConfig.Commands.UpdateAiRoute;

/// <summary>Admin đặt API chính và API dự phòng cho một loại việc AI (plan 24). Ghi audit AI_ROUTE_CHANGED.</summary>
public sealed record UpdateAiRouteCommand(AiCapability Capability, UpdateAiRouteRequest Request, Guid AdminUserId)
    : IRequest<Result<AiRouteDto>>;

public sealed class UpdateAiRouteCommandHandler(IPanelForgeDbContext db) : IRequestHandler<UpdateAiRouteCommand, Result<AiRouteDto>>
{
    public async Task<Result<AiRouteDto>> Handle(UpdateAiRouteCommand command, CancellationToken ct)
    {
        var (capability, r) = (command.Capability, command.Request);
        if (!AiCapabilities.IsActive(capability))
            return Result<AiRouteDto>.Failure("Loại việc AI không hợp lệ.", ResultErrorCodes.Validation);
        if (r.FallbackCredentialId == r.PrimaryCredentialId)
            return Result<AiRouteDto>.Failure("API dự phòng phải khác API chính.", ResultErrorCodes.Validation);

        var ids = r.FallbackCredentialId is { } f ? new[] { r.PrimaryCredentialId, f } : [r.PrimaryCredentialId];
        var creds = await db.AiProviderCredentials.AsNoTracking().Where(c => ids.Contains(c.Id)).ToListAsync(ct);
        foreach (var id in ids)
        {
            var role = id == r.PrimaryCredentialId ? "API chính" : "API dự phòng";
            if (creds.FirstOrDefault(c => c.Id == id) is not { } c)
                return Result<AiRouteDto>.Failure($"Không tìm thấy {role}.", ResultErrorCodes.Validation);
            if (!c.IsEnabled)
                return Result<AiRouteDto>.Failure($"{role} \"{c.Name}\" đang tắt.", ResultErrorCodes.Validation);
            if (!AiRoutes.Supports(c, capability))
                return Result<AiRouteDto>.Failure(capability == AiCapability.Image
                    ? $"{role} \"{c.Name}\" chưa có model ảnh."
                    : $"{role} \"{c.Name}\" không dùng được: tuyến AI chỉ nhận Gemini hoặc OpenAI.", ResultErrorCodes.Validation);
        }

        var route = await db.AiRoutes.FirstOrDefaultAsync(x => x.Capability == capability, ct);
        if (route is not null && r.Version is { } version && route.RowVersion != version)
            return Result<AiRouteDto>.Failure("Tuyến vừa được Administrator khác đổi. Tải lại rồi thử lại.", ResultErrorCodes.StaleData);

        var before = route is null ? "chưa đặt" : Describe(route.PrimaryCredentialId, route.FallbackCredentialId,
            await db.AiProviderCredentials.AsNoTracking().IgnoreQueryFilters()
                .Where(c => c.Id == route.PrimaryCredentialId || c.Id == route.FallbackCredentialId).ToListAsync(ct));
        var now = DateTime.UtcNow;
        if (route is null)
            db.AiRoutes.Add(AiRoute.Create(capability, r.PrimaryCredentialId, r.FallbackCredentialId, command.AdminUserId, now));
        else
            route.Change(r.PrimaryCredentialId, r.FallbackCredentialId, command.AdminUserId, now);

        db.AuditLogs.Add(AuditLog.Create(
            action: "AI_ROUTE_CHANGED",
            entityName: nameof(AiRoute),
            entityId: capability.ToString(),
            userId: command.AdminUserId,
            details: $"Tuyến {capability}: {before} → {Describe(r.PrimaryCredentialId, r.FallbackCredentialId, creds)}"));
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Concurrency (xmin) hoặc hai Admin cùng tạo tuyến lần đầu (trùng khoá capability).
            return Result<AiRouteDto>.Failure("Tuyến vừa được Administrator khác đổi. Tải lại rồi thử lại.", ResultErrorCodes.StaleData);
        }

        var dto = (await GetAiRoutesQueryHandler.LoadAsync(db, withStats: true, ct)).First(x => x.Capability == capability);
        return Result<AiRouteDto>.Success(dto);
    }

    // Tên API lấy từ danh sách vừa đọc; API cũ không còn trong danh sách thì ghi id
    private static string Describe(Guid primary, Guid? fallback, IReadOnlyList<AiProviderCredential> known)
    {
        string Name(Guid id) => known.FirstOrDefault(c => c.Id == id)?.Name ?? id.ToString();
        return fallback is { } f ? $"{Name(primary)}, dự phòng {Name(f)}" : $"{Name(primary)}, không dự phòng";
    }
}
