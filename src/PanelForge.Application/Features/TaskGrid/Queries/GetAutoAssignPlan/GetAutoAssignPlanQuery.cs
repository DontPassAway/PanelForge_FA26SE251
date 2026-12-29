using MediatR;
using PanelForge.Application.Features.SeriesWork.Common;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Assignments.Common;
using PanelForge.Application.Features.TaskGrid.Common;
using PanelForge.Application.Features.TaskGrid.Models;
using PanelForge.Application.Features.Workspaces.Common;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;
using PanelForge.Domain.Rules;

namespace PanelForge.Application.Features.TaskGrid.Queries.GetAutoAssignPlan;

/// <summary>
/// Lập phương án giao các ô chưa giao của chương; không ghi gì. Người dùng xác nhận bằng POST /lots.
/// ASG-10: trang có trong kế hoạch chia việc của chương (lưu ở Gate 1) giao đúng người và hạn của kế hoạch, như R1.
/// Khối lượng một ô = số panel của trang (tối thiểu 1). Trang đã có người làm ở công đoạn trước gần nhất thì giữ đúng người đó;
/// các ô còn lại chia dải trang liền nhau sao cho tổng khối lượng việc chưa xong trong Workspace cân nhau.
/// Hoà thì ưu tiên người được giao lâu nhất trước, để phần dư không luôn rơi vào cùng một người.
/// </summary>
public sealed record GetAutoAssignPlanQuery(Guid ChapterId) : IRequest<Result<AutoAssignPlanDto>>;

public sealed class GetAutoAssignPlanQueryHandler : IRequestHandler<GetAutoAssignPlanQuery, Result<AutoAssignPlanDto>>
{
    private readonly IPanelForgeDbContext _db;

    public GetAutoAssignPlanQueryHandler(IPanelForgeDbContext db) => _db = db;

