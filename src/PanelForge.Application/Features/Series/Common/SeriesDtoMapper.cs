using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Series.Commands.SetSeriesCover;
using PanelForge.Application.Features.Series.Commands.SetSeriesImage;
using PanelForge.Application.Features.Series.Models;
using DomainSeries = PanelForge.Domain.Entities.Content.Series;

namespace PanelForge.Application.Features.Series.Common;

internal static class SeriesDtoMapper
{
    public static async Task<SeriesDto> ToDtoAsync(
        IPanelForgeDbContext db, DomainSeries series, bool canEditBasics, CancellationToken ct) =>
        new(
            Id: series.Id,
            WorkspaceId: series.WorkspaceId,
            Title: series.Title,
            Synopsis: series.Synopsis,
            ReadingDirection: series.ReadingDirection,
            PipelineDefinitionId: series.PipelineDefinitionId,
            Genre: series.Genre,
            Format: series.Format,
            ReleaseScheduleJson: series.ReleaseScheduleJson,
            CreatedAt: series.CreatedAt,
            UpdatedAt: series.UpdatedAt,
            CreatedBy: series.CreatedBy,
            ChaptersCount: series.Chapters.Count,
            StoryArc: series.StoryArc,
            CoverUrl: SetSeriesCoverCommandHandler.CoverUrl(series.Id, series.CoverImageSha256),
            AvatarUrl: SetSeriesImageCommandHandler.ImageUrl(series.Id, SeriesImageKind.Avatar, series.AvatarImageSha256),
            BannerUrl: SetSeriesImageCommandHandler.ImageUrl(series.Id, SeriesImageKind.Banner, series.BannerImageSha256),
            IsCompleted: series.IsCompleted,
            OriginalLanguage: series.OriginalLanguage,
            ReleaseLanguages: series.ReleaseLanguages,
            AllowSoloCreatorReview: series.AllowSoloCreatorReview,
            AiImageLevel: series.AiImageLevel,
            AiReviewMode: series.AiReviewMode,
            ColorMode: series.ColorMode,
            ColorFirstPageCount: series.ColorFirstPageCount,
            ReaderLayout: series.ReaderLayout,
            AiEnabled: series.AiEnabled,
            OwnershipMode: series.OwnershipMode,
            SourceSeriesId: series.SourceSeriesId,
            OriginAuthorName: series.OriginAuthorUserId is { } authorId
                ? await db.Users.Where(u => u.Id == authorId).Select(u => u.FullName).FirstOrDefaultAsync(ct)
                : null,
            CanEditBasics: canEditBasics,
            AiTriesPerPageStage: series.AiTriesPerPageStage,
            ReadingDirectionLocked: series.IsReadingDirectionLocked,
            ReviewerLockPolicy: series.ReviewerLockPolicy,
            SlaPreset: series.SlaPreset
        );
}
