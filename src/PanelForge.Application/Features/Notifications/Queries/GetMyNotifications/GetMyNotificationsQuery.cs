using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.TaskGrid.Common;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Notifications.Queries.GetMyNotifications;

public sealed record NotificationDto(
    Guid Id,
    NotificationType Type,
    string Title,
    string Message,
    Guid? AssignmentId,
    Guid? ChapterId,
    DateTime? ReadAt,
    DateTime CreatedAt,
    Guid? SeriesId = null,
    Guid? BibleEntryId = null,
    /// <summary>Việc mà thông báo giao/nhắc đã xong (xem <see cref="GetMyNotificationsQueryHandler"/>). False khi không phải thông báo việc.</summary>
    bool IsCompleted = false,
    /// <summary>Lúc bỏ vào thùng rác; null khi chưa xoá.</summary>
    DateTime? DeletedAt = null,
    /// <summary>Thông báo Ví của độc giả: mã đơn để mở đúng đơn trong Lịch sử nạp (TASK-43).</summary>
    string? OrderCode = null,
    /// <summary>Thông báo Tập mới: ngôn ngữ ấn bản để mở đúng bản đọc (TASK-43).</summary>
    string? Language = null,
    /// <summary>Số tiền giao dịch Ví (VND).</summary>
    decimal? AmountVnd = null,
    string? DeepLink = null);

public sealed record NotificationListDto(
    IReadOnlyList<NotificationDto> Items,
    int TotalCount,
    int UnreadCount,
    int PageIndex,
    int PageSize);

/// <summary>
/// Thông báo của chính người gọi (UC-14), mới nhất trước. Không bao giờ trả thông báo của người khác.
/// Trashed = true: chỉ thông báo trong thùng rác. UnreadCount luôn chỉ đếm thông báo chưa xoá.
/// </summary>
public sealed record GetMyNotificationsQuery(Guid UserId, bool UnreadOnly = false, int PageIndex = 1, int PageSize = 20, bool Trashed = false)
    : IRequest<Result<NotificationListDto>>;

public sealed class GetMyNotificationsQueryHandler : IRequestHandler<GetMyNotificationsQuery, Result<NotificationListDto>>
{
    private const int MaxPageSize = 50;

    /// <summary>Thông báo giao/nhắc việc cho chính người nhận (lưới V3 chỉ gắn chapterId).</summary>
    private static readonly HashSet<NotificationType> AssigneeTaskTypes =
    [
        NotificationType.AssignmentAssigned,
        NotificationType.AssignmentReady,
        NotificationType.AssignmentChangesRequested,
        NotificationType.AssignmentDueSoon,
        NotificationType.AssignmentOverdue,
    ];

    private readonly IPanelForgeDbContext _db;

    public GetMyNotificationsQueryHandler(IPanelForgeDbContext db) => _db = db;

    public async Task<Result<NotificationListDto>> Handle(GetMyNotificationsQuery q, CancellationToken ct)
    {
        var pageIndex = Math.Max(1, q.PageIndex);
        var pageSize = Math.Clamp(q.PageSize, 1, MaxPageSize);

        // Bỏ global filter để đọc được thùng rác; lọc IsDeleted tường minh cho cả hai chiều.
        // IgnoreQueryFilters tắt filter của cả Chapter/Series/Workspace trong truy vấn con, nên lọc IsDeleted tường minh:
        // thông báo của chương, bộ truyện hay Studio đã xoá thì ẩn (FE không tra chi tiết chương đã xoá, không còn 404/403).
        var all = _db.Notifications.AsNoTracking().IgnoreQueryFilters()
            .Where(n => n.UserId == q.UserId)
            .Where(n => n.ChapterId == null || _db.Chapters.Any(c => c.Id == n.ChapterId && !c.IsDeleted
                && _db.Series.Any(s => s.Id == c.SeriesId && !s.IsDeleted
                    && _db.StudioWorkspaces.Any(w => w.Id == s.WorkspaceId && !w.IsDeleted))))
            .Where(n => n.SeriesId == null || _db.Series.Any(s => s.Id == n.SeriesId && !s.IsDeleted
                && _db.StudioWorkspaces.Any(w => w.Id == s.WorkspaceId && !w.IsDeleted)));
        var unreadCount = await all.CountAsync(n => !n.IsDeleted && n.ReadAt == null, ct);

        var scoped = all.Where(n => n.IsDeleted == q.Trashed);
        if (q.UnreadOnly) scoped = scoped.Where(n => n.ReadAt == null);
        var total = await scoped.CountAsync(ct);

        var rows = await scoped
            .OrderByDescending(n => n.CreatedAt)
            .Skip(PaginationGuard.SafeSkip(pageIndex, pageSize)).Take(pageSize)
            .ToListAsync(ct);

        var completed = await CompletedAsync(q.UserId, rows, ct);
        var storySeries = rows.Where(n => n.Type is NotificationType.StoryEdited or NotificationType.StoryCommentAdded)
            .Select(n => n.SeriesId).OfType<Guid>().Distinct().ToList();
        var storyLinks = storySeries.Count == 0 ? new Dictionary<Guid, string>() :
            await _db.Series.Where(s => storySeries.Contains(s.Id))
                .ToDictionaryAsync(s => s.Id, s => $"/workspaces/{s.WorkspaceId}/series/{s.Id}/story", ct);
        var items = rows.Select(n => new NotificationDto(
            n.Id, n.Type, n.Title, n.Message, n.AssignmentId, n.ChapterId, n.ReadAt, n.CreatedAt, n.SeriesId, n.BibleEntryId,
            completed.Contains(n.Id), n.IsDeleted ? n.DeletedAt : null, n.OrderCode, n.Language, n.AmountVnd,
            n.Type is NotificationType.StoryEdited or NotificationType.StoryCommentAdded && n.SeriesId is Guid series
                ? storyLinks.GetValueOrDefault(series) : null)).ToList();

        return Result<NotificationListDto>.Success(new NotificationListDto(items, total, unreadCount, pageIndex, pageSize));
    }

