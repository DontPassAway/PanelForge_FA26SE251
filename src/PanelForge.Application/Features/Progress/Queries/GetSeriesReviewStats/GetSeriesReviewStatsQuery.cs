using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.AiImages.Common;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Progress.Queries.GetSeriesReviewStats;

/// <param name="WaitingReview">Việc đã nộp, chưa ai mở duyệt (Submitted).</param>
/// <param name="InReview">Việc đang được duyệt (UnderReview).</param>
/// <param name="ResolvedChangeRequests">Yêu cầu sửa đã được sửa, chờ Editor xác minh.</param>
/// <param name="OpenFindings">Phát hiện nhất quán chưa phân loại (Open / NeedsClarification).</param>
/// <param name="Approved">Lần nộp được duyệt bởi người khác người nộp (không tính công đoạn tự duyệt).</param>
/// <param name="FirstPassApproved">Số lần duyệt ngay ở lần nộp đầu.</param>
/// <param name="EditionsInReview">Ấn bản ngôn ngữ chờ Editor duyệt bản dịch.</param>
/// <param name="EditionsEditorApproved">Ấn bản Editor đã duyệt, chờ Producer cho phép phát hành.</param>
/// <param name="AiMarksPending">Bản có ảnh AI đã cho qua bước không cổng (Series PassWithMark), chờ Editor xác nhận qua GET task-grid/ai-marks.</param>
public sealed record ChapterReviewStatsDto(
    Guid ChapterId, decimal ChapterNumber, string? Title, ChapterStatus Status, ScriptStatus ScriptStatus,
    int WaitingReview, int InReview,
    int OpenChangeRequests, int ResolvedChangeRequests, int VerifiedChangeRequests, int OverdueChangeRequests,
    int OpenFindings, int BlockingFindings,
    int Approved, int Rejected, int FirstPassApproved,
    int TasksTotal = 0, int TasksApproved = 0, int TasksInProgress = 0, int TasksRework = 0, int TasksOverdue = 0,
    int EditionsInReview = 0, int EditionsEditorApproved = 0, int AiMarksPending = 0);

/// <summary>Trạng thái thiết kế Series Bible theo revision mới nhất của mỗi mục (bỏ mục stub).</summary>
public sealed record BibleReviewSummaryDto(int Entries, int Draft, int ConceptSubmitted, int ReworkRequired, int CanonLocked);

public sealed record ReviewQualityDto(int FirstPass, int FirstDecisions, int UnderDay, int OneToThree,
    int ThreeToSeven, int SevenPlus, int UnknownAge);
public sealed record EraProgressDto(string Era, int Locked, int Total);
public sealed record ReleaseScheduleDto(int OnTime, int Late, int Overdue, int Upcoming);

public sealed record WeeklyPagesDto(DateOnly Start, int Count);
public sealed record ReasonCountDto(string Reason, int Count);
public sealed record StageLoadDto(string Stage, int Active, int Waiting, int Rework, int Overdue);
public sealed record EditionProgressDto(Guid ChapterId, string Language, string Status, int Approved, int Total, int Waiting, int Rework);

public sealed record ReviewDecisionPointDto(DateOnly Date, int Approved, int Rejected);

/// <param name="Decisions">Số quyết định duyệt / trả mỗi ngày (UTC) trong <see cref="GetSeriesReviewStatsQueryHandler.WindowDays"/> ngày gần nhất.</param>
/// <param name="AvgReviewHours">Thời gian trung bình từ lúc nộp tới lúc có quyết định, trong cùng khoảng; null khi chưa có quyết định.</param>
public sealed record SeriesReviewStatsDto(
    Guid SeriesId, DateTime GeneratedAt, IReadOnlyList<ChapterReviewStatsDto> Chapters,
    IReadOnlyList<ReviewDecisionPointDto> Decisions, double? AvgReviewHours,
    BibleReviewSummaryDto? Bible = null,
    IReadOnlyList<WeeklyPagesDto>? WeeklyPages = null,
    IReadOnlyList<ReasonCountDto>? Reasons = null,
    int DisputedCount = 0,
    IReadOnlyList<StageLoadDto>? StageLoads = null,
    IReadOnlyList<EditionProgressDto>? EditionProgress = null,
    ReviewQualityDto? Quality = null,
    IReadOnlyList<EraProgressDto>? Eras = null,
    ReleaseScheduleDto? Schedule = null);

