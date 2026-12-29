using PanelForge.Application.Features.Series.Commands.SetSeriesCover;
using PanelForge.Application.Features.Series.Commands.SetSeriesImage;
using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Features.AiConfig.Common;
using PanelForge.Application.Features.Series.Common;
using PanelForge.Application.Features.Series.Models;
using PanelForge.Application.Features.SeriesWork.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;

namespace PanelForge.Application.Features.Series.Queries.GetSeriesById;

public sealed record GetSeriesByIdQuery(Guid SeriesId, Guid? UserId = null) : IRequest<Result<SeriesDetailDto>>;

public sealed class GetSeriesByIdQueryHandler : IRequestHandler<GetSeriesByIdQuery, Result<SeriesDetailDto>>
{
    private readonly IPanelForgeDbContext _dbContext;
    private readonly IWorkspaceAuthorizationService _authorizationService;

    public GetSeriesByIdQueryHandler(
        IPanelForgeDbContext dbContext,
        IWorkspaceAuthorizationService authorizationService)
    {
        _dbContext = dbContext;
        _authorizationService = authorizationService;
    }

    public async Task<Result<SeriesDetailDto>> Handle(GetSeriesByIdQuery query, CancellationToken cancellationToken)
    {
        if (query.UserId.HasValue && !await _authorizationService.IsSeriesMemberAsync(query.UserId.Value, query.SeriesId, cancellationToken))
            return Result<SeriesDetailDto>.Failure("Bạn không có quyền truy cập bộ truyện này.", ResultErrorCodes.Forbidden);

        var series = await _dbContext.Series
            .AsNoTracking()
            .Include(s => s.Bible)
            .Include(s => s.Chapters)
            .FirstOrDefaultAsync(s => s.Id == query.SeriesId, cancellationToken);

        if (series == null)
            return Result<SeriesDetailDto>.Failure("Series này không tồn tại hoặc đã bị xoá.", ResultErrorCodes.NotFound);

        var chapters = series.Chapters
            .OrderBy(c => c.ChapterNumber)
            .Select(c => new SeriesChapterSummaryDto(
                c.Id,
                c.ChapterNumber,
                c.Title,
                c.TargetReleaseDate,
                c.VersionVector,
                c.CreatedAt
            ))
            .ToList();

        var imageKey = await AiRoutes.PrimaryPolicyAsync(_dbContext, PanelForge.Domain.Enums.AiCapability.Image, cancellationToken);

        var detail = new SeriesDetailDto(
            Id: series.Id,
            WorkspaceId: series.WorkspaceId,
            Title: series.Title,
            Synopsis: series.Synopsis,
            ReadingDirection: series.ReadingDirection,
            PipelineDefinitionId: series.PipelineDefinitionId,
            BibleId: series.Bible?.Id,
            Genre: series.Genre,
            Format: series.Format,
            ReleaseScheduleJson: series.ReleaseScheduleJson,
            CreatedAt: series.CreatedAt,
            UpdatedAt: series.UpdatedAt,
            CreatedBy: series.CreatedBy,
            Chapters: chapters,
            StoryArc: series.StoryArc,
            CoverUrl: SetSeriesCoverCommandHandler.CoverUrl(series.Id, series.CoverImageSha256),
            AvatarUrl: SetSeriesImageCommandHandler.ImageUrl(series.Id, SeriesImageKind.Avatar, series.AvatarImageSha256),
            BannerUrl: SetSeriesImageCommandHandler.ImageUrl(series.Id, SeriesImageKind.Banner, series.BannerImageSha256),
            OriginalLanguage: series.OriginalLanguage,
            ReleaseLanguages: series.ReleaseLanguages,
            Logline: series.Logline,
            Teaser: series.Teaser,
            AgeRating: series.AgeRating,
            AllowSoloCreatorReview: series.AllowSoloCreatorReview,
            AiImageLevel: series.AiImageLevel,
            AiReviewMode: series.AiReviewMode,
            CurrentUserRole: query.UserId is { } uid
                ? await _authorizationService.GetSeriesMemberRoleAsync(uid, series.Id, cancellationToken)
                : null,
            AiImageKeyDataUse: imageKey.DataUse,
            AiImageKeyLogRetentionDays: imageKey.LogRetentionDays,
            AiImageDisabledByAdmin: await AiRoutes.IsDisabledAsync(_dbContext, PanelForge.Domain.Enums.AiCapability.Image, cancellationToken),
            AiImageProvider: series.AiImageProvider,
            AiImageModel: series.AiImageModel,
            AiImageFallbackModel: series.AiImageFallbackModel,
            ColorMode: series.ColorMode,
            ColorFirstPageCount: series.ColorFirstPageCount,
            ReaderLayout: series.ReaderLayout,
            AiEnabled: series.AiEnabled,
            OwnershipMode: series.OwnershipMode,
            SourceSeriesId: series.SourceSeriesId,
            OriginAuthorName: series.OriginAuthorUserId is { } authorId
                ? await _dbContext.Users.Where(u => u.Id == authorId).Select(u => u.FullName).FirstOrDefaultAsync(cancellationToken)
                : null,
            CanEditBasics: query.UserId is { } editorId
                && await SeriesEditAccess.LevelAsync(_dbContext, series, editorId, cancellationToken) != SeriesEditLevel.None,
            AiTriesPerPageStage: series.AiTriesPerPageStage,
            CurrentUserWorkTypes: query.UserId is { } workerId
                ? [.. (await SeriesCapabilities.WorkTypesOfAsync(_dbContext, series.Id, workerId, cancellationToken)).Order()]
                : null,
            ReviewerLockPolicy: series.ReviewerLockPolicy,
            SlaPreset: series.SlaPreset
        );

        return Result<SeriesDetailDto>.Success(detail);
    }
}
