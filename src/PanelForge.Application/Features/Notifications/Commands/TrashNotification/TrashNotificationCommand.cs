using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;

namespace PanelForge.Application.Features.Notifications.Commands.TrashNotification;

/// <summary>Chuyển thông báo của chính người gọi vào thùng rác (Restore = false) hoặc khôi phục từ thùng rác (Restore = true).</summary>
public sealed record TrashNotificationCommand(Guid UserId, Guid NotificationId, bool Restore = false) : IRequest<Result<bool>>;

public sealed class TrashNotificationCommandHandler : IRequestHandler<TrashNotificationCommand, Result<bool>>
{
    private readonly IPanelForgeDbContext _db;

    public TrashNotificationCommandHandler(IPanelForgeDbContext db) => _db = db;

    public async Task<Result<bool>> Handle(TrashNotificationCommand cmd, CancellationToken ct)
    {
        // Thông báo trong thùng rác bị global filter ẩn; luôn lọc theo UserId để không chạm thông báo người khác.
        var n = await _db.Notifications.IgnoreQueryFilters()
            .FirstOrDefaultAsync(x => x.Id == cmd.NotificationId && x.UserId == cmd.UserId, ct);
        if (n is null)
            return Result<bool>.Failure($"Thông báo {cmd.NotificationId} không tồn tại.", ResultErrorCodes.NotFound);

        if (n.IsDeleted == !cmd.Restore) return Result<bool>.Success(false);
        if (cmd.Restore) n.Restore(); else n.MoveToTrash();
        await _db.SaveChangesAsync(ct);
        return Result<bool>.Success(true);
    }
}
