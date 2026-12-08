using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.AiConfig.Common;

namespace PanelForge.Application.Features.AiConfig.Commands.DeleteAiProviderCredential;

/// <summary>Xoá mềm API AI. Còn nằm trong tuyến Chữ/Ảnh/Dịch thì từ chối (plan 24): đổi tuyến trước.</summary>
public sealed record DeleteAiProviderCredentialCommand(Guid Id) : IRequest<Result<bool>>;

public sealed class DeleteAiProviderCredentialCommandHandler(IPanelForgeDbContext db)
    : IRequestHandler<DeleteAiProviderCredentialCommand, Result<bool>>
{
    public async Task<Result<bool>> Handle(DeleteAiProviderCredentialCommand command, CancellationToken ct)
    {
        var credential = await db.AiProviderCredentials.FirstOrDefaultAsync(c => c.Id == command.Id, ct);
        if (credential is null)
            return Result<bool>.Failure("Không tìm thấy API AI này.", ResultErrorCodes.NotFound);

        var uses = await AiRoutes.UsesOfAsync(db, command.Id, ct);
        if (uses.Count > 0)
            return Result<bool>.Failure($"API này đang nằm trong tuyến {AiRoutes.Describe(uses)}. Đổi tuyến trước khi xoá.",
                ResultErrorCodes.Conflict);

        db.AiProviderCredentials.Remove(credential); // SaveChanges chuyển thành soft-delete
        await db.SaveChangesAsync(ct);
        return Result<bool>.Success(true);
    }
}
