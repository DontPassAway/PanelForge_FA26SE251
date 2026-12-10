using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Bible.Models;

namespace PanelForge.Application.Features.Bible.Commands.DeleteBibleEntryRevision;

/// <summary>
/// Q53: Writer xoá một bản của mục Bible, kể cả bản đã khoá Canon, khi chưa chương nào gắn (kể cả chương đã chốt)
/// và chưa Panel nào dùng làm bản riêng. Mục phải còn ít nhất một bản.
/// </summary>
public sealed record DeleteBibleEntryRevisionCommand(
    Guid SeriesId,
    Guid BibleEntryId,
    Guid RevisionId,
    Guid UserId
) : IRequest<Result<bool>>;

public sealed class DeleteBibleEntryRevisionCommandHandler : IRequestHandler<DeleteBibleEntryRevisionCommand, Result<bool>>
{
    private readonly IPanelForgeDbContext _dbContext;

    public DeleteBibleEntryRevisionCommandHandler(IPanelForgeDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task<Result<bool>> Handle(DeleteBibleEntryRevisionCommand cmd, CancellationToken ct)
    {
        // Không nạp Events: bản bị xoá mềm (IsDeleted), lịch sử duyệt của nó giữ nguyên (append-only, BR-01).
        var entry = await _dbContext.BibleEntries
            .Include(e => e.Revisions)
            .Include(e => e.SeriesBible)
            .FirstOrDefaultAsync(e => e.Id == cmd.BibleEntryId && e.SeriesBible.SeriesId == cmd.SeriesId, ct);

        if (entry is null)
            return Result<bool>.Failure("Mục Bible không tồn tại.", ResultErrorCodes.NotFound);

        var revision = entry.Revisions.FirstOrDefault(r => r.Id == cmd.RevisionId);
        if (revision is null)
            return Result<bool>.Failure("Revision không tồn tại.", ResultErrorCodes.NotFound);

        if (entry.Revisions.Count <= 1)
            return Result<bool>.Failure("Không xoá được bản cuối cùng của mục Bible.", ResultErrorCodes.Conflict);

        // Chương (kể cả đã chốt) và Panel đang dùng bản này giữ nó làm nguồn sự thật; khoá ngoại Restrict cũng chặn xoá.
        var chapterNumbers = await _dbContext.ChapterBibleBindings.AsNoTracking()
            .Where(b => b.BoundRevisionId == revision.Id)
            .Join(_dbContext.Chapters, b => b.ChapterId, c => c.Id, (b, c) => c.ChapterNumber)
            .Distinct().OrderBy(n => n).ToListAsync(ct);
        var panelVariants = await _dbContext.PanelBibleVariants.AsNoTracking().CountAsync(v => v.RevisionId == revision.Id, ct);
        if (chapterNumbers.Count > 0 || panelVariants > 0)
        {
            var where = new List<string>();
            if (chapterNumbers.Count > 0) where.Add("chương " + string.Join(", ", chapterNumbers.Select(n => n.ToString("0.##"))));
            if (panelVariants > 0) where.Add($"{panelVariants} Panel");
            return Result<bool>.Failure(
                $"Không xoá được '{revision.StageName}' v{revision.VersionNumber}: đang dùng ở {string.Join(" và ", where)}. " +
                "Đổi bản của các chương/Panel đó trước.", ResultErrorCodes.Conflict);
        }

        entry.RemoveRevision(revision);
        _dbContext.BibleEntryRevisions.Remove(revision);

        // Thông tin cấp mục là cache của bản hiển thị; bản vừa xoá có thể chính là bản đó.
        var display = BibleEntrySnapshot.From(entry, entry.GetDisplayRevision());
        entry.UpdateDetails(display.Description, display.DetailsJson, display.ReferenceImageUrl);

        await _dbContext.SaveChangesAsync(ct);

        return Result<bool>.Success(true);
    }
}

