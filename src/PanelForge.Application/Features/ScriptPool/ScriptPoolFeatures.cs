using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Chapters.Common;
using PanelForge.Application.Features.Chapters.Services;
using PanelForge.Application.Features.ScriptVersions;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.ScriptPool;

/// <summary>Spec V3 §5.3: Writer trượt mục của mình thì vào Cần Writer, kể cả khi trượt cả Bible.</summary>
public enum ScriptPoolTier
{
    Ready,
    WaitingBible,
    NeedsWriter
}

public sealed record ScriptPoolArcDto(Guid Id, string Title);

public sealed record ScriptPoolFailedCheckDto(string Code, string Reason);

/// <summary>Cảnh báo không chặn của Gate 1 (MK-9, WQ4, PG-4); cùng nội dung ở dòng Kho và kết quả Gate 1.</summary>
public sealed record Gate1WarningDto(string Code, string Message);

public sealed record ScriptPoolRowDto(
    Guid ChapterId,
    decimal ChapterNumber,
    string Title,
    IReadOnlyList<ScriptPoolArcDto> Arcs,
    DateTime? SubmittedAt,
    Guid? LastSubmittedVersionId,
    int? LastSubmittedVersionNumber,
    int OpenCommentCount,
    int BibleLocked,
    int BibleTotal,
    ScriptPoolTier Tier,
    IReadOnlyList<ScriptPoolFailedCheckDto> FailedChecks,
    IReadOnlyList<decimal> OutOfOrderChapterNumbers,
    int PageCount,
    int TargetPageCount,
    bool PageCountOffTarget,
    IReadOnlyList<Gate1WarningDto> Gate1Warnings);

public sealed record ScriptPoolOutsideChapterDto(Guid ChapterId, decimal ChapterNumber, string Title, ScriptStatus ScriptStatus);

public sealed record ScriptPoolDto(
    Guid SeriesId,
    int ReminderDays,
    bool CrewMissingArtist,
    bool CrewMissingLetterer,
    IReadOnlyList<ScriptPoolRowDto> Chapters,
    IReadOnlyList<ScriptPoolOutsideChapterDto>? OutsidePool);

public sealed record ScriptPoolReminderDaysDto(int Days);

public sealed record SetScriptPoolReminderDaysRequest(int Days);

public static class ScriptPoolCheckCodes
{
    public const string ScriptHashSynced = "SCRIPT_HASH_SYNCED";
    public const string ManifestInSync = "MANIFEST_IN_SYNC";
    public const string BibleCanonLocked = "BIBLE_CANON_LOCKED";
    public const string ChapterPagesReady = "CHAPTER_PAGES_READY";
}

/// <summary>Luật dùng chung cho Kho kịch bản và Gate 1 (spec V3 §5.3, §5.4).</summary>
public static class ScriptPoolRules
{
    public const int OutOfOrderReasonMaxLength = 500;

    public sealed record ChapterOrderRow(decimal ChapterNumber, ChapterStatus Status, ScriptStatus ScriptStatus);

    /// <summary>WQ3 / MK-8: chương số nhỏ hơn (so số thập phân), không Archived, chưa Frozen.</summary>
    public static IReadOnlyList<decimal> OutOfOrder(decimal chapterNumber, IEnumerable<ChapterOrderRow> seriesChapters) =>
        seriesChapters
            .Where(c => c.ChapterNumber < chapterNumber && c.Status != ChapterStatus.Archived && c.ScriptStatus != ScriptStatus.Frozen)
            .Select(c => c.ChapterNumber).OrderBy(n => n).ToList();

    public static async Task<List<ChapterOrderRow>> LoadOrderRowsAsync(IPanelForgeDbContext db, Guid seriesId, CancellationToken ct) =>
        await db.Chapters.AsNoTracking().Where(c => c.SeriesId == seriesId)
            .Select(c => new ChapterOrderRow(c.ChapterNumber, c.Status, c.ScriptStatus)).ToListAsync(ct);

    /// <summary>MK-9: Ê-kíp Series chưa có Artist hoặc Letterer.</summary>
    public static async Task<(bool MissingArtist, bool MissingLetterer)> CrewGapsAsync(
        IPanelForgeDbContext db, Guid seriesId, CancellationToken ct)
    {
        var types = await db.SeriesWorkSlots.AsNoTracking()
            .Where(m => m.SeriesId == seriesId && m.EndedAt == null
                && (m.WorkType == WorkType.Artwork || m.WorkType == WorkType.Lettering))
            .Select(m => m.WorkType).Distinct().ToListAsync(ct);
        return (!types.Contains(WorkType.Artwork), !types.Contains(WorkType.Lettering));
    }

