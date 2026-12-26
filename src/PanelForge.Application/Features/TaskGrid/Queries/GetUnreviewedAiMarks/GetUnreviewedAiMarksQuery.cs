using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.AiImages.Common;
using PanelForge.Application.Features.TaskGrid.Common;
using PanelForge.Application.Features.TaskGrid.Models;

namespace PanelForge.Application.Features.TaskGrid.Queries.GetUnreviewedAiMarks;

/// <summary>
/// Danh sách bản có ảnh AI đã cho qua bước không cổng duyệt của chương mà Editor chưa xác nhận (Series để PassWithMark, TASK-425.22),
/// theo thứ tự trang rồi công đoạn. Xác nhận gộp bằng <see cref="Commands.AcknowledgeAiMarks.AcknowledgeAiMarksCommand"/>.
/// </summary>
public sealed record GetUnreviewedAiMarksQuery(Guid ChapterId) : IRequest<Result<IReadOnlyList<AiMarkDto>>>;

public sealed class GetUnreviewedAiMarksQueryHandler : IRequestHandler<GetUnreviewedAiMarksQuery, Result<IReadOnlyList<AiMarkDto>>>
{
    private readonly IPanelForgeDbContext _db;

    public GetUnreviewedAiMarksQueryHandler(IPanelForgeDbContext db) => _db = db;

    public async Task<Result<IReadOnlyList<AiMarkDto>>> Handle(GetUnreviewedAiMarksQuery q, CancellationToken ct)
    {
        var chapter = await _db.Chapters.AsNoTracking().FirstOrDefaultAsync(c => c.Id == q.ChapterId, ct);
        if (chapter is null)
            return Result<IReadOnlyList<AiMarkDto>>.Failure("Chương này không tồn tại hoặc đã bị xoá.", ResultErrorCodes.NotFound);

        var marks = await AiImageProvenanceRules.UnreviewedAiMarksAsync(_db, s => s.ChapterId == chapter.Id, ct);
        if (marks.Count == 0) return Result<IReadOnlyList<AiMarkDto>>.Success([]);

        var taskIds = marks.Select(s => s.StageTaskId).ToList();
        var tasks = await _db.StageTasks.AsNoTracking().Where(t => taskIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, ct);
        var pageIds = tasks.Values.Select(t => t.PageId).OfType<Guid>().Distinct().ToList();
        var pageNumbers = await _db.Pages.AsNoTracking().Where(p => pageIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.PageNumber, ct);
        var stages = await TaskGridRules.LoadStagesAsync(_db, chapter.SeriesId, ct);

        var rows = marks.Select(s =>
        {
            var task = tasks[s.StageTaskId];
            var stage = stages.FirstOrDefault(st => st.Id == task.PipelineStageId);
            return new AiMarkDto(s.Id, task.Id, task.PageId, task.PageId is { } p ? pageNumbers.GetValueOrDefault(p) : null,
                task.PipelineStageId, stage?.Name ?? "?", s.SubmittedByUserId, s.SubmittedAt, s.ArtworkReferenceIds);
        })
            .OrderBy(r => r.PageNumber ?? int.MaxValue)
            .ThenBy(r => stages.FindIndex(st => st.Id == r.PipelineStageId))
            .ToList();
        return Result<IReadOnlyList<AiMarkDto>>.Success(rows);
    }
}
