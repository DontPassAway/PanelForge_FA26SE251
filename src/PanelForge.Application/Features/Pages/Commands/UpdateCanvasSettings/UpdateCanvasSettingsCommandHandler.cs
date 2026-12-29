using PanelForge.Application.Features.Assignments.Common;
using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Features.Chapters.Common;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Pages.Commands.UpdateCanvasSettings;

public sealed class UpdateCanvasSettingsCommandHandler
    : IRequestHandler<UpdateCanvasSettingsCommand, Result<bool>>
{
    private readonly IPageRepository _pageRepository;
    private readonly IPanelForgeDbContext _dbContext;
    private readonly IUnitOfWork _unitOfWork;

    public UpdateCanvasSettingsCommandHandler(
        IPageRepository pageRepository,
        IPanelForgeDbContext dbContext,
        IUnitOfWork unitOfWork)
    {
        _pageRepository = pageRepository;
        _dbContext = dbContext;
        _unitOfWork = unitOfWork;
    }

    // Marten (event) + EF Core (read model) ghi trong cùng một transaction
    public Task<Result<bool>> Handle(
        UpdateCanvasSettingsCommand command,
        CancellationToken cancellationToken)
        => _unitOfWork.ExecuteInTransactionAsync(ct => UpdateAsync(command, ct), cancellationToken);

    private async Task<Result<bool>> UpdateAsync(
        UpdateCanvasSettingsCommand command,
        CancellationToken cancellationToken)
    {
        // 1. Nạp Page từ Marten Event Store
        var page = await _pageRepository.GetAsync(command.PageId, cancellationToken);
        if (page is null)
            return Result<bool>.Failure("Trang này không tồn tại hoặc đã bị xoá.");
        if (await ChapterEditGuard.ReadOnlyReasonAsync(_dbContext, page.ChapterId, cancellationToken) is { } readOnly)
            return Result<bool>.Failure(readOnly, ResultErrorCodes.ChapterReadOnly);
        if (await WorkScopeGuard.AwaitingReviewAsync(_dbContext, page.ChapterId, page.Id, cancellationToken) is { } pending)
            return Result<bool>.Failure(pending.Message, pending.Code);

        if (!Enum.TryParse<LayoutFormat>(command.LayoutFormat, ignoreCase: true, out var layoutFormat))
        {
            return Result<bool>.Failure($"LayoutFormat '{command.LayoutFormat}' không hợp lệ.");
        }

        // 2. Domain method: Validate và raise PageCanvasUpdatedEvent
        try
        {
            page.UpdateCanvasSettings(command.WidthPx, command.HeightPx, command.Dpi, layoutFormat);
        }
        catch (ArgumentOutOfRangeException ex)
        {
            return Result<bool>.Failure(ex.Message);
        }

        // 3. Write Model: Lưu event vào Marten Event Store
        await _pageRepository.SaveAsync(page, cancellationToken);

        // 4. Read Model: Đồng bộ bảng pages trong EF Core
        var efPage = await _dbContext.Pages
            .FirstOrDefaultAsync(p => p.Id == command.PageId, cancellationToken);

        if (efPage is not null)
        {
            efPage.UpdateCanvasSettings(command.WidthPx, command.HeightPx, command.Dpi, layoutFormat);
            await _dbContext.SaveChangesAsync(cancellationToken);
        }

        return Result<bool>.Success(true);
    }
}
