using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;
using SeriesEntity = PanelForge.Domain.Entities.Content.Series;

namespace PanelForge.Application.Features.AiImages.Commands.AiChapterSubmissions;

internal static class AiChapterSubmissionAccess
{
    /// <summary>Chương đang sản xuất của Series bật AI, người gọi là Editor của Series (Q45: chỉ Editor làm ảnh AI).</summary>
    public static async Task<Result<(Chapter Chapter, SeriesEntity Series)>> LoadForEditorAsync(IPanelForgeDbContext db,
        IWorkspaceAuthorizationService auth, Guid chapterId, Guid userId, CancellationToken ct)
    {
        var chapter = await db.Chapters.AsNoTracking().FirstOrDefaultAsync(c => c.Id == chapterId, ct);
        if (chapter is null) return Result<(Chapter, SeriesEntity)>.Failure("Chương không tồn tại.", ResultErrorCodes.NotFound);
        var series = await db.Series.AsNoTracking().FirstAsync(s => s.Id == chapter.SeriesId, ct);
        if (await auth.GetSeriesMemberRoleAsync(userId, series.Id, ct) != WorkspaceRole.Editor)
            return Result<(Chapter, SeriesEntity)>.Failure("Chỉ Editor của Series nộp hoặc rút chương ảnh AI.", ResultErrorCodes.Forbidden);
        if (series.AiImageLevel == AiImageLevel.Off)
            return Result<(Chapter, SeriesEntity)>.Failure("AI sinh ảnh đang tắt cho Series này.", ResultErrorCodes.AiDisabled);
        if (chapter.Status != ChapterStatus.InProduction)
            return Result<(Chapter, SeriesEntity)>.Failure($"Chương đang ở trạng thái {chapter.Status}; chỉ nộp khi chương đang sản xuất.",
                ResultErrorCodes.Conflict);
        return Result<(Chapter, SeriesEntity)>.Success((chapter, series));
    }
}
