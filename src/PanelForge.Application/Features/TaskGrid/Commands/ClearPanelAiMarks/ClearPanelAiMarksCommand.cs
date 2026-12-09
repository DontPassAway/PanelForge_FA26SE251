using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Assignments.Common;
using PanelForge.Domain.Entities.Assets;

namespace PanelForge.Application.Features.TaskGrid.Commands.ClearPanelAiMarks;

/// <summary>
/// Editor/Producer gỡ dấu "dựa trên AI" / "từng tải AI" theo từng panel khi duyệt bản nộp theo trang (TASK-425.28, KE_HOACH mục 4, 7, 19),
/// tất cả hoặc không. Mỗi version chọn gỡ luôn các version trước của cùng (trang, panel, bước) còn dấu tải AI, vì luật 2 và cờ trang
/// tính mọi version của bước. Ảnh AI dùng nguyên ("Dùng ảnh này") không gỡ được. Ghi người gỡ và thời điểm (BR-01, ghi một lần).
/// BR-06: không gỡ dấu bản mình tải lên hoặc ô mình đang giữ. Không đụng dấu PassWithMark của lần nộp (vẫn cần xác nhận riêng).
/// Trả Id các version đã gỡ.
/// </summary>
public sealed record ClearPanelAiMarksCommand(Guid ChapterId, IReadOnlyList<Guid> AssetReferenceIds, Guid UserId)
    : IRequest<Result<IReadOnlyList<Guid>>>, ITransactionalCommand;

public sealed class ClearPanelAiMarksCommandHandler : IRequestHandler<ClearPanelAiMarksCommand, Result<IReadOnlyList<Guid>>>
{
    private readonly IPanelForgeDbContext _db;

    public ClearPanelAiMarksCommandHandler(IPanelForgeDbContext db) => _db = db;

    public async Task<Result<IReadOnlyList<Guid>>> Handle(ClearPanelAiMarksCommand cmd, CancellationToken ct)
    {
        static Result<IReadOnlyList<Guid>> Fail(string msg, string code = ResultErrorCodes.Validation) =>
            Result<IReadOnlyList<Guid>>.Failure(msg, code);

        var ids = cmd.AssetReferenceIds.Distinct().ToList();
        if (ids.Count == 0) return Fail("Cần ít nhất một version để gỡ dấu.");

        var chapter = await _db.Chapters.AsNoTracking().FirstOrDefaultAsync(c => c.Id == cmd.ChapterId, ct);
        if (chapter is null) return Fail($"Chapter {cmd.ChapterId} không tồn tại.", ResultErrorCodes.NotFound);
        if (AssignmentRules.ChapterNotEditableReason(chapter) is { } locked) return Fail(locked, ResultErrorCodes.Conflict);

        await _db.LockChapterAsync(chapter.Id, ct);

        var selected = await _db.AssetReferences.Where(r => ids.Contains(r.Id) && r.ChapterId == chapter.Id).ToListAsync(ct);
        if (selected.Count != ids.Count) return Fail("Có version không thuộc chương này.", ResultErrorCodes.NotFound);
        var pageIds = selected.Select(r => r.PageId).Distinct().ToList();
        var stageIds = selected.Select(r => r.PipelineStageId).Distinct().ToList();
        var slotRefs = await _db.AssetReferences
            .Where(r => r.ChapterId == chapter.Id && pageIds.Contains(r.PageId) && stageIds.Contains(r.PipelineStageId)).ToListAsync(ct);
        var assignees = await (from t in _db.StageTasks.AsNoTracking()
                               join l in _db.StageTaskLots.AsNoTracking() on t.LotId equals (Guid?)l.Id
                               where t.ChapterId == chapter.Id && stageIds.Contains(t.PipelineStageId)
                               select new { t.PageId, t.PipelineStageId, l.AssigneeUserId }).ToListAsync(ct);

        // Kiểm tra hết trước khi ghi, báo đủ mọi version vướng một lượt
        var toClear = new Dictionary<Guid, AssetReference>();
        var blocked = new List<(string Message, string Code)>();
        foreach (var s in selected)
        {
            var versions = slotRefs.Where(r => r.PageId == s.PageId && r.PanelId == s.PanelId && r.PipelineStageId == s.PipelineStageId
                                               && r.VersionNumber <= s.VersionNumber && r.CanClearAiMark).ToList();
            var holdsTask = assignees.Any(a => a.PipelineStageId == s.PipelineStageId && (a.PageId is null || a.PageId == s.PageId)
                                               && a.AssigneeUserId == cmd.UserId);
            if (holdsTask || versions.Any(r => r.UploadedByUserId == cmd.UserId))
                blocked.Add(($"Version {s.Id}: không được tự gỡ dấu AI bản mình làm (BR-06).", ResultErrorCodes.Forbidden));
            else if (s.IsAiSourced)
                blocked.Add(($"Version {s.Id}: lấy nguyên từ ảnh AI, không gỡ dấu được.", ResultErrorCodes.Conflict));
            else if (versions.Count == 0)
                blocked.Add(($"Version {s.Id}: panel không còn dấu tải AI để gỡ.", ResultErrorCodes.Conflict));
            else
                foreach (var v in versions) toClear[v.Id] = v;
        }
        if (blocked.Count > 0)
            return Fail(string.Join("\n", blocked.Select(b => b.Message)),
                blocked.Any(b => b.Code == ResultErrorCodes.Forbidden) ? ResultErrorCodes.Forbidden : ResultErrorCodes.Conflict);

        foreach (var r in toClear.Values)
        {
            r.ClearAiMark(cmd.UserId);
            r.UpdatedBy = cmd.UserId.ToString();
        }
        await _db.SaveChangesAsync(ct);
        return Result<IReadOnlyList<Guid>>.Success(toClear.Keys.ToList());
    }
}
