using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common;
using PanelForge.Application.Features.Chapters.Common;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Assignments.Common;
using PanelForge.Domain.Entities.Content;

namespace PanelForge.Application.Features.CanvasElements.Commands.RemoveElement;

public sealed class RemoveElementCommandHandler
    : IRequestHandler<RemoveElementCommand, Result<bool>>
{
    private readonly IPageRepository _pageRepository;
    private readonly IPanelForgeDbContext _db;

    public RemoveElementCommandHandler(IPageRepository pageRepository, IPanelForgeDbContext db)
    {
        _pageRepository = pageRepository;
        _db = db;
    }

    public async Task<Result<bool>> Handle(
        RemoveElementCommand command,
        CancellationToken cancellationToken)
    {
        // 1. Load Page aggregate
        var page = await _pageRepository.GetAsync(command.PageId, cancellationToken);
        if (page is null)
            return Result<bool>.Failure($"Page {command.PageId} không tồn tại.");
        if (await ChapterEditGuard.ReadOnlyReasonAsync(_db, page.ChapterId, cancellationToken) is { } readOnly)
            return Result<bool>.Failure(readOnly, ResultErrorCodes.ChapterReadOnly);
        // Chỉ người giữ việc đang làm của phần này mới ghi (không đè phần đã chuyển giao cho người khác)
        if (await WorkScopeGuard.DenyReasonAsync(_db, command.RemovedByUserId, page.Id, page.Elements.TryGetValue(command.ElementId, out var scoped) ? scoped.PanelId : null, cancellationToken) is { } outOfScope)
            return Result<bool>.Failure(outOfScope, ResultErrorCodes.Forbidden);

        // 2. Domain method — validate element tồn tại và chưa bị xóa
        page.Elements.TryGetValue(command.ElementId, out var targetElement);
        var isText = targetElement is not null && Page.TextElementTypes.Contains(targetElement.ElementType);

        try
        {
            page.EnsureElementVersion(command.ElementId, command.ExpectedElementVersion);
            page.RemoveElement(
                elementId:       command.ElementId,
                reason:          command.Reason,
                removedByUserId: command.RemovedByUserId
            );
        }
        catch (InvalidOperationException ex)
        {
            return Result<bool>.Failure(ex.Message);
        }

        // 3. Chuẩn bị thay đổi EF trước nếu là element mang chữ
        if (isText)
        {
            await Chapters.Common.EditionSourceInvalidation.InvalidatePageAsync(
                _db, command.PageId, "Bóng thoại gốc đã bị xóa, cần cập nhật lại bản dịch.", cancellationToken);
        }

        // 4. Persist ElementRemovedEvent — thao tác APPEND duy nhất vào Marten
        try
        {
            await _pageRepository.SaveAsync(page, cancellationToken);
        }
        catch (ConcurrentPageUpdateException ex)
        {
            return Result<bool>.Failure(ex.Message);
        }

        // 5. Sau khi Marten thành công: lưu EF (retry 1 lần nếu gặp xung đột concurrency xmin)
        if (isText)
        {
            await Chapters.Common.EditionSourceInvalidation.SaveWithRetryAsync(
                _db, command.PageId, "Bóng thoại gốc đã bị xóa, cần cập nhật lại bản dịch.", cancellationToken);
        }

        return Result<bool>.Success(true);
    }
}
