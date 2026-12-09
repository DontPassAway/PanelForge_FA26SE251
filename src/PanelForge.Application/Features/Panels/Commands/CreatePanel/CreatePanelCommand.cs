using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Features.Chapters.Common;
using PanelForge.Application.Features.Panels.Models;
using PanelForge.Application.Common.Interfaces.Persistence;
using DomainPanel = PanelForge.Domain.Entities.Content.Panel;
using PanelForge.Application.Features.Assignments.Common;
using PanelForge.Application.Features.ScriptLines.Common;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Domain.Enums;
using PanelForge.Application.Features.Panels.Common;

namespace PanelForge.Application.Features.Panels.Commands.CreatePanel;

public sealed record CreatePanelCommand(
    Guid PageId,
    Guid UserId,
    int? PanelNumber = null,
    int? ReadingOrder = null,
    string? BoundingBox = null,
    string? Direction = null
) : IRequest<Result<PanelDto>>;

public sealed class CreatePanelCommandHandler : IRequestHandler<CreatePanelCommand, Result<PanelDto>>
{
    private readonly IPanelForgeDbContext _dbContext;
    private readonly IWorkspaceAuthorizationService _auth;

    public CreatePanelCommandHandler(IPanelForgeDbContext dbContext, IWorkspaceAuthorizationService auth)
    {
        _dbContext = dbContext;
        _auth = auth;
    }

    public async Task<Result<PanelDto>> Handle(CreatePanelCommand command, CancellationToken cancellationToken)
    {
        // 1. Kiểm tra Page có tồn tại không
        var chapterInfo = await _dbContext.Pages
            .Where(p => p.Id == command.PageId)
            .Select(p => new { ChapterId = (Guid?)p.ChapterId })
            .FirstOrDefaultAsync(cancellationToken);

        if (chapterInfo?.ChapterId is null)
            return Result<PanelDto>.Failure($"Page {command.PageId} không tồn tại.");

        var chapterId = chapterInfo.ChapterId.Value;
        if (await ChapterEditGuard.ReadOnlyReasonForPageAsync(_dbContext, command.PageId, cancellationToken) is { } readOnly)
            return Result<PanelDto>.Failure(readOnly, ResultErrorCodes.ChapterReadOnly);
        if (await ScriptLayoutLock.StructureDeniedAsync(_dbContext, chapterId, command.UserId, cancellationToken, _auth) is { } locked)
            return Result<PanelDto>.Failure(locked.Message, locked.Code);
        // Chỉ người giữ việc đang làm của phần này mới ghi (không đè phần đã chuyển giao cho người khác)
        if (await WorkScopeGuard.DenyAsync(_dbContext, command.UserId, command.PageId, null, cancellationToken, layout: true) is { } outOfScope)
            return Result<PanelDto>.Failure(outOfScope.Message, outOfScope.Code);
        if (await ScriptLineRules.WriterStructureBlockedReasonAsync(_dbContext, _auth, command.UserId, chapterId, cancellationToken) is { } writerBlock)
            return Result<PanelDto>.Failure(writerBlock.Error, writerBlock.Code);

        // 2. Tính số Panel và ReadingOrder tự động nếu chưa truyền vào
        int panelNumber;
        if (command.PanelNumber.HasValue && command.PanelNumber.Value > 0)
        {
            panelNumber = command.PanelNumber.Value;
        }
        else
        {
            var maxNum = await _dbContext.Panels
                .Where(p => p.PageId == command.PageId)
                .MaxAsync(p => (int?)p.PanelNumber, cancellationToken);
            panelNumber = (maxNum ?? 0) + 1;
        }

        int readingOrder;
        if (command.ReadingOrder.HasValue && command.ReadingOrder.Value > 0)
        {
            readingOrder = command.ReadingOrder.Value;
        }
        else
        {
            var maxOrder = await _dbContext.Panels
                .Where(p => p.PageId == command.PageId)
                .MaxAsync(p => (int?)p.ReadingOrder, cancellationToken);
            readingOrder = (maxOrder ?? 0) + 1;
        }

        // 3. Khởi tạo Panel
        DomainPanel panel;
        try
        {
            panel = DomainPanel.Create(
                pageId: command.PageId,
                panelNumber: panelNumber,
                readingOrder: readingOrder,
                boundingBox: command.BoundingBox ?? "{}",
                direction: command.Direction
            );
            panel.CreatedBy = command.UserId.ToString();
        }
        catch (ArgumentOutOfRangeException ex)
        {
            return Result<PanelDto>.Failure(ex.Message);
        }

        _dbContext.Panels.Add(panel);
        await _dbContext.SaveChangesAsync(cancellationToken);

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
            SceneId: panel.SceneId,
            Version: panel.Version,
            Direction: panel.Direction
        ));
    }
}
