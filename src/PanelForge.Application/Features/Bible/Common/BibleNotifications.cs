using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.SeriesWork.Common;
using PanelForge.Domain.Entities.Bible;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Bible.Common;

internal static class BibleNotifications
{
    public static async Task NotifyVariantCreatedAsync(
        IPanelForgeDbContext db,
        Guid seriesId,
        BibleEntry entry,
        string stageName,
        Guid? chapterId,
        decimal? chapterNumber,
        Guid actorUserId,
        CancellationToken ct)
    {
        if (db.Notifications is null) return;

        var workspaceId = await db.Series.AsNoTracking()
            .Where(s => s.Id == seriesId)
            .Select(s => (Guid?)s.WorkspaceId)
            .FirstOrDefaultAsync(ct);

        var artistIds = new HashSet<Guid>();
        // Q-a: mục đã giao người vẽ thì thời kỳ mới (chưa có người riêng) là việc của người đó; Artist khác không nộp được (403).
        if (entry.AssignedArtistUserId is { } assignee)
            artistIds.Add(assignee);
        else if (workspaceId.HasValue && db.SeriesWorkSlots is not null && db.WorkspaceMembers is not null)
        {
            foreach (var id in await SeriesCapabilities.UserIdsWithRoleAsync(db, workspaceId.Value, seriesId, WorkspaceRole.Artist, ct))
                artistIds.Add(id);
        }

        if (artistIds.Count == 0 && db.SeriesWorkSlots is not null)
        {
            var fallbackIds = await db.SeriesWorkSlots.AsNoTracking()
                .Where(sm => sm.SeriesId == seriesId && sm.EndedAt == null && sm.WorkType == WorkType.Artwork)
                .Select(sm => sm.UserId)
                .ToListAsync(ct);
            foreach (var id in fallbackIds) artistIds.Add(id);
        }

        var title = $"Cần vẽ tạo hình: {entry.Name} – {stageName}";
        var message = chapterNumber.HasValue
            ? $"Writer thêm thời kỳ mới cho Chương {chapterNumber.Value:0.##}."
            : "Writer thêm thời kỳ mới.";

        var affectedChapters = await (from binding in db.ChapterBibleBindings.AsNoTracking()
                                      join chapter in db.Chapters on binding.ChapterId equals chapter.Id
                                      where binding.BibleEntryId == entry.Id && chapter.SeriesId == seriesId
                                          && chapter.Id != chapterId && chapter.Status == ChapterStatus.InProduction
                                      select chapter.ChapterNumber).Distinct().OrderBy(number => number).ToListAsync(ct);
        if (affectedChapters.Count > 0 && workspaceId.HasValue)
        {
            var recipients = await SeriesCapabilities.GetSeriesAndStudioProducerIdsAsync(db, seriesId, ct);
            var writers = await SeriesCapabilities.UserIdsWithRoleAsync(db, workspaceId.Value, seriesId, WorkspaceRole.Writer, ct);
            var chapters = string.Join(", ", affectedChapters.Select(number => $"{number:0.##}"));
            foreach (var id in recipients.Union(writers))
            {
                artistIds.Remove(id);
                db.Notifications.Add(Notification.Create(id, NotificationType.BibleVariantCreated,
                    $"Có thời kỳ mới của {entry.Name}", $"Thời kỳ {stageName} đã được tạo. Các chương đang sản xuất dùng mục này: {chapters}.",
                    seriesId: seriesId, bibleEntryId: entry.Id));
            }
        }

        foreach (var artistId in artistIds.Where(id => id != Guid.Empty && id != actorUserId))
        {
            db.Notifications.Add(Notification.Create(
                artistId,
                NotificationType.BibleVariantCreated,
                title,
                message,
                seriesId: seriesId,
                bibleEntryId: entry.Id));
        }
    }

    public static Task NotifyReworkRequestedAsync(
        IPanelForgeDbContext db,
        Guid seriesId,
        BibleEntry entry,
        BibleEntryRevision revision,
        Guid actorUserId,
        string reason,
        CancellationToken ct)
    {
        if (db.Notifications is null) return Task.CompletedTask;

        var targetConceptEventId = revision.CurrentConceptEventId;
        var currentEvt = targetConceptEventId.HasValue
            ? revision.Events.FirstOrDefault(e => e.Id == targetConceptEventId.Value)
            : null;

        var artistUserId = currentEvt?.ActorId ?? revision.ArtistUserId;
        if (artistUserId.HasValue && artistUserId.Value != Guid.Empty && artistUserId.Value != actorUserId)
        {
            var title = $"Yêu cầu vẽ lại: {entry.Name}";
            var message = $"Mục '{entry.Name}' bị yêu cầu vẽ lại: {reason.Trim()}";
            db.Notifications.Add(Notification.Create(
                artistUserId.Value,
                NotificationType.BibleConceptReworkRequested,
                title,
                message,
                seriesId: seriesId,
                bibleEntryId: entry.Id));
        }

        return Task.CompletedTask;
    }

