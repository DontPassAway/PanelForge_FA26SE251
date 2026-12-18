using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Story.Common;
using PanelForge.Application.Features.Story.Models;

namespace PanelForge.Application.Features.Story.Commands.AssignChapterToArcs;

/// <summary>
/// A6: đặt trọn danh sách arc của một chương (Producer hoặc Writer). Arc phải cùng Series; thêm hoặc gỡ chương ở arc đã
/// đóng → 409 (mở lại arc trước, giữ A2).
/// </summary>
public sealed record AssignChapterToArcsCommand(
    Guid SeriesId, Guid ChapterId, Guid UserId, IReadOnlyList<Guid> ArcIds, uint ChapterRowVersion)
    : IRequest<Result<StoryChapterDto>>;

public sealed class AssignChapterToArcsCommandHandler(IPanelForgeDbContext db, IWorkspaceAuthorizationService auth)
    : IRequestHandler<AssignChapterToArcsCommand, Result<StoryChapterDto>>
{
    public async Task<Result<StoryChapterDto>> Handle(AssignChapterToArcsCommand cmd, CancellationToken ct)
    {
        if (!await StoryAccess.CanEditContentAsync(auth, cmd.UserId, cmd.SeriesId, ct))
            return StoryAccess.Forbidden<StoryChapterDto>("Series Writer, Editor or Producer required.");

        var chapter = await StoryAccess.FindChapterAsync(db, cmd.SeriesId, cmd.ChapterId, ct);
        if (chapter is null) return Result<StoryChapterDto>.Failure("Không tìm thấy chương.", ResultErrorCodes.NotFound);
        if (chapter.RowVersion != cmd.ChapterRowVersion) return StoryAccess.Stale<StoryChapterDto>("Chương");

        var wanted = cmd.ArcIds.ToHashSet();
        var current = await db.StoryArcChapters.Where(l => l.ChapterId == chapter.Id).ToListAsync(ct);
        var touchedIds = wanted.Union(current.Select(l => l.StoryArcId)).ToList();
        var arcs = await db.StoryArcs.Where(a => touchedIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, ct);
        if (wanted.Any(id => !arcs.TryGetValue(id, out var a) || a.SeriesId != cmd.SeriesId))
            return Result<StoryChapterDto>.Failure("Có arc không thuộc Series này.", ResultErrorCodes.Validation);

        foreach (var link in current.Where(l => !wanted.Contains(l.StoryArcId)))
        {
            // Liên kết tới arc đã xoá mềm thì gỡ luôn
            if (arcs.TryGetValue(link.StoryArcId, out var arc)
                && StoryAccess.Apply<StoryChapterDto>(arc.EnsureChaptersEditable) is { } blocked)
                return blocked;
            db.StoryArcChapters.Remove(link);
        }
        foreach (var arcId in wanted.Where(id => current.All(l => l.StoryArcId != id)))
        {
            var arc = arcs[arcId];
            if (StoryAccess.Apply<StoryChapterDto>(() => db.StoryArcChapters.Add(arc.Link(chapter))) is { } blocked)
                return blocked;
        }

        // Đổi xmin của chương để token chương bắt được hai lần gắn arc chồng nhau
        chapter.UpdatedBy = cmd.UserId.ToString();
        chapter.UpdatedAt = DateTime.UtcNow;
        await StoryHistory.RecordAsync(db, auth, cmd.SeriesId, cmd.UserId, chapter, ct, links: wanted);
        await db.SaveChangesAsync(ct);
        return Result<StoryChapterDto>.Success(await StoryAccess.ChapterDtoAsync(db, chapter, ct));
    }
}
