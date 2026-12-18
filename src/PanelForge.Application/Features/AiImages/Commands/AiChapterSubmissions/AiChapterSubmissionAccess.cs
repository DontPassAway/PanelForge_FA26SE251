using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Assignments.Common;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;
using SeriesEntity = PanelForge.Domain.Entities.Content.Series;

namespace PanelForge.Application.Features.AiImages.Commands.AiChapterSubmissions;

internal static class AiChapterSubmissionAccess
{
    /// <summary>
    /// Chương có lưới duyệt theo ô (456.19). Luồng nộp chương AI cũ mà chạy ở đây sẽ nộp hoặc duyệt cả bản dịch, bỏ qua cổng Pencil
    /// và bước Editor duyệt bản dịch. Trả lý do chặn, null = chương cũ chưa có lưới.
    /// </summary>
    public static async Task<string?> GridDeniedReasonAsync(IPanelForgeDbContext db, Guid chapterId, CancellationToken ct) =>
        await WorkScopeGuard.UsesGridAsync(db, chapterId, ct)
            ? "Chương đã có lưới việc nên nộp và duyệt theo từng ô trên lưới, không dùng luồng nộp chương ảnh AI."
            : null;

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
        if (await GridDeniedReasonAsync(db, chapter.Id, ct) is { } grid)
            return Result<(Chapter, SeriesEntity)>.Failure(grid, ResultErrorCodes.Conflict);
        return Result<(Chapter, SeriesEntity)>.Success((chapter, series));
    }
}
