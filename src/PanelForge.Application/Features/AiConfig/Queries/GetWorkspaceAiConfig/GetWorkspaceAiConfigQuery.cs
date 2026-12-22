using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.AiConfig.Models;
using PanelForge.Application.Features.AiConfig.Queries.GetAiRoutes;
using PanelForge.Domain.Entities.Workspaces;

namespace PanelForge.Application.Features.AiConfig.Queries.GetWorkspaceAiConfig;

public sealed record GetWorkspaceAiConfigQuery(Guid WorkspaceId) : IRequest<Result<WorkspaceAiConfigDto>>;

public sealed class GetWorkspaceAiConfigQueryHandler(IPanelForgeDbContext db)
    : IRequestHandler<GetWorkspaceAiConfigQuery, Result<WorkspaceAiConfigDto>>
{
    public async Task<Result<WorkspaceAiConfigDto>> Handle(GetWorkspaceAiConfigQuery request, CancellationToken ct)
    {
        var config = await db.WorkspaceAiConfigs.FirstOrDefaultAsync(c => c.WorkspaceId == request.WorkspaceId, ct);
        if (config == null)
        {
            if (!await db.StudioWorkspaces.AnyAsync(w => w.Id == request.WorkspaceId, ct))
                return Result<WorkspaceAiConfigDto>.Failure($"Workspace {request.WorkspaceId} không tồn tại.", ResultErrorCodes.NotFound);

            config = WorkspaceAiConfig.Create(request.WorkspaceId);
            db.WorkspaceAiConfigs.Add(config);
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex, "ix_workspace_ai_configs_workspace_id"))
            {
                // Request khác vừa tạo cấu hình của Studio này: bỏ bản ghi đang thêm và đọc lại bản đó.
                db.DiscardChanges();
                config = await db.WorkspaceAiConfigs.FirstOrDefaultAsync(c => c.WorkspaceId == request.WorkspaceId, ct);
                if (config == null) throw;
            }
        }

        return Result<WorkspaceAiConfigDto>.Success(await ToDtoAsync(db, config, ct));
    }

    internal static async Task<WorkspaceAiConfigDto> ToDtoAsync(IPanelForgeDbContext db, WorkspaceAiConfig config, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        return new WorkspaceAiConfigDto(
            config.Id, config.WorkspaceId, config.MonthlyTokenQuota, config.UsedTokensCurrentMonth,
            config.LastResetAt, config.CreatedAt, config.UpdatedAt, config.MonthlyImageQuota, config.UsedImagesCurrentMonth,
            config.DailyImageQuota, config.ImagesUsedOn(now), config.IsImageQuotaNearLimit(now),
            await GetAiRoutesQueryHandler.LoadAsync(db, withStats: false, ct));
    }
}