/// <summary>
/// Tổng quan Series cho Editor (CF3): kịch bản, việc sản xuất, hàng chờ duyệt, yêu cầu sửa, phát hiện nhất quán
/// và kết quả duyệt theo chương, cùng trạng thái thiết kế Series Bible.
/// Gộp việc V2 (Assignment/Submission) và ô lưới V3 (StageTask/StageTaskSubmission). Chỉ đọc.
/// </summary>
public sealed record GetSeriesReviewStatsQuery(Guid SeriesId) : IRequest<Result<SeriesReviewStatsDto>>;

public sealed class GetSeriesReviewStatsQueryHandler : IRequestHandler<GetSeriesReviewStatsQuery, Result<SeriesReviewStatsDto>>
{
    public const int WindowDays = 30;

    private readonly IPanelForgeDbContext _db;

    public GetSeriesReviewStatsQueryHandler(IPanelForgeDbContext db) => _db = db;

    private sealed record Decision(Guid ChapterId, SubmissionStatus Status, int Attempt, DateTime SubmittedAt, DateTime DecidedAt);

    public async Task<Result<SeriesReviewStatsDto>> Handle(GetSeriesReviewStatsQuery q, CancellationToken ct)
    {
        if (!await _db.Series.AsNoTracking().AnyAsync(s => s.Id == q.SeriesId, ct))
            return Result<SeriesReviewStatsDto>.Failure($"Series {q.SeriesId} không tồn tại.", ResultErrorCodes.NotFound);

        var now = DateTime.UtcNow;
        var chapters = await _db.Chapters.AsNoTracking().Where(c => c.SeriesId == q.SeriesId)
            .OrderBy(c => c.ChapterNumber)
            .Select(c => new { c.Id, c.ChapterNumber, c.Title, c.Status, c.ScriptStatus, c.TargetReleaseDate, c.PublishedAt })
            .ToListAsync(ct);
        var chapterIds = chapters.Select(c => c.Id).ToList();

        // Chỉ đếm ô ở công đoạn đang là cổng duyệt (mặc định Pencil + Letter) để khớp Bàn duyệt của Editor;
        // ô đã nộp ở công đoạn vừa bị bỏ cổng (dữ liệu cũ) không còn là việc chờ Editor.
        var taskStatuses = await (
                from t in _db.StageTasks.AsNoTracking()
                join st in _db.PipelineStages.AsNoTracking() on t.PipelineStageId equals st.Id
                where t.SeriesId == q.SeriesId && st.IsApprovalGate
                      && (t.Status == StageTaskStatus.Submitted || t.Status == StageTaskStatus.UnderReview)
                select new { t.Id, t.ChapterId, InReview = t.Status == StageTaskStatus.UnderReview })
            .ToListAsync(ct);
        // Luật 2 (KE_HOACH_AI_SINH_ANH, TASK-425.25): ô ở bước không cổng bị giữ duyệt vì có ảnh AI vẫn là việc chờ Editor.
        // Cùng điều kiện lúc nộp (SubmitStageTasks): bước đó của trang (hoặc cả chương khi ô không gắn trang) có version mang dòng AI
        var heldCandidates = await (
                from t in _db.StageTasks.AsNoTracking()
                join st in _db.PipelineStages.AsNoTracking() on t.PipelineStageId equals st.Id
                where t.SeriesId == q.SeriesId && !st.IsApprovalGate
                      && (t.Status == StageTaskStatus.Submitted || t.Status == StageTaskStatus.UnderReview)
                select new { t.Id, t.ChapterId, t.PageId, t.PipelineStageId, InReview = t.Status == StageTaskStatus.UnderReview })
            .ToListAsync(ct);
        if (heldCandidates.Count > 0)
        {
            var heldStageIds = heldCandidates.Select(t => t.PipelineStageId).Distinct().ToList();
            // ponytail: ô bị giữ chỉ vì khai báo "giữ nền AI" (TASK-425.29) chưa đếm ở đây; thêm nếu Editor thấy thiếu
            var aiArtwork = await _db.AssetReferences.AsNoTracking().Where(AiImageProvenanceRules.HasAiLineage)
                .Where(r => chapterIds.Contains(r.ChapterId) && heldStageIds.Contains(r.PipelineStageId))
                .Select(r => new { r.ChapterId, r.PageId, r.PipelineStageId }).Distinct().ToListAsync(ct);
            taskStatuses.AddRange(heldCandidates
                .Where(t => aiArtwork.Any(r => r.PipelineStageId == t.PipelineStageId
                                               && (t.PageId is { } pageId ? r.PageId == pageId : r.ChapterId == t.ChapterId)))
                .Select(t => new { t.Id, t.ChapterId, t.InReview }));
        }
        // Chế độ PassWithMark (TASK-425.22): bản AI đã cho qua, Editor chưa xác nhận. Đếm riêng vì ô đã Approved, không nằm ở Bàn duyệt
        var aiMarks = await AiImageProvenanceRules.UnreviewedAiMarksAsync(_db, s => chapterIds.Contains(s.ChapterId), ct);
        var queue = taskStatuses;

        // Mọi ô lưới đã giao (qua lô) để tính tiến độ sản xuất của chương
        var gridTasks = await (from t in _db.StageTasks.AsNoTracking()
                               join l in _db.StageTaskLots.AsNoTracking() on t.LotId equals (Guid?)l.Id
                               join stage in _db.PipelineStages.AsNoTracking() on t.PipelineStageId equals stage.Id into stages
                               from stage in stages.DefaultIfEmpty()
                               where t.SeriesId == q.SeriesId && t.Status != StageTaskStatus.Unassigned && t.Status != StageTaskStatus.Cancelled
                               select new { t.ChapterId, Status = t.Status.ToString(), l.DueDate, Stage = stage == null ? "—" : stage.Name })
                              .ToListAsync(ct);
        var work = gridTasks;

        var changeRequests = await _db.ChangeRequests.AsNoTracking()
            .Where(cr => chapterIds.Contains(cr.ChapterId))
            .Select(cr => new { cr.ChapterId, cr.Status, cr.DueDate, cr.Reason, cr.CreatedAt, cr.ObjectedAt })
            .ToListAsync(ct);

        var findings = await _db.ConsistencyFindings.AsNoTracking().Where(PanelForge.Domain.Entities.Content.ConsistencyFinding.OpenFilter)
            .Where(f => chapterIds.Contains(f.ChapterId))
            .Select(f => new { f.ChapterId, f.Severity })
            .ToListAsync(ct);

        var editions = await _db.ChapterEditions.AsNoTracking()
            .Where(e => chapterIds.Contains(e.ChapterId))
            .Select(e => new { e.Id, e.ChapterId, e.Status, e.LanguageCode })
            .ToListAsync(ct);

        // Lần nộp tự duyệt (công đoạn không có cổng) có DecidedBy = người nộp: không phải quyết định của Editor
        var decisions = await _db.StageTaskSubmissions.AsNoTracking()
                .Where(s => chapterIds.Contains(s.ChapterId) && s.DecidedAt != null && s.DecidedByUserId != s.SubmittedByUserId
                            && (s.Status == SubmissionStatus.Approved || s.Status == SubmissionStatus.Rejected))
                .Select(s => new Decision(s.ChapterId, s.Status, s.AttemptNumber, s.SubmittedAt, s.DecidedAt!.Value))
                .ToListAsync(ct);

        var chapterDtos = chapters.Select(c =>
        {
            var crs = changeRequests.Where(cr => cr.ChapterId == c.Id).ToList();
            var fs = findings.Where(f => f.ChapterId == c.Id).ToList();
            var ds = decisions.Where(d => d.ChapterId == c.Id).ToList();
            var qs = queue.Where(x => x.ChapterId == c.Id).ToList();
            var ws = work.Where(w => w.ChapterId == c.Id).ToList();
            static bool Is(string status, string name) => status == name;
            return new ChapterReviewStatsDto(
                c.Id, c.ChapterNumber, c.Title, c.Status, c.ScriptStatus,
                WaitingReview: qs.Count(x => !x.InReview),
                InReview: qs.Count(x => x.InReview),
                OpenChangeRequests: crs.Count(cr => cr.Status == ChangeRequestStatus.Open),
                ResolvedChangeRequests: crs.Count(cr => cr.Status == ChangeRequestStatus.Resolved),
                VerifiedChangeRequests: crs.Count(cr => cr.Status == ChangeRequestStatus.Verified),
                OverdueChangeRequests: crs.Count(cr => cr.Status == ChangeRequestStatus.Open && cr.DueDate is { } due && due < now),
                OpenFindings: fs.Count,
                BlockingFindings: fs.Count(f => f.Severity == ConsistencyFindingSeverity.Blocking),
                Approved: ds.Count(d => d.Status == SubmissionStatus.Approved),
                Rejected: ds.Count(d => d.Status == SubmissionStatus.Rejected),
                FirstPassApproved: ds.Count(d => d.Status == SubmissionStatus.Approved && d.Attempt == 1),
                TasksTotal: ws.Count,
                TasksApproved: ws.Count(w => Is(w.Status, "Approved")),
                TasksInProgress: ws.Count(w => Is(w.Status, "Assigned") || Is(w.Status, "InProgress")),
                TasksRework: ws.Count(w => Is(w.Status, "ReworkRequired")),
                TasksOverdue: ws.Count(w => w.DueDate is { } due && due < now && !Is(w.Status, "Approved")),
                EditionsInReview: editions.Count(e => e.ChapterId == c.Id && e.Status == EditionStatus.InReview),
                EditionsEditorApproved: editions.Count(e => e.ChapterId == c.Id && e.Status == EditionStatus.EditorApproved),
                AiMarksPending: aiMarks.Count(s => s.ChapterId == c.Id));
        }).ToList();

        var today = DateOnly.FromDateTime(now);
        var from = today.AddDays(-(WindowDays - 1));
        var recent = decisions.Where(d => DateOnly.FromDateTime(d.DecidedAt) >= from).ToList();
        var points = Enumerable.Range(0, WindowDays).Select(i =>
        {
            var day = from.AddDays(i);
            var onDay = recent.Where(d => DateOnly.FromDateTime(d.DecidedAt) == day).ToList();
            return new ReviewDecisionPointDto(day,
                onDay.Count(d => d.Status == SubmissionStatus.Approved),
                onDay.Count(d => d.Status == SubmissionStatus.Rejected));
        }).ToList();
        double? avgHours = recent.Count == 0
            ? null
            : Math.Round(recent.Average(d => (d.DecidedAt - d.SubmittedAt).TotalHours), 1);

        // Revision mới nhất của mỗi mục Bible quyết định trạng thái thiết kế hiện tại
        var bibleStatuses = await _db.BibleEntries.AsNoTracking()
            .Where(e => !e.IsStub && _db.SeriesBibles.Any(b => b.Id == e.SeriesBibleId && b.SeriesId == q.SeriesId))
            .Select(e => e.Revisions.OrderByDescending(r => r.VersionNumber).Select(r => (BibleRevisionStatus?)r.ReviewStatus).FirstOrDefault())
            .ToListAsync(ct);
        var bible = new BibleReviewSummaryDto(
            bibleStatuses.Count,
            bibleStatuses.Count(s => s is null or BibleRevisionStatus.Draft),
            bibleStatuses.Count(s => s == BibleRevisionStatus.ConceptSubmitted),
            bibleStatuses.Count(s => s == BibleRevisionStatus.ReworkRequired),
            bibleStatuses.Count(s => s == BibleRevisionStatus.CanonLocked));

        var monthStart = new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        var reasons = changeRequests.Where(r => r.CreatedAt >= monthStart)
            .GroupBy(r => r.Reason).Select(g => new ReasonCountDto(g.Key.ToString(), g.Count()))
            .OrderByDescending(r => r.Count).ToList();
        var disputed = changeRequests.Count(r => r.Status == ChangeRequestStatus.Open && r.ObjectedAt != null);
        var loads = work.Where(w => w.Status != nameof(StageTaskStatus.Approved))
            .GroupBy(w => w.Stage)
            .Select(g => new StageLoadDto(g.Key, g.Count(),
                g.Count(w => w.Status is "Submitted" or "UnderReview"),
                g.Count(w => w.Status == "ReworkRequired"), g.Count(w => w.DueDate < now)))
            .OrderByDescending(s => s.Waiting + s.Rework).ToList();

        var firstWeek = now.Date.AddDays(-((int)now.DayOfWeek + 6) % 7 - 49);
        var pages = await _db.Pages.AsNoTracking().Where(p => chapterIds.Contains(p.ChapterId))
            .Select(p => new { p.ChapterId, p.IsContentReady, p.ContentReadyAt }).ToListAsync(ct);
        var totals = pages.GroupBy(p => p.ChapterId).ToDictionary(g => g.Key, g => g.Count());
        var ready = pages.Where(p => p.IsContentReady && p.ContentReadyAt >= firstWeek && p.ContentReadyAt <= now)
            .GroupBy(p => (p.ContentReadyAt!.Value - firstWeek).Days / 7)
            .ToDictionary(g => g.Key, g => g.Count());
        var weeks = Enumerable.Range(0, 8).Select(i =>
            new WeeklyPagesDto(DateOnly.FromDateTime(firstWeek.AddDays(7 * i)), ready.GetValueOrDefault(i))).ToList();

        var reviews = await _db.PageTranslationReviews.AsNoTracking()
            .Where(r => chapterIds.Contains(r.ChapterId))
            .GroupBy(r => r.EditionId)
            .Select(g => new { Id = g.Key, Approved = g.Count(r => r.Status == PageTranslationStatus.Approved),
                Waiting = g.Count(r => r.Status == PageTranslationStatus.Submitted),
                Rework = g.Count(r => r.Status == PageTranslationStatus.ReworkRequired) })
            .ToDictionaryAsync(r => r.Id, ct);
        var progress = editions.Select(e =>
        {
            var review = reviews.GetValueOrDefault(e.Id);
            return new EditionProgressDto(e.ChapterId, e.LanguageCode, e.Status.ToString(),
                review?.Approved ?? 0, totals.GetValueOrDefault(e.ChapterId), review?.Waiting ?? 0, review?.Rework ?? 0);
        }).ToList();

        var queueIds = queue.Select(t => t.Id).ToArray();
        var pending = await _db.StageTaskSubmissions.AsNoTracking()
            .Where(s => queueIds.Contains(s.StageTaskId) && s.Status == SubmissionStatus.Pending)
            .GroupBy(s => s.StageTaskId).Select(g => g.Max(s => s.SubmittedAt))
            .ToListAsync(ct);
        var ages = pending.Select(at => (now - at).TotalHours).ToList();
        var first = recent.Where(d => d.Attempt == 1).ToList();
        var quality = new ReviewQualityDto(first.Count(d => d.Status == SubmissionStatus.Approved), first.Count,
            ages.Count(h => h < 24), ages.Count(h => h >= 24 && h < 72),
            ages.Count(h => h >= 72 && h < 168), ages.Count(h => h >= 168), queue.Count - ages.Count);

        var revisions = await _db.BibleEntryRevisions.AsNoTracking()
            .Where(r => !r.BibleEntry.IsStub && _db.SeriesBibles.Any(b =>
                b.Id == r.BibleEntry.SeriesBibleId && b.SeriesId == q.SeriesId))
            .Select(r => new { r.BibleEntryId, r.StageName, r.VersionNumber, r.ReviewStatus }).ToListAsync(ct);
        var eras = revisions.GroupBy(r => new { r.BibleEntryId, r.StageName })
            .Select(g => g.MaxBy(r => r.VersionNumber)!)
            .GroupBy(r => r.StageName)
            .Select(g => new EraProgressDto(g.Key, g.Count(r => r.ReviewStatus == BibleRevisionStatus.CanonLocked), g.Count()))
            .OrderBy(e => e.Era).ToList();

        var scheduled = chapters.Where(c => c.TargetReleaseDate.HasValue).Select(c => new
        {
            Target = c.TargetReleaseDate!.Value,
            Actual = c.Status == ChapterStatus.HandedOffAndPublished && c.PublishedAt is { } at && at <= now
                ? DateOnly.FromDateTime(at) : (DateOnly?)null
        }).ToList();
        var schedule = new ReleaseScheduleDto(
            scheduled.Count(c => c.Actual <= c.Target), scheduled.Count(c => c.Actual > c.Target),
            scheduled.Count(c => c.Actual == null && c.Target < today),
            scheduled.Count(c => c.Actual == null && c.Target >= today));

        return Result<SeriesReviewStatsDto>.Success(new SeriesReviewStatsDto(q.SeriesId, now, chapterDtos,
            points, avgHours, bible, weeks, reasons, disputed, loads, progress, quality, eras, schedule));
    }
}