    public async Task<Result<AutoAssignPlanDto>> Handle(GetAutoAssignPlanQuery q, CancellationToken ct)
    {
        var chapter = await _db.Chapters.AsNoTracking().FirstOrDefaultAsync(c => c.Id == q.ChapterId, ct);
        if (chapter is null)
            return Result<AutoAssignPlanDto>.Failure("Chương này không tồn tại hoặc đã bị xoá.", ResultErrorCodes.NotFound);
        if (AssignmentRules.ChapterNotEditableReason(chapter) is { } locked)
            return Result<AutoAssignPlanDto>.Failure(locked, ResultErrorCodes.Conflict);
        if (AssignmentRules.ProductionNotStartedReason(chapter) is { } notStarted)
            return Result<AutoAssignPlanDto>.Failure(notStarted, ResultErrorCodes.Conflict);

        var workspaceId = await _db.Series.AsNoTracking()
            .Where(s => s.Id == chapter.SeriesId).Select(s => s.WorkspaceId).FirstAsync(ct);
        var seriesIds = await _db.Series.AsNoTracking()
            .Where(s => s.WorkspaceId == workspaceId).Select(s => s.Id).ToListAsync(ct);
        // Plan 41: ứng viên là thành viên Studio nhận được việc; theo từng công đoạn lọc luật xung đột (risk 6)
        var assignable = await SeriesCapabilities.AssignableUserIdsAsync(_db, workspaceId, ct);
        var memberIds = assignable.ToList();
        var names = await _db.Users.AsNoTracking().Where(u => memberIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => u.FullName, ct);

        var openCells = await (
                from t in _db.StageTasks.AsNoTracking()
                join l in _db.StageTaskLots.AsNoTracking() on t.LotId equals (Guid?)l.Id
                where memberIds.Contains(l.AssigneeUserId) && seriesIds.Contains(t.SeriesId)
                      && t.Status != StageTaskStatus.Approved && t.Status != StageTaskStatus.Cancelled
                select new { l.AssigneeUserId, t.PageId }).ToListAsync(ct);
        var lastAssigned = (await _db.StageTaskLots.AsNoTracking()
                .Where(l => memberIds.Contains(l.AssigneeUserId))
                .Select(l => new { l.AssigneeUserId, l.CreatedAt }).ToListAsync(ct))
            .GroupBy(l => l.AssigneeUserId).ToDictionary(g => g.Key, g => g.Max(l => l.CreatedAt));

        var pageNumbers = await _db.Pages.AsNoTracking().Where(p => p.ChapterId == chapter.Id)
            .ToDictionaryAsync(p => p.Id, p => p.PageNumber, ct);
        var weightedPageIds = openCells.Where(c => c.PageId != null).Select(c => c.PageId!.Value)
            .Concat(pageNumbers.Keys).Distinct().ToList();
        var panelCounts = (await _db.Panels.AsNoTracking().Where(p => weightedPageIds.Contains(p.PageId))
                .Select(p => p.PageId).ToListAsync(ct))
            .GroupBy(id => id).ToDictionary(g => g.Key, g => g.Count());
        int Weight(Guid? pageId) => pageId is { } id ? Math.Max(1, panelCounts.GetValueOrDefault(id)) : 1;

        var openCount = memberIds.ToDictionary(id => id, id => openCells.Count(c => c.AssigneeUserId == id));
        var openUnits = memberIds.ToDictionary(id => id, id => openCells.Where(c => c.AssigneeUserId == id).Sum(c => Weight(c.PageId)));
        var load = new Dictionary<Guid, int>(openUnits);

        var stages = await TaskGridRules.LoadStagesAsync(_db, chapter.SeriesId, ct);
        var stageOrder = stages.ToDictionary(s => s.Id, s => s.StageOrder);
        var tasks = await _db.StageTasks.AsNoTracking().Where(t => t.ChapterId == chapter.Id).ToListAsync(ct);
        var assigneeByLot = await _db.StageTaskLots.AsNoTracking().Where(l => l.ChapterId == chapter.Id)
            .ToDictionaryAsync(l => l.Id, l => l.AssigneeUserId, ct);

        // Người đang giữ từng trang theo công đoạn (cả ô đã giao và ô vừa lập phương án)
        var owners = new List<(Guid PageId, int Order, Guid UserId)>();
        foreach (var t in tasks)
            if (t.LotId is { } lotId && t.PageId is { } pageId && t.Status != StageTaskStatus.Cancelled
                && assigneeByLot.TryGetValue(lotId, out var owner) && stageOrder.TryGetValue(t.PipelineStageId, out var order))
                owners.Add((pageId, order, owner));

        var generated = stages.Where(s => s.IsEnabled && !(s.IsTerminal && !s.IsApprovalGate)).ToList();
        var calendar = await StudioCalendar.LoadAsync(_db, workspaceId, ct);
        var lots = new List<AutoAssignLotDto>();
        var skipped = new List<AutoAssignSkippedDto>();
        var unassigned = tasks.Where(t => t.AwaitsAssignee).ToList();

        var planned = new Dictionary<Guid, HashSet<WorkType>>();
        foreach (var stage in stages.Where(s => s.IsEnabled))
        {
            var cells = unassigned.Where(t => t.PipelineStageId == stage.Id)
                .OrderBy(t => t.PageId is { } id ? pageNumbers.GetValueOrDefault(id) : 0).ToList();
            if (cells.Count == 0) continue;

            if (stage.AllowedRole is not { } role)
            {
                skipped.Add(new(stage.Id, stage.Name, cells.Count, "Công đoạn chưa cấu hình vai trò phụ trách."));
                continue;
            }
            // Ưu tiên người đang ở khe loại việc của stage; khe trống thì mọi người không bị luật xung đột chặn
            var eligible = await WorkConflictValidator.EligibleUserIdsAsync(_db, chapter.SeriesId, assignable, role, ct, chapter.Id);
            // Cùng một phương án không xếp một người vừa Vẽ/Chữ vừa Duyệt (áp phương án sẽ bị 409 cả lô)
            if (WorkTypes.FromRole(role) is { } stageType)
                eligible.RemoveWhere(id => planned.TryGetValue(id, out var taken)
                    && WorkConflictRules.Check(taken, taken.Contains(WorkType.Review), stageType) is not null);
            var holders = (await SeriesCapabilities.UserIdsWithRoleAsync(_db, workspaceId, chapter.SeriesId, role, ct)).Where(eligible.Contains).ToList();
            if (holders.Count == 0) holders = [.. eligible];
            var candidates = holders.Distinct()
                .OrderBy(id => lastAssigned.TryGetValue(id, out var at) ? at : DateTime.MinValue).ThenBy(id => id).ToList();
            if (candidates.Count == 0)
            {
                skipped.Add(new(stage.Id, stage.Name, cells.Count, $"Không có thành viên Active vai trò {role}."));
                continue;
            }

            var picked = candidates.ToDictionary(id => id, _ => new List<StageTask>());
            var rest = new List<StageTask>();
            foreach (var cell in cells)
            {
                // Giữ người đã làm đúng trang này ở công đoạn trước gần nhất
                var previous = cell.PageId is { } pageId
                    ? owners.Where(o => o.PageId == pageId && o.Order < stage.StageOrder && picked.ContainsKey(o.UserId))
                        .OrderByDescending(o => o.Order).Select(o => (Guid?)o.UserId).FirstOrDefault()
                    : null;
                if (previous is { } keep) picked[keep].Add(cell);
                else rest.Add(cell);
            }
            foreach (var (userId, list) in picked) load[userId] += list.Sum(c => Weight(c.PageId));

            if (rest.Count > 0)
            {
                // Chỉ tiêu khối lượng: từng ô cho người đang nhẹ nhất (hoà thì người được giao lâu nhất), rồi cắt dải liền nhau
                var target = candidates.ToDictionary(id => id, _ => 0);
                foreach (var cell in rest)
                    target[candidates.MinBy(id => load[id] + target[id])] += Weight(cell.PageId);

                var queue = new Queue<Guid>(candidates.Where(id => target[id] > 0));
                var current = queue.Dequeue();
                var given = 0;
                foreach (var cell in rest)
                {
                    var w = Weight(cell.PageId);
                    if (given > 0 && given + w / 2.0 > target[current] && queue.Count > 0)
                    {
                        current = queue.Dequeue();
                        given = 0;
                    }
                    picked[current].Add(cell);
                    given += w;
                    load[current] += w;
                }
            }

            var stageDue = PlanDueDate(chapter.TargetReleaseDate, stage, generated, DateTime.UtcNow, calendar);
            foreach (var userId in candidates.Where(id => picked[id].Count > 0))
            {
                if (WorkTypes.FromRole(role) is { } plannedType)
                    (planned.TryGetValue(userId, out var set) ? set : planned[userId] = []).Add(plannedType);
                var due = stageDue;
                var part = picked[userId].OrderBy(t => t.PageId is { } id ? pageNumbers.GetValueOrDefault(id) : 0).ToList();
                var pages = part.Where(t => t.PageId is not null && pageNumbers.ContainsKey(t.PageId.Value))
                    .Select(t => pageNumbers[t.PageId!.Value]).ToList();
                lots.Add(new(stage.Id, stage.Name, userId, names.GetValueOrDefault(userId, ""), role,
                    part.Select(t => t.Id).ToList(), pages, openCount.GetValueOrDefault(userId),
                    part.Sum(t => Weight(t.PageId)), openUnits.GetValueOrDefault(userId), due));
                foreach (var t in part.Where(t => t.PageId is not null)) owners.Add((t.PageId!.Value, stage.StageOrder, userId));
            }
        }

        return Result<AutoAssignPlanDto>.Success(new(chapter.Id, unassigned.Count, lots, skipped));
    }

