using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.SeriesWork.Common;
using PanelForge.Application.Features.TaskGrid.Commands.RequestStageTaskChanges;
using PanelForge.Application.Features.TaskGrid.Common;
using PanelForge.Application.Features.TaskGrid.Models;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.TaskGrid.Queries.GetReworkCandidates;

/// <summary>
/// UHC-08 (spec V3 §12.2): ai sửa được ô khi người nộp đã rời. Gợi ý trước là người làm bước trước của trang, sau đó là người làm
/// cùng công đoạn ở trang kế bên. Người nhận phải đúng vai và khác người duyệt (BR-06).
/// </summary>
/// <param name="Layer">Lớp của mục yêu cầu sửa; null = chính ô đang duyệt.</param>
public sealed record GetReworkCandidatesQuery(Guid ChapterId, Guid TaskId, Guid UserId, ChangeRequestLayer? Layer = null)
    : IRequest<Result<ReworkCandidatesDto>>;

public sealed class GetReworkCandidatesQueryHandler(IPanelForgeDbContext db)
    : IRequestHandler<GetReworkCandidatesQuery, Result<ReworkCandidatesDto>>
{
    public async Task<Result<ReworkCandidatesDto>> Handle(GetReworkCandidatesQuery query, CancellationToken ct)
    {
        var chapterTasks = await db.StageTasks.AsNoTracking().Where(t => t.ChapterId == query.ChapterId).ToListAsync(ct);
        if (chapterTasks.FirstOrDefault(t => t.Id == query.TaskId) is not { } task)
            return Result<ReworkCandidatesDto>.Failure($"Ô {query.TaskId} không thuộc chương này.", ResultErrorCodes.NotFound);

        var workspaceId = await db.Series.Where(s => s.Id == task.SeriesId).Select(s => s.WorkspaceId).FirstOrDefaultAsync(ct);
        var stages = await TaskGridRules.LoadStagesAsync(db, task.SeriesId, ct);
        var target = query.Layer is { } layer ? RequestStageTaskChangesCommandHandler.TargetOf(task, layer, stages, chapterTasks) ?? task : task;
        var stage = stages.First(s => s.Id == target.PipelineStageId);

        var holders = await db.StageTaskLots.AsNoTracking().Where(l => l.ChapterId == query.ChapterId)
            .ToDictionaryAsync(l => l.Id, l => l.AssigneeUserId, ct);
        Guid? HolderOf(StageTask? t) => t?.LotId is { } id && holders.TryGetValue(id, out var user) ? user : null;

        var active = await SeriesCapabilities.ActiveUserIdsAsync(db, workspaceId, ct);
        var holder = HolderOf(target) ?? HolderOf(task);
        // Plan 41: người nhận là thành viên nhận được việc và không bị luật xung đột chặn ở loại việc của công đoạn
        var stageRole = stage.AllowedRole ?? WorkspaceRole.Member;
        var roles = (await WorkConflictValidator.EligibleUserIdsAsync(db, task.SeriesId,
                active.Where(id => id != query.UserId && id != holder), stageRole, ct, query.ChapterId))
            .ToDictionary(id => id, _ => stageRole);

        var pageNumbers = await db.Pages.AsNoTracking().Where(p => p.ChapterId == query.ChapterId).ToDictionaryAsync(p => p.Id, p => p.PageNumber, ct);
        int? NumberOf(StageTask t) => t.PageId is { } id && pageNumbers.TryGetValue(id, out var number) ? number : null;
        var previousStages = StageDependencies.DirectPrerequisites(stage, TaskGridRules.StagesForPage(target.PageId, stages, chapterTasks))
            .OrderByDescending(s => s.StageOrder).Select(s => s.Id).ToList();
        var previous = previousStages.Select(id => HolderOf(chapterTasks.FirstOrDefault(t => t.PipelineStageId == id && t.PageId == target.PageId)))
            .Select(id => (Id: id, Reason: ReworkSuggestionReason.PreviousStage));
        var neighbors = NumberOf(target) is { } page
            ? chapterTasks.Where(t => t.PipelineStageId == stage.Id && NumberOf(t) is { } n && Math.Abs(n - page) == 1).OrderBy(NumberOf)
                .Select(t => (Id: HolderOf(t), Reason: ReworkSuggestionReason.NeighborPage))
            : [];
        var suggested = previous.Concat(neighbors).Where(s => s.Id is { } id && roles.ContainsKey(id)).DistinctBy(s => s.Id).ToList();

        var ids = roles.Keys.Append(holder ?? Guid.Empty).ToList();
        var names = await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        string NameOf(Guid id) => names.GetValueOrDefault(id, "");
        return Result<ReworkCandidatesDto>.Success(new ReworkCandidatesDto(
            target.Id, holder, holder is { } h ? NameOf(h) : null, holder is { } left && !active.Contains(left),
            suggested.Select(s => new ReworkSuggestionDto(s.Id!.Value, NameOf(s.Id.Value), s.Reason)).ToList(),
            roles.Select(r => new ReworkReceiverDto(r.Key, NameOf(r.Key), r.Value)).OrderBy(r => r.FullName).ToList()));
    }
}
