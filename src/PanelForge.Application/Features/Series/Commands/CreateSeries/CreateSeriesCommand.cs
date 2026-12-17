using PanelForge.Application.Features.Series.Commands.SetSeriesCover;
using PanelForge.Application.Features.Series.Commands.SetSeriesImage;
using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Features.Series.Models;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Domain.Entities.Bible;
using DomainSeries = PanelForge.Domain.Entities.Content.Series;
using PanelForge.Domain.Common;
using PanelForge.Domain.Enums;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.MasterData;

using PanelForge.Application.Features.Series.Common;

namespace PanelForge.Application.Features.Series.Commands.CreateSeries;

public sealed record CreateSeriesCommand(
    Guid WorkspaceId,
    Guid UserId,
    string Title,
    string Format = "MANGA",
    ReadingDirection? ReadingDirection = null,
    string? Synopsis = null,
    string? Genre = null,
    string? StoryArc = null,
    AiImageLevel AiImageLevel = AiImageLevel.Off,
    SeriesColorMode? ColorMode = null,
    int? ColorFirstPageCount = null,
    ReaderLayout? ReaderLayout = null
) : IRequest<Result<SeriesDto>>;

/// <summary>
/// Lightweight CreateSeriesCommandHandler (UC-03).
/// Accepts minimal input (Title + Format) or full initial setup (ReadingDirection, Genre, Synopsis, StoryArc):
/// - Defaults reading direction to RTL for Manga, LTR otherwise; Webtoon defaults to vertical-scroll display.
/// - Clones active or requested PipelineTemplate.
/// - Initializes empty Series Bible v1.0.
/// </summary>
public sealed class CreateSeriesCommandHandler : IRequestHandler<CreateSeriesCommand, Result<SeriesDto>>
{
    private readonly IPanelForgeDbContext _dbContext;
    private readonly PanelForge.Application.Features.AiAgents.Models.AiAgentSettings? _aiSettings;

    public CreateSeriesCommandHandler(IPanelForgeDbContext dbContext,
        PanelForge.Application.Features.AiAgents.Models.AiAgentSettings? aiSettings = null)
    {
        _dbContext = dbContext;
        _aiSettings = aiSettings;
    }

