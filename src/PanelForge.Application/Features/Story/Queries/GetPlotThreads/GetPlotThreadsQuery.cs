using MediatR;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Story.Common;
using PanelForge.Application.Features.Story.Models;

namespace PanelForge.Application.Features.Story.Queries.GetPlotThreads;

/// <summary>Mọi tuyến của Series kèm dấu mốc (cả dấu mốc đã rút, có cờ) và mục Bible liên quan. Quyền đọc như khung cốt truyện.</summary>
public sealed record GetPlotThreadsQuery(Guid SeriesId, Guid UserId) : IRequest<Result<IReadOnlyList<PlotThreadDto>>>;

public sealed class GetPlotThreadsQueryHandler(IPanelForgeDbContext db, IWorkspaceAuthorizationService auth)
    : IRequestHandler<GetPlotThreadsQuery, Result<IReadOnlyList<PlotThreadDto>>>
{
    public async Task<Result<IReadOnlyList<PlotThreadDto>>> Handle(GetPlotThreadsQuery q, CancellationToken ct)
    {
        if (!await StoryAccess.CanReadAsync(auth, q.UserId, q.SeriesId, ct))
            return StoryAccess.Forbidden<IReadOnlyList<PlotThreadDto>>("Bạn không thuộc Series này.");
        return Result<IReadOnlyList<PlotThreadDto>>.Success(await PlotThreadStore.LoadDtosAsync(db, q.SeriesId, null, ct));
    }
}
