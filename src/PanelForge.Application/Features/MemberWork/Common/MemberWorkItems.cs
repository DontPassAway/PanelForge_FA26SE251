using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Chapters.Common;
using PanelForge.Application.Features.MemberWork.Models;
using PanelForge.Application.Features.SeriesMembers.Common;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;
using SeriesEntity = PanelForge.Domain.Entities.Content.Series;

namespace PanelForge.Application.Features.MemberWork.Common;

/// <summary>
/// Việc chưa xong theo người giữ, dùng chung cho danh sách trước khi gỡ, gỡ thành viên, đếm việc của Producer và quét việc mồ côi
/// (UHC-07, UHC-P3/P4/P5/P8).
/// </summary>
internal static class MemberWorkItems
{
    public const string ReleasedAction = "MEMBER_WORK_RELEASED";

    public static IQueryable<SeriesEntity> SeriesOf(IPanelForgeDbContext db, Guid workspaceId, Guid? seriesId = null) =>
        db.Series.Where(s => s.WorkspaceId == workspaceId && (seriesId == null || s.Id == seriesId));

    /// <summary>Mọi việc đang đứng tên một người.</summary>
    public static async Task<List<MemberWorkItemDto>> HeldAsync(
        IPanelForgeDbContext db, IQueryable<SeriesEntity> series, Guid userId, CancellationToken ct) =>
        [.. await HeldCellsAsync(db, series, userId, ct), .. await NonCellsAsync(db, series, userId, ct)];

    /// <summary>
    /// Việc chưa giao của người đã rời: ô đã trả về chưa giao, cùng phiếu sửa, bản dịch, thiết kế Bible còn đứng tên họ,
    /// chỉ ở Series mà họ không còn làm việc được. <paramref name="userId"/> null = mọi người đã rời của Studio.
    /// </summary>
    public static async Task<List<MemberWorkItemDto>> LeftAsync(
        IPanelForgeDbContext db, Guid workspaceId, Guid? userId, CancellationToken ct, Guid? seriesId = null)
    {
        var series = SeriesOf(db, workspaceId, seriesId);
        List<MemberWorkItemDto> items =
            [.. await ReleasedCellsAsync(db, workspaceId, series, userId, ct), .. await NonCellsAsync(db, series, userId, ct)];
        var left = new List<MemberWorkItemDto>(items.Count);
        foreach (var group in items.GroupBy(i => i.SeriesId))
        {
            var active = await SeriesRoles.ActiveUserIdsAsync(db, workspaceId, group.Key, ct);
            left.AddRange(group.Where(i => !active.Contains(i.HolderUserId)));
        }
        return left;
    }

    private static async Task<List<MemberWorkItemDto>> HeldCellsAsync(
        IPanelForgeDbContext db, IQueryable<SeriesEntity> series, Guid userId, CancellationToken ct)
    {
        var rows = await (
            from t in db.StageTasks.AsNoTracking()
            join l in db.StageTaskLots.AsNoTracking() on t.LotId equals (Guid?)l.Id
            join c in db.Chapters on t.ChapterId equals c.Id
            join s in series on c.SeriesId equals s.Id
            join st in db.PipelineStages on t.PipelineStageId equals st.Id
            where l.AssigneeUserId == userId && c.Status != ChapterStatus.Archived
                  && t.Status != StageTaskStatus.Approved && t.Status != StageTaskStatus.Cancelled
            select new
            {
                t.Id, SeriesId = s.Id, s.Title, ChapterId = c.Id, c.ChapterNumber, ChapterStatus = c.Status, t.Status, t.IsInputOutdated,
                st.Name, st.AllowedRole, l.DueDate,
                PageNumber = db.Pages.Where(p => p.Id == t.PageId).Select(p => (int?)p.PageNumber).FirstOrDefault()
            }).ToListAsync(ct);
        return rows.Select(r => new MemberWorkItemDto(MemberWorkItemType.StageTask, r.Id, userId, r.SeriesId, r.Title,
            r.ChapterId, r.ChapterNumber, r.PageNumber, r.Name, null, null, r.Status.ToString(), r.DueDate,
            r.ChapterStatus == ChapterStatus.InProduction && !r.IsInputOutdated
                && r.Status is StageTaskStatus.Assigned or StageTaskStatus.InProgress or StageTaskStatus.ReworkRequired,
            StageRoles(r.AllowedRole))).ToList();
    }

