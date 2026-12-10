using PanelForge.Application.Features.TaskGrid.Common;
using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Features.Workspaces.Models;
using PanelForge.Application.Features.Workspaces.Common;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Workspaces.Queries.GetWorkspaceById;

/// <summary>GET /api/workspaces/{id} — chỉ thành viên của Studio mới xem được.</summary>
public sealed record GetWorkspaceByIdQuery(Guid UserId, Guid WorkspaceId) : IRequest<Result<WorkspaceDto>>;

public sealed class GetWorkspaceByIdQueryHandler : IRequestHandler<GetWorkspaceByIdQuery, Result<WorkspaceDto>>
{
    private readonly IPanelForgeDbContext _dbContext;
    private readonly IWorkspaceAuthorizationService _authorizationService;

    public GetWorkspaceByIdQueryHandler(IPanelForgeDbContext dbContext, IWorkspaceAuthorizationService authorizationService)
    {
        _dbContext = dbContext;
        _authorizationService = authorizationService;
    }

    public async Task<Result<WorkspaceDto>> Handle(GetWorkspaceByIdQuery query, CancellationToken cancellationToken)
    {
        var workspace = await _dbContext.StudioWorkspaces
            .Include(w => w.Owner)
            .Include(w => w.Members.Where(m => !m.IsDeleted))
            .FirstOrDefaultAsync(w => w.Id == query.WorkspaceId && !w.IsDeleted, cancellationToken);
        if (workspace is null)
            return Result<WorkspaceDto>.Failure("Workspace không tồn tại.", ResultErrorCodes.NotFound);

        if (!await _authorizationService.IsMemberAsync(query.UserId, query.WorkspaceId, cancellationToken))
            return Result<WorkspaceDto>.Failure("Bạn không có quyền truy cập Workspace này.", ResultErrorCodes.Forbidden);

        var seriesIds = await _dbContext.Series.Where(s => s.WorkspaceId == query.WorkspaceId).Select(s => s.Id)
            .ToListAsync(cancellationToken);
        var pendingTasks = await TaskGridRules.UnfinishedCellsOf(_dbContext, query.UserId, seriesIds).CountAsync(cancellationToken);

        var pendingEditorReviews = await (
                from t in _dbContext.StageTasks
                join l in _dbContext.StageTaskLots on t.LotId equals (Guid?)l.Id
                where seriesIds.Contains(t.SeriesId)
                      && (t.Status == StageTaskStatus.Submitted || t.Status == StageTaskStatus.UnderReview)
                      && l.AssigneeUserId != query.UserId
                select t)
            .CountAsync(cancellationToken);

        return Result<WorkspaceDto>.Success(WorkspaceMapper.ToDto(
            workspace,
            query.UserId,
            workspace.Members.Count(m => !m.IsDeleted),
            pendingTasks,
            pendingEditorReviews: pendingEditorReviews));
    }
}
