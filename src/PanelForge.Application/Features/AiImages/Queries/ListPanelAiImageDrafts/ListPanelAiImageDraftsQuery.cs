using MediatR;
using PanelForge.Application.Features.AiImages.Common;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiAgents.Common;
using PanelForge.Application.Features.AiImages.Models;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.AiImages.Queries.ListPanelAiImageDrafts;

/// <summary>
/// Nháp ảnh AI của một panel, mới nhất trước (cột "Nháp AI"; tải lại trang vẫn thấy nháp chờ duyệt). Mặc định bỏ nháp đã Bỏ;
/// <paramref name="IncludeDiscarded"/> = true để xem cả lịch sử.
/// </summary>
public sealed record ListPanelAiImageDraftsQuery(Guid SeriesId, Guid PanelId, Guid UserId, bool IncludeDiscarded = false)
    : IRequest<Result<IReadOnlyList<AiImageDraftDto>>>;

public sealed class ListPanelAiImageDraftsQueryHandler : IRequestHandler<ListPanelAiImageDraftsQuery, Result<IReadOnlyList<AiImageDraftDto>>>
{
    private readonly IPanelForgeDbContext _db;
    private readonly IWorkspaceAuthorizationService _auth;

    public ListPanelAiImageDraftsQueryHandler(IPanelForgeDbContext db, IWorkspaceAuthorizationService auth)
    {
        _db = db;
        _auth = auth;
    }

    public async Task<Result<IReadOnlyList<AiImageDraftDto>>> Handle(ListPanelAiImageDraftsQuery q, CancellationToken ct)
    {
        if (await _auth.GetSeriesMemberRoleAsync(q.UserId, q.SeriesId, ct) is null)
            return AiRunHelpers.Fail<IReadOnlyList<AiImageDraftDto>>("Bạn không thuộc Series này.", ResultErrorCodes.Forbidden);
        var drafts = await _db.AiImageDrafts.AsNoTracking()
            .Where(d => d.SeriesId == q.SeriesId && d.PanelId == q.PanelId && (q.IncludeDiscarded || d.Status != AiImageDraftStatus.Discarded))
            .OrderByDescending(d => d.CreatedAt).Take(100).ToListAsync(ct);
        // Vị trí hàng đợi tính một lần cho cả danh sách
        var queued = await _db.AiImageDrafts.AsNoTracking().Where(d => d.Status == AiImageDraftStatus.Queued)
            .Select(d => d.CreatedAt).ToListAsync(ct);
        var freshness = await AiImageDraftRules.FreshnessAsync(_db, drafts, ct);
        return Result<IReadOnlyList<AiImageDraftDto>>.Success(drafts
            .Select(d => AiImageDraftDto.From(d, queued.Count(c => c <= d.CreatedAt), freshness.GetValueOrDefault(d.Id))).ToList());
    }
}
