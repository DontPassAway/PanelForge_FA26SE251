using PanelForge.Domain.Enums;

namespace PanelForge.Application.Common.Interfaces.Services;

public interface IWorkspaceAuthorizationService
{
    Task<bool> IsOwnerAsync(Guid userId, Guid workspaceId, CancellationToken cancellationToken = default);
    Task<bool> IsOwnerOrProducerAsync(Guid userId, Guid workspaceId, CancellationToken cancellationToken = default);
    Task<bool> HasWorkspaceRoleAsync(Guid userId, Guid workspaceId, WorkspaceRole[] allowedRoles, CancellationToken cancellationToken = default);
    Task<bool> IsMemberAsync(Guid userId, Guid workspaceId, CancellationToken cancellationToken = default);
    Task<WorkspaceRole?> GetMemberRoleAsync(Guid userId, Guid workspaceId, CancellationToken cancellationToken = default);

    /// <summary>Workspace chứa Series; null nếu Series không tồn tại.</summary>
    Task<Guid?> GetWorkspaceIdOfSeriesAsync(Guid seriesId, CancellationToken cancellationToken = default);

    /// <summary>Workspace chứa Chapter (qua Series); null nếu Chapter không tồn tại.</summary>
    Task<Guid?> GetWorkspaceIdOfChapterAsync(Guid chapterId, CancellationToken cancellationToken = default);

    /// <summary>Workspace chứa Page (qua Chapter, Series); null nếu Page không tồn tại.</summary>
    Task<Guid?> GetWorkspaceIdOfPageAsync(Guid pageId, CancellationToken cancellationToken = default);

    /// <summary>Workspace chứa Panel (qua Page, Chapter, Series); null nếu Panel không tồn tại.</summary>
    Task<Guid?> GetWorkspaceIdOfPanelAsync(Guid panelId, CancellationToken cancellationToken = default);

    /// <summary>Series chứa Chapter; null nếu Chapter không tồn tại.</summary>
    Task<Guid?> GetSeriesIdOfChapterAsync(Guid chapterId, CancellationToken cancellationToken = default);

    /// <summary>Series chứa Page (qua Chapter); null nếu Page không tồn tại.</summary>
    Task<Guid?> GetSeriesIdOfPageAsync(Guid pageId, CancellationToken cancellationToken = default);

    /// <summary>Series chứa Panel (qua Page, Chapter); null nếu Panel không tồn tại.</summary>
    Task<Guid?> GetSeriesIdOfPanelAsync(Guid panelId, CancellationToken cancellationToken = default);


    /// <summary>Kiểm tra xem người dùng có phải là thành viên của Series hay không (Workspace Owner / Producer luôn có quyền, thành viên Active khác của Studio cũng đọc được; quyền ghi theo khe việc, plan 41).</summary>
    Task<bool> IsSeriesMemberAsync(Guid userId, Guid seriesId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Quyền GHI theo vai cấp Series: Workspace Owner/Producer chỉ qua khi <paramref name="allowedRoles"/> có Producer (IMP-0.1);
    /// ngoài ra cần đang giữ việc khớp vai: khe mặc định còn hiệu lực hoặc việc còn mở (SWS-D12).
    /// </summary>
    Task<bool> HasSeriesRoleAsync(Guid userId, Guid seriesId, WorkspaceRole[] allowedRoles, CancellationToken cancellationToken = default);

    /// <summary>
    /// Quyền ĐỌC và góp ý theo vai cấp Series: như <see cref="HasSeriesRoleAsync"/> nhưng tính cả khe đã kết thúc,
    /// vì hết việc vẫn xem Series, lịch sử và góp ý được (SWS-D12).
    /// </summary>
    Task<bool> HasSeriesReadRoleAsync(Guid userId, Guid seriesId, WorkspaceRole[] allowedRoles, CancellationToken cancellationToken = default);
    Task<WorkspaceRole?> GetSeriesMemberRoleAsync(Guid userId, Guid seriesId, CancellationToken cancellationToken = default);

    /// <summary>Thành viên Active vai Publisher của Studio (spec Q44). Quyền phủ mọi Series của Studio.</summary>
    Task<bool> IsStudioPublisherAsync(Guid publisherUserId, Guid workspaceId, CancellationToken cancellationToken = default);

    /// <summary>Các Studio mà người dùng là Publisher (lọc hàng đợi phát hành, dashboard doanh thu).</summary>
    Task<IReadOnlyList<Guid>> GetPublisherWorkspaceIdsAsync(Guid publisherUserId, CancellationToken cancellationToken = default);
}
