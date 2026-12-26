using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Features.Chapters.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Assignments.Common;
using PanelForge.Application.Features.Panels.Common;

namespace PanelForge.Application.Features.Panels.Commands.DeletePanel;

public sealed record DeletePanelCommand(Guid PanelId, Guid UserId) : IRequest<Result<bool>>, ITransactionalCommand;

public sealed class DeletePanelCommandHandler : IRequestHandler<DeletePanelCommand, Result<bool>>
{
    private readonly IPanelForgeDbContext _dbContext;

    public DeletePanelCommandHandler(IPanelForgeDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task<Result<bool>> Handle(DeletePanelCommand command, CancellationToken cancellationToken)
    {
        var panel = await _dbContext.Panels
            .FirstOrDefaultAsync(p => p.Id == command.PanelId, cancellationToken);

        if (panel == null)
            return Result<bool>.Failure("Khung tranh này không tồn tại hoặc đã bị xoá.");
        if (await ChapterEditGuard.ReadOnlyReasonForPageAsync(_dbContext, panel.PageId, cancellationToken) is { } readOnly)
            return Result<bool>.Failure(readOnly, ResultErrorCodes.ChapterReadOnly);
        var chapterId = await _dbContext.Pages.AsNoTracking().Where(p => p.Id == panel.PageId).Select(p => p.ChapterId).FirstOrDefaultAsync(cancellationToken);
        // Chỉ người giữ việc đang làm của phần này mới ghi (không đè phần đã chuyển giao cho người khác)
        var outOfScope = await WorkScopeGuard.DenyAsync(_dbContext, command.UserId, panel.PageId, panel.Id, cancellationToken, layout: true);
        if (outOfScope?.Code == ResultErrorCodes.PageAwaitingReview)
            return Result<bool>.Failure(outOfScope.Message, outOfScope.Code);
        if (await ScriptLayoutLock.StructureDeniedAsync(_dbContext, chapterId, command.UserId, cancellationToken) is { } locked)
            return Result<bool>.Failure(locked.Message, locked.Code);
        if (outOfScope is not null)
            return Result<bool>.Failure(outOfScope.Message, outOfScope.Code);

        // Còn ô lưới đã bắt đầu trên trang chứa khung thì không xoá
        if (await AssignmentRules.DeleteBlockedReasonAsync(_dbContext, "panel", [command.PanelId], cancellationToken) is { } blocked)
            return Result<bool>.Failure(blocked, ResultErrorCodes.Conflict);

        panel.DeletedBy = command.UserId.ToString();

        // Xoá mềm không kích hoạt FK SetNull: tự nhả dòng kịch bản để dòng không trỏ vào khung đã xoá.
        var anchoredLines = await _dbContext.ScriptLines.Where(l => l.PanelId == panel.Id).ToListAsync(cancellationToken);
        foreach (var line in anchoredLines)
            line.AssignToPanel(null);

        // Xóa thông thường -> DbContext tự động đổi thành Soft-delete
        _dbContext.Panels.Remove(panel);
        await _dbContext.SaveChangesAsync(cancellationToken);

        return Result<bool>.Success(true);
    }
}
