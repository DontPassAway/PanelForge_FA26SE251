using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Domain.Entities.Audit;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Workspaces.Commands.GrantStudioPublisher;

/// <summary>IMP-0.4: Producer/Owner cấp quyền phát hành mọi Series của Studio cho một tài khoản Publisher.</summary>
public sealed record GrantStudioPublisherCommand(Guid WorkspaceId, Guid PublisherUserId, Guid ActorId)
    : IRequest<Result<Unit>>;

public sealed class GrantStudioPublisherCommandHandler : IRequestHandler<GrantStudioPublisherCommand, Result<Unit>>
{
    private readonly IPanelForgeDbContext _db;

    public GrantStudioPublisherCommandHandler(IPanelForgeDbContext db) => _db = db;

    public async Task<Result<Unit>> Handle(GrantStudioPublisherCommand command, CancellationToken ct)
    {
        var publisher = await _db.Users.AsNoTracking()
            .Where(u => u.Id == command.PublisherUserId)
            .Select(u => new { u.Email, u.Role, u.IsActive })
            .FirstOrDefaultAsync(ct);
        if (publisher is null)
            return Result<Unit>.Failure("Không tìm thấy tài khoản Publisher.", ResultErrorCodes.NotFound);
        if (publisher.Role != SystemRole.Publisher || !publisher.IsActive)
            return Result<Unit>.Failure("Chỉ cấp quyền phát hành cho tài khoản Publisher đang hoạt động.");

        var alreadyGranted = await _db.StudioPublisherGrants.AnyAsync(
            g => g.WorkspaceId == command.WorkspaceId && g.PublisherUserId == command.PublisherUserId && g.RevokedAt == null, ct);
        if (alreadyGranted)
            return Result<Unit>.Failure("Publisher này đã được Studio cấp quyền phát hành.", ResultErrorCodes.Conflict);

        _db.StudioPublisherGrants.Add(StudioPublisherGrant.Grant(command.WorkspaceId, command.PublisherUserId, command.ActorId));

        var actorEmail = await _db.Users.AsNoTracking()
            .Where(u => u.Id == command.ActorId).Select(u => u.Email).FirstOrDefaultAsync(ct);
        _db.AuditLogs.Add(AuditLog.Create(
            action: "GRANT_PUBLISHER",
            entityName: "StudioPublisherGrant",
            entityId: command.PublisherUserId.ToString(),
            workspaceId: command.WorkspaceId,
            userId: command.ActorId,
            userEmail: actorEmail,
            details: $"Cấp quyền phát hành của Studio cho Publisher {publisher.Email}."));

        await _db.SaveChangesAsync(ct);
        return Result<Unit>.Success(Unit.Value);
    }
}
