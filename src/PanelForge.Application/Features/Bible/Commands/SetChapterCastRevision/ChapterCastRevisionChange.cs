using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Domain.Entities.Bible;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Bible.Commands.SetChapterCastRevision;

/// <summary>
/// Đổi bản của một thực thể trong chương trên các entity đang track, tính lại kế thừa và ảnh hưởng (Q23).
/// Không gọi SaveChanges: lệnh ghi lưu lại, bản xem trước (dry-run) hoàn tác.
/// Dùng chung để bản xem trước luôn trả đúng kết quả lệnh ghi sẽ trả.
/// </summary>
internal sealed class ChapterCastRevisionChange
{
    private readonly IPanelForgeDbContext _dbContext;
    private readonly IChapterCastInheritanceResolver _inheritanceResolver;

    public ChapterCastRevisionChange(IPanelForgeDbContext dbContext, IChapterCastInheritanceResolver inheritanceResolver)
    {
        _dbContext = dbContext;
        _inheritanceResolver = inheritanceResolver;
    }

    public sealed record Applied(
        Chapter Chapter,
        BibleEntry Entry,
        ChapterBibleBinding Binding,
        IReadOnlyList<decimal> AffectedChapterNumbers,
        IReadOnlyList<string> Warnings)
    {
        public SetChapterCastRevisionResultDto ToDto() => new(
            ChapterId: Chapter.Id,
            BibleEntryId: Entry.Id,
            BoundRevisionId: Binding.BoundRevisionId,
            ChosenByWriter: Binding.ChosenByWriter,
            AffectedChapterNumbers: AffectedChapterNumbers,
            Warnings: Warnings);
    }

    public async Task<Result<Applied>> ApplyAsync(
        Guid chapterId,
        Guid bibleEntryId,
        Guid? revisionId,
        Guid userId,
        CancellationToken ct)
    {
        var chapter = await _dbContext.Chapters
            .FirstOrDefaultAsync(c => c.Id == chapterId, ct);

        if (chapter == null)
        {
            return Result<Applied>.Failure(
                $"Chương {chapterId} không tồn tại.", ResultErrorCodes.NotFound);
        }

        if (chapter.ScriptStatus == ScriptStatus.Frozen || chapter.IsScriptFrozen)
        {
            return Result<Applied>.Failure(
                "Kịch bản chương đã đóng băng (Frozen), không thể thay đổi bản của thực thể.", ResultErrorCodes.Conflict);
        }

        var entry = await _dbContext.BibleEntries
            .Include(e => e.Revisions).ThenInclude(r => r.Events)
            .FirstOrDefaultAsync(e => e.Id == bibleEntryId, ct);

        if (entry == null)
        {
            return Result<Applied>.Failure(
                $"Mục BibleEntry {bibleEntryId} không tồn tại.", ResultErrorCodes.NotFound);
        }

        var binding = await _dbContext.ChapterBibleBindings
            .FirstOrDefaultAsync(b => b.ChapterId == chapterId && b.BibleEntryId == bibleEntryId, ct);

        if (binding == null)
        {
            return Result<Applied>.Failure(
                // Không nêu tên: entryId có thể là mục Bible của series/studio khác
                "Thực thể không thuộc danh sách thực thể của chương này.", ResultErrorCodes.NotFound);
        }

        if (revisionId.HasValue)
        {
            var targetRevision = entry.Revisions.FirstOrDefault(r => r.Id == revisionId.Value);
            if (targetRevision == null)
            {
                return Result<Applied>.Failure(
                    $"Revision {revisionId.Value} không thuộc mục Bible '{entry.Name}'.", ResultErrorCodes.Conflict);
            }

            var isSuperseded = targetRevision.Events.Any(e => e.Type == BibleRevisionEventType.Superseded)
                || entry.Revisions.Any(other => other.SupersedesRevisionId == targetRevision.Id && other.IsLocked);

            if (isSuperseded)
            {
                return Result<Applied>.Failure(
                    "Không thể chọn bản đã bị thay thế (Superseded).", ResultErrorCodes.Conflict);
            }

            // Gắn bản do Writer tự chọn (kể cả chưa khoá)
            binding.UpdateBinding(
                boundRevisionId: targetRevision.Id,
                source: binding.Source,
                chosenByWriter: true,
                boundById: userId);
        }
        else
        {
            // Trả về bản kế thừa
            binding.UpdateBinding(
                boundRevisionId: null,
                source: binding.Source,
                chosenByWriter: false,
                boundById: userId);
        }

        // Tính lại bản kế thừa cho chương này (nếu chosen_by_writer = false) và các chương sau chưa Frozen
        await _inheritanceResolver.ResolveInheritedAsync(chapter.SeriesId, chapter.ChapterNumber, ct);

        // Thu thập các chương phía sau kế thừa theo và cảnh báo các chương phía sau đã chốt với bản khác
        var laterChapters = await _dbContext.Chapters
            .Where(c => c.SeriesId == chapter.SeriesId && c.ChapterNumber > chapter.ChapterNumber)
            .OrderBy(c => c.ChapterNumber)
            .ToListAsync(ct);

        var laterChapterIds = laterChapters.Select(c => c.Id).ToList();
        var laterBindings = await _dbContext.ChapterBibleBindings
            .Where(b => b.BibleEntryId == bibleEntryId && laterChapterIds.Contains(b.ChapterId))
            .ToListAsync(ct);

        var affectedChapterNumbers = new List<decimal>();
        var warnings = new List<string>();

        foreach (var laterCh in laterChapters)
        {
            var lb = laterBindings.FirstOrDefault(b => b.ChapterId == laterCh.Id);
            if (lb == null) continue;

            var isLaterFrozen = laterCh.ScriptStatus == ScriptStatus.Frozen || laterCh.IsScriptFrozen;
            if (!isLaterFrozen && !lb.ChosenByWriter)
            {
                affectedChapterNumbers.Add(laterCh.ChapterNumber);
            }
            else if (isLaterFrozen && lb.BoundRevisionId != binding.BoundRevisionId)
            {
                warnings.Add($"Chương {laterCh.ChapterNumber:0.##} đã đóng băng kịch bản với bản khác.");
            }
        }

        return Result<Applied>.Success(new Applied(chapter, entry, binding, affectedChapterNumbers, warnings));
    }
}
