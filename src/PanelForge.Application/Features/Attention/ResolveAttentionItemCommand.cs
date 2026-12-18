using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Domain.Entities.Audit;
using PanelForge.Domain.Entities.Workflow;

namespace PanelForge.Application.Features.Attention;

public sealed record ResolveAttentionItemCommand(Guid ItemId, Guid UserId, string Resolution) : IRequest;

public sealed class ResolveAttentionItemCommandHandler(IPanelForgeDbContext db, IWorkspaceAuthorizationService authorization)
    : IRequestHandler<ResolveAttentionItemCommand>
{
    public async Task Handle(ResolveAttentionItemCommand command, CancellationToken ct)
    {
        var item = await db.AttentionItems.SingleOrDefaultAsync(i => i.Id == command.ItemId, ct)
            ?? throw new KeyNotFoundException("Attention item not found.");
        if (!await authorization.IsOwnerOrProducerAsync(command.UserId, item.WorkspaceId, ct))
            throw new UnauthorizedAccessException("Only a workspace producer or owner can resolve this item.");
        item.Resolve(command.UserId, command.Resolution, DateTime.UtcNow);
        db.AuditLogs.Add(AuditLog.Create("RESOLVE_ATTENTION_ITEM", nameof(AttentionItem), item.Id.ToString(),
            item.WorkspaceId, command.UserId, details: item.Resolution));
        await db.SaveChangesAsync(ct);
    }
}