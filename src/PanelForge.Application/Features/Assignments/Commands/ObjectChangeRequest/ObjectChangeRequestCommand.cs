using MediatR;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Assignments.Common;
using PanelForge.Application.Features.Assignments.Models;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Assignments.Commands.ObjectChangeRequest;

/// <summary>BR-39: Người chịu trách nhiệm phản đối yêu cầu sửa (CR vẫn Open, ghi ObjectionReason, thông báo cho người tạo CR).</summary>
public sealed record ObjectChangeRequestCommand(Guid ChapterId, Guid ChangeRequestId, Guid UserId, string Reason)
    : IRequest<Result<ChangeRequestDto>>;

public sealed class ObjectChangeRequestCommandHandler : IRequestHandler<ObjectChangeRequestCommand, Result<ChangeRequestDto>>
{
    private readonly IPanelForgeDbContext _db;

    public ObjectChangeRequestCommandHandler(IPanelForgeDbContext db) => _db = db;

    public async Task<Result<ChangeRequestDto>> Handle(ObjectChangeRequestCommand cmd, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(cmd.Reason))
            return Result<ChangeRequestDto>.Failure("Lý do phản đối không được để trống.", ResultErrorCodes.Validation);

        var loaded = await ChangeRequestRules.LoadAsync(_db, cmd.ChapterId, cmd.ChangeRequestId, ct);
        if (!loaded.IsSuccess)
            return Result<ChangeRequestDto>.Failure(loaded.ErrorMessage!, loaded.ErrorCode);

        var cr = loaded.Value!;
        if (cr.ResponsibleUserId != cmd.UserId)
            return Result<ChangeRequestDto>.Failure("Chỉ người chịu trách nhiệm mới có quyền phản đối yêu cầu sửa.", ResultErrorCodes.Forbidden);

        if (cr.Status != ChangeRequestStatus.Open)
            return Result<ChangeRequestDto>.Failure($"Chỉ phản đối được khi yêu cầu sửa đang mở (Open), hiện là {cr.Status}.", ResultErrorCodes.Conflict);

        try
        {
            cr.Object(cmd.UserId, cmd.Reason);
        }
        catch (InvalidOperationException ex)
        {
            return Result<ChangeRequestDto>.Failure(ex.Message, ResultErrorCodes.Conflict);
        }

        cr.UpdatedBy = cmd.UserId.ToString();

        if (cr.CreatedByUserId != cmd.UserId && cr.CreatedByUserId != Guid.Empty && _db.Notifications is not null)
        {
            _db.Notifications.Add(Notification.Create(
                cr.CreatedByUserId,
                NotificationType.ChangeRequestObjected,
                "Phản đối yêu cầu sửa",
                $"Người làm đã phản đối yêu cầu sửa: {cmd.Reason.Trim()}",
                chapterId: cmd.ChapterId));
        }

        await _db.SaveChangesAsync(ct);
        return Result<ChangeRequestDto>.Success(ChangeRequestDto.From(cr));
    }
}
