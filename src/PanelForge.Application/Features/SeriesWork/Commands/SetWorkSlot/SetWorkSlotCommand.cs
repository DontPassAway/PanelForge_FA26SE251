using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.SeriesWork.Common;
using PanelForge.Application.Features.SeriesWork.Models;
using PanelForge.Application.Features.SeriesWork.Queries.GetWorkSlots;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.SeriesWork.Commands.SetWorkSlot;

/// <summary>
/// Plan 41 §3.4: Producer thay cả khe mặc định của một loại việc. Người mới qua <see cref="WorkConflictValidator"/> (409 khi bị chặn);
/// người bị gỡ thì đặt <c>ended_at</c>, không xoá dòng (dòng Review còn lại là dấu đã từng Duyệt). Việc đang giao không bị gỡ.
/// </summary>
public sealed record SetWorkSlotCommand(Guid UserId, Guid SeriesId, WorkType WorkType, IReadOnlyList<Guid> UserIds)
    : IRequest<Result<IReadOnlyList<WorkSlotDto>>>, ITransactionalCommand;

public sealed class SetWorkSlotCommandHandler(IPanelForgeDbContext db, IWorkspaceAuthorizationService auth)
    : IRequestHandler<SetWorkSlotCommand, Result<IReadOnlyList<WorkSlotDto>>>
{
    public async Task<Result<IReadOnlyList<WorkSlotDto>>> Handle(SetWorkSlotCommand cmd, CancellationToken ct)
    {
        static Result<IReadOnlyList<WorkSlotDto>> Fail(string msg, string code) => Result<IReadOnlyList<WorkSlotDto>>.Failure(msg, code);

        var workspaceId = await auth.GetWorkspaceIdOfSeriesAsync(cmd.SeriesId, ct);
        if (workspaceId is null) return Fail("Series không tồn tại.", ResultErrorCodes.NotFound);
        if (!await auth.IsOwnerOrProducerAsync(cmd.UserId, workspaceId.Value, ct))
            return Fail("Chỉ Producer của Studio mới phân việc trong Series.", ResultErrorCodes.Forbidden);

        var wanted = cmd.UserIds.Distinct().ToHashSet();
        var assignable = await SeriesCapabilities.AssignableUserIdsAsync(db, workspaceId.Value, ct);
        if (wanted.FirstOrDefault(id => !assignable.Contains(id)) is var outsider && outsider != Guid.Empty)
            return Fail($"Người {outsider} không phải thành viên đang hoạt động của Studio, hoặc là Publisher.", ResultErrorCodes.Validation);

        var current = await db.SeriesWorkSlots
            .Where(s => s.SeriesId == cmd.SeriesId && s.WorkType == cmd.WorkType && s.IsDefault && s.EndedAt == null)
            .ToListAsync(ct);
        foreach (var slot in current.Where(s => !wanted.Contains(s.UserId))) slot.End();

        foreach (var userId in wanted.Where(id => current.All(s => s.UserId != id)))
        {
            if (await WorkConflictValidator.BlockedReasonAsync(db, cmd.SeriesId, userId, cmd.WorkType, ct) is { } reason)
                return new WorkConflict(userId, cmd.WorkType, reason).ToFailure<IReadOnlyList<WorkSlotDto>>();
            await WorkConflictValidator.AddSlotsAsync(db, cmd.SeriesId, userId, [cmd.WorkType], isDefault: true, cmd.UserId, ct);
        }

        await db.SaveChangesAsync(ct);
        return await new GetWorkSlotsQueryHandler(db, auth).Handle(new GetWorkSlotsQuery(cmd.UserId, cmd.SeriesId), ct);
    }
}
