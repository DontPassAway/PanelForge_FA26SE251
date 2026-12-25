using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.TaskGrid.Common;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Panels.Common;

/// <summary>
/// ASG-04: khung đổi toạ độ sau khi công đoạn vẽ đầu tiên (Pencil) của trang đã duyệt thì ô công đoạn sau đã bắt đầu đang làm trên
/// bố cục cũ: gắn cờ đầu vào lỗi thời để qua Impact Review, như khi mở lại ô. Pencil chưa duyệt hoặc đang mở lại thì dời khung là
/// việc bình thường của Pencil, và lúc mở lại ô hạ nguồn đã được xử lý.
/// </summary>
internal static class LayoutChangeImpact
{
    /// <summary>Gọi trước SaveChanges của thao tác đổi bố cục, chỉ với các khung thật sự đổi toạ độ.</summary>
    public static async Task FlagAsync(
        IPanelForgeDbContext db, Guid chapterId, Guid pageId, IReadOnlyCollection<Guid> panelIds, Guid userId, CancellationToken ct)
    {
        if (panelIds.Count == 0) return;
        var chapterTasks = await db.StageTasks.Where(t => t.ChapterId == chapterId).ToListAsync(ct);
        if (chapterTasks.Count == 0) return;

        var stages = await TaskGridRules.LoadStagesAsync(db, chapterTasks[0].SeriesId, ct);
        var layout = (from t in chapterTasks
                      where t.PageId == pageId && t.Status != StageTaskStatus.Cancelled
                      join s in stages on t.PipelineStageId equals s.Id
                      where s.AllowedRole == WorkspaceRole.Artist
                      orderby s.StageOrder
                      select new { Task = t, s.Name }).FirstOrDefault();
        if (layout is not { Task.Status: StageTaskStatus.Approved }) return;

        var reason = $"Bố cục khung đã đổi sau khi {layout.Name} được duyệt.";
        var outdated = TaskGridRules.Downstream(layout.Task, stages, chapterTasks).Where(cell =>
        {
            var wasOutdated = cell.IsInputOutdated;
            cell.MarkInputOutdated(reason, cell.PageId == pageId ? panelIds : null);
            return cell.IsInputOutdated && !wasOutdated;
        }).ToList();
        foreach (var cell in outdated) cell.UpdatedBy = userId.ToString();

        var assigneeByLot = await TaskGridNotifications.AssigneesByLotAsync(db, outdated, ct);
        foreach (var group in outdated.Where(t => t.LotId is not null)
                     .GroupBy(t => assigneeByLot.GetValueOrDefault(t.LotId!.Value)).Where(g => g.Key != Guid.Empty && g.Key != userId))
            db.Notifications.Add(TaskGridNotifications.InputOutdated(group.Key, chapterId, group.Count(), reason));
    }
}
