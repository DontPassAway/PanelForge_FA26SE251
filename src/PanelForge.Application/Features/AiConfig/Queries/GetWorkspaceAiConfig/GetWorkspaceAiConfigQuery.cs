using System.Text.Json;
using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiConfig.Common;
using PanelForge.Application.Features.AiConfig.Models;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Domain.Entities.Workspaces;

namespace PanelForge.Application.Features.AiConfig.Queries.GetWorkspaceAiConfig;

public sealed record GetWorkspaceAiConfigQuery(Guid WorkspaceId) : IRequest<Result<WorkspaceAiConfigDto>>;

public sealed class GetWorkspaceAiConfigQueryHandler(IPanelForgeDbContext db, IAiKeyProtector? protector = null)
    : IRequestHandler<GetWorkspaceAiConfigQuery, Result<WorkspaceAiConfigDto>>
{
    public async Task<Result<WorkspaceAiConfigDto>> Handle(GetWorkspaceAiConfigQuery request, CancellationToken ct)
    {
        var config = await db.WorkspaceAiConfigs.FirstOrDefaultAsync(c => c.WorkspaceId == request.WorkspaceId, ct);

        if (config == null)
        {
            if (!await db.StudioWorkspaces.AnyAsync(w => w.Id == request.WorkspaceId, ct))
                return Result<WorkspaceAiConfigDto>.Failure($"Workspace {request.WorkspaceId} không tồn tại.", ResultErrorCodes.NotFound);

            // Tự động khởi tạo cấu hình mặc định cho Workspace nếu chưa có
            config = WorkspaceAiConfig.Create(request.WorkspaceId);
            db.WorkspaceAiConfigs.Add(config);
            await db.SaveChangesAsync(ct);
        }

        List<string> models;
        try
        {
            models = JsonSerializer.Deserialize<List<string>>(config.AllowedModelsJson) ?? [];
        }
        catch
        {
            models = [.. WorkspaceAiConfig.DefaultAllowedModels];
        }

        return Result<WorkspaceAiConfigDto>.Success(await ToDtoAsync(db, config, models, ct, protector));
    }

    /// <summary>
    /// TASK-350/355: HasApiKey = có API chữ dùng được (Studio tự chọn hoặc API mặc định);
    /// ApiKeyUsable = API đó còn bật và giải mã được key.
    /// </summary>
    internal static async Task<WorkspaceAiConfigDto> ToDtoAsync(
        IPanelForgeDbContext db, WorkspaceAiConfig config, List<string> models, CancellationToken ct, IAiKeyProtector? protector = null)
    {
        var cred = await AiCredentials.EffectiveTextIdAsync(db, config, ct) is { } id
            ? await db.AiProviderCredentials.AsNoTracking()
                .Where(c => c.Id == id).Select(c => new { c.ProviderType, c.IsEnabled, c.ApiKeyEncrypted }).FirstOrDefaultAsync(ct)
            : null;
        var decryptable = cred is not null && (protector is null || AiCredentials.Unprotect(protector, cred.ApiKeyEncrypted) is not null);
        var imagePolicy = await AiCredentials.ImageKeyPolicyAsync(db, config, ct);

        return new WorkspaceAiConfigDto(
            Id: config.Id,
            WorkspaceId: config.WorkspaceId,
            Provider: cred?.ProviderType ?? "",
            HasApiKey: cred is not null,
            IsEnabled: config.IsEnabled,
            MonthlyTokenQuota: config.MonthlyTokenQuota,
            UsedTokensCurrentMonth: config.UsedTokensCurrentMonth,
            AllowedModels: models,
            LastResetAt: config.LastResetAt,
            CreatedAt: config.CreatedAt,
            UpdatedAt: config.UpdatedAt,
            MonthlyImageQuota: config.MonthlyImageQuota,
            UsedImagesCurrentMonth: config.UsedImagesCurrentMonth,
            ApiKeyUsable: cred?.IsEnabled == true && decryptable,
            ProviderCredentialId: config.ProviderCredentialId,
            ImageProviderCredentialId: config.ImageProviderCredentialId,
            DailyImageQuota: config.DailyImageQuota,
            UsedImagesToday: config.ImagesUsedOn(DateTime.UtcNow),
            ImageQuotaWarning: config.IsImageQuotaNearLimit(DateTime.UtcNow),
            ImageBlockedTerms: config.ImageBlockedTerms,
            ImageKeyDataUse: imagePolicy.DataUse,
            ImageKeyLogRetentionDays: imagePolicy.LogRetentionDays);
    }
}
