using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Features.SeriesPipeline.Models;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;
using PanelForge.Application.Features.SeriesPipeline.Common;

namespace PanelForge.Application.Features.SeriesPipeline.Commands.UpdatePipelineStage;

public sealed record UpdatePipelineStageCommand(
    Guid SeriesId,
    Guid StageId,
    string Name,
    string? ColorCode,
    WorkspaceRole? AllowedRole,
    bool IsApprovalGate,
    int? EstimatedDurationDays,
    bool? IsEnabled = null,
    string? Track = null,
    AiImageTool? AiImageTool = null,
    bool? AiPixelsInFinal = null
) : IRequest<Result<SeriesPipelineDto>>;

public sealed class UpdatePipelineStageCommandHandler : IRequestHandler<UpdatePipelineStageCommand, Result<SeriesPipelineDto>>
{
    private readonly IPanelForgeDbContext _dbContext;
    private readonly PanelForge.Application.Features.AiAgents.Models.AiAgentSettings? _aiSettings;

    public UpdatePipelineStageCommandHandler(IPanelForgeDbContext dbContext,
        PanelForge.Application.Features.AiAgents.Models.AiAgentSettings? aiSettings = null)
    {
        _dbContext = dbContext;
        _aiSettings = aiSettings;
    }

    public async Task<Result<SeriesPipelineDto>> Handle(UpdatePipelineStageCommand cmd, CancellationToken ct)
    {
        var pipeline = await SeriesPipelineStore.LoadAsync(_dbContext, cmd.SeriesId, ct);
        if (pipeline is null) return SeriesPipelineStore.NotFound(cmd.SeriesId);

        var stage = pipeline.Stages.FirstOrDefault(s => s.Id == cmd.StageId);
        if (stage is null)
            return Result<SeriesPipelineDto>.Failure("Stage không thuộc pipeline của Series này.", ResultErrorCodes.NotFound);

        if (cmd.EstimatedDurationDays is < 0)
            return Result<SeriesPipelineDto>.Failure("Số ngày ước tính không được âm.");

        // Lưới V3: đổi nhánh / vai trò cần lưới không còn ô dở; tắt stage cần stage đó chưa có ô được giao
        var trackChanged = cmd.Track is not null &&
            !string.Equals(string.IsNullOrWhiteSpace(cmd.Track) ? null : cmd.Track.Trim().ToUpperInvariant(), stage.Track);
        if ((trackChanged || cmd.AllowedRole != stage.AllowedRole) &&
            await SeriesPipelineStore.StructureLockedReasonAsync(_dbContext, cmd.SeriesId, ct) is { } locked)
            return Result<SeriesPipelineDto>.Failure(locked, ResultErrorCodes.Conflict);
        if (cmd.IsEnabled == false && stage.IsEnabled &&
            await SeriesPipelineStore.StageInUseOnGridReasonAsync(_dbContext, stage.Id, ct) is { } inUse)
            return Result<SeriesPipelineDto>.Failure(inUse, ResultErrorCodes.Conflict);

        // TASK-425.21: chỉ chặn khi đổi SANG công cụ đang tắt; bước đã gắn sẵn vẫn sửa tên / cổng được
        if (AiImageStageRules.DisabledToolError(cmd.AiImageTool, stage.AiImageTool, _aiSettings?.DisabledImageTools) is { } toolOff)
            return Result<SeriesPipelineDto>.Failure(toolOff, ResultErrorCodes.Validation);

        try
        {
            stage.UpdateDetails(cmd.Name, cmd.ColorCode, cmd.AllowedRole,
                cmd.IsApprovalGate || PipelineStage.IsPencilSlug(stage.Slug), cmd.EstimatedDurationDays);
            if (cmd.IsEnabled is { } enabled) stage.SetEnabled(enabled);
            if (cmd.Track is not null) stage.SetTrack(cmd.Track);
            if (cmd.AiImageTool is not null || cmd.AiPixelsInFinal is not null)
                stage.SetAiImage(cmd.AiImageTool ?? stage.AiImageTool, cmd.AiPixelsInFinal ?? stage.AiPixelsInFinal);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return Result<SeriesPipelineDto>.Failure(ex.Message);
        }

        if (cmd.IsEnabled == false) pipeline.MoveGateOffDisabledStage(stage);

        // TASK-36: công đoạn Color và kiểu màu của Series là một quyết định; tắt Color = không màu, bật lại khi đang
        // không màu = có màu (vài trang đầu thì giữ nguyên).
        if (cmd.IsEnabled is { } colorOn && string.Equals(stage.Slug, "color", StringComparison.OrdinalIgnoreCase)
            && await _dbContext.Series.FirstOrDefaultAsync(s => s.Id == cmd.SeriesId, ct) is { } series)
        {
            if (!colorOn) series.SetColorMode(SeriesColorMode.Monochrome);
            else if (series.ColorMode == SeriesColorMode.Monochrome) series.SetColorMode(SeriesColorMode.FullColor);
        }

        // Luật 3: bật/tắt bước hoặc đổi công cụ phải giữ chuỗi AI hợp lệ
        if (AiImageStageRules.ChainError(pipeline.Stages) is { } chainError)
            return Result<SeriesPipelineDto>.Failure(chainError, ResultErrorCodes.Validation);

        // Tắt stage: huỷ luôn các ô chưa giao của nó, nếu không cổng duyệt chương đếm chúng là "chưa duyệt" và kẹt mãi.
        // Bật lại thì lần "Sinh / Đồng bộ ô" sau hồi sinh các ô này.
        if (cmd.IsEnabled == false)
            foreach (var cell in await _dbContext.StageTasks
                         .Where(t => t.PipelineStageId == stage.Id && t.Status == StageTaskStatus.Unassigned).ToListAsync(ct))
                cell.Cancel();

        // Vai trò / cổng duyệt thay đổi thì RequiredRole và nhánh reject của transition cũng đổi theo
        SeriesPipelineStore.RebuildTransitions(_dbContext, pipeline);
        await _dbContext.SaveChangesAsync(ct);

        return Result<SeriesPipelineDto>.Success(pipeline.ToDto(cmd.SeriesId, _aiSettings));
    }
}
