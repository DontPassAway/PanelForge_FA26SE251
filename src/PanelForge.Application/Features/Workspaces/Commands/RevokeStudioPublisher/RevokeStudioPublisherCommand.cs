using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Domain.Entities.Audit;

namespace PanelForge.Application.Features.Workspaces.Commands.RevokeStudioPublisher;

/// <summary>
/// IMP-0.4: Producer/Owner thu hồi quyền phát hành của một Publisher. Dòng cấp quyền được giữ lại kèm thời điểm thu hồi.
/// Ấn bản đã phát hành không bị ảnh hưởng; Publisher chỉ mất quyền thao tác và xem hàng đợi của Studio.
/// </summary>
public sealed record RevokeStudioPublisherCommand(Guid WorkspaceId, Guid PublisherUserId, Guid ActorId)
    : IRequest<Result<Unit>>;

public sealed class RevokeStudioPublisherCommandHandler : IRequestHandler<RevokeStudioPublisherCommand, Result<Unit>>
{
    private readonly IPanelForgeDbContext _db;

    public RevokeStudioPublisherCommandHandler(IPanelForgeDbContext db) => _db = db;

    public async Task<Result<Unit>> Handle(RevokeStudioPublisherCommand command, CancellationToken ct)
    {
        var grant = await _db.StudioPublisherGrants.FirstOrDefaultAsync(
            g => g.WorkspaceId == command.WorkspaceId && g.PublisherUserId == command.PublisherUserId && g.RevokedAt == null, ct);
        if (grant is null)
            return Result<Unit>.Failure("Publisher này chưa được Studio cấp quyền phát hành.", ResultErrorCodes.NotFound);

        grant.Revoke(command.ActorId);

        var emails = await _db.Users.AsNoTracking()
            .Where(u => u.Id == command.ActorId || u.Id == command.PublisherUserId)
            .Select(u => new { u.Id, u.Email })
            .ToDictionaryAsync(u => u.Id, u => u.Email, ct);
        _db.AuditLogs.Add(AuditLog.Create(
            action: "REVOKE_PUBLISHER",
            entityName: "StudioPublisherGrant",
            entityId: command.PublisherUserId.ToString(),
            workspaceId: command.WorkspaceId,
            userId: command.ActorId,
            userEmail: emails.GetValueOrDefault(command.ActorId),
            details: $"Thu hồi quyền phát hành của Studio với Publisher {emails.GetValueOrDefault(command.PublisherUserId)}."));

        await _db.SaveChangesAsync(ct);
        return Result<Unit>.Success(Unit.Value);
    }
}