    /// <summary>
    /// Thông báo việc đã xong, xét theo chương vì thông báo lưới chỉ gắn chapterId:
    /// - giao/nhắc việc: mọi ô của tôi trong chương đã duyệt (hoặc huỷ, có ít nhất một ô duyệt);
    /// - nhắc hạn lô (nội dung có mã lô): lô đó không còn ô chưa duyệt, xét cho cả Producer được báo;
    /// - các tin nhắc tồn đọng: xem <see cref="RemindersDoneAsync"/>;
    /// - chờ duyệt: chương không còn ô chờ duyệt và kịch bản không còn ở trạng thái chờ duyệt.
    /// shortcut: theo chương, không theo từng lô; được giao thêm ô mới trong cùng chương thì thông báo cũ chưa tick lại tới khi xong hết.
    /// </summary>
    private async Task<HashSet<Guid>> CompletedAsync(Guid userId, List<Notification> rows, CancellationToken ct)
    {
        var done = await RemindersDoneAsync(rows, ct);
        var assigneeChapters = rows.Where(n => n.ChapterId is not null && AssigneeTaskTypes.Contains(n.Type) && LotOf(n) is null)
            .Select(n => n.ChapterId!.Value).Distinct().ToList();
        var reviewChapters = rows.Where(n => n.ChapterId is not null && n.Type == NotificationType.AssignmentSubmitted)
            .Select(n => n.ChapterId!.Value).Distinct().ToList();
        if (assigneeChapters.Count == 0 && reviewChapters.Count == 0) return done;

        var doneAssignee = new HashSet<Guid>();
        if (assigneeChapters.Count > 0)
        {
            var mine = await (
                from t in _db.StageTasks.AsNoTracking()
                join l in _db.StageTaskLots.AsNoTracking() on t.LotId equals l.Id
                where assigneeChapters.Contains(t.ChapterId) && l.AssigneeUserId == userId
                select new { t.ChapterId, t.Status }).ToListAsync(ct);
            foreach (var g in mine.GroupBy(x => x.ChapterId))
            {
                if (g.All(x => x.Status is StageTaskStatus.Approved or StageTaskStatus.Cancelled)
                    && g.Any(x => x.Status == StageTaskStatus.Approved))
                    doneAssignee.Add(g.Key);
            }
        }

        var doneReview = new HashSet<Guid>();
        if (reviewChapters.Count > 0)
        {
            var waitingCells = await _db.StageTasks.AsNoTracking()
                .Where(t => reviewChapters.Contains(t.ChapterId)
                            && (t.Status == StageTaskStatus.Submitted || t.Status == StageTaskStatus.UnderReview))
                .Select(t => t.ChapterId).Distinct().ToListAsync(ct);
            var scriptInReview = await _db.Chapters.AsNoTracking()
                .Where(c => reviewChapters.Contains(c.Id) && c.ScriptStatus == ScriptStatus.InReview)
                .Select(c => c.Id).ToListAsync(ct);
            doneReview = reviewChapters.Except(waitingCells).Except(scriptInReview).ToHashSet();
        }

        foreach (var n in rows)
        {
            if (n.ChapterId is not { } chapterId) continue;
            if ((AssigneeTaskTypes.Contains(n.Type) && LotOf(n) is null && doneAssignee.Contains(chapterId))
                || (n.Type == NotificationType.AssignmentSubmitted && doneReview.Contains(chapterId)))
                done.Add(n.Id);
        }
        return done;
    }

