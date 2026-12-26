using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.SeriesWork.Common;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Story;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Story.Common;

internal static class StoryHistory
{
    public static async Task<StoryRevision> RecordAsync(IPanelForgeDbContext db, IWorkspaceAuthorizationService auth,
        Guid series, Guid actor, object target, CancellationToken ct, bool deleted = false,
        IEnumerable<Guid>? links = null, string? reason = null, Guid? revert = null)
    {
        (StoryTargetType type, Guid id, object state) = target switch
        {
            StoryArc a => (StoryTargetType.Arc, a.Id, (object)new { a.Title, a.Goal, a.Order, a.Status, a.ReopenReason }),
            StoryFact f => (StoryTargetType.Fact, f.Id, FactSnapshot(f, deleted)),
            ChapterSummary s => (StoryTargetType.Summary, s.ChapterId, (object)s),
            Chapter c => (StoryTargetType.Chapter, c.Id, (object)new { c.InStoryOrder, c.StoryTimeLabel,
                ArcIds = links ?? await db.StoryArcChapters.Where(l => l.ChapterId == c.Id).Select(l => l.StoryArcId).ToListAsync(ct) }),
            PlotThread t => (StoryTargetType.Thread, t.Id, (object)new { t.Title, t.Kind, t.Status, t.PlannedPayoffChapter,
                t.ResolvedByBeatId, t.OpenedInChapterId, t.ResolvedInChapterId, t.AbandonReason, t.ReopenReason,
                t.OwnerUserId, t.Beats, EntryIds = links ?? await db.PlotThreadEntryLinks.Where(l => l.ThreadId == t.Id).Select(l => l.BibleEntryId).ToListAsync(ct) }),
            _ => throw new ArgumentException("Unknown story target.")
        };
        var json = JsonSerializer.Serialize(state);
        var revision = Append(db, series, type, id, json, actor, reason, revert);
        if (!await StoryAccess.IsSeriesWriterAsync(auth, actor, series, ct))
        {
            var previous = await db.StoryRevisions.Where(r => r.SeriesId == series && r.TargetType == type && r.TargetId == id)
                .OrderByDescending(r => r.ChangedAt).Select(r => r.SnapshotJson).FirstOrDefaultAsync(ct);
            var before = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(previous ?? "{}")!;
            var after = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!;
            var changes = after.Where(p => !before.TryGetValue(p.Key, out var old) || !JsonElement.DeepEquals(old, p.Value))
                .Take(4).Select(p => $"{p.Key}: {Short(before.GetValueOrDefault(p.Key))} → {Short(p.Value)}");
            await NotifyAsync(db, series, actor, type, id, NotificationType.StoryEdited, string.Join(", ", changes), ct);
        }
        return revision;
    }

    private static object FactSnapshot(StoryFact f, bool deleted) =>
        new { f.SubjectEntryId, f.Predicate, f.ObjectEntryId,
                f.Value, f.FromChapter, f.ToChapter, f.Source, f.CreatedBy, f.RowVersion, deleted };

    internal static StoryRevision RecordImportedFact(IPanelForgeDbContext db, StoryFact fact) =>
        Append(db, fact.SeriesId, StoryTargetType.Fact, fact.Id, JsonSerializer.Serialize(FactSnapshot(fact, false)),
            fact.CreatedBy, "Backfill", null);

    private static StoryRevision Append(IPanelForgeDbContext db, Guid series, StoryTargetType type, Guid id,
        string snapshot, Guid actor, string? reason, Guid? revert)
    {
        var revision = new StoryRevision(series, type, id, snapshot, actor, reason, revert);
        db.StoryRevisions.Add(revision);
        return revision;
    }

    private static string Short(JsonElement value)
    {
        var text = value.ToString();
        return text.Length <= 32 ? text : text[..31] + "…";
    }

    internal static async Task NotifyAsync(IPanelForgeDbContext db, Guid series, Guid actor, StoryTargetType type,
        Guid id, NotificationType kind, string summary, CancellationToken ct)
    {
        var ws = await db.Series.Where(s => s.Id == series).Select(s => s.WorkspaceId).SingleAsync(ct);
        var name = await db.Users.Where(u => u.Id == actor).Select(u => u.FullName).SingleOrDefaultAsync(ct) ?? "?";
        var target = type switch
        {
            StoryTargetType.Arc => "arc",
            StoryTargetType.Thread => "tuyến truyện",
            StoryTargetType.Fact => "dữ kiện nhân vật",
            StoryTargetType.Summary => "tóm tắt chương",
            _ => "chương",
        };
        // ponytail: groups per kind + target type per minute (Title is the group key), not per target id.
        var title = kind == NotificationType.StoryCommentAdded ? $"Góp ý mới về {target}" : $"Cốt truyện: {target} được sửa";
        var message = $"{name}: {summary}";
        var since = DateTime.UtcNow.AddMinutes(-1);
        foreach (var writer in await SeriesCapabilities.UserIdsWithRoleAsync(db, ws, series, WorkspaceRole.Writer, ct))
        {
            if (writer == actor) continue;
            var group = await db.Notifications.Where(n => n.SeriesId == series && n.UserId == writer &&
                n.Type == kind && n.Title == title && n.ReadAt == null && n.CreatedAt > since)
                .OrderByDescending(n => n.CreatedAt).FirstOrDefaultAsync(ct);
            if (group == null) db.Notifications.Add(Notification.Create(writer, kind, title, message, seriesId: series));
            else group.Refresh(title, message, DateTime.UtcNow);
        }
    }
}
