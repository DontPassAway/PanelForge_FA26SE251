using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.SeriesWork.Models;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.SeriesWork.Queries.GetWorkSlots;

/// <summary>Khe mặc định đang hiệu lực của Series, đủ mọi loại việc (khe trống trả danh sách rỗng). Thành viên Studio xem được.</summary>
public sealed record GetWorkSlotsQuery(Guid UserId, Guid SeriesId) : IRequest<Result<IReadOnlyList<WorkSlotDto>>>;

public sealed class GetWorkSlotsQueryHandler(IPanelForgeDbContext db, IWorkspaceAuthorizationService auth)
    : IRequestHandler<GetWorkSlotsQuery, Result<IReadOnlyList<WorkSlotDto>>>
{
    public async Task<Result<IReadOnlyList<WorkSlotDto>>> Handle(GetWorkSlotsQuery query, CancellationToken ct)
    {
        if (await auth.GetWorkspaceIdOfSeriesAsync(query.SeriesId, ct) is null)
            return Result<IReadOnlyList<WorkSlotDto>>.Failure("Series không tồn tại.", ResultErrorCodes.NotFound);
        if (!await auth.IsSeriesMemberAsync(query.UserId, query.SeriesId, ct))
            return Result<IReadOnlyList<WorkSlotDto>>.Failure("Bạn không thuộc Studio của Series này.", ResultErrorCodes.Forbidden);

        var rows = await (from s in db.SeriesWorkSlots.AsNoTracking()
                          join u in db.Users.AsNoTracking() on s.UserId equals u.Id
                          where s.SeriesId == query.SeriesId && s.IsDefault && s.EndedAt == null
                          orderby u.FullName
                          select new { s.WorkType, Holder = new WorkSlotHolderDto(u.Id, u.FullName, u.AvatarUrl, s.StartedAt) })
            .ToListAsync(ct);
        IReadOnlyList<WorkSlotDto> slots = Enum.GetValues<WorkType>()
            .Select(t => new WorkSlotDto(t, rows.Where(r => r.WorkType == t).Select(r => r.Holder).ToList()))
            .ToList();
        return Result<IReadOnlyList<WorkSlotDto>>.Success(slots);
    }
}