    private static Guid? LotOf(Notification n) =>
        n.Type is NotificationType.AssignmentDueSoon or NotificationType.AssignmentOverdue ? TaskGridNotifications.LotIdOf(n.Message) : null;

    private static bool IsStaleCells(Notification n) =>
        n.Type == NotificationType.AssignmentUpdated && n.Title.EndsWith(TaskGridNotifications.StaleTitleSuffix, StringComparison.Ordinal);

    /// <summary>
    /// Tin nhắc tồn đọng tự xong khi điều nó nhắc không còn đúng. Xét theo chương hoặc mục Bible, nghiêng về giữ tin:
    /// còn bất kỳ ô/bản vẽ nào cùng tình trạng thì vẫn coi là chưa xong.
    /// </summary>
    private async Task<HashSet<Guid>> RemindersDoneAsync(List<Notification> rows, CancellationToken ct)
    {
        var done = new HashSet<Guid>();

        var lotIds = rows.Select(LotOf).OfType<Guid>().Distinct().ToList();
        if (lotIds.Count > 0)
        {
            var open = await _db.StageTasks.AsNoTracking()
                .Where(t => t.LotId != null && lotIds.Contains(t.LotId.Value)
                            && t.Status != StageTaskStatus.Approved && t.Status != StageTaskStatus.Cancelled)
                .Select(t => t.LotId!.Value).Distinct().ToListAsync(ct);
            done.UnionWith(rows.Where(n => LotOf(n) is { } lot && !open.Contains(lot)).Select(n => n.Id));
        }

        var cellReminders = rows.Where(n => n.ChapterId is not null && n.BibleEntryId is null
            && (n.Type is NotificationType.ReviewQueueStale or NotificationType.ReviewLockHeld || IsStaleCells(n))).ToList();
        if (cellReminders.Count > 0)
        {
            var chapterIds = cellReminders.Select(n => n.ChapterId!.Value).Distinct().ToList();
            var cells = await _db.StageTasks.AsNoTracking()
                .Where(t => chapterIds.Contains(t.ChapterId))
                .Select(t => new { t.ChapterId, t.Status }).Distinct().ToListAsync(ct);
            done.UnionWith(cellReminders.Where(n => !cells.Any(c => c.ChapterId == n.ChapterId && n.Type switch
            {
                NotificationType.ReviewQueueStale => c.Status is StageTaskStatus.Submitted or StageTaskStatus.UnderReview,
                NotificationType.ReviewLockHeld => c.Status == StageTaskStatus.UnderReview,
                _ => c.Status is StageTaskStatus.Assigned or StageTaskStatus.ReworkRequired,
            })).Select(n => n.Id));
        }

        var idle = rows.Where(n => n.Type == NotificationType.PreProductionIdle && n.ChapterId is not null).ToList();
        if (idle.Count > 0)
        {
            var chapterIds = idle.Select(n => n.ChapterId!.Value).Distinct().ToList();
            var waiting = await _db.Chapters.AsNoTracking()
                .Where(c => chapterIds.Contains(c.Id) && c.Status == ChapterStatus.PreProduction)
                .Select(c => c.Id).ToListAsync(ct);
            done.UnionWith(idle.Where(n => !waiting.Contains(n.ChapterId!.Value)).Select(n => n.Id));
        }

        var bible = rows.Where(n => n.BibleEntryId is not null
            && n.Type is NotificationType.ReviewQueueStale or NotificationType.BibleDesignDue).ToList();
        if (bible.Count > 0)
        {
            var entryIds = bible.Select(n => n.BibleEntryId!.Value).Distinct().ToList();
            var latest = (await _db.BibleEntries.AsNoTracking().Include(e => e.Revisions)
                    .Where(e => entryIds.Contains(e.Id)).ToListAsync(ct))
                .SelectMany(e => e.LatestRevisionPerStage().Select(r => (EntryId: e.Id, r.ReviewStatus))).ToList();
            done.UnionWith(bible.Where(n => !latest.Any(r => r.EntryId == n.BibleEntryId
                && (n.Type == NotificationType.ReviewQueueStale
                    ? r.ReviewStatus == BibleRevisionStatus.ConceptSubmitted
                    : r.ReviewStatus is BibleRevisionStatus.Draft or BibleRevisionStatus.ReworkRequired))).Select(n => n.Id));
        }
        return done;
    }
}