    public static IReadOnlyList<Gate1WarningDto> Gate1Warnings(
        (bool MissingArtist, bool MissingLetterer) crew, int openCommentCount, Chapter chapter, int pageCount)
    {
        var warnings = new List<Gate1WarningDto>();
        if (crew.MissingArtist || crew.MissingLetterer)
            warnings.Add(new("CREW_MISSING_ARTIST_OR_LETTERER",
                "Series chưa có Artist hoặc Letterer. Ô việc sinh ra sẽ ở trạng thái Chưa giao."));
        if (openCommentCount > 0)
            warnings.Add(new("OPEN_SCRIPT_COMMENTS", $"Còn {openCommentCount} góp ý kịch bản chưa đóng."));
        if (pageCount > 0 && chapter.PageCountWarning(pageCount) is { } pageWarning)
            warnings.Add(new("PAGE_COUNT_OFF_TARGET", pageWarning));
        return warnings;
    }
}

public sealed record GetSeriesScriptPoolQuery(Guid SeriesId, Guid UserId) : IRequest<Result<ScriptPoolDto>>;

/// <summary>
/// STY-12 (spec V3 §5.3): Kho kịch bản = chương có kịch bản <c>InReview</c>, chấm lại theo lô bằng cùng luật với Gate 1.
/// Dữ liệu chung tải theo lô (chương, phiên bản, trang, góp ý, arc, binding, Ê-kíp). Phần Bible và hash kịch bản dùng
/// đúng hàm của Gate 1 (ChapterCastGate tính lại cast, SubmittedScriptManifestBuilder, ScriptSnapshotBuilder) nên chạy theo chương.
/// </summary>
public sealed class GetSeriesScriptPoolQueryHandler(
    IPanelForgeDbContext db,
    IWorkspaceAuthorizationService auth,
    IChapterCastGate castGate) : IRequestHandler<GetSeriesScriptPoolQuery, Result<ScriptPoolDto>>
{
    public async Task<Result<ScriptPoolDto>> Handle(GetSeriesScriptPoolQuery q, CancellationToken ct)
    {
        var series = await db.Series.AsNoTracking().Where(s => s.Id == q.SeriesId)
            .Select(s => new { s.Id, s.ScriptPoolReminderDays }).FirstOrDefaultAsync(ct);
        if (series is null)
            return Result<ScriptPoolDto>.Failure("Series này không tồn tại hoặc đã bị xoá.", ResultErrorCodes.NotFound);

        var role = await auth.GetSeriesMemberRoleAsync(q.UserId, q.SeriesId, ct);
        if (role is not (WorkspaceRole.Producer or WorkspaceRole.Writer or WorkspaceRole.Editor))
            return Result<ScriptPoolDto>.Failure(
                "Chỉ Producer, Writer, Editor của Series xem Kho kịch bản.", ResultErrorCodes.Forbidden);

        var chapters = await db.Chapters.AsNoTracking().Where(c => c.SeriesId == q.SeriesId).ToListAsync(ct);
        var orderRows = chapters.Select(c => new ScriptPoolRules.ChapterOrderRow(c.ChapterNumber, c.Status, c.ScriptStatus)).ToList();
        var pool = chapters
            .Where(c => c.ScriptStatus == ScriptStatus.InReview && c.Status == ChapterStatus.PreProduction)
            .OrderBy(c => c.ChapterNumber).ToList();
        var ids = pool.Select(c => c.Id).ToList();

        var pageCounts = await db.Pages.AsNoTracking().Where(p => ids.Contains(p.ChapterId))
            .GroupBy(p => p.ChapterId).Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        var openComments = await db.ScriptComments.AsNoTracking()
            .Where(c => ids.Contains(c.ChapterId) && c.ResolvedAt == null && c.WithdrawnAt == null && c.UnresolvedAtFreezeAt == null)
            .GroupBy(c => c.ChapterId).Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        var pointers = pool.Where(c => c.LastSubmittedVersionId != null).Select(c => c.LastSubmittedVersionId!.Value).ToList();
        var submittedVersions = await db.ScriptVersions.AsNoTracking()
            .Where(v => ids.Contains(v.ChapterId) && (v.SubmittedAt != null || pointers.Contains(v.Id)))
            .Select(v => new { v.Id, v.ChapterId, v.VersionNumber, v.ContentHash })
            .ToListAsync(ct);
        var arcs = (await db.StoryArcChapters.AsNoTracking()
                .Where(l => ids.Contains(l.ChapterId))
                .Join(db.StoryArcs.AsNoTracking(), l => l.StoryArcId, a => a.Id,
                    (l, a) => new { l.ChapterId, a.Id, a.Title, a.Order })
                .ToListAsync(ct))
            .GroupBy(x => x.ChapterId)
            .ToDictionary(g => g.Key, g => g.OrderBy(x => x.Order).Select(x => new ScriptPoolArcDto(x.Id, x.Title)).ToList());
        var crew = await ScriptPoolRules.CrewGapsAsync(db, q.SeriesId, ct);

        var evaluated = new List<(Chapter Chapter, Guid? SubmittedId, int? SubmittedNumber, List<ScriptPoolFailedCheckDto> Failed, HashSet<Guid> BibleBlocked)>();
        foreach (var chapter in pool)
        {
            // Cùng cách Gate 1 chọn bản gửi: con trỏ trên chương, chương cũ thì bản gửi mới nhất.
            var submitted = submittedVersions.Where(v => v.ChapterId == chapter.Id)
                .Where(v => chapter.LastSubmittedVersionId == null || v.Id == chapter.LastSubmittedVersionId)
                .MaxBy(v => v.VersionNumber);
            var failed = new List<ScriptPoolFailedCheckDto>();

            if (submitted is not null)
            {
                var snapshot = await ScriptSnapshotBuilder.BuildWithChoicesAsync(db, chapter.Id, ct);
                if (!string.Equals(submitted.ContentHash, snapshot.Hash, StringComparison.Ordinal))
                    failed.Add(new(ScriptPoolCheckCodes.ScriptHashSynced,
                        $"Kịch bản đã sửa sau lần gửi v{submitted.VersionNumber}; Writer cần gửi duyệt lại."));
            }

            // Tính lại cast trước (như Gate 1) rồi mới so manifest với chuỗi kế thừa hiện hành.
            var gate = await castGate.EvaluateStartAsync(chapter.Id, ct);
            if (submitted is not null)
            {
                var changes = await SubmittedScriptManifestBuilder.OutdatedSinceSubmitAsync(db, chapter.Id, submitted.Id, ct);
                if (changes.Count > 0)
                    failed.Add(new(ScriptPoolCheckCodes.ManifestInSync,
                        $"Bản Bible đổi sau lần gửi: {JoinNames(changes.Select(c => c.EntryName))}."));
            }

            if (pageCounts.GetValueOrDefault(chapter.Id) == 0)
                failed.Add(new(ScriptPoolCheckCodes.ChapterPagesReady, "Chương chưa có trang."));

            var blocked = gate.Blockers.Select(b => b.BibleEntryId).ToHashSet();
            if (!gate.CanStart)
                failed.Add(new(ScriptPoolCheckCodes.BibleCanonLocked,
                    $"Còn {blocked.Count} mục Bible chưa khoá Canon: {JoinNames(gate.Blockers.Select(b => b.EntryName))}."));

            evaluated.Add((chapter, submitted?.Id, submitted?.VersionNumber, failed, blocked));
        }

        // Binding sau khi tính lại: bản trong DB cộng bản vừa tính lại còn ở Local (chưa lưu, như ChapterCastGate).
        var dbBindings = await db.ChapterBibleBindings.AsNoTracking().Where(b => ids.Contains(b.ChapterId))
            .Select(b => new { b.ChapterId, b.BibleEntryId, b.IsCrowdAtBind }).ToListAsync(ct);
        var bindings = ((IEnumerable<ChapterBibleBinding>?)db.ChapterBibleBindings.Local ?? [])
            .Where(b => ids.Contains(b.ChapterId))
            .Select(b => new { b.ChapterId, b.BibleEntryId, b.IsCrowdAtBind })
            .Concat(dbBindings).DistinctBy(b => (b.ChapterId, b.BibleEntryId))
            .Where(b => !b.IsCrowdAtBind)
            .GroupBy(b => b.ChapterId).ToDictionary(g => g.Key, g => g.Select(b => b.BibleEntryId).ToList());

        var rows = evaluated.Select(e =>
        {
            var c = e.Chapter;
            var pageCount = pageCounts.GetValueOrDefault(c.Id);
            var open = openComments.GetValueOrDefault(c.Id);
            var required = bindings.GetValueOrDefault(c.Id) ?? [];
            var writerFailed = e.Failed.Any(f => f.Code != ScriptPoolCheckCodes.BibleCanonLocked);
            var tier = writerFailed ? ScriptPoolTier.NeedsWriter
                : e.Failed.Count > 0 ? ScriptPoolTier.WaitingBible
                : ScriptPoolTier.Ready;
            return new ScriptPoolRowDto(
                c.Id, c.ChapterNumber, c.Title ?? string.Empty,
                arcs.GetValueOrDefault(c.Id) ?? [],
                c.ScriptSubmittedAt, e.SubmittedId, e.SubmittedNumber, open,
                BibleLocked: required.Count(id => !e.BibleBlocked.Contains(id)),
                BibleTotal: required.Count,
                tier, e.Failed,
                ScriptPoolRules.OutOfOrder(c.ChapterNumber, orderRows),
                pageCount, c.TargetPageCount,
                PageCountOffTarget: pageCount > 0 && c.PageCountWarning(pageCount) is not null,
                ScriptPoolRules.Gate1Warnings(crew, open, c, pageCount));
        }).ToList();

        // MK-1: Writer thấy thêm chương Draft và Frozen để viết tiếp mà không đổi tab.
        var outside = role == WorkspaceRole.Writer
            ? chapters
                .Where(c => c.Status != ChapterStatus.Archived && c.ScriptStatus is ScriptStatus.Draft or ScriptStatus.Frozen)
                .OrderBy(c => c.ChapterNumber)
                .Select(c => new ScriptPoolOutsideChapterDto(c.Id, c.ChapterNumber, c.Title ?? string.Empty, c.ScriptStatus))
                .ToList()
            : null;

        return Result<ScriptPoolDto>.Success(new ScriptPoolDto(
            series.Id, series.ScriptPoolReminderDays, crew.MissingArtist, crew.MissingLetterer, rows, outside));
    }

    private static string JoinNames(IEnumerable<string> names) =>
        string.Join(", ", names.Where(n => n.Length > 0).Distinct());
}

