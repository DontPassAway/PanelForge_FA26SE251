using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.TaskGrid.Commands.UpdateStageTaskLot;
using PanelForge.Application.Features.TaskGrid.Common;
using PanelForge.Application.Features.TaskGrid.Models;
using PanelForge.Application.Features.TaskGrid.Queries.GetAutoAssignPlan;
using PanelForge.Application.Features.Workspaces.Common;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.TaskGrid.Queries.PreviewLotDueChange;

/// <summary>
/// Plan 43 C3: xem trước khâu sau bị ảnh hưởng và ngày xong dự kiến khi Producer định dời hạn một lô.
/// </summary>
public sealed record PreviewLotDueChangeQuery(Guid ChapterId, Guid LotId, DateTime NewDueDate)
    : IRequest<Result<LotDueChangePreviewDto>>;

public sealed class PreviewLotDueChangeQueryHandler(IPanelForgeDbContext db)
    : IRequestHandler<PreviewLotDueChangeQuery, Result<LotDueChangePreviewDto>>
{
    public async Task<Result<LotDueChangePreviewDto>> Handle(PreviewLotDueChangeQuery q, CancellationToken ct)
    {
        if (q.NewDueDate == default)
            return Result<LotDueChangePreviewDto>.Failure("Cần truyền ngày hạn mới.", ResultErrorCodes.Validation);

        var chapter = await db.Chapters.AsNoTracking().FirstOrDefaultAsync(c => c.Id == q.ChapterId, ct);
        if (chapter is null)
            return Result<LotDueChangePreviewDto>.Failure("Chương này không tồn tại hoặc đã bị xoá.", ResultErrorCodes.NotFound);

        var lot = await db.StageTaskLots.AsNoTracking().FirstOrDefaultAsync(l => l.Id == q.LotId && l.ChapterId == chapter.Id, ct);
        if (lot is null)
            return Result<LotDueChangePreviewDto>.Failure("Lô việc này không thuộc chương đang xem.", ResultErrorCodes.NotFound);

        var newDue = q.NewDueDate.Kind == DateTimeKind.Unspecified
            ? DateTime.SpecifyKind(q.NewDueDate, DateTimeKind.Utc)
            : q.NewDueDate.ToUniversalTime();

        var workspaceId = await db.Series.AsNoTracking().Where(x => x.Id == chapter.SeriesId).Select(x => x.WorkspaceId).FirstAsync(ct);
        var calendar = await StudioCalendar.LoadAsync(db, workspaceId, ct);
        var stages = await TaskGridRules.LoadStagesAsync(db, chapter.SeriesId, ct);
        var stageById = stages.ToDictionary(s => s.Id);
        var generated = stages.Where(s => s.IsEnabled && !(s.IsTerminal && !s.IsApprovalGate)).ToList();
        var chapterTasks = await db.StageTasks.AsNoTracking().Where(t => t.ChapterId == chapter.Id).ToListAsync(ct);
        var activeLots = await db.StageTaskLots.AsNoTracking()
            .Where(l => l.ChapterId == chapter.Id && l.Status == StageTaskLotStatus.Active && l.DueDate != null)
            .ToDictionaryAsync(l => l.Id, ct);
        var pageNumbers = await db.Pages.AsNoTracking()
            .Where(p => p.ChapterId == chapter.Id)
            .ToDictionaryAsync(p => p.Id, p => p.PageNumber, ct);

        var downstreamTasks = TaskGridRules.DownstreamTasksForLot(lot.Id, stages, chapterTasks);
        var downstreamGroups = downstreamTasks
            .Where(t => t.LotId is { } id && activeLots.ContainsKey(id))
            .GroupBy(t => t.LotId!.Value)
            .Select(g => new
            {
                Lot = activeLots[g.Key],
                Stage = stageById.GetValueOrDefault(activeLots[g.Key].PipelineStageId),
                Tasks = g.ToList()
            })
            .Where(x => x.Stage is not null)
            .OrderBy(x => x.Stage!.StageOrder)
            .ThenBy(x => x.Lot.DueDate)
            .ThenBy(x => x.Lot.Id)
            .ToList();

        // Tính hạn tiền đề hiệu dụng theo thứ tự công đoạn: nếu khâu trước đã trễ qua hạn của nó thì kéo khâu sau theo.
        var effectivePredDue = new Dictionary<Guid, DateTime> { [lot.Id] = newDue };
        var impacts = new List<LotDueImpactDto>();
        foreach (var item in downstreamGroups)
        {
            var dStage = item.Stage!;
            var currentDue = item.Lot.DueDate!.Value.Kind == DateTimeKind.Unspecified
                ? DateTime.SpecifyKind(item.Lot.DueDate.Value, DateTimeKind.Utc)
                : item.Lot.DueDate.Value.ToUniversalTime();

            var predDue = item.Tasks
                .SelectMany(dt =>
                {
                    var prereqIds = StageDependencies.DirectPrerequisites(
                        dStage, TaskGridRules.StagesForPage(dt.PageId, stages, chapterTasks)).Select(p => p.Id).ToHashSet();
                    return chapterTasks.Where(u => prereqIds.Contains(u.PipelineStageId)
                        && u.Status != StageTaskStatus.Cancelled
                        && (dt.PageId is null || u.PageId is null || u.PageId == dt.PageId));
                })
                .Select(u => u.LotId is { } uLotId && effectivePredDue.TryGetValue(uLotId, out var eff) ? (DateTime?)eff : null)
                .OfType<DateTime>()
                .DefaultIfEmpty(newDue)
                .Max();

            effectivePredDue[item.Lot.Id] = predDue > currentDue ? predDue : currentDue;

            var availableDaysAfter = calendar.WorkdaysBetween(predDue, currentDue);
            var need = dStage.EstimatedDurationDays ?? GetAutoAssignPlanQueryHandler.DefaultStageDays;
            var pages = item.Tasks
                .Where(t => t.PageId is not null && pageNumbers.ContainsKey(t.PageId.Value))
                .Select(t => pageNumbers[t.PageId!.Value]).Distinct().Order().ToList();

            impacts.Add(new LotDueImpactDto(
                item.Lot.Id, dStage.Name, currentDue, availableDaysAfter, availableDaysAfter < need, pages, need));
        }

        var deltaDays = lot.DueDate is { } oldDue ? UpdateStageTaskLotCommandHandler.ShiftWorkdays(calendar, oldDue, newDue) : 0;
        var finishDates = new List<DateOnly>();
        if (stageById.TryGetValue(lot.PipelineStageId, out var lotStage))
        {
            var daysAfter = generated.Any(s => s.Id == lotStage.Id)
                ? GetAutoAssignPlanQueryHandler.DaysAfter(lotStage, generated) : 0;
            finishDates.Add(DateOnly.FromDateTime(calendar.AddWorkdays(newDue, daysAfter)));
        }
        foreach (var item in downstreamGroups)
        {
            var dStage = item.Stage!;
            var daysAfter = generated.Any(s => s.Id == dStage.Id)
                ? GetAutoAssignPlanQueryHandler.DaysAfter(dStage, generated) : 0;
            var shiftedDue = calendar.AddWorkdays(item.Lot.DueDate!.Value, deltaDays);
            finishDates.Add(DateOnly.FromDateTime(calendar.AddWorkdays(shiftedDue, daysAfter)));
        }

        DateOnly? projectedFinish = finishDates.Count > 0 ? finishDates.Max() : DateOnly.FromDateTime(newDue);
        var passesRelease = chapter.TargetReleaseDate is not { } release || projectedFinish <= release;
        return Result<LotDueChangePreviewDto>.Success(new(impacts, projectedFinish, passesRelease));
    }
}