    /// <summary>
    /// Ô từng thuộc người đã rời, hiện chưa ai nhận. Ô về chưa giao không còn giữ tên người cũ nên lấy lại từ Audit Log của lần trả việc.
    /// </summary>
    // ponytail: ô đã giao cho người khác rồi lại bị bỏ gán vẫn hiện dưới tên người đã rời; cần chính xác hơn thì lưu người giữ cũ trên ô.
    private static async Task<List<MemberWorkItemDto>> ReleasedCellsAsync(
        IPanelForgeDbContext db, Guid workspaceId, IQueryable<SeriesEntity> series, Guid? userId, CancellationToken ct)
    {
        var holder = userId?.ToString();
        var logs = await db.AuditLogs.AsNoTracking()
            .Where(a => a.Action == ReleasedAction && a.WorkspaceId == workspaceId && (holder == null || a.EntityId == holder))
            .OrderBy(a => a.TimestampUtc)
            .Select(a => new { a.EntityId, a.ChangesJson }).ToListAsync(ct);
        var holderByCell = new Dictionary<Guid, Guid>();
        foreach (var log in logs)
            foreach (var id in JsonSerializer.Deserialize<ReleasedWork>(log.ChangesJson!)!.TaskIds)
                holderByCell[id] = Guid.Parse(log.EntityId!);
        if (holderByCell.Count == 0) return [];

        var ids = holderByCell.Keys.ToList();
        var rows = await (
            from t in db.StageTasks.AsNoTracking()
            join c in db.Chapters on t.ChapterId equals c.Id
            join s in series on c.SeriesId equals s.Id
            join st in db.PipelineStages on t.PipelineStageId equals st.Id
            where ids.Contains(t.Id) && t.LotId == null && c.Status == ChapterStatus.InProduction
                  && (t.Status == StageTaskStatus.Unassigned || t.Status == StageTaskStatus.ReworkRequired)
            select new
            {
                t.Id, SeriesId = s.Id, s.Title, ChapterId = c.Id, c.ChapterNumber, t.Status, st.Name, st.AllowedRole,
                PageNumber = db.Pages.Where(p => p.Id == t.PageId).Select(p => (int?)p.PageNumber).FirstOrDefault()
            }).ToListAsync(ct);
        return rows.Select(r => new MemberWorkItemDto(MemberWorkItemType.StageTask, r.Id, holderByCell[r.Id], r.SeriesId, r.Title,
            r.ChapterId, r.ChapterNumber, r.PageNumber, r.Name, null, null, r.Status.ToString(), null, true,
            StageRoles(r.AllowedRole))).ToList();
    }

