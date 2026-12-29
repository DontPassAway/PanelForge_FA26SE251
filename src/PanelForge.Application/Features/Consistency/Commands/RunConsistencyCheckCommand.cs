using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Bible.Common;
using PanelForge.Application.Features.Chapters.Services;
using PanelForge.Domain.Entities.Bible;
using PanelForge.Application.Features.Consistency.Common;
using PanelForge.Application.Features.Consistency.Models;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Consistency.Commands;

/// <summary>
/// CF3 bước 4: chạy kiểm tra nhất quán bằng code trên script của Chapter, so với Series Bible có hiệu lực ở chương này
/// (BR-15). Ghép kết quả với finding cũ theo fingerprint: lỗi mới → Open; vẫn còn → giữ
/// trạng thái (Ignored/Rejected không báo lại, BR-21); không còn → Resolved (nếu Confirmed) hoặc Stale.
/// </summary>
public sealed record RunConsistencyCheckCommand(Guid ChapterId, Guid UserId)
    : IRequest<Result<ConsistencyCheckResultDto>>, ITransactionalCommand;

public sealed class RunConsistencyCheckCommandHandler
    : IRequestHandler<RunConsistencyCheckCommand, Result<ConsistencyCheckResultDto>>
{
    private readonly IPanelForgeDbContext _db;

    public RunConsistencyCheckCommandHandler(IPanelForgeDbContext db) => _db = db;

    public Task<Result<ConsistencyCheckResultDto>> Handle(RunConsistencyCheckCommand cmd, CancellationToken ct) =>
        RunAsync(_db, cmd, ct);

    /// <summary>
    /// Thân lượt kiểm, dùng chung cho nút "Kiểm tra" (controller), Gate 1 (StartChapterProduction) và ApproveChapter,
    /// để cổng duyệt luôn dựa trên kết quả kiểm của script HIỆN TẠI chứ không phải lần bấm nút gần nhất (hoặc chưa bấm lần nào).
    /// Gọi SaveChangesAsync trên cùng DbContext.
    /// </summary>
    public static async Task<Result<ConsistencyCheckResultDto>> RunAsync(
        IPanelForgeDbContext _db, RunConsistencyCheckCommand cmd, CancellationToken ct)
    {
        var chapter = await _db.Chapters.AsNoTracking().FirstOrDefaultAsync(c => c.Id == cmd.ChapterId, ct);
        if (chapter is null)
            return Result<ConsistencyCheckResultDto>.Failure("Chương này không tồn tại hoặc đã bị xoá.", ResultErrorCodes.NotFound);

        // Một lượt kiểm mỗi chương tại một thời điểm (nút Kiểm tra, ApproveChapter, Gate 1, Accept AI, triage cùng khoá này):
        // hai lượt song song từng cùng chèn một fingerprint → vi phạm unique index → 500. Mọi nơi gọi đều chạy trong transaction.
        await _db.LockChapterAsync(chapter.Id, ct);

        // ── Dữ liệu nguồn ──
        var rawLines = await _db.ScriptLines.AsNoTracking().Where(l => l.ChapterId == chapter.Id)
            .Select(l => new { l.Id, l.LineOrder, l.DialogueText, l.StageDirection, l.PanelId, l.NarrationMode, l.SpeakerLabel })
            .ToListAsync(ct);
        var lineIds = rawLines.Select(l => l.Id).ToList();
        var links = (await _db.ScriptLineBibleLinks.AsNoTracking().Where(k => lineIds.Contains(k.ScriptLineId))
                .Select(k => new { k.ScriptLineId, k.BibleEntryId }).ToListAsync(ct))
            .ToLookup(k => k.ScriptLineId, k => k.BibleEntryId);

        var panelIds = rawLines.Where(l => l.PanelId.HasValue).Select(l => l.PanelId!.Value).Distinct().ToList();
        var panels = await _db.Panels.AsNoTracking().Where(p => panelIds.Contains(p.Id))
            .Select(p => new { p.Id, p.ReadingOrder, PageNumber = p.Page.PageNumber })
            .ToDictionaryAsync(p => p.Id, ct);
        var panelVariantRevsByEntry = panelIds.Count > 0
            ? (await _db.PanelBibleVariants.AsNoTracking()
                .Include(v => v.Revision)
                .Where(v => v.PanelId.HasValue && panelIds.Contains(v.PanelId.Value))
                .ToListAsync(ct))
                .ToLookup(v => v.BibleEntryId, v => v.Revision)
            : Enumerable.Empty<BibleEntryRevision>().ToLookup(_ => Guid.Empty);

        var bibleNames = await _db.BibleEntries.AsNoTracking()
            .Where(e => e.SeriesBible.SeriesId == chapter.SeriesId)
            .ToListAsync(ct);
        // Tên chuẩn hoá có thể trùng giữa các danh mục (vd nhân vật và địa điểm cùng tên): ưu tiên Nhân vật, không ném lỗi
        // (lượt kiểm chạy cả trong ApproveChapter nên không được crash vì dữ liệu Bible).
        var speakerToEntryMap = bibleNames
            .GroupBy(e => e.NormalizedName)
            .ToDictionary(g => g.Key, g => (g.FirstOrDefault(e => e.Category == BibleEntryCategory.Character) ?? g.First()).Id);

        var lines = rawLines.Select(l =>
        {
            int? readingOrder = null;
            int? pageNumber = null;
            if (l.PanelId.HasValue && panels.TryGetValue(l.PanelId.Value, out var p))
            {
                readingOrder = p.ReadingOrder;
                pageNumber = p.PageNumber;
            }

            Guid? speakerId = null;
            if (!string.IsNullOrWhiteSpace(l.SpeakerLabel))
            {
                var norm = SpeakerResolver.NormalizeSpeaker(l.SpeakerLabel);
                if (speakerToEntryMap.TryGetValue(norm, out var sid))
                    speakerId = sid;
            }

            return new CheckLine(
                l.Id, l.LineOrder, l.DialogueText, l.StageDirection,
                speakerId, links[l.Id].ToList(), l.PanelId, readingOrder, pageNumber, l.NarrationMode, l.SpeakerLabel);
        }).ToList();

        var bibleIds = await _db.SeriesBibles.AsNoTracking().Where(b => b.SeriesId == chapter.SeriesId)
            .Select(b => b.Id).ToListAsync(ct);
        var bibleEntries = await _db.BibleEntries.AsNoTracking().Where(e => bibleIds.Contains(e.SeriesBibleId))
            .Include(e => e.Revisions).ThenInclude(r => r.Events)
            .ToListAsync(ct);

        var bindings = await _db.ChapterBibleBindings.AsNoTracking()
            .Where(b => b.ChapterId == chapter.Id)
            .ToListAsync(ct);
        var bindingByEntryId = bindings.ToDictionary(b => b.BibleEntryId);

        var chapterInt = (int)Math.Floor(chapter.ChapterNumber);
        var isFrozen = chapter.ScriptStatus == ScriptStatus.Frozen || chapter.IsScriptFrozen;

        var entries = new Dictionary<Guid, CheckEntry>();
        foreach (var e in bibleEntries)
        {
            int? firstEffective;
            int? firstLocked;
            // Bản hiệu lực của mục tại chương này: dữ kiện mạch truyện (chương chết, mốc tiết lộ...) phải đọc từ ĐÚNG bản đó,
            // không phải DetailsJson cấp mục (luôn là bản Canon mới nhất) — chương cũ gắn bản cũ thì kiểm theo dữ kiện cũ (BR-15, Q23).
            BibleEntryRevision? effectiveRev = null;

            if (bindings.Count > 0)
            {
                var hasUnlockedPanelVariant = panelVariantRevsByEntry[e.Id].Any(r => r == null || !r.IsLocked);
                if (bindingByEntryId.TryGetValue(e.Id, out var cb))
                {
                    firstEffective = chapterInt;
                    var boundRev = cb.BoundRevisionId.HasValue
                        ? e.Revisions.FirstOrDefault(r => r.Id == cb.BoundRevisionId.Value)
                        : (e.GetDefaultVariantRevision(canonOnly: true) ?? e.GetDefaultVariantRevision());
                    effectiveRev = boundRev;
                    firstLocked = (boundRev?.IsLocked == true && !hasUnlockedPanelVariant) ? chapterInt : null;
                }
                else if (!isFrozen)
                {
                    // Trước Gate 1: dùng bản tự gắn (auto binding), ưu tiên bản đã khoá canon giống ChapterCastGate
                    var autoRev = e.GetDefaultVariantRevision(canonOnly: true) ?? e.GetDefaultVariantRevision();
                    effectiveRev = autoRev;
                    if (autoRev != null)
                    {
                        firstEffective = chapterInt;
                        firstLocked = (autoRev.IsLocked && !hasUnlockedPanelVariant) ? chapterInt : null;
                    }
                    else
                    {
                        firstEffective = int.MaxValue;
                        firstLocked = null;
                    }
                }
                else
                {
                    // Chương đã khoá nhưng không có binding cho mục này
                    firstEffective = int.MaxValue;
                    firstLocked = null;
                }
            }
            else
            {
                // Fallback tương thích cho các unit test cũ chưa nạp ChapterBibleBindings
                // Nếu mục Bible có detailsJson chỉ định availableFromChapter/firstEffective thì tôn trọng
                var checkEntryTemp = new CheckEntry(e.Id, e.Name, e.Category, 1, null, detailsJson: e.DetailsJson, isCrowd: e.IsCrowd);
                firstEffective = checkEntryTemp.AvailableFromChapter ?? 1;
                firstLocked = e.Revisions.Any(r => r.LockedAt != null) ? 1 : null;
            }

            entries[e.Id] = new CheckEntry(
                e.Id, e.Name, e.Category, firstEffective, firstLocked,
                detailsJson: BibleDetailsParser.DetailsJsonOf(e.DetailsJson, effectiveRev), code: e.Id.ToString("N")[..8].ToUpperInvariant(), isCrowd: e.IsCrowd);
        }

        // ── Kiểm tra + ghép với finding cũ theo fingerprint ──
        var facts = await _db.StoryFacts.AsNoTracking().Where(f => f.SeriesId == chapter.SeriesId).ToListAsync(ct);
        var orders = await _db.Chapters.AsNoTracking().Where(c => c.SeriesId == chapter.SeriesId && c.Status != ChapterStatus.Archived)
            .ToDictionaryAsync(c => c.ChapterNumber, c => c.InStoryOrder, ct);
        var threads = await _db.PlotThreads.AsNoTracking().Where(t => t.SeriesId == chapter.SeriesId)
            .Select(t => new CheckThread(t.Id, t.Title, t.Status, t.PlannedPayoffChapter)).ToListAsync(ct);
        var beats = await (from b in _db.PlotThreadBeats
                           join t in _db.PlotThreads on b.ThreadId equals t.Id
                           join c in _db.Chapters on b.ChapterId equals c.Id
                           join l in _db.ScriptLines on b.ScriptLineId equals l.Id into anchors
                           from l in anchors.DefaultIfEmpty()
                           where t.SeriesId == chapter.SeriesId && b.RetractedAt == null
                           select new CheckBeat(b.Id, t.Id, b.BeatKind, c.ChapterNumber,
                               l == null ? null : (int?)l.LineOrder, b.ScriptLineId)).ToListAsync(ct);
        var detected = ConsistencyChecker.Check(chapter.ChapterNumber, lines, entries, facts, orders, threads, beats)
            .GroupBy(d => d.Fingerprint).Select(g => g.First()).ToList();
        var existing = await _db.ConsistencyFindings.Where(f => f.ChapterId == chapter.Id).ToListAsync(ct);
        // Ghép theo khoá tính từ chính cột của finding (luật + dòng + mục Bible), nên finding tạo trước khi fingerprint
        // bỏ câu chữ vẫn ghép được, không cần migration. Trùng khoá (bản cũ sinh mỗi lần sửa chữ): giữ bản đã có khoá mới,
        // rồi bản người đã kết luận Ignored/Rejected (BR-21), rồi bản còn mở; các bản còn lại thành Stale/Resolved bên dưới.
        var byKey = existing.Where(f => !ConsistencyChecker.IsAiOrVisualFinding(f.RuleCode))
            .GroupBy(KeyOf)
            .ToDictionary(g => g.Key, g => g
                .OrderByDescending(f => f.Fingerprint == g.Key)
                .ThenByDescending(f => f.Status is ConsistencyFindingStatus.Ignored or ConsistencyFindingStatus.Rejected)
                .ThenByDescending(f => f.IsOpen)
                .ThenByDescending(f => f.LastDetectedAt)
                .First());
        var matched = new HashSet<ConsistencyFinding>();
        var now = DateTime.UtcNow;

        var newCount = 0;
        foreach (var d in detected)
        {
            if (byKey.TryGetValue(d.Fingerprint, out var old))
            {
                old.Redetected(now, d.Message, d.Evidence, d.Severity);
                matched.Add(old);
                continue;
            }
            var finding = ConsistencyFinding.Create(chapter.Id, d.RuleCode, d.Severity, d.Message, d.Fingerprint,
                d.Evidence, d.ScriptLineId, d.BibleEntryId);
            finding.CreatedBy = cmd.UserId.ToString();
            _db.ConsistencyFindings.Add(finding);
            existing.Add(finding);
            matched.Add(finding);
            newCount++;
        }

        var cleared = 0;
        foreach (var f in existing.Where(f => !ConsistencyChecker.IsAiOrVisualFinding(f.RuleCode) && !matched.Contains(f)))
        {
            var wasOpen = f.IsOpen;
            f.NoLongerDetected(now);
            if (wasOpen) cleared++;
        }

        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            // xmin (BR-11): finding vừa đổi bởi lượt kiểm ảnh/AI (không giữ khoá chương) → báo thử lại, không ghi đè
            return Result<ConsistencyCheckResultDto>.Failure(
                "Lỗi nhất quán của chương vừa được cập nhật ở nơi khác. Chạy lại kiểm tra.", ResultErrorCodes.Conflict);
        }

        var open = existing.Where(f => f.IsOpen).ToList();
        return Result<ConsistencyCheckResultDto>.Success(new ConsistencyCheckResultDto(
            chapter.Id, now, newCount, open.Count,
            open.Count(f => f.Severity == ConsistencyFindingSeverity.Blocking), cleared,
            ConsistencyFindingOrdering.Order(existing).Select(ConsistencyFindingDto.From).ToList()));
    }

    private static string KeyOf(ConsistencyFinding f) =>
        f.RuleCode is ConsistencyChecker.ThreadOverdue or ConsistencyChecker.ThreadPayoffBeforeSetup ? f.Fingerprint :
        DetectedFinding.FingerprintOf(f.RuleCode, f.ScriptLineId, f.BibleEntryId);
}

internal static class ConsistencyFindingOrdering
{
    /// <summary>Lỗi đang mở trước, nặng trước, rồi theo thời gian phát hiện.</summary>
    public static IEnumerable<ConsistencyFinding> Order(IEnumerable<ConsistencyFinding> findings) =>
        findings.OrderByDescending(f => f.IsOpen).ThenByDescending(f => f.Severity).ThenBy(f => f.CreatedAt);
}
