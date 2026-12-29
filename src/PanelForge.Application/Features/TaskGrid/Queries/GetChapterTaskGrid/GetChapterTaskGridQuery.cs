using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.TaskGrid.Common;
using PanelForge.Application.Features.TaskGrid.Models;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.TaskGrid.Queries.GetChapterTaskGrid;

/// <summary>Lưới Trang × Công đoạn của một chương: công đoạn kèm tiền đề theo nhánh, trang, ô và lô.</summary>
public sealed record GetChapterTaskGridQuery(Guid ChapterId) : IRequest<Result<TaskGridDto>>;

public sealed class GetChapterTaskGridQueryHandler : IRequestHandler<GetChapterTaskGridQuery, Result<TaskGridDto>>
{
    private readonly IPanelForgeDbContext _db;

    public GetChapterTaskGridQueryHandler(IPanelForgeDbContext db) => _db = db;

    public async Task<Result<TaskGridDto>> Handle(GetChapterTaskGridQuery q, CancellationToken ct)
    {
        var chapter = await _db.Chapters.AsNoTracking().FirstOrDefaultAsync(c => c.Id == q.ChapterId, ct);
        if (chapter is null)
            return Result<TaskGridDto>.Failure("Chương này không tồn tại hoặc đã bị xoá.", ResultErrorCodes.NotFound);

        var stages = await TaskGridRules.LoadStagesAsync(_db, chapter.SeriesId, ct);
        var pages = await _db.Pages.AsNoTracking().Where(p => p.ChapterId == chapter.Id)
            .OrderBy(p => p.PageNumber).Select(p => new TaskGridPageDto(p.Id, p.PageNumber)).ToListAsync(ct);
        var tasks = await _db.StageTasks.AsNoTracking().Where(t => t.ChapterId == chapter.Id).ToListAsync(ct);
        var lots = await _db.StageTaskLots.AsNoTracking().Where(l => l.ChapterId == chapter.Id).ToListAsync(ct);
        var assigneeByLot = lots.ToDictionary(l => l.Id, l => l.AssigneeUserId);

        var stageDtos = stages.Select(s => new TaskGridStageDto(
            s.Id, s.Name, s.StageOrder, s.Track, s.AllowedRole, s.IsApprovalGate, s.AssignmentGranularity, s.IsEnabled,
            s.IsEnabled ? StageDependencies.DirectPrerequisites(s, stages).Select(p => p.Id).ToList() : [],
            s.Slug)).ToList();

        var summary = await TaskGridRules.SubmissionSummaryAsync(_db, tasks.Select(t => t.Id).ToList(), ct);
        // ASG-11: số liệu ô đang làm cho Producer quyết định bàn giao (khung đã có ảnh / tổng khung, hoạt động gần nhất, phiếu sửa mở).
        var pageIds = pages.Select(p => p.Id).ToList();
        var panelCount = await _db.Panels.AsNoTracking().Where(p => pageIds.Contains(p.PageId))
            .GroupBy(p => p.PageId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        var art = await _db.AssetReferences.AsNoTracking().Where(r => r.ChapterId == chapter.Id)
            .GroupBy(r => new { r.PageId, r.PipelineStageId })
            .Select(g => new { g.Key.PageId, g.Key.PipelineStageId, Panels = g.Where(r => r.PanelId != null).Select(r => r.PanelId).Distinct().Count(),
                Last = g.Max(r => r.CreatedAt) })
            .ToListAsync(ct);
        var taskIds = tasks.Select(t => t.Id).ToList();
        var openRequests = await _db.ChangeRequests.AsNoTracking()
            .Where(c => c.StageTaskId != null && taskIds.Contains(c.StageTaskId.Value)
                        && c.Status != ChangeRequestStatus.Verified && c.Status != ChangeRequestStatus.Rejected)
            .GroupBy(c => c.StageTaskId!.Value).Select(g => new { g.Key, Count = g.Count(), Due = g.Min(c => c.DueDate) })
            .ToDictionaryAsync(x => x.Key, ct);
        var stageById = stages.ToDictionary(s => s.Id);
        var lotById = lots.ToDictionary(l => l.Id);
        int? UpstreamDelayDays(StageTask t)
        {
            if (t.ReadyAt is not { } readyAt || !stageById.TryGetValue(t.PipelineStageId, out var stage)) return null;
            var prereqIds = StageDependencies.DirectPrerequisites(stage, TaskGridRules.StagesForPage(t.PageId, stages, tasks))
                .Select(p => p.Id).ToHashSet();
            if (prereqIds.Count == 0) return null;
            var delays = tasks
                .Where(u => prereqIds.Contains(u.PipelineStageId) && u.Status != StageTaskStatus.Cancelled
                            && (t.PageId is null || u.PageId is null || u.PageId == t.PageId))
                .Select(u => u.LotId is { } uLotId && lotById.TryGetValue(uLotId, out var uLot) ? uLot.DueDate : null)
                .OfType<DateTime>()
                .Select(uDue => (readyAt - uDue).Days)
                .ToList();
            return delays.Count == 0 ? null : Math.Max(0, delays.Max());
        }

        var taskDtos = tasks.Select(t => StageTaskDto.From(
            t,
            t.LotId is { } lotId && assigneeByLot.TryGetValue(lotId, out var assignee) ? assignee : null,
            t.Status is StageTaskStatus.Assigned or StageTaskStatus.ReworkRequired && !t.IsInputOutdated
                && TaskGridRules.PrerequisitesApproved(t, stages, tasks)) with
            {
                LastDecisionComment = summary.TryGetValue(t.Id, out var s) ? s.Comment : null,
                AttemptCount = summary.TryGetValue(t.Id, out var a) ? a.Attempts : 0,
                PanelCount = t.PageId is { } pid ? panelCount.GetValueOrDefault(pid) : 0,
                ArtPanelCount = art.FirstOrDefault(x => x.PageId == t.PageId && x.PipelineStageId == t.PipelineStageId)?.Panels ?? 0,
                OpenChangeRequestCount = openRequests.TryGetValue(t.Id, out var open) ? open.Count : 0,
                ReworkDueDate = open?.Due,
                LastActivityAt = new[]
                {
                    t.StartedAt, t.UpdatedAt,
                    art.FirstOrDefault(x => x.PageId == t.PageId && x.PipelineStageId == t.PipelineStageId)?.Last
                }.Max(),
                UpstreamDelayDays = UpstreamDelayDays(t),
            }).ToList();

        var now = DateTime.UtcNow;
        var lotDtos = lots.Select(l => StageTaskLotDto.From(l, tasks.Where(t => t.LotId == l.Id).ToList(), now)).ToList();

        return Result<TaskGridDto>.Success(new TaskGridDto(chapter.Id, stageDtos, pages, taskDtos, lotDtos));
    }
}
