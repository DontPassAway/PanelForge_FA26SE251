using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiAgents.Common;
using PanelForge.Application.Features.AiImages.Common;
using PanelForge.Application.Features.AiImages.Models;

namespace PanelForge.Application.Features.AiImages.Queries.GetAiImageDraft;

/// <summary>Trạng thái một job nháp ảnh AI (client hỏi định kỳ cho tới khi Ready/Failed), kèm vị trí hàng đợi.</summary>
public sealed record GetAiImageDraftQuery(Guid SeriesId, Guid DraftId, Guid UserId) : IRequest<Result<AiImageDraftDto>>;

public sealed class GetAiImageDraftQueryHandler : IRequestHandler<GetAiImageDraftQuery, Result<AiImageDraftDto>>
{
    private readonly IPanelForgeDbContext _db;
    private readonly IWorkspaceAuthorizationService _auth;

    public GetAiImageDraftQueryHandler(IPanelForgeDbContext db, IWorkspaceAuthorizationService auth)
    {
        _db = db;
        _auth = auth;
    }

    public async Task<Result<AiImageDraftDto>> Handle(GetAiImageDraftQuery q, CancellationToken ct)
    {
        if (await _auth.GetSeriesMemberRoleAsync(q.UserId, q.SeriesId, ct) is null)
            return AiRunHelpers.Fail<AiImageDraftDto>("Bạn không thuộc Series này.", ResultErrorCodes.Forbidden);
        var draft = await _db.AiImageDrafts.AsNoTracking().FirstOrDefaultAsync(d => d.Id == q.DraftId && d.SeriesId == q.SeriesId, ct);
        if (draft is null) return AiRunHelpers.Fail<AiImageDraftDto>("Nháp ảnh AI không tồn tại trong Series này.", ResultErrorCodes.NotFound);
        var freshness = await AiImageDraftRules.FreshnessAsync(_db, [draft], ct);
        return Result<AiImageDraftDto>.Success(AiImageDraftDto.From(draft, await AiImageDraftRules.QueuePositionAsync(_db, draft, ct),
            freshness.GetValueOrDefault(draft.Id)));
    }
}
