using PanelForge.Application.Features.Workspaces.Commands.SetWorkspaceCover;
using PanelForge.Application.Features.Workspaces.Models;
using PanelForge.Domain.Entities.Identity;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Workspaces.Common;

internal static class WorkspaceMapper
{
    /// <summary>Owner luôn được coi là Producer của Studio mình tạo (BR-22); chủ không gian viết riêng là Writer (COL-01).</summary>
    public static WorkspaceRole? RoleOf(StudioWorkspace workspace, Guid userId)
        => workspace.OwnerId == userId && workspace.Kind == WorkspaceKind.Studio
            ? WorkspaceRole.Producer
            : workspace.Members.FirstOrDefault(m => m.UserId == userId && m.Status == WorkspaceMemberStatus.Active)?.Role;

    /// <summary>Yêu cầu workspace đã Include(Owner) và Include(Members).</summary>
    public static WorkspaceDto ToDto(
        StudioWorkspace workspace,
        Guid currentUserId,
        int memberCount,
        int pendingTasks = 0,
        IReadOnlyList<WorkspaceMemberPreviewDto>? memberPreviews = null,
        int pendingEditorReviews = 0,
        WorkspaceActivity? activity = null)
        => new(
            Id: workspace.Id,
            Name: workspace.Name,
            OwnerId: workspace.Owner.Id,
            OwnerName: workspace.Owner.FullName,
            OwnerEmail: workspace.Owner.Email,
            StorageQuotaBytes: workspace.StorageQuotaBytes,
            UsedStorageBytes: workspace.UsedStorageBytes,
            CreatedAt: workspace.CreatedAt,
            IsOwner: workspace.OwnerId == currentUserId,
            CurrentUserRole: RoleOf(workspace, currentUserId),
            MemberCount: memberCount,
            PendingTasks: pendingTasks,
            CoverUrl: SetWorkspaceCoverCommandHandler.CoverUrl(workspace.Id, workspace.CoverImageSha256),
            Description: null,
            MemberPreviews: memberPreviews,
            PendingEditorReviews: pendingEditorReviews,
            SeriesCount: activity?.SeriesCount ?? 0,
            SeriesPreviews: activity?.SeriesPreviews,
            LastActivityAt: activity?.LastActivityAt,
            Kind: workspace.Kind,
            TimeZone: workspace.TimeZone,
            DigestHour: workspace.DigestHour,
            SkipWeekends: workspace.SkipWeekends);

    /// <summary>Tóm tắt series và hoạt động gần nhất của một Studio cho danh sách Studio.</summary>
    public sealed record WorkspaceActivity(int SeriesCount, IReadOnlyList<WorkspaceSeriesPreviewDto> SeriesPreviews, DateTime? LastActivityAt);

    /// <param name="hideContact">
    /// Ẩn email và số điện thoại: người chỉ mới được mời chưa đồng ý chia sẻ liên hệ với studio,
    /// nên chỉ Producer (người mời) thấy.
    /// </param>
    public static WorkspaceMemberDto ToMemberDto(WorkspaceMember member, User user, Guid ownerId, bool hideContact = false)
        => new(
            UserId: user.Id,
            FullName: user.FullName,
            Email: hideContact ? string.Empty : user.Email,
            PhoneNumber: hideContact ? null : user.PhoneNumber,
            AvatarUrl: user.AvatarUrl,
            Role: member.Role,
            IsOwner: user.Id == ownerId,
            JoinedAt: member.JoinedAt,
            IsEmailConfirmed: user.IsEmailConfirmed,
            Status: member.Status);
}
