using PanelForge.Application.Features.Series.Commands.SetSeriesCover;
using PanelForge.Application.Features.Series.Commands.SetSeriesImage;
using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Features.Series.Models;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.SeriesWork.Common;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Series.Queries.GetSeriesList;

public sealed record GetSeriesListQuery(
    Guid WorkspaceId,
    Guid UserId,
    string? SearchTerm = null
) : IRequest<Result<IReadOnlyList<SeriesDto>>>;

public sealed class GetSeriesListQueryHandler : IRequestHandler<GetSeriesListQuery, Result<IReadOnlyList<SeriesDto>>>
{
    private readonly IPanelForgeDbContext _dbContext;
    private readonly IWorkspaceAuthorizationService _authorizationService;

    public GetSeriesListQueryHandler(
        IPanelForgeDbContext dbContext,
        IWorkspaceAuthorizationService authorizationService)
    {
        _dbContext = dbContext;
        _authorizationService = authorizationService;
    }

    public async Task<Result<IReadOnlyList<SeriesDto>>> Handle(GetSeriesListQuery query, CancellationToken cancellationToken)
    {
        // 1. Kiểm tra nếu là Owner hoặc Producer của Workspace thì xem được toàn bộ Series trong Workspace
        var isOwnerOrProducer = await _authorizationService.IsOwnerOrProducerAsync(query.UserId, query.WorkspaceId, cancellationToken);
        // Spec Q44: Publisher của Studio thấy mọi Series của Studio (chỉ đọc)
        var seesAllSeries = isOwnerOrProducer
            || await _authorizationService.IsStudioPublisherAsync(query.UserId, query.WorkspaceId, cancellationToken);

        var dbQuery = _dbContext.Series
            .AsNoTracking()
            .Where(s => s.WorkspaceId == query.WorkspaceId);

        // 2. Member chỉ thấy Series mình từng có việc (plan 41: khe việc, kể cả khe đã kết thúc để còn đọc, SWS-D12)
        if (!seesAllSeries)
        {
            dbQuery = dbQuery.Where(s => _dbContext.SeriesWorkSlots.Any(w => w.SeriesId == s.Id && w.UserId == query.UserId));
        }

        if (!string.IsNullOrWhiteSpace(query.SearchTerm))
        {
            var search = query.SearchTerm.Trim().ToLower();
            dbQuery = dbQuery.Where(s => s.Title.ToLower().Contains(search) || 
                                        (s.Synopsis != null && s.Synopsis.ToLower().Contains(search)));
        }

        var list = await dbQuery
            .OrderByDescending(s => s.CreatedAt)
            .Select(s => new SeriesDto(
                s.Id,
                s.WorkspaceId,
                s.Title,
                s.Synopsis,
                s.ReadingDirection,
                s.PipelineDefinitionId,
                s.Genre,
                s.Format,
                s.ReleaseScheduleJson,
                s.CreatedAt,
                s.UpdatedAt,
                s.CreatedBy,
                s.Chapters.Count,
                s.StoryArc,
                SetSeriesCoverCommandHandler.CoverUrl(s.Id, s.CoverImageSha256),
                SetSeriesImageCommandHandler.ImageUrl(s.Id, SeriesImageKind.Avatar, s.AvatarImageSha256),
                SetSeriesImageCommandHandler.ImageUrl(s.Id, SeriesImageKind.Banner, s.BannerImageSha256),
                s.IsCompleted,
                s.OriginalLanguage,
                s.ReleaseLanguages,
                s.AllowSoloCreatorReview,
                s.Workspace != null && s.Workspace.OwnerId == query.UserId
                    ? WorkspaceRole.Producer
                    : isOwnerOrProducer ? WorkspaceRole.Producer : null,
                s.AiImageLevel,
                s.AiReviewMode,
                s.ColorMode,
                s.ColorFirstPageCount,
                s.ReaderLayout,
                s.AiEnabled,
                s.OwnershipMode,
                s.SourceSeriesId,
                _dbContext.Users.Where(u => u.Id == s.OriginAuthorUserId).Select(u => u.FullName).FirstOrDefault(),
                isOwnerOrProducer
                    || (s.Workspace != null && s.Workspace.Kind == WorkspaceKind.Personal && s.Workspace.OwnerId == query.UserId)
                    || (s.OwnershipMode == SeriesOwnershipMode.CoProduced && s.OriginAuthorUserId == query.UserId),
                s.AiTriesPerPageStage,
                // Bản SQL của Series.IsReadingDirectionLocked
                s.OwnershipMode == SeriesOwnershipMode.CoProduced ? s.Chapters.Any(c => c.IsScriptFrozen) : s.Chapters.Any(),
                s.ReviewerLockPolicy,
                s.SlaPreset
            ))
            .ToListAsync(cancellationToken);

        // Plan 41: vai trong Series lấy từ khe việc của người gọi (ưu tiên hơn vai Producer của Studio, như trước)
        var ids = list.Select(s => s.Id).ToList();
        var work = (await _dbContext.SeriesWorkSlots.AsNoTracking()
                .Where(w => w.UserId == query.UserId && ids.Contains(w.SeriesId))
                .Select(w => new { w.SeriesId, w.WorkType })
                .ToListAsync(cancellationToken))
            .GroupBy(w => w.SeriesId)
            .ToDictionary(g => g.Key, g => SeriesCapabilities.PrimaryRole(g.Select(w => w.WorkType).ToHashSet()));
        var isOwner = await _dbContext.StudioWorkspaces.AnyAsync(w => w.Id == query.WorkspaceId && w.OwnerId == query.UserId, cancellationToken);
        if (!isOwner)
            list = [.. list.Select(s => s with { CurrentUserRole = work.GetValueOrDefault(s.Id) ?? s.CurrentUserRole })];

        return Result<IReadOnlyList<SeriesDto>>.Success(list);
    }
}
