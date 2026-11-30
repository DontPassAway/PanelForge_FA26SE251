using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Assignments.Common;
using PanelForge.Application.Features.Assignments.Models;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Assignments.Commands.KeepChangeRequest;

/// <summary>Bác bỏ phản đối, giữ nguyên yêu cầu sửa (CR vẫn Open, lý do bắt buộc, chỉ người tạo hoặc Producer của Series).</summary>
public sealed record KeepChangeRequestCommand(Guid ChapterId, Guid ChangeRequestId, Guid UserId, string? Reason)
    : IRequest<Result<ChangeRequestDto>>;

public sealed class KeepChangeRequestCommandHandler : IRequestHandler<KeepChangeRequestCommand, Result<ChangeRequestDto>>
{
    private readonly IPanelForgeDbContext _db;

    public KeepChangeRequestCommandHandler(IPanelForgeDbContext db) => _db = db;

    public async Task<Result<ChangeRequestDto>> Handle(KeepChangeRequestCommand cmd, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(cmd.Reason))
            return Result<ChangeRequestDto>.Failure("Lý do giữ yêu cầu không được để trống.", ResultErrorCodes.Validation);

        var loaded = await ChangeRequestRules.LoadAsync(_db, cmd.ChapterId, cmd.ChangeRequestId, ct);
        if (!loaded.IsSuccess)
            return Result<ChangeRequestDto>.Failure(loaded.ErrorMessage!, loaded.ErrorCode);

        var cr = loaded.Value!;
        var isCreator = cr.CreatedByUserId == cmd.UserId;
        var isProducer = false;
        if (!isCreator)
        {
            var seriesId = await _db.Chapters.AsNoTracking()
                .Where(c => c.Id == cmd.ChapterId)
                .Select(c => (Guid?)c.SeriesId)
                .FirstOrDefaultAsync(ct);

            if (seriesId.HasValue)
            {
                if (_db.SeriesMembers is not null)
                {
                    isProducer = await _db.SeriesMembers.AsNoTracking()
                        .AnyAsync(sm => sm.SeriesId == seriesId.Value && sm.UserId == cmd.UserId && sm.Role == WorkspaceRole.Producer && !sm.IsDeleted, ct);
                }

                if (!isProducer && _db.Series is not null && _db.WorkspaceMembers is not null)
                {
                    var wsId = await _db.Series.AsNoTracking()
                        .Where(s => s.Id == seriesId.Value)
                        .Select(s => (Guid?)s.WorkspaceId)
                        .FirstOrDefaultAsync(ct);
                    if (wsId.HasValue)
                    {
                        isProducer = await _db.WorkspaceMembers.AsNoTracking()
                            .AnyAsync(m => m.WorkspaceId == wsId.Value && m.UserId == cmd.UserId && m.Role == WorkspaceRole.Producer && m.Status == WorkspaceMemberStatus.Active, ct);
                    }
                }
            }
        }

        if (!isCreator && !isProducer)
        {
            return Result<ChangeRequestDto>.Failure("Chỉ người tạo yêu cầu sửa hoặc Producer của Series mới có quyền giữ yêu cầu.", ResultErrorCodes.Forbidden);
        }

        if (cr.Status != ChangeRequestStatus.Open)
            return Result<ChangeRequestDto>.Failure($"Chỉ có thể giữ yêu cầu khi yêu cầu sửa đang mở (Open), hiện là {cr.Status}.", ResultErrorCodes.Conflict);

        if (cr.ObjectedAt is null && string.IsNullOrWhiteSpace(cr.ObjectionReason))
            return Result<ChangeRequestDto>.Failure("Chỉ có thể giữ yêu cầu khi yêu cầu sửa đang bị phản đối.", ResultErrorCodes.Conflict);

        try
        {
            cr.KeepAfterObjection(cmd.UserId, cmd.Reason);
        }
        catch (InvalidOperationException ex)
        {
            return Result<ChangeRequestDto>.Failure(ex.Message, ResultErrorCodes.Conflict);
        }
        catch (ArgumentException ex)
        {
            return Result<ChangeRequestDto>.Failure(ex.Message, ResultErrorCodes.Validation);
        }

        cr.UpdatedBy = cmd.UserId.ToString();

        if (cr.ResponsibleUserId != cmd.UserId && cr.ResponsibleUserId != Guid.Empty && _db.Notifications is not null)
        {
            _db.Notifications.Add(Notification.Create(
                cr.ResponsibleUserId,
                NotificationType.ChangeRequestReopened,
                "Giữ yêu cầu sửa",
                $"Yêu cầu sửa đã được giữ nguyên: {cmd.Reason.Trim()}",
                cr.WorkItemId,
                cmd.ChapterId));
        }

        await _db.SaveChangesAsync(ct);
        return Result<ChangeRequestDto>.Success(ChangeRequestDto.From(cr));
    }
}
