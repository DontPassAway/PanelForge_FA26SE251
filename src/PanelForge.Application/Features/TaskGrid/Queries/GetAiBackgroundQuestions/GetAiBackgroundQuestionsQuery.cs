using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.AiImages.Common;
using PanelForge.Application.Features.TaskGrid.Common;

namespace PanelForge.Application.Features.TaskGrid.Queries.GetAiBackgroundQuestions;

/// <summary>
/// Panel cần hỏi "Bản này có giữ nền AI không?" trước khi nộp các ô (TASK-425.29, KE_HOACH mục 4). Cùng luật với lúc nộp
/// (<see cref="AiImageProvenanceRules.AiBackgroundCheckAsync"/>), nên FE hỏi đủ thì nộp không bị từ chối vì thiếu câu trả lời.
/// </summary>
public sealed record GetAiBackgroundQuestionsQuery(Guid ChapterId, IReadOnlyList<Guid> TaskIds)
    : IRequest<Result<IReadOnlyList<AiImageProvenanceRules.AiBackgroundQuestion>>>;

public sealed class GetAiBackgroundQuestionsQueryHandler
    : IRequestHandler<GetAiBackgroundQuestionsQuery, Result<IReadOnlyList<AiImageProvenanceRules.AiBackgroundQuestion>>>
{
    private readonly IPanelForgeDbContext _db;

    public GetAiBackgroundQuestionsQueryHandler(IPanelForgeDbContext db) => _db = db;

    public async Task<Result<IReadOnlyList<AiImageProvenanceRules.AiBackgroundQuestion>>> Handle(
        GetAiBackgroundQuestionsQuery q, CancellationToken ct)
    {
        var chapter = await _db.Chapters.AsNoTracking().FirstOrDefaultAsync(c => c.Id == q.ChapterId, ct);
        if (chapter is null)
            return Result<IReadOnlyList<AiImageProvenanceRules.AiBackgroundQuestion>>.Failure(
                "Chương này không tồn tại hoặc đã bị xoá.", ResultErrorCodes.NotFound);

        var ids = q.TaskIds.Distinct().ToList();
        var tasks = await _db.StageTasks.AsNoTracking().Where(t => t.ChapterId == chapter.Id && ids.Contains(t.Id)).ToListAsync(ct);
        if (tasks.Count == 0) return Result<IReadOnlyList<AiImageProvenanceRules.AiBackgroundQuestion>>.Success([]);
        var stages = await TaskGridRules.LoadStagesAsync(_db, chapter.SeriesId, ct);
        var pageIds = await _db.Pages.AsNoTracking().Where(p => p.ChapterId == chapter.Id).Select(p => p.Id).ToListAsync(ct);
        var panels = await _db.Panels.AsNoTracking().Where(p => pageIds.Contains(p.PageId)).ToListAsync(ct);

        var check = await AiImageProvenanceRules.AiBackgroundCheckAsync(_db, tasks, stages, panels, ct);
        return Result<IReadOnlyList<AiImageProvenanceRules.AiBackgroundQuestion>>.Success(check.Questions);
    }
}
