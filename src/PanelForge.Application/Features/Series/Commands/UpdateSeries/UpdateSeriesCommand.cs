using PanelForge.Application.Features.Series.Commands.SetSeriesCover;
using PanelForge.Application.Features.Series.Commands.SetSeriesImage;
using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Features.Series.Models;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Series.Commands.UpdateSeries;

public sealed record UpdateSeriesCommand(
    Guid SeriesId,
    Guid UserId,
    string Title,
    string? Synopsis,
    ReadingDirection ReadingDirection,
    Guid? PipelineDefinitionId,
    string? Genre = null,
    string? Format = null,
    string? ReleaseScheduleJson = null,
    string? StoryArc = null,
    bool? IsCompleted = null,
    bool? AllowSoloCreatorReview = null,
    AiImageLevel? AiImageLevel = null,
    AiReviewMode? AiReviewMode = null,
    bool ResetAiImageModelPin = false
) : IRequest<Result<SeriesDto>>;

public sealed class UpdateSeriesCommandHandler : IRequestHandler<UpdateSeriesCommand, Result<SeriesDto>>
{
    private readonly IPanelForgeDbContext _dbContext;

    public UpdateSeriesCommandHandler(IPanelForgeDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task<Result<SeriesDto>> Handle(UpdateSeriesCommand command, CancellationToken cancellationToken)
    {
        var series = await _dbContext.Series
            .Include(s => s.Chapters)
            .FirstOrDefaultAsync(s => s.Id == command.SeriesId, cancellationToken);

        if (series == null)
            return Result<SeriesDto>.Failure($"Series {command.SeriesId} không tồn tại.");

        try
        {
            series.UpdateDetails(
                command.Title,
                command.Synopsis,
                command.ReadingDirection,
                command.Genre,
                command.Format,
                command.ReleaseScheduleJson,
                command.StoryArc
            );
            series.SetPipelineDefinition(command.PipelineDefinitionId);
            if (command.IsCompleted is { } completed) series.SetCompleted(completed);
            if (command.AllowSoloCreatorReview is { } allowSolo) series.SetAllowSoloCreatorReview(allowSolo);
            if (command.AiImageLevel is { } aiLevel) series.SetAiImageLevel(aiLevel);
            if (command.AiReviewMode is { } aiReview) series.SetAiReviewMode(aiReview);
            if (command.ResetAiImageModelPin) series.ClearAiImageModelPin();
            series.UpdatedBy = command.UserId.ToString();
        }
        catch (ArgumentException ex)
        {
            return Result<SeriesDto>.Failure(ex.Message);
        }

        await _dbContext.SaveChangesAsync(cancellationToken);

        return Result<SeriesDto>.Success(new SeriesDto(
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
            AiReviewMode: series.AiReviewMode
        ));
    }
}
