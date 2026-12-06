using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiAgents.Common;
using PanelForge.Application.Features.AiAgents.Models;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.AiImages.Queries.GetAiImageUsage;

/// <summary>Một dòng của bảng chi phí (theo Series / người / công cụ).</summary>
public sealed record AiImageUsageRowDto(string Key, int Generated, int Used, int Discarded, int Failed, decimal EstimatedCostUsd);

/// <summary>
/// Bảng chi phí + chỉ số AI sinh ảnh (KE_HOACH_AI_SINH_ANH mục 13 và 17, TASK-425.17/425.12) trong khoảng [From, To).
/// UseRate = Dùng / đã sinh; ReturnedAiSubmissions = lần nộp có version AI bị Editor trả về; UsersReusingAcrossChapters = số người
/// đã Dùng nháp AI ở từ hai chương trở lên. DeviatesFromPreviousStage = mục yêu cầu sửa Editor chọn lý do "lệch bước trước" (TASK-425.36);
/// DeviationRate = số đó / nháp Lên nét + Tô phẳng đã Dùng (AiTransformUsed) trong kỳ, null khi chưa Dùng nháp nào. Chi phí là ước tính (AiService:ImageCostUsd × số ảnh sinh được, gồm thumbnail).
/// </summary>
public sealed record AiImageUsageDto(
    DateTime From, DateTime To,
    int Requested, int Generated, int Used, int Discarded, int Failed, int Pending, int Regenerations, int ThumbnailsGenerated,
    double UseRate, double? AvgSeconds, double? P95Seconds, int ReturnedAiSubmissions, int UsersReusingAcrossChapters,
    decimal EstimatedCostUsd,
    long MonthlyImageQuota, long UsedImagesCurrentMonth, long DailyImageQuota, long UsedImagesToday, bool ImageQuotaWarning,
    IReadOnlyList<AiImageUsageRowDto> BySeries, IReadOnlyList<AiImageUsageRowDto> ByUser, IReadOnlyList<AiImageUsageRowDto> ByTool,
    int AiTransformUsed = 0, int DeviatesFromPreviousStage = 0, double? DeviationRate = null);

/// <summary><paramref name="SeriesId"/> null = cả Studio (có BySeries). Chỉ Producer/Editor của Studio xem được.</summary>
public sealed record GetAiImageUsageQuery(Guid WorkspaceId, Guid? SeriesId, Guid UserId, DateTime? From = null, DateTime? To = null)
    : IRequest<Result<AiImageUsageDto>>;

public sealed class GetAiImageUsageQueryHandler : IRequestHandler<GetAiImageUsageQuery, Result<AiImageUsageDto>>
{
    private sealed record DraftRow(Guid SeriesId, Guid? ChapterId, Guid RequestedByUserId, AiImageTool Tool, AiImageDraftStatus Status,
        Guid? AssetId, Guid? ParentDraftId, DateTime? StartedAt, DateTime? CompletedAt);

    private readonly IPanelForgeDbContext _db;
    private readonly IWorkspaceAuthorizationService _auth;
    private readonly AiAgentSettings _settings;

    public GetAiImageUsageQueryHandler(IPanelForgeDbContext db, IWorkspaceAuthorizationService auth, AiAgentSettings settings)
    {
        _db = db;
        _auth = auth;
        _settings = settings;
    }

    public async Task<Result<AiImageUsageDto>> Handle(GetAiImageUsageQuery q, CancellationToken ct)
    {
        // Route theo Series: Studio lấy từ Series (không tin workspaceId client gửi)
        var workspaceId = q.WorkspaceId;
        if (q.SeriesId is { } seriesId)
        {
            var ws = await _db.Series.AsNoTracking().Where(s => s.Id == seriesId).Select(s => (Guid?)s.WorkspaceId).FirstOrDefaultAsync(ct);
            if (ws is null) return AiRunHelpers.Fail<AiImageUsageDto>($"Series {seriesId} không tồn tại.", ResultErrorCodes.NotFound);
            workspaceId = ws.Value;
        }
        if (!await _auth.HasWorkspaceRoleAsync(q.UserId, workspaceId, [WorkspaceRole.Producer, WorkspaceRole.Editor], ct))
            return AiRunHelpers.Fail<AiImageUsageDto>("Chỉ Producer hoặc Editor của Studio xem được chi phí AI sinh ảnh.", ResultErrorCodes.Forbidden);
        var now = DateTime.UtcNow;
        var from = q.From ?? new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        var to = q.To ?? now.AddSeconds(1);
        if (from >= to) return AiRunHelpers.Fail<AiImageUsageDto>("from phải trước to.", ResultErrorCodes.Validation);

        var drafts = await _db.AiImageDrafts.AsNoTracking()
            .Where(d => d.WorkspaceId == workspaceId && (q.SeriesId == null || d.SeriesId == q.SeriesId)
                        && d.CreatedAt >= from && d.CreatedAt < to)
            .Select(d => new DraftRow(d.SeriesId, d.ChapterId, d.RequestedByUserId, d.Tool, d.Status, d.AssetId, d.ParentDraftId, d.StartedAt, d.CompletedAt))
            .ToListAsync(ct);
        var thumbnails = await _db.AiWorkflowRuns.AsNoTracking().CountAsync(r => r.WorkspaceId == workspaceId
            && (q.SeriesId == null || r.SeriesId == q.SeriesId) && r.WorkflowType == AiWorkflowType.Thumbnail
            && r.Status == AiRunStatus.Completed && r.CreatedAt >= from && r.CreatedAt < to, ct);

        var cost = _settings.ImageCostUsd;
        AiImageUsageRowDto Row(string key, IEnumerable<DraftRow> rows)
        {
            var list = rows.ToList();
            var generated = list.Count(d => d.AssetId != null);
            return new AiImageUsageRowDto(key, generated, list.Count(d => d.Status == AiImageDraftStatus.Used),
                list.Count(d => d.Status == AiImageDraftStatus.Discarded), list.Count(d => d.Status == AiImageDraftStatus.Failed), generated * cost);
        }

        var seriesNames = await _db.Series.AsNoTracking().Where(s => s.WorkspaceId == workspaceId)
            .ToDictionaryAsync(s => s.Id, s => s.Title, ct);
        var userIds = drafts.Select(d => d.RequestedByUserId).Distinct().ToList();
        var userNames = await _db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => u.FullName, ct);

