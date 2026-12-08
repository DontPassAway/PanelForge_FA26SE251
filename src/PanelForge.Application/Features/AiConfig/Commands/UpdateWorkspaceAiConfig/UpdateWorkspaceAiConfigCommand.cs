using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.AiConfig.Models;
using PanelForge.Application.Features.AiConfig.Queries.GetWorkspaceAiConfig;
using PanelForge.Domain.Entities.Workspaces;

namespace PanelForge.Application.Features.AiConfig.Commands.UpdateWorkspaceAiConfig;

/// <summary>
/// Bật/tắt AI của Studio. Hạn mức token/ảnh/lượt gọi đặt ở màn Tài nguyên (OPS-23/24); các trường quota ở đây
/// còn nhận cho client cũ, null = giữ nguyên. API theo tuyến nền tảng (plan 24), không chọn theo Studio.
/// </summary>
public sealed record UpdateWorkspaceAiConfigCommand(
    Guid WorkspaceId,
    bool IsEnabled,
    long? MonthlyTokenQuota,
    long? MonthlyImageQuota = null,
    long? DailyImageQuota = null
) : IRequest<Result<WorkspaceAiConfigDto>>;

public sealed class UpdateWorkspaceAiConfigCommandHandler(IPanelForgeDbContext db)
    : IRequestHandler<UpdateWorkspaceAiConfigCommand, Result<WorkspaceAiConfigDto>>
{
    public async Task<Result<WorkspaceAiConfigDto>> Handle(UpdateWorkspaceAiConfigCommand request, CancellationToken ct)
    {
        if (!await db.StudioWorkspaces.AnyAsync(w => w.Id == request.WorkspaceId, ct))
            return Result<WorkspaceAiConfigDto>.Failure($"Workspace {request.WorkspaceId} không tồn tại.");

        var config = await db.WorkspaceAiConfigs.FirstOrDefaultAsync(c => c.WorkspaceId == request.WorkspaceId, ct);
        if (config == null)
        {
            config = WorkspaceAiConfig.Create(request.WorkspaceId);
            db.WorkspaceAiConfigs.Add(config);
        }
        config.UpdateSettings(request.IsEnabled, request.MonthlyTokenQuota ?? config.MonthlyTokenQuota);
        if (request.MonthlyImageQuota.HasValue)
            config.SetMonthlyImageQuota(request.MonthlyImageQuota.Value);
        if (request.DailyImageQuota.HasValue)
            config.SetDailyImageQuota(request.DailyImageQuota.Value);

        await db.SaveChangesAsync(ct);
        return Result<WorkspaceAiConfigDto>.Success(await GetWorkspaceAiConfigQueryHandler.ToDtoAsync(db, config, ct));
    }
}