    public static async Task NotifyConceptSubmittedAsync(
        IPanelForgeDbContext db,
        Guid seriesId,
        BibleEntry entry,
        Guid actorUserId,
        CancellationToken ct)
    {
        if (db.Notifications is null) return;

        var workspaceId = db.Series is not null
            ? await db.Series.AsNoTracking().Where(s => s.Id == seriesId).Select(s => (Guid?)s.WorkspaceId).FirstOrDefaultAsync(ct)
            : null;

        var editorIds = new HashSet<Guid>();
        if (workspaceId.HasValue && db.SeriesWorkSlots is not null && db.WorkspaceMembers is not null)
        {
            var editors = await SeriesCapabilities.UserIdsWithRoleAsync(db, workspaceId.Value, seriesId, WorkspaceRole.Editor, ct);
            foreach (var id in editors) editorIds.Add(id);
        }

        if (editorIds.Count == 0 && db.SeriesWorkSlots is not null)
        {
            var editors = await db.SeriesWorkSlots.AsNoTracking()
                .Where(sm => sm.SeriesId == seriesId && sm.EndedAt == null && sm.WorkType == WorkType.Review)
                .Select(sm => sm.UserId)
                .ToListAsync(ct);
            foreach (var id in editors) editorIds.Add(id);
        }

        var title = $"Concept mới chờ duyệt: {entry.Name}";
        var message = $"Artist đã nộp bản vẽ Concept cho mục '{entry.Name}'.";

        foreach (var editorId in editorIds)
        {
            if (editorId != actorUserId && editorId != Guid.Empty)
            {
                db.Notifications.Add(Notification.Create(
                    editorId,
                    NotificationType.BibleConceptSubmitted,
                    title,
                    message,
                    seriesId: seriesId,
                    bibleEntryId: entry.Id));
            }
        }
    }

    public static async Task NotifyCanonLockedAsync(
        IPanelForgeDbContext db,
        Guid seriesId,
        BibleEntry entry,
        BibleEntryRevision revision,
        Guid actorUserId,
        CancellationToken ct)
    {
        if (db.Notifications is null) return;

        var targetConceptEventId = revision.CurrentConceptEventId;
        var currentEvt = targetConceptEventId.HasValue
            ? revision.Events.FirstOrDefault(e => e.Id == targetConceptEventId.Value)
            : null;

        var artistUserId = currentEvt?.ActorId ?? revision.ArtistUserId;

        var recipients = new HashSet<Guid>();
        if (artistUserId.HasValue && artistUserId.Value != Guid.Empty)
        {
            recipients.Add(artistUserId.Value);
        }

        var workspaceId = db.Series is not null
            ? await db.Series.AsNoTracking().Where(s => s.Id == seriesId).Select(s => (Guid?)s.WorkspaceId).FirstOrDefaultAsync(ct)
            : null;

        var writerIds = new HashSet<Guid>();
        if (workspaceId.HasValue && db.SeriesWorkSlots is not null && db.WorkspaceMembers is not null)
        {
            var writers = await SeriesCapabilities.UserIdsWithRoleAsync(db, workspaceId.Value, seriesId, WorkspaceRole.Writer, ct);
            foreach (var id in writers) writerIds.Add(id);
        }

        if (writerIds.Count == 0 && db.SeriesWorkSlots is not null)
        {
            var writers = await db.SeriesWorkSlots.AsNoTracking()
                .Where(sm => sm.SeriesId == seriesId && sm.EndedAt == null && sm.WorkType == WorkType.Script)
                .Select(sm => sm.UserId)
                .ToListAsync(ct);
            foreach (var id in writers) writerIds.Add(id);
        }

        foreach (var id in writerIds) recipients.Add(id);

        var title = $"Khoá Canon: {entry.Name}";
        var message = $"Mục '{entry.Name}' đã được xác nhận và khoá Canon.";

        foreach (var recipientId in recipients)
        {
            if (recipientId != actorUserId && recipientId != Guid.Empty)
            {
                db.Notifications.Add(Notification.Create(
                    recipientId,
                    NotificationType.BibleCanonLocked,
                    title,
                    message,
                    seriesId: seriesId,
                    bibleEntryId: entry.Id));
            }
        }
    }

    public static async Task NotifyProducerReworkWarningAsync(
        IPanelForgeDbContext db,
        Guid seriesId,
        BibleEntry entry,
        BibleEntryRevision revision,
        CancellationToken ct)
    {
        if (db.Notifications is null) return;
        var producerIds = await SeriesCapabilities.GetSeriesAndStudioProducerIdsAsync(db, seriesId, ct);
        var title = $"Cảnh báo vòng sửa Bible: {entry.Name}";
        var message = $"Mục '{entry.Name}' đã bước vào vòng sửa thứ {revision.ReworkRound}.";

        foreach (var producerId in producerIds)
        {
            if (producerId != Guid.Empty)
            {
                db.Notifications.Add(Notification.Create(
                    producerId,
                    NotificationType.ReworkLoopWarning,
                    title,
                    message,
                    seriesId: seriesId,
                    bibleEntryId: entry.Id));
            }
        }
    }
}
