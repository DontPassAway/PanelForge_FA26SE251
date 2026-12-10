using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiAgents.Common;
using PanelForge.Application.Features.AiImages.Common;
using PanelForge.Application.Features.AiImages.Models;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.AiImages.Queries.GetChapterAiReview;

/// <summary>Trạng thái ảnh AI từng trang của chương: hàng chờ duyệt của Producer và lý do trả sửa cho Editor (Q45).</summary>
public sealed record GetChapterAiReviewQuery(Guid ChapterId, Guid UserId) : IRequest<Result<IReadOnlyList<AiPageReviewStateDto>>>;

public sealed class GetChapterAiReviewQueryHandler : IRequestHandler<GetChapterAiReviewQuery, Result<IReadOnlyList<AiPageReviewStateDto>>>
{
    private readonly IPanelForgeDbContext _db;
    private readonly IWorkspaceAuthorizationService _auth;

    public GetChapterAiReviewQueryHandler(IPanelForgeDbContext db, IWorkspaceAuthorizationService auth)
    {
        _db = db;
        _auth = auth;
    }

    public async Task<Result<IReadOnlyList<AiPageReviewStateDto>>> Handle(GetChapterAiReviewQuery q, CancellationToken ct)
    {
        var seriesId = await _db.Chapters.AsNoTracking().Where(c => c.Id == q.ChapterId).Select(c => (Guid?)c.SeriesId).FirstOrDefaultAsync(ct);
        if (seriesId is null)
            return AiRunHelpers.Fail<IReadOnlyList<AiPageReviewStateDto>>("Chương không tồn tại.", ResultErrorCodes.NotFound);
        if (!await AiPageReviewAccess.CanViewAsync(_db, _auth, q.UserId, seriesId.Value, ct))
            return AiRunHelpers.Fail<IReadOnlyList<AiPageReviewStateDto>>("Chỉ Producer và Editor xem được duyệt ảnh AI.", ResultErrorCodes.Forbidden);
        var pages = await AiPageReviewRules.EvaluateAsync(_db, seriesId.Value, q.ChapterId, ct);
        return Result<IReadOnlyList<AiPageReviewStateDto>>.Success(pages.Select(AiPageReviewStateDto.From).ToList());
    }
}

internal static class AiPageReviewAccess
{
    public static async Task<bool> CanViewAsync(IPanelForgeDbContext db, IWorkspaceAuthorizationService auth, Guid userId, Guid seriesId,
        CancellationToken ct)
    {
        var workspaceId = await db.Series.AsNoTracking().Where(s => s.Id == seriesId).Select(s => s.WorkspaceId).FirstAsync(ct);
        return await auth.IsOwnerOrProducerAsync(userId, workspaceId, ct)
               || await auth.GetSeriesMemberRoleAsync(userId, seriesId, ct) == WorkspaceRole.Editor;
    }
}
