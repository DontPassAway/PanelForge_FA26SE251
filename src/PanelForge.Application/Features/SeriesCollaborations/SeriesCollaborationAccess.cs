using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Domain.Entities.Collaboration;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.SeriesCollaborations;

internal static class SeriesCollaborationAccess
{
    /// <summary>Studio (không phải không gian viết riêng) mà người này là chủ hoặc Producer đang hoạt động.</summary>
    public static IQueryable<Guid> ProducerStudioIds(IPanelForgeDbContext db, Guid userId) =>
        db.StudioWorkspaces
            .Where(w => w.Kind == WorkspaceKind.Studio
                        && (w.OwnerId == userId || w.Members.Any(m => m.UserId == userId && !m.IsDeleted
                            && m.Role == WorkspaceRole.Producer && m.Status == WorkspaceMemberStatus.Active)))
            .Select(w => w.Id);

    public static Task<bool> IsProducerOfAsync(IPanelForgeDbContext db, Guid userId, Guid studioWorkspaceId, CancellationToken ct) =>
        ProducerStudioIds(db, userId).AnyAsync(id => id == studioWorkspaceId, ct);

    public static async Task<IReadOnlyList<SeriesCollaborationDto>> ToDtosAsync(
        IPanelForgeDbContext db, IReadOnlyList<SeriesCollaboration> items, CancellationToken ct)
    {
        var seriesIds = items.Select(c => c.SourceSeriesId).Distinct().ToList();
        var studioIds = items.Select(c => c.StudioWorkspaceId).Distinct().ToList();
        var userIds = items.Select(c => c.ProposedByUserId).Distinct().ToList();
        var chapterIds = items.SelectMany(c => c.Samples).Select(s => s.ChapterId).Distinct().ToList();

        var series = await db.Series.AsNoTracking().Where(s => seriesIds.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.Title, ct);
        var studios = await db.StudioWorkspaces.AsNoTracking().Where(w => studioIds.Contains(w.Id)).ToDictionaryAsync(w => w.Id, w => w.Name, ct);
        var users = await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        var chapters = await db.Chapters.AsNoTracking().Where(c => chapterIds.Contains(c.Id))
            .ToDictionaryAsync(c => c.Id, c => new { c.ChapterNumber, c.Title }, ct);

        return items.Select(c => new SeriesCollaborationDto(
                c.Id, c.SourceSeriesId, series.GetValueOrDefault(c.SourceSeriesId) ?? string.Empty,
                c.StudioWorkspaceId, studios.GetValueOrDefault(c.StudioWorkspaceId) ?? string.Empty,
                c.ProposedByUserId, users.GetValueOrDefault(c.ProposedByUserId) ?? string.Empty,
                c.Status, c.Message, c.TermsAcceptedAt, c.DeclineReason, c.CreatedAt, c.RespondedAt,
                c.Samples
                    .Select(s => chapters.TryGetValue(s.ChapterId, out var ch)
                        ? new SeriesCollaborationSampleDto(s.ChapterId, ch.ChapterNumber, ch.Title, s.ScriptVersionId)
                        : new SeriesCollaborationSampleDto(s.ChapterId, 0, null, s.ScriptVersionId))
                    .OrderBy(s => s.ChapterNumber)
                    .ToList(),
                c.StudioSeriesId))
            .ToList();
    }
}