public sealed record SetScriptPoolReminderDaysCommand(Guid SeriesId, Guid UserId, int Days)
    : IRequest<Result<ScriptPoolReminderDaysDto>>;

/// <summary>MK-3: Producer đặt số ngày nhắc ngay trên tab Kho kịch bản (0 là tắt, 0..365). Chưa có job nhắc (MIG-02, P2).</summary>
public sealed class SetScriptPoolReminderDaysCommandHandler(
    IPanelForgeDbContext db,
    IWorkspaceAuthorizationService auth) : IRequestHandler<SetScriptPoolReminderDaysCommand, Result<ScriptPoolReminderDaysDto>>
{
    public async Task<Result<ScriptPoolReminderDaysDto>> Handle(SetScriptPoolReminderDaysCommand cmd, CancellationToken ct)
    {
        var series = await db.Series.FirstOrDefaultAsync(s => s.Id == cmd.SeriesId, ct);
        if (series is null)
            return Result<ScriptPoolReminderDaysDto>.Failure("Series này không tồn tại hoặc đã bị xoá.", ResultErrorCodes.NotFound);

        if (await auth.GetSeriesMemberRoleAsync(cmd.UserId, cmd.SeriesId, ct) != WorkspaceRole.Producer)
            return Result<ScriptPoolReminderDaysDto>.Failure(
                "Chỉ Producer của Series đặt số ngày nhắc Kho kịch bản.", ResultErrorCodes.Forbidden);

        try
        {
            series.SetScriptPoolReminderDays(cmd.Days);
        }
        catch (ArgumentException ex)
        {
            return Result<ScriptPoolReminderDaysDto>.Failure(ex.Message, ResultErrorCodes.Validation);
        }

        await db.SaveChangesAsync(ct);
        return Result<ScriptPoolReminderDaysDto>.Success(new(series.ScriptPoolReminderDays));
    }
}
