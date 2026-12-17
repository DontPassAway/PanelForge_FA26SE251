using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.SeriesCollaborations;
using PanelForge.Domain.Enums;
using DomainSeries = PanelForge.Domain.Entities.Content.Series;

namespace PanelForge.Application.Features.Series.Common;

internal enum SeriesEditLevel { None, Basics, Full }

/// <summary>
/// COL-16: Producer sửa mọi thứ. Writer chỉ sửa tên, giới thiệu, ảnh khi là chủ không gian viết riêng chứa Series, hoặc là
/// nguyên tác của Series CoProduced. Endpoint đã chặn người không phải Producer/Writer của Series.
/// </summary>
internal static class SeriesEditAccess
{
    public static async Task<SeriesEditLevel> LevelAsync(IPanelForgeDbContext db, DomainSeries series, Guid userId, CancellationToken ct)
    {
        if (await SeriesCollaborationAccess.IsProducerOfAsync(db, userId, series.WorkspaceId, ct)) return SeriesEditLevel.Full;
        if (series.OwnershipMode == SeriesOwnershipMode.CoProduced && series.OriginAuthorUserId == userId) return SeriesEditLevel.Basics;
        return await db.StudioWorkspaces.AnyAsync(w => w.Id == series.WorkspaceId && w.Kind == WorkspaceKind.Personal && w.OwnerId == userId, ct)
            ? SeriesEditLevel.Basics
            : SeriesEditLevel.None;
    }
}
