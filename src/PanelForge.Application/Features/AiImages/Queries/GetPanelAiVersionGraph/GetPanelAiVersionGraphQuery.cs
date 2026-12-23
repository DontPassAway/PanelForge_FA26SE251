using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiAgents.Common;
using PanelForge.Application.Features.AiImages.Common;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.AiImages.Queries.GetPanelAiVersionGraph;

/// <summary>
/// Một nút của đồ thị. Kind: Version (AssetReference) | Draft (AiImageDraft). Source của Version: Manual | AiThumbnail | AiDraft |
/// AiDownload (tải lên sau khi "Tải PNG gốc" các nháp AiDownloadDraftIds; AiDownloadDeclined = khai báo không dùng, vẫn là Manual;
/// AiMarkClearedAt = Editor đã gỡ dấu khi duyệt, cũng là Manual).
/// Cạnh: Draft.ParentDraftId (sinh lại), Draft.UsedAssetReferenceId → Version, Draft.InputAssetReferenceId / PreviousPanelAssetReferenceId
/// (đầu vào khác bước / panel trước), Version.SourceDraftId ← Draft. Sha256 giống nhau = cùng một ảnh.
/// IsWholePage = ảnh cả trang chứ không phải ảnh riêng của khung; PatchPanelNumber = nháp vá khung nào (ảnh vẫn là cả trang).
/// </summary>
public sealed record AiVersionNodeDto(
    Guid Id, string Kind, Guid? PipelineStageId, int? VersionNumber, string Source, AiImageTool? Tool, AiImageDraftStatus? Status,
    string? Sha256, Guid ByUserId, DateTime CreatedAt, bool IsCurrent,
    Guid? ParentDraftId = null, Guid? UsedAssetReferenceId = null, Guid? InputAssetReferenceId = null,
    Guid? PreviousPanelAssetReferenceId = null, Guid? SourceDraftId = null, Guid? SourceAiSuggestionId = null,
    IReadOnlyList<Guid>? AiDownloadDraftIds = null, bool AiDownloadDeclined = false,
    Guid? AiMarkClearedByUserId = null, DateTime? AiMarkClearedAt = null, bool? AiBackgroundKept = null,
    string? Instruction = null, bool IsWholePage = false, int? PatchPanelNumber = null);

/// <summary>
/// Một bước của pipeline: dòng version (thủ công lẫn từ AI) và dòng nháp AI song song. ApprovedPriorVersionId = bản đã duyệt
/// của bước trước để làm lớp chồng; CurrentVersionId = version hiện hành của khung ở bước này
/// (có ảnh cả trang thì là ảnh cả trang, cùng quy tắc với FinalArtwork và ApprovedPriorInputAsync).
/// </summary>
public sealed record AiVersionStageDto(
    Guid StageId, string Name, int StageOrder, AiImageTool AiImageTool, bool AiPixelsInFinal,
    Guid? ApprovedPriorVersionId, Guid? CurrentVersionId,
    IReadOnlyList<AiVersionNodeDto> Versions, IReadOnlyList<AiVersionNodeDto> Drafts);

/// <summary>
/// Ảnh tham khảo (không gắn bước) nằm riêng ở <see cref="References"/>. BoundingBox + kích thước trang để giao diện cắt phần của khung
/// từ ảnh cả trang.
/// </summary>
public sealed record AiVersionGraphDto(
    Guid PanelId, Guid PageId, int PanelNumber, string BoundingBox, int PageWidthPx, int PageHeightPx,
    IReadOnlyList<AiVersionStageDto> Stages, IReadOnlyList<AiVersionNodeDto> References);

/// <summary>Đồ thị version AI đầy đủ của một panel qua các bước (TASK-425.14, KE_HOACH mục 7 và mục 12 bậc 7).</summary>
public sealed record GetPanelAiVersionGraphQuery(Guid SeriesId, Guid PanelId, Guid UserId) : IRequest<Result<AiVersionGraphDto>>;

public sealed class GetPanelAiVersionGraphQueryHandler : IRequestHandler<GetPanelAiVersionGraphQuery, Result<AiVersionGraphDto>>
{
    private readonly IPanelForgeDbContext _db;
    private readonly IWorkspaceAuthorizationService _auth;

    public GetPanelAiVersionGraphQueryHandler(IPanelForgeDbContext db, IWorkspaceAuthorizationService auth)
    {
        _db = db;
        _auth = auth;
    }