        var durations = drafts.Where(d => d.AssetId != null && d.StartedAt != null && d.CompletedAt != null)
            .Select(d => (d.CompletedAt!.Value - d.StartedAt!.Value).TotalSeconds).OrderBy(s => s).ToList();
        var generatedCount = drafts.Count(d => d.AssetId != null);
        var usedCount = drafts.Count(d => d.Status == AiImageDraftStatus.Used);

        // Lần nộp (giao việc lẫn lưới) có version AI bị Editor trả về trong kỳ
        var chapterIds = await _db.Chapters.AsNoTracking()
            .Where(c => q.SeriesId == null ? seriesNames.Keys.Contains(c.SeriesId) : c.SeriesId == q.SeriesId)
            .Select(c => c.Id).ToListAsync(ct);
        var aiRefs = (await _db.AssetReferences.AsNoTracking()
            .Where(r => chapterIds.Contains(r.ChapterId) && (r.SourceAiSuggestionId != null || r.SourceAiImageDraftId != null))
            .Select(r => r.Id).ToListAsync(ct)).ToHashSet();
        var returned = 0;
        if (aiRefs.Count > 0)
        {
            var rejectedA = await _db.Submissions.AsNoTracking().Where(s => chapterIds.Contains(s.ChapterId)
                && s.Status == SubmissionStatus.Rejected && s.DecidedAt >= from && s.DecidedAt < to).Select(s => s.ArtworkReferenceIds).ToListAsync(ct);
            var rejectedG = await _db.StageTaskSubmissions.AsNoTracking().Where(s => chapterIds.Contains(s.ChapterId)
                && s.Status == SubmissionStatus.Rejected && s.DecidedAt >= from && s.DecidedAt < to).Select(s => s.ArtworkReferenceIds).ToListAsync(ct);
            returned = rejectedA.Concat(rejectedG).Count(ids => ids.Any(aiRefs.Contains));
        }

        // TASK-425.36: chỉ số "lệch so với bước trước"
        var deviations = await _db.ChangeRequests.AsNoTracking().CountAsync(c => chapterIds.Contains(c.ChapterId)
            && c.Reason == ChangeRequestReason.AiDeviatesFromPreviousStage && c.CreatedAt >= from && c.CreatedAt < to, ct);
        var transformUsed = drafts.Count(d => d.Status == AiImageDraftStatus.Used && d.Tool is AiImageTool.LineArt or AiImageTool.FlatColor);

        var config = await _db.WorkspaceAiConfigs.AsNoTracking().FirstOrDefaultAsync(c => c.WorkspaceId == workspaceId, ct);
        return Result<AiImageUsageDto>.Success(new AiImageUsageDto(
            from, to, drafts.Count, generatedCount, usedCount,
            drafts.Count(d => d.Status == AiImageDraftStatus.Discarded), drafts.Count(d => d.Status == AiImageDraftStatus.Failed),
            drafts.Count(d => d.Status is AiImageDraftStatus.Queued or AiImageDraftStatus.Running),
            drafts.Count(d => d.ParentDraftId != null), thumbnails,
            generatedCount == 0 ? 0 : Math.Round((double)usedCount / generatedCount, 3),
            durations.Count == 0 ? null : Math.Round(durations.Average(), 1),
            durations.Count == 0 ? null : durations[(int)Math.Ceiling(durations.Count * 0.95) - 1],
            returned,
            drafts.Where(d => d.Status == AiImageDraftStatus.Used).GroupBy(d => d.RequestedByUserId).Count(g => g.Select(d => d.ChapterId).Distinct().Count() > 1),
            (generatedCount + thumbnails) * cost,
            config?.MonthlyImageQuota ?? 0, config?.UsedImagesCurrentMonth ?? 0, config?.DailyImageQuota ?? 0,
            config?.ImagesUsedOn(now) ?? 0, config?.IsImageQuotaNearLimit(now) ?? false,
            q.SeriesId is null
                ? drafts.GroupBy(d => d.SeriesId).Select(g => Row(seriesNames.GetValueOrDefault(g.Key, g.Key.ToString()), g)).OrderByDescending(r => r.Generated).ToList()
                : [],
            drafts.GroupBy(d => d.RequestedByUserId).Select(g => Row(userNames.GetValueOrDefault(g.Key, g.Key.ToString()), g)).OrderByDescending(r => r.Generated).ToList(),
            drafts.GroupBy(d => d.Tool).Select(g => Row(g.Key.ToString(), g)).OrderByDescending(r => r.Generated).ToList(),
            transformUsed, deviations, transformUsed == 0 ? null : Math.Round((double)deviations / transformUsed, 3)));
    }
}
