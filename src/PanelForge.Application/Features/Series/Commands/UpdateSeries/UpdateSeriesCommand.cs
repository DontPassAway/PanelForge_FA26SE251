using PanelForge.Application.Features.Series.Commands.SetSeriesCover;
using PanelForge.Application.Features.Series.Commands.SetSeriesImage;
using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Features.Series.Models;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.SeriesPipeline.Common;
using PanelForge.Domain.Enums;
using PanelForge.Application.Features.Series.Common;
using DomainSeries = PanelForge.Domain.Entities.Content.Series;

namespace PanelForge.Application.Features.Series.Commands.UpdateSeries;

public sealed record UpdateSeriesCommand(
    Guid SeriesId,
    Guid UserId,
    string Title,
    string? Synopsis,
    ReadingDirection ReadingDirection,
    string? Genre = null,
    string? Format = null,
    string? ReleaseScheduleJson = null,
    string? StoryArc = null,
    bool? IsCompleted = null,
    bool? AllowSoloCreatorReview = null,
    AiImageLevel? AiImageLevel = null,
    AiReviewMode? AiReviewMode = null,
    bool ResetAiImageModelPin = false,
    SeriesColorMode? ColorMode = null,
    int? ColorFirstPageCount = null,
    ReaderLayout? ReaderLayout = null,
    bool? AiEnabled = null,
    int? AiTriesPerPageStage = null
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

        var access = await SeriesEditAccess.LevelAsync(_dbContext, series, command.UserId, cancellationToken);
        if (access == SeriesEditLevel.None)
            return Result<SeriesDto>.Failure("Chỉ Producer được sửa Series này.", ResultErrorCodes.Forbidden);
        if (access == SeriesEditLevel.Basics && ChangesStudioSettings(command, series))
            return Result<SeriesDto>.Failure("Writer chỉ sửa được tên và giới thiệu Series (COL-16).", ResultErrorCodes.Forbidden);

        if (!Enum.IsDefined(command.ReadingDirection) || command.ReaderLayout is { } layout && !Enum.IsDefined(layout))
            return Result<SeriesDto>.Failure("Hướng đọc hoặc kiểu hiển thị không hợp lệ.", ResultErrorCodes.Validation);

        // Hướng đọc quyết định thứ tự khung, bố cục chữ và bản xuất của mọi trang đã làm; đổi giữa chừng làm các trang cũ đọc ngược.
        if (command.ReadingDirection != series.ReadingDirection && series.IsReadingDirectionLocked)
            return Result<SeriesDto>.Failure(
                series.OwnershipMode == SeriesOwnershipMode.CoProduced
                    ? "Series đã có chương vào sản xuất nên không đổi được hướng đọc."
                    : "Series đã có chương nên không đổi được hướng đọc.", ResultErrorCodes.Conflict);

        if (command.AiTriesPerPageStage is < 1 or > 50)
            return Result<SeriesDto>.Failure("Giới hạn lượt AI phải từ 1 đến 50.", ResultErrorCodes.Validation);

        try
        {
            series.UpdateDetails(
                command.Title,
                command.Synopsis,
                command.ReadingDirection,
                command.Genre,
                command.Format,
                command.ReleaseScheduleJson,
                command.StoryArc,
                command.ReaderLayout
            );
            if (command.IsCompleted is { } completed) series.SetCompleted(completed);
            if (command.AllowSoloCreatorReview is { } allowSolo) series.SetAllowSoloCreatorReview(allowSolo);
            if (command.AiEnabled is { } aiEnabled) series.SetAiEnabled(aiEnabled);
            if (command.AiTriesPerPageStage is { } tries) series.SetAiTriesPerPageStage(tries);
            if (command.AiImageLevel is { } aiLevel) series.SetAiImageLevel(aiLevel);
            if (command.AiReviewMode is { } aiReview) series.SetAiReviewMode(aiReview);
            if (command.ResetAiImageModelPin) series.ClearAiImageModelPin();
            if (command.ColorMode is { } colorMode) series.SetColorMode(colorMode, command.ColorFirstPageCount);
            series.UpdatedBy = command.UserId.ToString();
        }
        catch (ArgumentException ex)
        {
            return Result<SeriesDto>.Failure(ex.Message);
        }

        if (command.ColorMode is not null && await SyncColorStageAsync(series, cancellationToken) is { } colorError)
            return colorError;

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
            AiReviewMode: series.AiReviewMode,
            ColorMode: series.ColorMode,
            ColorFirstPageCount: series.ColorFirstPageCount,
            ReaderLayout: series.ReaderLayout,
            AiEnabled: series.AiEnabled,
            OwnershipMode: series.OwnershipMode,
            SourceSeriesId: series.SourceSeriesId,
            OriginAuthorName: series.OriginAuthorUserId is { } authorId
                ? await _dbContext.Users.Where(u => u.Id == authorId).Select(u => u.FullName).FirstOrDefaultAsync(cancellationToken)
                : null,
            CanEditBasics: true,
            AiTriesPerPageStage: series.AiTriesPerPageStage,
            ReadingDirectionLocked: series.IsReadingDirectionLocked
        ));
    }

    // COL-16: Writer gửi lại cả form; trường Studio giữ nguyên giá trị thì cho qua, đổi thì từ chối.
    private static bool ChangesStudioSettings(UpdateSeriesCommand c, DomainSeries s) =>
        c.ReadingDirection != s.ReadingDirection
        || !string.IsNullOrWhiteSpace(c.Genre) && c.Genre.Trim() != s.Genre
        || !string.IsNullOrWhiteSpace(c.Format) && c.Format.Trim() != s.Format
        || c.ReleaseScheduleJson is { } schedule && schedule.Trim() != s.ReleaseScheduleJson
        || c.StoryArc is { } arc && (string.IsNullOrWhiteSpace(arc) ? null : arc.Trim()) != s.StoryArc
        || c.ReaderLayout is { } layout && layout != s.ReaderLayout
        || c.IsCompleted is { } completed && completed != s.IsCompleted
        || c.AllowSoloCreatorReview is { } solo && solo != s.AllowSoloCreatorReview
        || c.AiImageLevel is { } level && level != s.AiImageLevel
        || c.AiReviewMode is { } mode && mode != s.AiReviewMode
        || c.ResetAiImageModelPin
        || c.ColorMode is { } color && (color != s.ColorMode || c.ColorFirstPageCount != s.ColorFirstPageCount)
        || c.AiEnabled is { } ai && ai != s.AiEnabled;

    /// <summary>
    /// TASK-36: kiểu màu và công đoạn Color của pipeline phải khớp nhau. Không màu thì tắt Color, có màu thì bật;
    /// ô Color chưa giao của trang không còn là trang màu bị huỷ ngay để cổng duyệt không chờ chúng. Trang mới thành
    /// trang màu có việc Color ở lần "Sinh / Đồng bộ ô" sau, như khi bật lại một công đoạn.
    /// </summary>
    private async Task<Result<SeriesDto>?> SyncColorStageAsync(Domain.Entities.Content.Series series, CancellationToken ct)
    {
        var wantColor = series.ColorMode != SeriesColorMode.Monochrome;
        var pipeline = await SeriesPipelineStore.LoadAsync(_dbContext, series.Id, ct);
        var colorStage = pipeline?.Stages.FirstOrDefault(s => string.Equals(s.Slug, "color", StringComparison.OrdinalIgnoreCase));
        if (pipeline is null || colorStage is null)
            return wantColor
                ? Result<SeriesDto>.Failure("Quy trình của Series chưa có công đoạn Color; thêm công đoạn Color ở cấu hình quy trình trước khi chọn có màu.",
                    ResultErrorCodes.Validation)
                : null;

        if (colorStage.IsEnabled != wantColor)
        {
            if (!wantColor && await SeriesPipelineStore.StageInUseOnGridReasonAsync(_dbContext, colorStage.Id, ct) is { } inUse)
                return Result<SeriesDto>.Failure(inUse, ResultErrorCodes.Conflict);
            colorStage.SetEnabled(wantColor);
            if (!wantColor) pipeline.MoveGateOffDisabledStage(colorStage);
            if (AiImageStageRules.ChainError(pipeline.Stages) is { } chainError)
                return Result<SeriesDto>.Failure(chainError, ResultErrorCodes.Validation);
            SeriesPipelineStore.RebuildTransitions(_dbContext, pipeline);
        }

        var openCells = await _dbContext.StageTasks
            .Where(t => t.PipelineStageId == colorStage.Id && t.Status == StageTaskStatus.Unassigned)
            .ToListAsync(ct);
        if (openCells.Count == 0) return null;

        var pageIds = openCells.Where(t => t.PageId != null).Select(t => t.PageId!.Value).Distinct().ToList();
        var pageNumbers = await _dbContext.Pages.Where(p => pageIds.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, p => p.PageNumber, ct);
        foreach (var cell in openCells.Where(t => !wantColor ||
                     (t.PageId is { } page && pageNumbers.TryGetValue(page, out var number) && !series.IsColorPage(number))))
            cell.Cancel();
        return null;
    }
}
