using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.TaskGrid.Common;
using PanelForge.Application.Features.TaskGrid.Models;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.TaskGrid.Queries.GetSeriesActiveTasks;

/// <summary>
/// AG-16: Lấy danh sách các ô việc đang hoạt động của series ở các chương InProduction.
/// Trả các ô có trạng thái Assigned (khi ReadyAt != null), InProgress, Submitted, UnderReview, ReworkRequired.
/// <paramref name="IncludeApproved"/>: thêm ô đã duyệt của các chương đó, cho làn "Hoàn thành" trên bảng việc của vai sáng tác.
/// </summary>
public sealed record GetSeriesActiveTasksQuery(Guid SeriesId, bool IncludeApproved = false)
    : IRequest<Result<IReadOnlyList<SeriesActiveTaskDto>>>;

public sealed class GetSeriesActiveTasksQueryHandler
    : IRequestHandler<GetSeriesActiveTasksQuery, Result<IReadOnlyList<SeriesActiveTaskDto>>>
{
    private static readonly StageTaskStatus[] ActiveStatuses =
    [
        StageTaskStatus.Assigned,
        StageTaskStatus.InProgress,
        StageTaskStatus.Submitted,
        StageTaskStatus.UnderReview,
        StageTaskStatus.ReworkRequired
    ];

    private static readonly StageTaskStatus[] WorkerHoldingStatuses =
    [
        StageTaskStatus.Assigned,
        StageTaskStatus.InProgress,
        StageTaskStatus.ReworkRequired
    ];

    private readonly IPanelForgeDbContext _db;

    public GetSeriesActiveTasksQueryHandler(IPanelForgeDbContext db) => _db = db;

    public async Task<Result<IReadOnlyList<SeriesActiveTaskDto>>> Handle(GetSeriesActiveTasksQuery q, CancellationToken ct)
    {
        var seriesExists = await _db.Series.AsNoTracking().AnyAsync(s => s.Id == q.SeriesId, ct);
        if (!seriesExists)
            return Result<IReadOnlyList<SeriesActiveTaskDto>>.Failure("Không tìm thấy series.", ResultErrorCodes.NotFound);

        var rows = await (
            from t in _db.StageTasks.AsNoTracking()
            join c in _db.Chapters.AsNoTracking() on t.ChapterId equals c.Id
            join st in _db.PipelineStages.AsNoTracking() on t.PipelineStageId equals st.Id
            where t.SeriesId == q.SeriesId
                && c.Status == ChapterStatus.InProduction
                && st.IsEnabled
                && (ActiveStatuses.Contains(t.Status) || (q.IncludeApproved && t.Status == StageTaskStatus.Approved))
                && (t.Status != StageTaskStatus.Assigned || t.ReadyAt != null)
            select new
            {
                Task = t,
                c.ChapterNumber,
                ChapterTitle = c.Title,
                StageName = st.Name,
                st.StageOrder,
                st.IsApprovalGate
            })
            .ToListAsync(ct);

        if (rows.Count == 0)
            return Result<IReadOnlyList<SeriesActiveTaskDto>>.Success([]);

        var lotIds = rows.Select(r => r.Task.LotId).OfType<Guid>().Distinct().ToList();
        var lots = await _db.StageTaskLots.AsNoTracking()
            .Where(l => lotIds.Contains(l.Id))
            .ToDictionaryAsync(l => l.Id, ct);

        var pageIds = rows.Select(r => r.Task.PageId).OfType<Guid>().Distinct().ToList();
        var pages = await _db.Pages.AsNoTracking()
            .Where(p => pageIds.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, p => p.PageNumber, ct);

        var submissionIds = rows.Select(r => r.Task.CurrentSubmissionId).OfType<Guid>().Distinct().ToList();
        var submissions = await _db.StageTaskSubmissions.AsNoTracking()
            .Where(s => submissionIds.Contains(s.Id))
            .ToDictionaryAsync(s => s.Id, ct);

        var taskIds = rows.Select(r => r.Task.Id).Distinct().ToList();
        var openChangeRequests = await _db.ChangeRequests.AsNoTracking()
            .Where(cr => cr.StageTaskId != null && taskIds.Contains(cr.StageTaskId.Value) && cr.Status == ChangeRequestStatus.Open)
            .Select(cr => new { TaskId = cr.StageTaskId!.Value, cr.DueDate })
            .ToListAsync(ct);
        var openCrCounts = openChangeRequests
            .GroupBy(cr => cr.TaskId)
            .ToDictionary(g => g.Key, g => g.Count());
        // ASG-12: hạn sửa sớm nhất của các yêu cầu còn mở (người trả sửa chọn)
        var reworkDue = openChangeRequests.Where(cr => cr.DueDate != null)
            .GroupBy(cr => cr.TaskId)
            .ToDictionary(g => g.Key, g => g.Min(cr => cr.DueDate));

        var userIds = lots.Values.Select(l => l.AssigneeUserId)
            .Concat(rows.Select(r => r.Task.ReviewerUserId).OfType<Guid>())
            .Distinct()
            .ToList();
        var userNames = await _db.Users.AsNoTracking()
            .Where(u => userIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => u.FullName, ct);

        var stages = await TaskGridRules.LoadStagesAsync(_db, q.SeriesId, ct);
        var chapterIds = rows.Select(r => r.Task.ChapterId).Distinct().ToList();
        var chapterTasks = await _db.StageTasks.AsNoTracking()
            .Where(t => chapterIds.Contains(t.ChapterId))
            .ToListAsync(ct);
        var tasksByChapter = chapterTasks
            .GroupBy(t => t.ChapterId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<StageTask>)g.ToList());

        var nowUtc = DateTime.UtcNow;

        var dtos = rows.Select(r =>
        {
            var t = r.Task;
            var lot = t.LotId is { } lid ? lots.GetValueOrDefault(lid) : null;
            var sub = t.CurrentSubmissionId is { } sid ? submissions.GetValueOrDefault(sid) : null;
            var assigneeUserId = lot?.AssigneeUserId;
            var assigneeName = assigneeUserId is { } uid ? userNames.GetValueOrDefault(uid) : null;
            var reviewerName = t.ReviewerUserId is { } rid ? userNames.GetValueOrDefault(rid) : null;
            var pageNumber = t.PageId is { } pid && pages.TryGetValue(pid, out var pn) ? pn : (int?)null;
            var dueDate = lot?.DueDate;
            var isOverdue = WorkerHoldingStatuses.Contains(t.Status) && dueDate.HasValue && dueDate.Value < nowUtc;
            var openCrs = openCrCounts.GetValueOrDefault(t.Id, 0);
            var chapterList = tasksByChapter.GetValueOrDefault(t.ChapterId, Array.Empty<StageTask>());
            var awaiting = t.Status is StageTaskStatus.Submitted or StageTaskStatus.UnderReview
                ? TaskGridRules.AwaitingSiblingBranch(t, stages, chapterList)
                : null;

            return new SeriesActiveTaskDto(
                t.Id,
                t.ChapterId,
                r.ChapterNumber,
                r.ChapterTitle,
                t.PageId,
                pageNumber,
                t.PipelineStageId,
                r.StageName,
                r.StageOrder,
                r.IsApprovalGate,
                t.Status,
                assigneeUserId,
                assigneeName,
                lot?.AssignedRole,
                dueDate,
                isOverdue,
                t.StartedAt,
                t.ReadyAt,
                sub?.SubmittedAt,
                t.ReviewerUserId,
                reviewerName,
                openCrs,
                t.IsInputOutdated,
                awaiting,
                t.ReworkRound,
                reworkDue.GetValueOrDefault(t.Id));
        })
        .OrderBy(d => d.ChapterNumber)
        .ThenBy(d => d.PageNumber ?? 0)
        .ThenBy(d => d.StageOrder)
        .ToList();

        return Result<IReadOnlyList<SeriesActiveTaskDto>>.Success(dtos);
    }
}
