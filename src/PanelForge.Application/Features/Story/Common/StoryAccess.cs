using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Story.Models;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Story;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Story.Common;

/// <summary>
/// Quyền lớp cốt truyện, phần P0 (spec V3 §3, Q61, A5): Writer của Series tạo, sửa, sắp, đóng, mở lại arc và đặt thời gian
/// truyện; Producer và Writer gắn chương vào arc; mọi vai trong Series, Producer và Publisher của Studio được đọc.
/// Editor/Producer sửa nội dung kèm StoryRevision là P1.
/// </summary>
internal static class StoryAccess
{
    private static readonly WorkspaceRole[] WriterOnly = [WorkspaceRole.Writer];
    private static readonly WorkspaceRole[] ChapterArrangers = [WorkspaceRole.Producer, WorkspaceRole.Writer];
    private static readonly WorkspaceRole[] Readers =
        [WorkspaceRole.Producer, WorkspaceRole.Writer, WorkspaceRole.Artist, WorkspaceRole.Letterer, WorkspaceRole.Editor, WorkspaceRole.Publisher];

    public static Task<bool> CanWriteAsync(IWorkspaceAuthorizationService auth, Guid userId, Guid seriesId, CancellationToken ct) =>
        auth.HasSeriesRoleAsync(userId, seriesId, WriterOnly, ct);

    public static Task<bool> CanArrangeChaptersAsync(IWorkspaceAuthorizationService auth, Guid userId, Guid seriesId, CancellationToken ct) =>
        auth.HasSeriesRoleAsync(userId, seriesId, ChapterArrangers, ct);

    public static async Task<bool> CanReadAsync(IWorkspaceAuthorizationService auth, Guid userId, Guid seriesId, CancellationToken ct) =>
        await auth.HasSeriesRoleAsync(userId, seriesId, Readers, ct)
        || (await auth.GetWorkspaceIdOfSeriesAsync(seriesId, ct) is { } workspaceId
            && await auth.IsStudioPublisherAsync(userId, workspaceId, ct));

    public static Result<T> Forbidden<T>(string message) => Result<T>.Failure(message, ResultErrorCodes.Forbidden);

    public static Result<T> Stale<T>(string what) =>
        Result<T>.Failure($"{what} vừa được người khác thay đổi. Tải lại rồi thử lại.", ResultErrorCodes.Conflict);

    /// <summary>Chạy luật của entity: dữ liệu sai → 400, sai trạng thái → 409; null nếu qua.</summary>
    public static Result<T>? Apply<T>(Action rule)
    {
        try
        {
            rule();
            return null;
        }
        catch (ArgumentException ex)
        {
            return Result<T>.Failure(ex.Message, ResultErrorCodes.Validation);
        }
        catch (InvalidOperationException ex)
        {
            return Result<T>.Failure(ex.Message, ResultErrorCodes.Conflict);
        }
    }

    public static Task<StoryArc?> FindArcAsync(IPanelForgeDbContext db, Guid seriesId, Guid arcId, CancellationToken ct) =>
        db.StoryArcs.FirstOrDefaultAsync(a => a.Id == arcId && a.SeriesId == seriesId, ct);

    /// <summary>Chương còn hiệu lực của Series; chương Archived không tham gia lớp cốt truyện (giống N4).</summary>
    public static Task<Chapter?> FindChapterAsync(IPanelForgeDbContext db, Guid seriesId, Guid chapterId, CancellationToken ct) =>
        db.Chapters.FirstOrDefaultAsync(c => c.Id == chapterId && c.SeriesId == seriesId && c.Status != ChapterStatus.Archived, ct);

    public static async Task<StoryArcDto> ArcDtoAsync(IPanelForgeDbContext db, StoryArc arc, CancellationToken ct)
    {
        var chapterIds = await (
                from l in db.StoryArcChapters
                where l.StoryArcId == arc.Id
                join c in db.Chapters on l.ChapterId equals c.Id
                where c.Status != ChapterStatus.Archived
                orderby c.ChapterNumber
                select c.Id)
            .ToListAsync(ct);
        return StoryArcDto.From(arc, chapterIds);
    }

    public static async Task<StoryChapterDto> ChapterDtoAsync(IPanelForgeDbContext db, Chapter chapter, CancellationToken ct)
    {
        var arcIds = await (
                from l in db.StoryArcChapters
                where l.ChapterId == chapter.Id
                join a in db.StoryArcs on l.StoryArcId equals a.Id
                orderby a.Order
                select a.Id)
            .ToListAsync(ct);
        var summary = await db.ChapterSummaries.AsNoTracking().SingleOrDefaultAsync(s => s.ChapterId == chapter.Id, ct);
        return StoryChapterDto.From(chapter, arcIds) with { Summary = summary == null ? null : ChapterSummaryDto.From(summary, chapter) };
    }
}
