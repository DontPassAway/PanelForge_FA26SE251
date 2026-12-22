using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Assignments.Common;
using PanelForge.Application.Features.Panels.Models;
using PanelForge.Application.Features.Panels.Services;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;
using PanelForge.Application.Features.Panels.Common;

namespace PanelForge.Application.Features.Panels.Commands.ReplacePageLayout;

public sealed record ReplacePageLayoutCommand(
    Guid PageId,
    Guid UserId,
    IReadOnlyList<CreatePanelRequest> Panels) : IRequest<Result<PageLayoutDto>>, ITransactionalCommand;

public sealed class ReplacePageLayoutCommandHandler : IRequestHandler<ReplacePageLayoutCommand, Result<PageLayoutDto>>
{
    private readonly IPanelForgeDbContext _db;
    private readonly IPageRepository _pages;
    private readonly PageLayoutReplacer _replacer;

    public ReplacePageLayoutCommandHandler(IPanelForgeDbContext db, IPageRepository pages, PageLayoutReplacer replacer)
    {
        _db = db;
        _pages = pages;
        _replacer = replacer;
    }

    public async Task<Result<PageLayoutDto>> Handle(ReplacePageLayoutCommand command, CancellationToken ct)
    {
        var target = await _db.Pages.Where(p => p.Id == command.PageId)
            .Select(p => new { p.ChapterId, p.Chapter.Status })
            .FirstOrDefaultAsync(ct);
        if (target is null)
            return Result<PageLayoutDto>.Failure($"Page {command.PageId} không tồn tại.", ResultErrorCodes.NotFound);
        if (await ScriptLayoutLock.PreProductionDeniedAsync(_db, target.ChapterId, command.UserId, ct) is { } preProduction)
            return Result<PageLayoutDto>.Failure(preProduction.Message, preProduction.Code);
        if (target.Status != ChapterStatus.InProduction)
            return Result<PageLayoutDto>.Failure("Chương không còn ở trạng thái sản xuất, không dựng lại bố cục được (BR-12).", ResultErrorCodes.Conflict);
        if (await WorkScopeGuard.DenyAsync(_db, command.UserId, command.PageId, null, ct, layout: true) is { } outOfScope)
            return Result<PageLayoutDto>.Failure(outOfScope.Message, outOfScope.Code);
        if (command.Panels.Count == 0)
            return Result<PageLayoutDto>.Failure("Bố cục phải có ít nhất một Panel.", ResultErrorCodes.Validation);

        var page = await _pages.GetAsync(command.PageId, ct);
        if (page is null)
            return Result<PageLayoutDto>.Failure($"Page {command.PageId} không tồn tại.", ResultErrorCodes.NotFound);

        // Thứ tự đọc do PageLayoutReplacer tính theo vị trí khung và hướng của Series (ART-01)
        var panels = command.Panels.Select((item, index) =>
        {
            var number = item.PanelNumber is > 0 ? item.PanelNumber.Value : index + 1;
            var panel = Panel.Create(command.PageId, number, index + 1, item.BoundingBox ?? "{}", direction: item.Direction);
            panel.CreatedBy = command.UserId.ToString();
            return panel;
        }).ToList();

        if (panels.Select(p => p.PanelNumber).Distinct().Count() != panels.Count)
            return Result<PageLayoutDto>.Failure("PanelNumber không được trùng nhau.", ResultErrorCodes.Validation);
        if (await ScriptLayoutLock.PanelSetMismatchAsync(_db, command.PageId, panels.Select(p => p.PanelNumber), ct) is { } mismatch)
            return Result<PageLayoutDto>.Failure(mismatch.Message, mismatch.Code);

        var replacement = await _replacer.ReplaceAsync(page, panels, command.UserId, ct);
        return Result<PageLayoutDto>.Success(new PageLayoutDto(
            replacement.Panels.OrderBy(p => p.ReadingOrder).Select(p => new PanelDto(
                p.Id, p.PageId, p.PanelNumber, p.BoundingBox, p.ReadingOrder, p.CurrentStageId,
                p.CreatedAt, p.UpdatedAt, p.CreatedBy, p.Version, p.Direction)).ToList(),
            replacement.UnassignedArtworkCount));
    }
}