    /// <summary>
    /// Phiếu sửa, ấn bản và trang dịch, thiết kế Bible. Các việc này vẫn đứng tên người cũ sau khi họ rời.
    /// <paramref name="userId"/> null = mọi người.
    /// </summary>
    public static async Task<List<MemberWorkItemDto>> NonCellsAsync(
        IPanelForgeDbContext db, IQueryable<SeriesEntity> series, Guid? userId, CancellationToken ct)
    {
        var requests = await (
            from cr in db.ChangeRequests.AsNoTracking()
            join t in db.StageTasks on cr.StageTaskId equals (Guid?)t.Id
            join c in db.Chapters on cr.ChapterId equals c.Id
            join s in series on c.SeriesId equals s.Id
            join st in db.PipelineStages on t.PipelineStageId equals st.Id
            where cr.Status == ChangeRequestStatus.Open && c.Status != ChapterStatus.Archived
                  && cr.ResponsibleUserId != Guid.Empty && (userId == null || cr.ResponsibleUserId == userId)
            select new
            {
                cr.Id, cr.ResponsibleUserId, SeriesId = s.Id, s.Title, ChapterId = c.Id, c.ChapterNumber, st.Name, st.AllowedRole,
                cr.Description, cr.Status, cr.DueDate,
                PageNumber = db.Pages.Where(p => p.Id == t.PageId).Select(p => (int?)p.PageNumber).FirstOrDefault()
            }).ToListAsync(ct);

        var editions = await (
            from e in db.ChapterEditions.AsNoTracking()
            join c in db.Chapters on e.ChapterId equals c.Id
            join s in series on c.SeriesId equals s.Id
            where e.OpenedAt != null && e.AssigneeUserId != null && (userId == null || e.AssigneeUserId == userId)
                  && (e.Status == EditionStatus.Draft || e.Status == EditionStatus.InReview) && c.Status != ChapterStatus.Archived
            select new
            {
                e.Id, e.AssigneeUserId, SeriesId = s.Id, s.Title, s.AiImageLevel, ChapterId = c.Id, c.ChapterNumber,
                e.LanguageCode, e.Status, e.DueDate
            }).ToListAsync(ct);

        var pages = await (
            from r in db.PageTranslationReviews.AsNoTracking()
            join e in db.ChapterEditions on r.EditionId equals e.Id
            join c in db.Chapters on e.ChapterId equals c.Id
            join s in series on c.SeriesId equals s.Id
            join p in db.Pages on r.PageId equals p.Id
            where r.AssigneeUserId != null && (userId == null || r.AssigneeUserId == userId)
                  && r.Status != PageTranslationStatus.Approved && e.OpenedAt != null
                  && (e.Status == EditionStatus.Draft || e.Status == EditionStatus.InReview) && c.Status != ChapterStatus.Archived
            select new
            {
                r.Id, r.AssigneeUserId, SeriesId = s.Id, s.Title, s.AiImageLevel, ChapterId = c.Id, c.ChapterNumber, p.PageNumber,
                e.LanguageCode, r.Status, e.DueDate
            }).ToListAsync(ct);

        // Người giao cho cả mục chỉ còn việc khi có thời kỳ chưa khoá mà không có người riêng, hoặc mục chưa có thời kỳ nào
        var entries = await (
            from e in db.BibleEntries.AsNoTracking()
            join b in db.SeriesBibles on e.SeriesBibleId equals b.Id
            join s in series on b.SeriesId equals s.Id
            where e.AssignedArtistUserId != null && (userId == null || e.AssignedArtistUserId == userId)
                  && (!e.Revisions.Any() || e.Revisions.Any(r => r.AssignedArtistUserId == null && r.ReviewStatus != BibleRevisionStatus.CanonLocked))
            select new { e.Id, e.AssignedArtistUserId, SeriesId = s.Id, s.Title, e.Name, e.AssignmentDueDate }).ToListAsync(ct);

        var revisions = await (
            from r in db.BibleEntryRevisions.AsNoTracking()
            join e in db.BibleEntries on r.BibleEntryId equals e.Id
            join b in db.SeriesBibles on e.SeriesBibleId equals b.Id
            join s in series on b.SeriesId equals s.Id
            where r.AssignedArtistUserId != null && (userId == null || r.AssignedArtistUserId == userId)
                  && r.ReviewStatus != BibleRevisionStatus.CanonLocked
            select new { r.Id, r.AssignedArtistUserId, SeriesId = s.Id, s.Title, e.Name, r.StageName, r.ReviewStatus, r.AssignmentDueDate })
            .ToListAsync(ct);

        return
        [
            .. requests.Select(r => new MemberWorkItemDto(MemberWorkItemType.ChangeRequest, r.Id, r.ResponsibleUserId, r.SeriesId, r.Title,
                r.ChapterId, r.ChapterNumber, r.PageNumber, r.Name, null, r.Description, r.Status.ToString(), r.DueDate, true, StageRoles(r.AllowedRole))),
            .. editions.Select(e => new MemberWorkItemDto(MemberWorkItemType.Edition, e.Id, e.AssigneeUserId!.Value, e.SeriesId, e.Title,
                e.ChapterId, e.ChapterNumber, null, null, e.LanguageCode, null, e.Status.ToString(), e.DueDate, true, TranslatorRoles(e.AiImageLevel))),
            .. pages.Select(p => new MemberWorkItemDto(MemberWorkItemType.TranslationPage, p.Id, p.AssigneeUserId!.Value, p.SeriesId, p.Title,
                p.ChapterId, p.ChapterNumber, p.PageNumber, null, p.LanguageCode, null, p.Status.ToString(), p.DueDate, true, TranslatorRoles(p.AiImageLevel))),
            .. entries.Select(e => new MemberWorkItemDto(MemberWorkItemType.BibleEntry, e.Id, e.AssignedArtistUserId!.Value, e.SeriesId, e.Title,
                null, null, null, null, null, e.Name, "Assigned", ToUtc(e.AssignmentDueDate), true, [WorkspaceRole.Artist])),
            .. revisions.Select(r => new MemberWorkItemDto(MemberWorkItemType.BibleRevision, r.Id, r.AssignedArtistUserId!.Value, r.SeriesId, r.Title,
                null, null, null, r.StageName, null, r.Name, r.ReviewStatus.ToString(), ToUtc(r.AssignmentDueDate),
                r.ReviewStatus is BibleRevisionStatus.Draft or BibleRevisionStatus.ReworkRequired, [WorkspaceRole.Artist]))
        ];
    }

    private static IReadOnlyList<WorkspaceRole> StageRoles(WorkspaceRole? allowed) =>
        allowed is { } role ? PipelineStage.RolesAllowedFor(role) : [];

    /// <summary>Cùng luật với <see cref="EditionWorkGuard.AssigneeErrorAsync"/>.</summary>
    private static IReadOnlyList<WorkspaceRole> TranslatorRoles(AiImageLevel level) =>
        level == AiImageLevel.Off ? [WorkspaceRole.Letterer] : [WorkspaceRole.Letterer, WorkspaceRole.Editor];

    private static DateTime? ToUtc(DateOnly? day) => day?.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
}

/// <summary>ChangesJson của <see cref="MemberWorkItems.ReleasedAction"/>.</summary>
internal sealed record ReleasedWork(IReadOnlyList<Guid> TaskIds, MemberWorkCountsDto? Left = null, int ReviewsReturned = 0, int Reassigned = 0);
