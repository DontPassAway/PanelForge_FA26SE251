using PanelForge.Domain.Common;

namespace PanelForge.Domain.Entities.Workspaces;

/// <summary>
/// Quyền phát hành của một tài khoản Publisher (SystemRole.Publisher) trên một Studio (IMP-0.4, BC-11 chốt 2026-12-03).
/// Producer/Owner cấp và thu hồi; quyền phủ mọi Series của Studio. Thu hồi giữ lại dòng cũ (có thời điểm, người thu hồi),
/// cấp lại tạo dòng mới, nên lịch sử cấp quyền không bị ghi đè.
/// </summary>
public class StudioPublisherGrant : BaseEntity
{
    public Guid WorkspaceId { get; private set; }
    public Guid PublisherUserId { get; private set; }
    public Guid GrantedByUserId { get; private set; }
    public DateTime GrantedAt { get; private set; }
    public Guid? RevokedByUserId { get; private set; }
    public DateTime? RevokedAt { get; private set; }

    public bool IsActive => RevokedAt is null;

    public StudioWorkspace Workspace { get; private set; } = default!;

    private StudioPublisherGrant() { }

    public static StudioPublisherGrant Grant(Guid workspaceId, Guid publisherUserId, Guid grantedByUserId)
    {
        if (workspaceId == Guid.Empty) throw new ArgumentException("Thiếu Studio.", nameof(workspaceId));
        if (publisherUserId == Guid.Empty) throw new ArgumentException("Thiếu tài khoản Publisher.", nameof(publisherUserId));
        if (grantedByUserId == Guid.Empty) throw new ArgumentException("Thiếu người cấp quyền.", nameof(grantedByUserId));

        return new StudioPublisherGrant
        {
            WorkspaceId = workspaceId,
            PublisherUserId = publisherUserId,
            GrantedByUserId = grantedByUserId,
            GrantedAt = DateTime.UtcNow
        };
    }

    public void Revoke(Guid revokedByUserId)
    {
        if (revokedByUserId == Guid.Empty) throw new ArgumentException("Thiếu người thu hồi.", nameof(revokedByUserId));
        if (!IsActive) throw new InvalidOperationException("Quyền phát hành này đã bị thu hồi.");

        RevokedByUserId = revokedByUserId;
        RevokedAt = DateTime.UtcNow;
        UpdatedAt = RevokedAt;
    }
}
