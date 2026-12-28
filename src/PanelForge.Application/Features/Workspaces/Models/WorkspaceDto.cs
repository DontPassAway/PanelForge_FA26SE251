using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Workspaces.Models;

public record WorkspaceDto(
    Guid Id,
    string Name,
    Guid OwnerId,
    string OwnerName,
    string OwnerEmail,
    long StorageQuotaBytes,
    long UsedStorageBytes,
    DateTime CreatedAt,
    bool IsOwner,
    WorkspaceRole? CurrentUserRole,
    int MemberCount,
    int PendingTasks = 0,
    string? CoverUrl = null,
    string? Description = null,
    IReadOnlyList<WorkspaceMemberPreviewDto>? MemberPreviews = null,
    int PendingEditorReviews = 0,
    int SeriesCount = 0,
    IReadOnlyList<WorkspaceSeriesPreviewDto>? SeriesPreviews = null,
    /// <summary>Lần cập nhật gần nhất của series, chương hoặc việc trong Studio; null = chưa có hoạt động.</summary>
    DateTime? LastActivityAt = null,
    /// <summary>COL-01: Personal = không gian viết riêng (không ê-kíp, Gate 1, ảnh).</summary>
    WorkspaceKind Kind = WorkspaceKind.Studio,
    /// <summary>Plan 43 D4 (SWS-D18/D19): múi giờ IANA, giờ gửi bản tin (0..23), bỏ cuối tuần khi tính hạn.</summary>
    string TimeZone = StudioWorkspace.DefaultTimeZone,
    int DigestHour = StudioWorkspace.DefaultDigestHour,
    bool SkipWeekends = true
);

/// <summary>Series cập nhật gần đây nhất của Studio, để hiện ảnh bìa nhỏ trên thẻ Studio.</summary>
public sealed record WorkspaceSeriesPreviewDto(Guid Id, string Title, string? CoverUrl);
