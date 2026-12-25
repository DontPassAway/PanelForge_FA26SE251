using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Features.Assignments.Common;
using PanelForge.Application.Features.Chapters.Common;
using PanelForge.Application.Features.Panels.Models;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Domain.Enums;
using PanelForge.Domain.Services;
using PanelForge.Application.Features.Panels.Common;

namespace PanelForge.Application.Features.Panels.Commands.UpdatePanelCoordinates;

public sealed record UpdatePanelCoordinatesCommand(
    Guid PanelId,
    Guid UserId,
    string BoundingBox,
    int? ExpectedVersion = null   // BR-11: version client đã thấy; null = không kiểm
) : IRequest<Result<PanelDto>>, ITransactionalCommand;

public sealed class UpdatePanelCoordinatesCommandHandler : IRequestHandler<UpdatePanelCoordinatesCommand, Result<PanelDto>>
{
    private readonly IPanelForgeDbContext _dbContext;

    public UpdatePanelCoordinatesCommandHandler(IPanelForgeDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task<Result<PanelDto>> Handle(UpdatePanelCoordinatesCommand command, CancellationToken cancellationToken)
    {
        var panel = await _dbContext.Panels
            .FirstOrDefaultAsync(p => p.Id == command.PanelId, cancellationToken);

        if (panel == null)
            return Result<PanelDto>.Failure($"Panel {command.PanelId} không tồn tại.");
        if (await ChapterEditGuard.ReadOnlyReasonForPageAsync(_dbContext, panel.PageId, cancellationToken) is { } readOnly)
            return Result<PanelDto>.Failure(readOnly, ResultErrorCodes.ChapterReadOnly);
        var chapterId = await _dbContext.Pages.AsNoTracking().Where(p => p.Id == panel.PageId).Select(p => p.ChapterId).FirstOrDefaultAsync(cancellationToken);
        // Chỉ người giữ việc đang làm của phần này mới ghi (không đè phần đã chuyển giao cho người khác)
        if (await WorkScopeGuard.DenyAsync(_dbContext, command.UserId, panel.PageId, panel.Id, cancellationToken, layout: true) is { } outOfScope)
            return Result<PanelDto>.Failure(outOfScope.Message, outOfScope.Code);
        if (await ScriptLayoutLock.PreProductionDeniedAsync(_dbContext, chapterId, command.UserId, cancellationToken) is { } locked)
            return Result<PanelDto>.Failure(locked.Message, locked.Code);
        if (command.ExpectedVersion is { } expected && expected != panel.Version)
            return Result<PanelDto>.Failure(
                $"Panel đã được người khác sửa (version hiện tại {panel.Version}, bạn đang sửa bản {expected}). Tải lại rồi thử lại.",
                ResultErrorCodes.Conflict);

        var previousBox = panel.BoundingBox;
        try
        {
            panel.UpdateBoundingBox(command.BoundingBox);
            panel.UpdatedBy = command.UserId.ToString();
        }
        catch (ArgumentException ex)
        {
            return Result<PanelDto>.Failure(ex.Message);
        }

        await PageReadingOrder.RecomputeAsync(_dbContext, panel.PageId, cancellationToken);
        if (!PanelOverlap.SameGeometry(previousBox, panel.BoundingBox))
            await LayoutChangeImpact.FlagAsync(_dbContext, chapterId, panel.PageId, [panel.Id], command.UserId, cancellationToken);

        try
        {
            await _dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            // Hai người lưu gần như cùng lúc: Version là concurrency token nên bản lưu sau bị từ chối (BR-11)
            return Result<PanelDto>.Failure("Panel vừa được người khác sửa. Tải lại rồi thử lại.", ResultErrorCodes.Conflict);
        }

        return Result<PanelDto>.Success(new PanelDto(
            Id: panel.Id,
            PageId: panel.PageId,
            PanelNumber: panel.PanelNumber,
            BoundingBox: panel.BoundingBox,
            ReadingOrder: panel.ReadingOrder,
            CurrentStageId: panel.CurrentStageId,
            CreatedAt: panel.CreatedAt,
            UpdatedAt: panel.UpdatedAt,
            CreatedBy: panel.CreatedBy,
            Version: panel.Version,
            Direction: panel.Direction
        ));
    }
}
