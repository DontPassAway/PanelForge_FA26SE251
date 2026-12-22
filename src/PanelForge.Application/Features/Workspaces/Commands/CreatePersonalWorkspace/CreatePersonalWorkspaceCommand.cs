using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Workspaces.Models;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Workspaces.Commands.CreatePersonalWorkspace;

/// <summary>
/// POST /api/workspaces/personal — "Viết riêng" (spec V3 §15.1 bước 1, COL-01). Không cần CanCreateStudio, mỗi người tối đa một (409).
/// Người tạo là thành viên vai Writer, không phải Producer, nên không mở được Gate 1. Admin không tạo được (BR-07).
/// </summary>
public sealed record CreatePersonalWorkspaceCommand(Guid OwnerId, string? Name = null) : IRequest<Result<WorkspaceDto>>;

public sealed class CreatePersonalWorkspaceCommandHandler(IPanelForgeDbContext db)
    : IRequestHandler<CreatePersonalWorkspaceCommand, Result<WorkspaceDto>>
{
    public async Task<Result<WorkspaceDto>> Handle(CreatePersonalWorkspaceCommand command, CancellationToken ct)
    {
        var owner = await db.Users.FirstOrDefaultAsync(u => u.Id == command.OwnerId, ct);
        if (owner is null || !owner.IsActive)
            return Result<WorkspaceDto>.Failure("Người dùng không tồn tại hoặc đã bị vô hiệu hóa.", ResultErrorCodes.Unauthorized);
        if (owner.Role == SystemRole.Admin)
            return Result<WorkspaceDto>.Failure("Administrator không được phép tạo không gian viết riêng (BR-07).", ResultErrorCodes.Unauthorized);

        if (await db.StudioWorkspaces.AnyAsync(w => w.OwnerId == owner.Id && w.Kind == WorkspaceKind.Personal, ct))
            return Result<WorkspaceDto>.Failure("Bạn đã có không gian viết riêng.", ResultErrorCodes.PersonalWorkspaceExists);

        StudioWorkspace workspace;
        try
        {
            workspace = StudioWorkspace.CreatePersonal(string.IsNullOrWhiteSpace(command.Name) ? owner.FullName : command.Name, owner.Id);
        }
        catch (ArgumentException ex)
        {
            return Result<WorkspaceDto>.Failure(ex.Message, ResultErrorCodes.Validation);
        }

        db.StudioWorkspaces.Add(workspace);
        db.WorkspaceMembers.Add(WorkspaceMember.Create(workspace.Id, owner.Id, WorkspaceRole.Writer));
        await db.SaveChangesAsync(ct);

        return Result<WorkspaceDto>.Success(new WorkspaceDto(
            Id: workspace.Id,
            Name: workspace.Name,
            OwnerId: owner.Id,
            OwnerName: owner.FullName,
            OwnerEmail: owner.Email,
            StorageQuotaBytes: workspace.StorageQuotaBytes,
            UsedStorageBytes: workspace.UsedStorageBytes,
            CreatedAt: workspace.CreatedAt,
            IsOwner: true,
            CurrentUserRole: WorkspaceRole.Writer,
            MemberCount: 1,
            Kind: workspace.Kind));
    }
}
