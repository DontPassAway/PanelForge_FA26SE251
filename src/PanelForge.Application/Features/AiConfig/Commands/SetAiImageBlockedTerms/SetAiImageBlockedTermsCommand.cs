using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.AiImages.Common;

namespace PanelForge.Application.Features.AiConfig.Commands.SetAiImageBlockedTerms;

/// <summary>
/// Producer đặt lại toàn bộ danh sách từ cấm cho prompt sinh ảnh của Workspace (TASK-425.32): bỏ khoảng trắng, bỏ trùng không phân
/// biệt hoa thường. Workspace chưa có cấu hình AI thì 409 (AI chưa bật, chưa sinh ảnh được). Trả danh sách đã lưu.
/// </summary>
public sealed record SetAiImageBlockedTermsCommand(Guid WorkspaceId, IReadOnlyList<string>? Terms) : IRequest<Result<IReadOnlyList<string>>>;

public sealed class SetAiImageBlockedTermsCommandHandler(IPanelForgeDbContext db)
    : IRequestHandler<SetAiImageBlockedTermsCommand, Result<IReadOnlyList<string>>>
{
    public async Task<Result<IReadOnlyList<string>>> Handle(SetAiImageBlockedTermsCommand cmd, CancellationToken ct)
    {
        if (AiPromptBlocklist.Validate(cmd.Terms) is { } error)
            return Result<IReadOnlyList<string>>.Failure(error, ResultErrorCodes.Validation);
        var config = await db.WorkspaceAiConfigs.FirstOrDefaultAsync(c => c.WorkspaceId == cmd.WorkspaceId, ct);
        if (config is null)
            return Result<IReadOnlyList<string>>.Failure("Workspace chưa được cấu hình AI.", ResultErrorCodes.Conflict);

        config.SetImageBlockedTerms(cmd.Terms!);
        await db.SaveChangesAsync(ct);
        return Result<IReadOnlyList<string>>.Success(config.ImageBlockedTerms);
    }
}
