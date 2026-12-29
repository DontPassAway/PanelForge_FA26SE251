using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.AiConfig.Models;
using PanelForge.Application.Features.AiConfig.Queries.GetAiRoutes;
using PanelForge.Domain.Entities.Ai;
using PanelForge.Domain.Entities.Audit;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.AiConfig.Commands.SetAiRouteEnabled;

/// <summary>
/// Admin bật/tắt một loại việc AI cho mọi Studio, giữ nguyên API đã chọn (plan 24). Tắt Ảnh thì Producer, Editor, Bible
/// không sinh được ảnh AI, nháp đang chờ cũng dừng. Ghi audit AI_ROUTE_ENABLED / AI_ROUTE_DISABLED.
/// </summary>
public sealed record SetAiRouteEnabledCommand(AiCapability Capability, SetAiRouteEnabledRequest Request, Guid AdminUserId)
    : IRequest<Result<AiRouteDto>>;

public sealed class SetAiRouteEnabledCommandHandler(IPanelForgeDbContext db) : IRequestHandler<SetAiRouteEnabledCommand, Result<AiRouteDto>>
{
    public async Task<Result<AiRouteDto>> Handle(SetAiRouteEnabledCommand command, CancellationToken ct)
    {
        var (capability, r) = (command.Capability, command.Request);
        if (!AiCapabilities.IsActive(capability))
            return Result<AiRouteDto>.Failure("Loại việc AI không hợp lệ.", ResultErrorCodes.Validation);

        var route = await db.AiRoutes.FirstOrDefaultAsync(x => x.Capability == capability, ct);
        if (route is null)
            return Result<AiRouteDto>.Failure("Tuyến chưa có API chính. Đặt API trước khi bật/tắt.", ResultErrorCodes.Validation);
        if (r.Version is { } version && route.RowVersion != version)
            return Result<AiRouteDto>.Failure("Tuyến vừa được Administrator khác đổi. Tải lại rồi thử lại.", ResultErrorCodes.StaleData);

        if (route.IsEnabled != r.IsEnabled)
        {
            route.SetEnabled(r.IsEnabled, command.AdminUserId, DateTime.UtcNow);
            db.AuditLogs.Add(AuditLog.Create(
                action: r.IsEnabled ? "AI_ROUTE_ENABLED" : "AI_ROUTE_DISABLED",
                entityName: nameof(AiRoute),
                entityId: capability.ToString(),
                userId: command.AdminUserId,
                details: $"Tuyến {capability}: {(r.IsEnabled ? "bật" : "tắt")}"));
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateConcurrencyException)
            {
                return Result<AiRouteDto>.Failure("Tuyến vừa được Administrator khác đổi. Tải lại rồi thử lại.", ResultErrorCodes.StaleData);
            }
        }

        var dto = (await GetAiRoutesQueryHandler.LoadAsync(db, withStats: true, ct)).First(x => x.Capability == capability);
        return Result<AiRouteDto>.Success(dto);
    }
}
