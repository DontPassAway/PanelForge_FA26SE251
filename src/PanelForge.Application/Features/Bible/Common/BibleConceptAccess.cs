using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Domain.Entities.Bible;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Bible.Common;

internal static class BibleConceptAccess
{
    public static Task<bool> IsArtistAsync(IWorkspaceAuthorizationService auth, Guid userId, Guid seriesId, CancellationToken ct) =>
        auth.HasSeriesRoleAsync(userId, seriesId, [WorkspaceRole.Artist], ct);

    public static bool CanSubmit(BibleEntry entry, BibleEntryRevision? target, Guid userId) =>
        entry.AssignedArtistFor(target) is not { } assignee || assignee == userId;
}
