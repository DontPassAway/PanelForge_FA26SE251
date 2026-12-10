using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiAgents.Common;
using PanelForge.Application.Features.AiImages.Models;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.AiImages.Queries.ListBibleAiImageDrafts;

/// <summary>Nháp Model Sheet AI của một mục Bible, mới nhất trước (Plan 19 AIIMG-02). Mặc định bỏ nháp đã Bỏ.</summary>
public sealed record ListBibleAiImageDraftsQuery(Guid SeriesId, Guid BibleEntryId, Guid UserId, bool IncludeDiscarded = false)
    : IRequest<Result<IReadOnlyList<AiImageDraftDto>>>;

public sealed class ListBibleAiImageDraftsQueryHandler : IRequestHandler<ListBibleAiImageDraftsQuery, Result<IReadOnlyList<AiImageDraftDto>>>
{
    private readonly IPanelForgeDbContext _db;
    private readonly IWorkspaceAuthorizationService _auth;

    public ListBibleAiImageDraftsQueryHandler(IPanelForgeDbContext db, IWorkspaceAuthorizationService auth)
    {
        _db = db;
        _auth = auth;
    }

    public async Task<Result<IReadOnlyList<AiImageDraftDto>>> Handle(ListBibleAiImageDraftsQuery q, CancellationToken ct)
    {
        if (await _auth.GetSeriesMemberRoleAsync(q.UserId, q.SeriesId, ct) is null)
            return AiRunHelpers.Fail<IReadOnlyList<AiImageDraftDto>>("Bạn không thuộc Series này.", ResultErrorCodes.Forbidden);
        var drafts = await _db.AiImageDrafts.AsNoTracking()
            .Where(d => d.SeriesId == q.SeriesId && d.BibleEntryId == q.BibleEntryId
                        && (q.IncludeDiscarded || d.Status != AiImageDraftStatus.Discarded))
            .OrderByDescending(d => d.CreatedAt).Take(50).ToListAsync(ct);
        var queued = await _db.AiImageDrafts.AsNoTracking().Where(d => d.Status == AiImageDraftStatus.Queued)
            .Select(d => d.CreatedAt).ToListAsync(ct);
        return Result<IReadOnlyList<AiImageDraftDto>>.Success(drafts
            .Select(d => AiImageDraftDto.From(d, queued.Count(c => c <= d.CreatedAt))).ToList());
    }
}
