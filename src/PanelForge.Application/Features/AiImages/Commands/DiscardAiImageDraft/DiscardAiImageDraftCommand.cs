using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiAgents.Common;
using PanelForge.Application.Features.AiImages.Common;
using PanelForge.Application.Features.AiImages.Models;
using PanelForge.Domain.Entities.Ai;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.AiImages.Commands.DiscardAiImageDraft;

/// <summary>
/// "Bỏ" nháp chờ duyệt hoặc huỷ job còn trong hàng đợi. Người tạo nháp, Producer, hoặc Artist đang giữ ô (trừ nháp Model Sheet).
/// Bản ghi giữ lại với trạng thái Discarded (truy vết ai bỏ, lúc nào); huỷ lúc Queued thì tắt CountsTowardTryLimit.
/// </summary>
public sealed record DiscardAiImageDraftCommand(Guid SeriesId, Guid DraftId, Guid UserId) : IRequest<Result<AiImageDraftDto>>;

public sealed class DiscardAiImageDraftCommandHandler : IRequestHandler<DiscardAiImageDraftCommand, Result<AiImageDraftDto>>
{
    private readonly IPanelForgeDbContext _db;
    private readonly IWorkspaceAuthorizationService _auth;

    public DiscardAiImageDraftCommandHandler(IPanelForgeDbContext db, IWorkspaceAuthorizationService auth)
    {
        _db = db;
        _auth = auth;
    }

    public async Task<Result<AiImageDraftDto>> Handle(DiscardAiImageDraftCommand cmd, CancellationToken ct)
    {
        var draft = await _db.AiImageDrafts.FirstOrDefaultAsync(d => d.Id == cmd.DraftId && d.SeriesId == cmd.SeriesId, ct);
        if (draft is null) return AiRunHelpers.Fail<AiImageDraftDto>("Nháp ảnh AI không tồn tại trong Series này.", ResultErrorCodes.NotFound);
        var allowed = draft.RequestedByUserId == cmd.UserId
            || await _auth.HasWorkspaceRoleAsync(cmd.UserId, draft.WorkspaceId, [WorkspaceRole.Producer], ct)
            || (draft.Kind != AiImageDraftKind.Bible && await IsCurrentCellArtistAsync(draft, cmd.UserId, ct));
        if (!allowed)
            return AiRunHelpers.Fail<AiImageDraftDto>("Chỉ người tạo nháp, Producer hoặc Artist đang giữ ô mới bỏ được nháp.", ResultErrorCodes.Forbidden);
        if (draft.Status is not (AiImageDraftStatus.Ready or AiImageDraftStatus.Queued or AiImageDraftStatus.Failed))
            return AiRunHelpers.Fail<AiImageDraftDto>($"Nháp đang ở trạng thái {draft.Status}, không bỏ được.", ResultErrorCodes.Conflict);

        draft.Discard(cmd.UserId);
        draft.UpdatedBy = cmd.UserId.ToString();
        try { await _db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException)
        {
            return AiRunHelpers.Fail<AiImageDraftDto>("Nháp vừa được worker nhận chạy. Chờ xong rồi bỏ.", ResultErrorCodes.Conflict);
        }
        return Result<AiImageDraftDto>.Success(AiImageDraftDto.From(draft));
    }

    private async Task<bool> IsCurrentCellArtistAsync(AiImageDraft draft, Guid userId, CancellationToken ct)
    {
        var stageId = draft.PipelineStageId ?? (draft.Kind == AiImageDraftKind.Panel && draft.Purpose == AiImageDraftPurpose.Reference
            ? (await AiImageDraftRules.EditorTargetStageAsync(_db, draft.SeriesId, ct))?.Id : null);
        if (draft.ChapterId is not { } chapterId || draft.PageId is not { } pageId || stageId is not { } sid) return false;
        var target = await AiPageDraftRules.TargetAsync(_db, chapterId, pageId, sid, ct);
        if (target is null || target.Series.Id != draft.SeriesId) return false;
        return await AiPageDraftRules.AssignmentAsync(_db, _auth, target.Chapter, draft.WorkspaceId, sid, pageId, userId,
            AiPageDraftRules.UseStates, ct) is null;
    }
}
