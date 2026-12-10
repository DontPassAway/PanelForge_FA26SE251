using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Assignments.Models;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Assignments.Queries.GetChangeRequestsByChapter;

/// <summary>Danh sách yêu cầu sửa của Chapter (UC-17), lọc tuỳ chọn theo việc, trạng thái, người chịu trách nhiệm. Quá hạn nằm ở <c>dueDate</c>.</summary>
public sealed record GetChangeRequestsByChapterQuery(
    Guid ChapterId,
    Guid? AssignmentId = null,
    ChangeRequestStatus? Status = null,
    Guid? ResponsibleUserId = null,
    Guid? StageTaskId = null   // ô lưới V3; assignmentId cũng khớp ô lưới để client cũ dùng được
) : IRequest<Result<IReadOnlyList<ChangeRequestDto>>>;

public sealed class GetChangeRequestsByChapterQueryHandler
    : IRequestHandler<GetChangeRequestsByChapterQuery, Result<IReadOnlyList<ChangeRequestDto>>>
{
    private readonly IPanelForgeDbContext _db;

    public GetChangeRequestsByChapterQueryHandler(IPanelForgeDbContext db) => _db = db;

    public async Task<Result<IReadOnlyList<ChangeRequestDto>>> Handle(GetChangeRequestsByChapterQuery q, CancellationToken ct)
    {
        if (!await _db.Chapters.AsNoTracking().AnyAsync(c => c.Id == q.ChapterId, ct))
            return Result<IReadOnlyList<ChangeRequestDto>>.Failure($"Chapter {q.ChapterId} không tồn tại.", ResultErrorCodes.NotFound);

        var query = _db.ChangeRequests.AsNoTracking().Where(c => c.ChapterId == q.ChapterId);
        if (q.AssignmentId is { } assignmentId) query = query.Where(c => c.StageTaskId == assignmentId);
        if (q.StageTaskId is { } stageTaskId) query = query.Where(c => c.StageTaskId == stageTaskId);
        if (q.Status is { } status) query = query.Where(c => c.Status == status);
        if (q.ResponsibleUserId is { } responsible) query = query.Where(c => c.ResponsibleUserId == responsible);

        var rows = await query.OrderBy(c => c.CreatedAt).ToListAsync(ct);

        // Trang + công đoạn để màn làm việc đưa người sửa tới đúng chỗ ("Xem vị trí").
        // Khung được khoanh → trang của khung; nếu không thì trang của ô bị trả về (null với ô cấp chương).
        var taskIds = rows.Where(r => r.StageTaskId != null).Select(r => r.StageTaskId!.Value).Distinct().ToList();
        var tasks = await _db.StageTasks.AsNoTracking()
            .Where(t => taskIds.Contains(t.Id))
            .Select(t => new { t.Id, t.PageId, t.PipelineStageId })
            .ToDictionaryAsync(t => t.Id, ct);
        var panelIds = rows.Where(r => r.PanelId != null).Select(r => r.PanelId!.Value).Distinct().ToList();
        var panelPage = await _db.Panels.AsNoTracking()
            .Where(p => panelIds.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, p => p.PageId, ct);

        Guid? PageOf(Domain.Entities.Workflow.ChangeRequest c)
        {
            if (c.PanelId is { } pid && panelPage.TryGetValue(pid, out var fromPanel)) return fromPanel;
            return c.StageTaskId is { } tid && tasks.TryGetValue(tid, out var task) ? task.PageId : null;
        }

        return Result<IReadOnlyList<ChangeRequestDto>>.Success(rows.Select(c => ChangeRequestDto.From(c) with
        {
            PageId = PageOf(c),
            PipelineStageId = c.StageTaskId is { } tid && tasks.TryGetValue(tid, out var task) ? task.PipelineStageId : null,
        }).ToList());
    }
}
