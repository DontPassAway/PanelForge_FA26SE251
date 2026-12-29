using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.AiImages.Common;
using PanelForge.Application.Features.Assignments.Common;

namespace PanelForge.Application.Features.TaskGrid.Commands.AcknowledgeAiMarks;

/// <summary>
/// Editor/Producer xác nhận gộp các bản có ảnh AI đã cho qua bước không cổng (luật 2, chế độ PassWithMark, TASK-425.22), tất cả hoặc không.
/// Mỗi lần nộp ghi người và giờ xác nhận (BR-01, ghi một lần). BR-06: không xác nhận bản mình nộp hoặc ô mình đang giữ.
/// Bản cần sửa thì dùng mở lại ô (reopen) như ô đã duyệt khác. Trả các SubmissionId đã xác nhận.
/// </summary>
public sealed record AcknowledgeAiMarksCommand(Guid ChapterId, IReadOnlyList<Guid> SubmissionIds, Guid UserId)
    : IRequest<Result<IReadOnlyList<Guid>>>, ITransactionalCommand;

public sealed class AcknowledgeAiMarksCommandHandler : IRequestHandler<AcknowledgeAiMarksCommand, Result<IReadOnlyList<Guid>>>
{
    private readonly IPanelForgeDbContext _db;

    public AcknowledgeAiMarksCommandHandler(IPanelForgeDbContext db) => _db = db;

    public async Task<Result<IReadOnlyList<Guid>>> Handle(AcknowledgeAiMarksCommand cmd, CancellationToken ct)
    {
        static Result<IReadOnlyList<Guid>> Fail(string msg, string code = ResultErrorCodes.Validation) =>
            Result<IReadOnlyList<Guid>>.Failure(msg, code);

        var ids = cmd.SubmissionIds.Distinct().ToList();
        if (ids.Count == 0) return Fail("Cần ít nhất một bản để xác nhận.");

        var chapter = await _db.Chapters.AsNoTracking().FirstOrDefaultAsync(c => c.Id == cmd.ChapterId, ct);
        if (chapter is null) return Fail("Chương này không tồn tại hoặc đã bị xoá.", ResultErrorCodes.NotFound);
        if (AssignmentRules.ChapterNotEditableReason(chapter) is { } locked) return Fail(locked, ResultErrorCodes.Conflict);

        await _db.LockChapterAsync(chapter.Id, ct);

        var submissions = await _db.StageTaskSubmissions.Where(s => ids.Contains(s.Id) && s.ChapterId == chapter.Id).ToListAsync(ct);
        if (submissions.Count != ids.Count) return Fail("Có bản nộp không thuộc chương này.", ResultErrorCodes.NotFound);
        var open = (await AiImageProvenanceRules.UnreviewedAiMarksAsync(_db, s => ids.Contains(s.Id), ct)).Select(s => s.Id).ToList();
        var taskIds = submissions.Select(s => s.StageTaskId).Distinct().ToList();
        var assigneeByTask = await (from t in _db.StageTasks.AsNoTracking()
                                    join l in _db.StageTaskLots.AsNoTracking() on t.LotId equals (Guid?)l.Id
                                    where taskIds.Contains(t.Id)
                                    select new { t.Id, l.AssigneeUserId }).ToDictionaryAsync(x => x.Id, x => x.AssigneeUserId, ct);

        // Kiểm tra hết trước khi ghi, báo đủ mọi bản vướng một lượt
        var blocked = new List<(string Message, string Code)>();
        foreach (var s in submissions)
        {
            if (s.SubmittedByUserId == cmd.UserId || assigneeByTask.GetValueOrDefault(s.StageTaskId) == cmd.UserId)
                blocked.Add(("Có bản do bạn làm: bạn không tự xác nhận dấu AI được, nhờ người khác xác nhận.", ResultErrorCodes.Forbidden));
            else if (s.AiReviewedAt is not null)
                blocked.Add(("Có bản đã được xác nhận dấu ảnh AI trước đó.", ResultErrorCodes.Conflict));
            else if (!open.Contains(s.Id))
                blocked.Add(("Có bản không còn chờ xác nhận dấu AI (không mang dấu, hoặc ô đã được mở lại).", ResultErrorCodes.Conflict));
        }
        if (blocked.Count > 0)
            return Fail(string.Join("\n", blocked.Select(b => b.Message).Distinct()),
                blocked.Any(b => b.Code == ResultErrorCodes.Forbidden) ? ResultErrorCodes.Forbidden : ResultErrorCodes.Conflict);

        foreach (var s in submissions)
        {
            s.AcknowledgeAi(cmd.UserId);
            s.UpdatedBy = cmd.UserId.ToString();
        }
        await _db.SaveChangesAsync(ct);
        return Result<IReadOnlyList<Guid>>.Success(submissions.Select(s => s.Id).ToList());
    }
}
