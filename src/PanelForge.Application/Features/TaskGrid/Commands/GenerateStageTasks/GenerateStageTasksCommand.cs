using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Assignments.Common;
using PanelForge.Application.Features.TaskGrid.Common;
using PanelForge.Application.Features.TaskGrid.Models;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.TaskGrid.Commands.GenerateStageTasks;

/// <summary>
/// Producer sinh các ô còn thiếu của lưới: mỗi công đoạn đang bật cấp Chương một ô, cấp Trang mỗi trang một ô.
/// Gọi lại nhiều lần an toàn: ô đã có giữ nguyên (theo Page.Id, không theo số trang), ô của trang đã xoá chuyển Cancelled.
/// </summary>
public sealed record GenerateStageTasksCommand(Guid ChapterId, Guid UserId) : IRequest<Result<GenerateStageTasksResultDto>>, ITransactionalCommand;

public sealed class GenerateStageTasksCommandHandler : IRequestHandler<GenerateStageTasksCommand, Result<GenerateStageTasksResultDto>>
{
    private readonly IPanelForgeDbContext _db;

    public GenerateStageTasksCommandHandler(IPanelForgeDbContext db) => _db = db;

    public async Task<Result<GenerateStageTasksResultDto>> Handle(GenerateStageTasksCommand cmd, CancellationToken ct)
    {
        static Result<GenerateStageTasksResultDto> Fail(string msg, string code) => Result<GenerateStageTasksResultDto>.Failure(msg, code);

        var chapter = await _db.Chapters.AsNoTracking().FirstOrDefaultAsync(c => c.Id == cmd.ChapterId, ct);
        if (chapter is null) return Fail("Chương này không tồn tại hoặc đã bị xoá.", ResultErrorCodes.NotFound);
        if (AssignmentRules.ChapterNotEditableReason(chapter) is { } locked) return Fail(locked, ResultErrorCodes.Conflict);

        if (await TaskGridRules.LockEditableChapterAsync(_db, chapter.Id, ct) is { } nowLocked)
            return Fail(nowLocked, ResultErrorCodes.Conflict);

        var allStages = await TaskGridRules.LoadStagesAsync(_db, chapter.SeriesId, ct);
        // Công đoạn cuối không có cổng duyệt (vd. "Approved") là trạng thái đích, không phải việc: không sinh ô (ô thừa kẹt duyệt chương).
        var stages = allStages.Where(s => s.IsEnabled && !(s.IsTerminal && !s.IsApprovalGate)).ToList();
        if (stages.Count == 0) return Fail("Series chưa có công đoạn nào đang bật.", ResultErrorCodes.Conflict);

        var pages = await _db.Pages.AsNoTracking().Where(p => p.ChapterId == chapter.Id)
            .Select(p => new { p.Id, p.PageNumber }).ToListAsync(ct);
        var pageIds = pages.Select(p => p.Id).ToList();
        var series = await _db.Series.AsNoTracking().FirstAsync(s => s.Id == chapter.SeriesId, ct);
        // TASK-53: kiểu "màu N trang đầu" chỉ sinh ô Color ở trang màu; trang khác đi xuyên qua Color (TaskGridRules.StagesForPage).
        // Kiểu khác giữ như cũ: Color bật (kể cả Producer tự bật cho series đen trắng) thì mọi trang có ô.
        var colorPageIds = pages.Where(p => series.IsColorPage(p.PageNumber)).Select(p => p.Id).ToHashSet();
        bool AppliesTo(PipelineStage stage, Guid pageId) =>
            series.ColorMode != SeriesColorMode.ColorFirstPages || !IsColorStage(stage) || colorPageIds.Contains(pageId);

        var existing = await _db.StageTasks.Where(t => t.ChapterId == chapter.Id).ToListAsync(ct);

        var created = 0;
        foreach (var stage in stages)
        {
            IEnumerable<Guid?> targets = stage.AssignmentGranularity == WorkflowEntityType.Chapter
                ? new Guid?[] { null }
                : pageIds.Where(id => AppliesTo(stage, id)).Select(id => (Guid?)id);
            foreach (var pageId in targets)
            {
                if (existing.FirstOrDefault(t => t.PipelineStageId == stage.Id && t.PageId == pageId) is { } found)
                {
                    // Công đoạn được bật lại: ô đã huỷ khi tắt được dùng lại ở trạng thái chưa giao
                    if (found.Status == StageTaskStatus.Cancelled) { found.Revive(); created++; }
                    continue;
                }
                var task = StageTask.Create(chapter.SeriesId, chapter.Id, stage.Id, pageId);
                task.CreatedBy = cmd.UserId.ToString();
                _db.StageTasks.Add(task);
                existing.Add(task);
                created++;
            }
        }

        var orphaned = existing
            // Trang đã xoá, ô chưa giao của công đoạn vừa tắt (vd. bỏ Thumbnail), hoặc ô Color chưa giao của trang không còn là trang màu
            .Where(t => t.Status != StageTaskStatus.Cancelled &&
                        ((t.PageId is { } pid && !pageIds.Contains(pid)) ||
                         (t.Status == StageTaskStatus.Unassigned &&
                          (stages.FirstOrDefault(s => s.Id == t.PipelineStageId) is not { } stage ||
                           (t.PageId is { } page && !AppliesTo(stage, page))))))
            .ToList();
        foreach (var task in orphaned) task.Cancel();
        await TaskGridRules.RefreshLotsAsync(_db, orphaned.Select(t => t.LotId), orphaned, ct);

        await _db.SaveChangesAsync(ct);
        return Result<GenerateStageTasksResultDto>.Success(
            new GenerateStageTasksResultDto(created, orphaned.Count, existing.Count(t => t.Status != StageTaskStatus.Cancelled)));
    }

    private static bool IsColorStage(PipelineStage stage) =>
        string.Equals(stage.Slug, "color", StringComparison.OrdinalIgnoreCase);
}