    public async Task<Result<AiVersionGraphDto>> Handle(GetPanelAiVersionGraphQuery q, CancellationToken ct)
    {
        if (await _auth.GetSeriesMemberRoleAsync(q.UserId, q.SeriesId, ct) is null)
            return AiRunHelpers.Fail<AiVersionGraphDto>("Bạn không thuộc Series này.", ResultErrorCodes.Forbidden);
        var panel = await (from p in _db.Panels.AsNoTracking()
                           join pg in _db.Pages.AsNoTracking() on p.PageId equals pg.Id
                           join c in _db.Chapters.AsNoTracking() on pg.ChapterId equals c.Id
                           where p.Id == q.PanelId && c.SeriesId == q.SeriesId
                           select new { p.Id, p.PageId, p.PanelNumber, p.BoundingBox, pg.WidthPx, pg.HeightPx, ChapterId = c.Id, c.SeriesId }).FirstOrDefaultAsync(ct);
        if (panel is null) return AiRunHelpers.Fail<AiVersionGraphDto>("Panel không thuộc Series này.", ResultErrorCodes.NotFound);

        var pipelineId = await _db.Series.AsNoTracking().Where(s => s.Id == q.SeriesId).Select(s => s.PipelineDefinitionId).FirstOrDefaultAsync(ct);
        var stages = await _db.PipelineStages.AsNoTracking().Where(s => s.PipelineDefinitionId == pipelineId)
            .OrderBy(s => s.StageOrder).ToListAsync(ct);
        // Version của khung (và artwork cả trang khi bước làm theo trang)
        var versions = await (from r in _db.AssetReferences.AsNoTracking()
                              join a in _db.Assets.AsNoTracking() on r.AssetId equals a.Id
                              where r.PageId == panel.PageId && (r.PanelId == panel.Id || r.PanelId == null)
                              select new { r, a.Sha256 }).ToListAsync(ct);
        // Nháp của khung và nháp cả trang (gồm nháp vá): "AI vẽ trang" tạo nháp không gắn khung
        var drafts = await _db.AiImageDrafts.AsNoTracking()
            .Where(d => d.PanelId == panel.Id || (d.PageId == panel.PageId && d.PanelId == null))
            .OrderBy(d => d.CreatedAt).ToListAsync(ct);
        var panelNumbers = await _db.Panels.AsNoTracking().Where(p => p.PageId == panel.PageId)
            .ToDictionaryAsync(p => p.Id, p => p.PanelNumber, ct);

        AiVersionNodeDto Draft(PanelForge.Domain.Entities.Ai.AiImageDraft d) => new(
            d.Id, "Draft", d.PipelineStageId, null, "AiDraft", d.Tool, d.Status, d.Sha256, d.RequestedByUserId, d.CreatedAt, false,
            d.ParentDraftId, d.UsedAssetReferenceId, d.InputAssetReferenceId, d.PreviousPanelAssetReferenceId,
            Instruction: d.Instruction, IsWholePage: d.PanelId is null,
            PatchPanelNumber: d.PatchPanelId is { } patched && panelNumbers.TryGetValue(patched, out var number) ? number : null);

        var result = new List<AiVersionStageDto>();
        foreach (var stage in stages)
        {
            var mine = versions.Where(v => v.r.PipelineStageId == stage.Id)
                .OrderBy(v => v.r.PanelId == null ? 0 : 1).ThenByDescending(v => v.r.VersionNumber).ToList();
            var currentId = mine.FirstOrDefault()?.r.Id;
            var stageDrafts = drafts.Where(d => d.PipelineStageId == stage.Id).ToList();
            if (mine.Count == 0 && stageDrafts.Count == 0) continue;
            var prior = await AiImageDraftRules.ApprovedPriorInputAsync(_db, panel.ChapterId, panel.PageId, panel.Id, stage.Id, ct);
            result.Add(new AiVersionStageDto(stage.Id, stage.Name, stage.StageOrder, stage.AiImageTool, stage.AiPixelsInFinal,
                prior?.Id, currentId,
                mine.OrderBy(v => v.r.CreatedAt).Select(v => new AiVersionNodeDto(
                    v.r.Id, "Version", stage.Id, v.r.VersionNumber,
                    v.r.SourceAiImageDraftId is not null ? "AiDraft" : v.r.SourceAiSuggestionId is not null ? "AiThumbnail"
                        : v.r.HasAiLineage ? "AiDownload" : "Manual",
                    null, null, v.Sha256, v.r.UploadedByUserId, v.r.CreatedAt, v.r.Id == currentId,
                    SourceDraftId: v.r.SourceAiImageDraftId, SourceAiSuggestionId: v.r.SourceAiSuggestionId,
                    AiDownloadDraftIds: v.r.AiDownloadDraftIds, AiDownloadDeclined: v.r.AiDownloadDeclined,
                    AiMarkClearedByUserId: v.r.AiMarkClearedByUserId, AiMarkClearedAt: v.r.AiMarkClearedAt,
                    AiBackgroundKept: v.r.AiBackgroundKept, IsWholePage: v.r.PanelId is null)).ToList(),
                stageDrafts.Select(Draft).ToList()));
        }
        return Result<AiVersionGraphDto>.Success(new AiVersionGraphDto(
            panel.Id, panel.PageId, panel.PanelNumber, panel.BoundingBox, panel.WidthPx, panel.HeightPx, result,
            drafts.Where(d => d.PipelineStageId is null).Select(Draft).ToList()));
    }
}