    /// <summary>Số ngày ước tính của công đoạn chưa cấu hình, cùng mặc định với hạn gợi ý ở Gate 1 (A8).</summary>
    internal const int DefaultStageDays = 3;

    /// <summary>
    /// Hạn gợi ý = 23:59 giờ Studio của ngày phát hành dự kiến, lùi số ngày làm việc của đường dài nhất từ sau công đoạn này
    /// tới công đoạn cuối (nhánh song song chạy cùng lúc nên chỉ tính nhánh dài nhất). Rơi vào ngày nghỉ thì lùi về ngày làm
    /// việc trước (SWS-D18). Không có ngày phát hành thì không gợi ý.
    /// </summary>
    internal static DateTime? SuggestedDueDate(DateOnly? releaseDate, PipelineStage stage, IReadOnlyList<PipelineStage> generated,
        StudioCalendar calendar)
    {
        if (releaseDate is not { } release) return null;
        return calendar.PreviousWorkdayEnd(calendar.AddWorkdays(calendar.DayEnd(release), -DaysAfter(stage, generated)));
    }

    /// <summary>
    /// ASG-09: phương án giao luôn có hạn. Hạn theo ngày phát hành nếu còn ở tương lai,
    /// không thì 23:59 giờ Studio hôm nay cộng số ngày làm việc của đường dài nhất từ đầu tới hết công đoạn này.
    /// </summary>
    internal static DateTime PlanDueDate(DateOnly? releaseDate, PipelineStage stage, IReadOnlyList<PipelineStage> generated,
        DateTime now, StudioCalendar calendar)
    {
        if (SuggestedDueDate(releaseDate, stage, generated, calendar) is { } byRelease && byRelease > now) return byRelease;
        return calendar.AddWorkdays(calendar.DayEnd(calendar.LocalDate(now)), Math.Max(1, DaysThrough(stage, generated)));
    }

    private static int Days(PipelineStage stage) => stage.EstimatedDurationDays ?? DefaultStageDays;

    /// <summary>R(s): số ngày dài nhất từ sau <paramref name="stage"/> tới công đoạn cuối.</summary>
    internal static int DaysAfter(PipelineStage stage, IReadOnlyList<PipelineStage> generated)
    {
        var successors = generated.ToDictionary(s => s.Id, _ => new List<PipelineStage>());
        foreach (var s in generated)
            foreach (var p in StageDependencies.DirectPrerequisites(s, generated))
                if (successors.TryGetValue(p.Id, out var list)) list.Add(s);
        var memo = new Dictionary<Guid, int>();
        int After(PipelineStage s) => memo.TryGetValue(s.Id, out var d) ? d
            : memo[s.Id] = successors.GetValueOrDefault(s.Id, []).Select(n => Days(n) + After(n)).DefaultIfEmpty(0).Max();
        return After(stage);
    }

    /// <summary>C(s): số ngày dài nhất từ đầu tới hết <paramref name="stage"/>.</summary>
    internal static int DaysThrough(PipelineStage stage, IReadOnlyList<PipelineStage> generated)
    {
        var memo = new Dictionary<Guid, int>();
        int Through(PipelineStage s) => memo.TryGetValue(s.Id, out var d) ? d
            : memo[s.Id] = Days(s) + StageDependencies.DirectPrerequisites(s, generated).Select(Through).DefaultIfEmpty(0).Max();
        return Through(stage);
    }
}
