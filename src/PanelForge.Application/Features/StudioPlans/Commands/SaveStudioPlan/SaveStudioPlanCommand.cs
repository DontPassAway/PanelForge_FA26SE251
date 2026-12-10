using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.StudioPlans.Models;
using PanelForge.Application.Features.StudioPlans.Queries.GetAdminStudioPlans;
using PanelForge.Domain.Entities.Audit;
using PanelForge.Domain.Entities.Payments;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.StudioPlans.Commands.SaveStudioPlan;

/// <summary>
/// POST /api/admin/studio-plans (PlanId null) hoặc PUT /api/admin/studio-plans/{id} — Admin tạo / sửa / ẩn gói Studio (D13).
/// Mọi thay đổi ghi audit kèm giá trị cũ → mới; người đang mua với giá cũ nhận 409 PRICE_CHANGED.
/// Admin chỉ đặt giá bán, không cấp tài nguyên cho ai (C7).
/// </summary>
public sealed record SaveStudioPlanCommand(Guid AdminUserId, Guid? PlanId, SaveStudioPlanRequest Plan)
    : IRequest<Result<AdminStudioPlansDto>>;

public sealed class SaveStudioPlanCommandHandler : IRequestHandler<SaveStudioPlanCommand, Result<AdminStudioPlansDto>>
{
    private readonly IPanelForgeDbContext _db;

    public SaveStudioPlanCommandHandler(IPanelForgeDbContext db) => _db = db;

    public async Task<Result<AdminStudioPlansDto>> Handle(SaveStudioPlanCommand command, CancellationToken ct)
    {
        var r = command.Plan;
        StudioPlan plan;
        string details;
        try
        {
            if (command.PlanId is null)
            {
                plan = StudioPlan.Create(r.Kind, r.Name, r.Description, r.PriceVnd, r.StorageBytes, r.AiTokens, r.MaxStudios,
                    r.IsHighlighted, r.SortOrder, r.IsActive, command.AdminUserId);
                _db.StudioPlans.Add(plan);
                details = $"Tạo gói Studio \"{plan.Name}\": {Describe(plan)}";
            }
            else
            {
                var existing = await _db.StudioPlans.FirstOrDefaultAsync(p => p.Id == command.PlanId && !p.IsDeleted, ct);
                if (existing is null)
                    return Result<AdminStudioPlansDto>.Failure("Không tìm thấy gói Studio.", ResultErrorCodes.NotFound);

                var before = Describe(existing);
                existing.Update(r.Name, r.Description, r.PriceVnd, r.StorageBytes, r.AiTokens, r.MaxStudios,
                    r.IsHighlighted, r.SortOrder, r.IsActive, command.AdminUserId);
                plan = existing;
                details = $"Sửa gói Studio \"{plan.Name}\": {before} → {Describe(plan)}";
            }
        }
        catch (ArgumentException ex)
        {
            return Result<AdminStudioPlansDto>.Failure(ex.Message.Split(" (Parameter")[0], ResultErrorCodes.Validation);
        }

        _db.AuditLogs.Add(AuditLog.Create(
            action: command.PlanId is null ? "STUDIO_PLAN_CREATED" : "STUDIO_PLAN_UPDATED",
            entityName: nameof(StudioPlan),
            entityId: plan.Id.ToString(),
            userId: command.AdminUserId,
            details: details));
        await _db.SaveChangesAsync(ct);

        return Result<AdminStudioPlansDto>.Success(await GetAdminStudioPlansQueryHandler.LoadAsync(_db, ct));
    }

    private static string Describe(StudioPlan p) =>
        $"{(p.Kind == StudioPlanKind.TopUp ? "gói mua thêm" : "gói mở Studio")}, {(p.IsFree ? "Miễn phí" : $"{p.PriceVnd:N0}đ")}, {p.StorageBytes / (1024d * 1024 * 1024):0.##} GB, {p.AiTokens:N0} token, " +
        (p.MaxStudios is { } max ? $"{max} Studio, " : "") +
        $"{(p.IsActive ? "đang bán" : "đã ẩn")}{(p.IsHighlighted ? ", nổi bật" : "")}";
}