    public async Task<Result<SeriesDto>> Handle(CreateSeriesCommand command, CancellationToken cancellationToken)
    {
        // STY-15 (spec V3 §6.3 X12): DraftPerStep ẩn tới khi làm chế độ AI; Series cũ đang ở mức này vẫn đọc được.
        if (command.AiImageLevel == AiImageLevel.DraftPerStep)
            return Result<SeriesDto>.Failure("Chế độ AI tạo bản nháp từng bước chưa mở.", ResultErrorCodes.Validation);

        // 1. Kiểm tra Workspace có tồn tại không
        var workspace = await _dbContext.StudioWorkspaces.AsNoTracking()
            .Where(w => w.Id == command.WorkspaceId)
            .Select(w => new { w.OwnerId, w.Kind })
            .FirstOrDefaultAsync(cancellationToken);

        if (workspace is null)
            return Result<SeriesDto>.Failure($"Workspace {command.WorkspaceId} không tồn tại.");
        // COL-01: chủ không gian viết riêng tự tạo Series và giữ vai Writer của Series đó
        var personalOwner = workspace.Kind == WorkspaceKind.Personal && workspace.OwnerId == command.UserId;

        // 2. Kiểm tra User có phải thành viên Workspace và có vai trò Producer (UC-03)
        var member = await _dbContext.WorkspaceMembers
            .FirstOrDefaultAsync(m => m.WorkspaceId == command.WorkspaceId && m.UserId == command.UserId, cancellationToken);
        if (member is null)
            return Result<SeriesDto>.Failure("Bạn không phải thành viên của Workspace này.");

        if (member.Role != WorkspaceRole.Producer && !personalOwner)
            return Result<SeriesDto>.Failure("Chỉ người dùng có vai trò Producer mới có quyền tạo Series trong Workspace (UC-03).",
                ResultErrorCodes.Forbidden);

        // 3. Hướng sản xuất luôn trái/phải; cuộn dọc chỉ là cách hiển thị (quyết định 2026-12-09)
        var formatUpper = (command.Format ?? "MANGA").Trim().ToUpperInvariant();
        var readingDir = command.ReadingDirection ?? (formatUpper.Contains("MANGA")
            ? ReadingDirection.RightToLeft
            : ReadingDirection.LeftToRight);
        var readerLayout = command.ReaderLayout ?? (formatUpper.Contains("WEBTOON")
            ? ReaderLayout.VerticalScroll
            : ReaderLayout.Paged);
        if (!Enum.IsDefined(readingDir) || !Enum.IsDefined(readerLayout))
            return Result<SeriesDto>.Failure("Hướng đọc hoặc kiểu hiển thị không hợp lệ.", ResultErrorCodes.Validation);

        // Q45: Producer bật AI sinh ảnh ở cấp Series ngay khi tạo, chỉ khi Studio đã bật AI
        if (command.AiImageLevel != AiImageLevel.Off
            && !await _dbContext.WorkspaceAiConfigs.AnyAsync(c => c.WorkspaceId == command.WorkspaceId, cancellationToken))
            return Result<SeriesDto>.Failure("Studio chưa có cấu hình AI nên chưa bật được AI sinh ảnh cho Series.", ResultErrorCodes.AiDisabled);

        // 4. Tạo Series entity
        DomainSeries series;
        try
        {
            series = DomainSeries.Create(
                workspaceId: command.WorkspaceId,
                title: command.Title,
                readingDirection: readingDir,
                synopsis: string.IsNullOrWhiteSpace(command.Synopsis) ? null : command.Synopsis.Trim(),
                genre: string.IsNullOrWhiteSpace(command.Genre) ? "Shonen Manga" : command.Genre.Trim(),
                format: command.Format ?? "B5 Tankōbon (600 DPI)",
                releaseScheduleJson: null,
                readerLayout: readerLayout
            );

            if (!string.IsNullOrWhiteSpace(command.StoryArc))
            {
                series.SetStoryArc(command.StoryArc.Trim());
            }

            series.SetAiImageLevel(command.AiImageLevel);
            // TASK-53: không gửi kiểu màu thì giữ hành vi cũ theo định dạng (Manga đen trắng, còn lại có màu)
            series.SetColorMode(
                command.ColorMode ?? (formatUpper.Contains("MANGA") ? SeriesColorMode.Monochrome : SeriesColorMode.FullColor),
                command.ColorFirstPageCount);
            series.CreatedBy = command.UserId.ToString();
        }
        catch (ArgumentException ex)
        {
            return Result<SeriesDto>.Failure(ex.Message);
        }

        // 5. Mọi Series dùng chung mẫu quy trình của hệ thống (quyết định 2026-12-10); không có mẫu thì factory dựng bộ công đoạn chuẩn.
        var template = await _dbContext.PipelineTemplates
            .Include(t => t.Stages)
            .FirstOrDefaultAsync(t => t.Code == SystemFlowPolicy.PipelineTemplateCode && t.IsActive, cancellationToken);

        var pipeline = SeriesPipelineFactory.Create(command.WorkspaceId, series.Id, series.Title, formatUpper, template,
            _aiSettings?.DisabledImageTools, colorEnabled: series.ColorMode != SeriesColorMode.Monochrome);

        series.SetPipelineDefinition(pipeline.Id);
        _dbContext.PipelineDefinitions.Add(pipeline);

        // 6. Khởi tạo SeriesBible v1.0 cho bộ truyện
        var bible = SeriesBible.Create(series.Id, command.WorkspaceId, $"{series.Title} - Bible", "Initialized empty Series Bible v1.0");
        series.AttachBible(bible);

        _dbContext.Series.Add(series);
        _dbContext.SeriesBibles.Add(bible);
        if (personalOwner)
            _dbContext.SeriesMembers.Add(SeriesMember.Create(series.Id, command.UserId, WorkspaceRole.Writer));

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
            ChaptersCount: 0,
            StoryArc: series.StoryArc,
            CoverUrl: SetSeriesCoverCommandHandler.CoverUrl(series.Id, series.CoverImageSha256),
            AvatarUrl: SetSeriesImageCommandHandler.ImageUrl(series.Id, SeriesImageKind.Avatar, series.AvatarImageSha256),
            BannerUrl: SetSeriesImageCommandHandler.ImageUrl(series.Id, SeriesImageKind.Banner, series.BannerImageSha256),
            IsCompleted: series.IsCompleted,
            OriginalLanguage: series.OriginalLanguage,
            ReleaseLanguages: series.ReleaseLanguages,
            AiImageLevel: series.AiImageLevel,
            ColorMode: series.ColorMode,
            ColorFirstPageCount: series.ColorFirstPageCount,
            ReaderLayout: series.ReaderLayout,
            CanEditBasics: true
        ));
    }
}
