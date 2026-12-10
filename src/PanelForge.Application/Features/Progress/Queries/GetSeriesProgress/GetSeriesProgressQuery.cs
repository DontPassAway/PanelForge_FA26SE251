using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Progress.Queries.GetSeriesProgress;

/// <summary>
/// Số Panel ở từng trạng thái của một Stage. Chương có lưới: Panel mang trạng thái ô việc của trang nó (hoặc ô cấp chương);
/// ô chưa bắt đầu tính vào NotStarted. Chương chưa có lưới: theo StageProgress của luồng V2 cũ.
/// </summary>
public sealed record StageBreakdownDto(
    Guid StageId, string Name, int StageOrder,
    int NotStarted, int InProgress, int Submitted, int InReview, int ChangesRequested, int Approved);

public sealed record ChapterProgressDto(
    Guid ChapterId, decimal ChapterNumber, string? Title, ChapterStatus Status, DateOnly? TargetReleaseDate,
    int PageCount, int PanelCount, double PercentComplete, IReadOnlyList<StageBreakdownDto> Stages,
    IReadOnlyDictionary<string, int> AssignmentsByStatus, int OverdueAssignments,
    int OverdueChangeRequests = 0);

public sealed record WorkloadDto(
    Guid UserId, string FullName, WorkspaceRole Role, int Open, int Overdue, int WaitingReview, int Done);

public sealed record OverdueAssignmentDto(
    Guid AssignmentId, Guid ChapterId, Guid AssigneeUserId, string AssigneeName, AssignmentStatus Status, DateTime DueDate, string Brief);

public sealed record OverdueChangeRequestDto(
    Guid ChangeRequestId, Guid AssignmentId, Guid ChapterId, Guid ResponsibleUserId, string ResponsibleUserName,
    ChangeRequestStatus Status, DateTime DueDate, string Description);

/// <param name="Remaining">Số việc chưa Approved vào cuối ngày <paramref name="Date"/> (UTC).</param>
/// <param name="CreatedToday">Số việc tạo trong ngày (UTC).</param>
/// <param name="ApprovedToday">Số việc Approved trong ngày (UTC).</param>
public sealed record BurndownPointDto(DateOnly Date, int Remaining, int? CreatedToday = null, int? ApprovedToday = null);

public sealed record SeriesProgressDto(
    Guid SeriesId, DateTime GeneratedAt, IReadOnlyList<ChapterProgressDto> Chapters, IReadOnlyList<WorkloadDto> Workload,
    IReadOnlyList<OverdueAssignmentDto> Overdue, IReadOnlyList<BurndownPointDto> Burndown,
    IReadOnlyList<OverdueChangeRequestDto>? OverdueChangeRequests = null);

/// <summary>
/// UC-16: tổng hợp tiến độ của Series cho Producer: theo stage và Panel, khối lượng việc từng người, việc quá hạn, burndown.
/// Tiến độ lấy từ ô lưới giao việc (StageTask), chương chưa có lưới thì từ StageProgress cũ; <c>PercentComplete</c> = Panel
/// Approved ở stage làm việc cuối (bỏ qua stage terminal) / số Panel.
/// </summary>
public sealed record GetSeriesProgressQuery(Guid SeriesId) : IRequest<Result<SeriesProgressDto>>;

public sealed class GetSeriesProgressQueryHandler : IRequestHandler<GetSeriesProgressQuery, Result<SeriesProgressDto>>
{
    private const int MaxBurndownDays = 90;

    private readonly IPanelForgeDbContext _db;

    public GetSeriesProgressQueryHandler(IPanelForgeDbContext db) => _db = db;

    public async Task<Result<SeriesProgressDto>> Handle(GetSeriesProgressQuery q, CancellationToken ct)
    {
        if (!await _db.Series.AsNoTracking().AnyAsync(s => s.Id == q.SeriesId, ct))
            return Result<SeriesProgressDto>.Failure($"Series {q.SeriesId} không tồn tại.", ResultErrorCodes.NotFound);

        var now = DateTime.UtcNow;

        var stages = await _db.PipelineStages.AsNoTracking()
            .Where(s => _db.PipelineDefinitions.Any(d => d.Id == s.PipelineDefinitionId && d.SeriesId == q.SeriesId))
            .OrderBy(s => s.StageOrder).Select(s => new { s.Id, s.Name, s.StageOrder, s.IsTerminal }).ToListAsync(ct);
        // Stage terminal ("Approved") chỉ là nhãn kết thúc, không ai làm việc ở đó: hoàn thành = duyệt xong stage làm việc cuối
        var finalStageId = (stages.LastOrDefault(s => !s.IsTerminal) ?? stages.LastOrDefault())?.Id;

        var chapters = await _db.Chapters.AsNoTracking().Where(c => c.SeriesId == q.SeriesId)
            .OrderBy(c => c.ChapterNumber).ToListAsync(ct);
        var chapterIds = chapters.Select(c => c.Id).ToList();

        var pages = await _db.Pages.AsNoTracking().Where(p => chapterIds.Contains(p.ChapterId))
            .Select(p => new { p.Id, p.ChapterId }).ToListAsync(ct);
        var pageIds = pages.Select(p => p.Id).ToList();
        var panels = await _db.Panels.AsNoTracking().Where(p => pageIds.Contains(p.PageId))
            .Select(p => new { p.Id, p.PageId }).ToListAsync(ct);
        var panelIds = panels.Select(p => p.Id).ToList();
        var progress = await _db.StageProgresses.AsNoTracking().Where(s => s.PanelId.HasValue && panelIds.Contains(s.PanelId.Value)).ToListAsync(ct);
        var cellTasks = await _db.StageTasks.AsNoTracking()
            .Where(t => t.SeriesId == q.SeriesId && t.Status != StageTaskStatus.Cancelled)
            .Select(t => new { t.ChapterId, t.PageId, t.PipelineStageId, t.Status }).ToListAsync(ct);
        // Việc = ô lưới đã giao (theo lô). Trạng thái ô cùng tên với AssignmentStatus.
        var gridRows = await (from t in _db.StageTasks.AsNoTracking()
                              join l in _db.StageTaskLots.AsNoTracking() on t.LotId equals (Guid?)l.Id
                              where t.SeriesId == q.SeriesId && t.Status != StageTaskStatus.Unassigned && t.Status != StageTaskStatus.Cancelled
                              select new { t.Id, t.ChapterId, t.Status, t.CreatedAt, t.UpdatedAt, l.AssigneeUserId, l.AssignedRole, l.DueDate, l.Brief })
                             .ToListAsync(ct);
        var assignments = gridRows.Select(t =>
            {
                var status = Enum.Parse<AssignmentStatus>(t.Status.ToString());
                return new WorkItem(t.Id, t.ChapterId, t.AssigneeUserId, t.AssignedRole, status, t.DueDate, t.Brief ?? "",
                    t.CreatedAt, status == AssignmentStatus.Approved ? t.UpdatedAt ?? t.CreatedAt : null);
            })
            .ToList();
        var changeRequests = await _db.ChangeRequests.AsNoTracking()
            .Where(cr => chapterIds.Contains(cr.ChapterId))
            .ToListAsync(ct);

        var pageChapter = pages.ToDictionary(p => p.Id, p => p.ChapterId);
        var panelChapter = panels.ToDictionary(p => p.Id, p => pageChapter[p.PageId]);

        bool IsOverdue(WorkItem a) => a.DueDate is { } due && due < now && a.Status != AssignmentStatus.Approved;
        bool IsCrOverdue(ChangeRequest cr) => cr.DueDate is { } due && due < now && cr.Status == ChangeRequestStatus.Open;

        var chapterDtos = chapters.Select(c =>
        {
            var chapterPanelRows = panels.Where(p => panelChapter[p.Id] == c.Id).ToList();
            var chapterPanels = chapterPanelRows.Select(p => p.Id).ToHashSet();
            var chapterCells = cellTasks.Where(t => t.ChapterId == c.Id).ToList();
            var rows = chapterCells.Count > 0
                ? (from t in chapterCells
                   from p in chapterPanelRows
                   where t.PageId == null || t.PageId == p.PageId
                   let st = PanelStatus(t.Status)
                   where st is not null
                   select new PanelStage(t.PipelineStageId, st.Value)).ToList()
                : progress.Where(r => r.PanelId.HasValue && chapterPanels.Contains(r.PanelId.Value))
                    .Select(r => new PanelStage(r.PipelineStageId, r.Status)).ToList();
            var breakdown = stages.Select(s =>
            {
                int Count(StageProgressStatus st) => rows.Count(r => r.PipelineStageId == s.Id && r.Status == st);
                var started = rows.Count(r => r.PipelineStageId == s.Id);
                return new StageBreakdownDto(s.Id, s.Name, s.StageOrder, chapterPanels.Count - started,
                    Count(StageProgressStatus.InProgress), Count(StageProgressStatus.Submitted), Count(StageProgressStatus.InReview),
                    Count(StageProgressStatus.ChangesRequested), Count(StageProgressStatus.Approved));
            }).ToList();

            var finalApproved = finalStageId is null ? 0
                : rows.Count(r => r.PipelineStageId == finalStageId && r.Status == StageProgressStatus.Approved);
            var percent = chapterPanels.Count == 0 ? 0 : Math.Round(100.0 * finalApproved / chapterPanels.Count, 1);
            var mine = assignments.Where(a => a.ChapterId == c.Id).ToList();
            var chapterCrs = changeRequests.Where(cr => cr.ChapterId == c.Id).ToList();

            return new ChapterProgressDto(
                c.Id, c.ChapterNumber, c.Title, c.Status, c.TargetReleaseDate,
                pages.Count(p => p.ChapterId == c.Id), chapterPanels.Count, percent, breakdown,
                mine.GroupBy(a => a.Status.ToString()).ToDictionary(g => g.Key, g => g.Count()),
                mine.Count(IsOverdue),
                chapterCrs.Count(IsCrOverdue));
        }).ToList();

        var assigneeIds = assignments.Select(a => a.AssigneeUserId)
            .Concat(changeRequests.Select(cr => cr.ResponsibleUserId))
            .Distinct().ToList();
        var names = await _db.Users.AsNoTracking().Where(u => assigneeIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => u.FullName, ct);

        var workload = assignments.GroupBy(a => new { a.AssigneeUserId, a.AssignedRole })
            .Select(g => new WorkloadDto(
                g.Key.AssigneeUserId, names.GetValueOrDefault(g.Key.AssigneeUserId, "?"), g.Key.AssignedRole,
                g.Count(a => a.Status != AssignmentStatus.Approved), g.Count(IsOverdue),
                g.Count(a => a.Status is AssignmentStatus.Submitted or AssignmentStatus.UnderReview),
                g.Count(a => a.Status == AssignmentStatus.Approved)))
            .OrderByDescending(w => w.Open).ThenBy(w => w.FullName).ToList();

        var overdue = assignments.Where(IsOverdue).OrderBy(a => a.DueDate)
            .Select(a => new OverdueAssignmentDto(a.Id, a.ChapterId, a.AssigneeUserId,
                names.GetValueOrDefault(a.AssigneeUserId, "?"), a.Status, a.DueDate!.Value, a.Brief)).ToList();

        var overdueCrs = changeRequests.Where(IsCrOverdue).OrderBy(cr => cr.DueDate)
            .Select(cr => new OverdueChangeRequestDto(
                cr.Id, cr.WorkItemId, cr.ChapterId, cr.ResponsibleUserId,
                names.GetValueOrDefault(cr.ResponsibleUserId, "?"), cr.Status, cr.DueDate!.Value, cr.Description)).ToList();

        // Burndown theo số việc: còn lại(ngày) = đã tạo đến ngày đó - đã Approved đến ngày đó (ngày UTC, tối đa 90 ngày gần nhất)
        var burndown = new List<BurndownPointDto>();
        if (assignments.Count > 0)
        {
            var today = DateOnly.FromDateTime(now);
            var first = DateOnly.FromDateTime(assignments.Min(a => a.CreatedAt));
            var from = first < today.AddDays(-(MaxBurndownDays - 1)) ? today.AddDays(-(MaxBurndownDays - 1)) : first;
            for (var d = from; d <= today; d = d.AddDays(1))
            {
                var startOfDay = d.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
                var endOfDay = d.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
                burndown.Add(new BurndownPointDto(d,
                    assignments.Count(a => a.CreatedAt < endOfDay) - assignments.Count(a => a.CompletedAt != null && a.CompletedAt < endOfDay),
                    assignments.Count(a => a.CreatedAt >= startOfDay && a.CreatedAt < endOfDay),
                    assignments.Count(a => a.CompletedAt >= startOfDay && a.CompletedAt < endOfDay)));
            }
        }

        return Result<SeriesProgressDto>.Success(new SeriesProgressDto(q.SeriesId, now, chapterDtos, workload, overdue, burndown, overdueCrs));
    }

    /// <summary>Trạng thái ô lưới quy về trạng thái Panel của dashboard; null = chưa bắt đầu.</summary>
    private static StageProgressStatus? PanelStatus(StageTaskStatus status) => status switch
    {
        StageTaskStatus.InProgress => StageProgressStatus.InProgress,
        StageTaskStatus.Submitted => StageProgressStatus.Submitted,
        StageTaskStatus.UnderReview => StageProgressStatus.InReview,
        StageTaskStatus.ReworkRequired => StageProgressStatus.ChangesRequested,
        StageTaskStatus.Approved => StageProgressStatus.Approved,
        _ => null
    };

    private sealed record PanelStage(Guid PipelineStageId, StageProgressStatus Status);
}

/// <summary>Một việc trên dashboard: Assignment cũ hoặc ô lưới V3 đã giao.</summary>
internal sealed record WorkItem(
    Guid Id, Guid ChapterId, Guid AssigneeUserId, WorkspaceRole AssignedRole, AssignmentStatus Status,
    DateTime? DueDate, string Brief, DateTime CreatedAt, DateTime? CompletedAt);
