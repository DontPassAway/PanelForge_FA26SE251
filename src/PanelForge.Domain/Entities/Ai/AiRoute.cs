using PanelForge.Domain.Enums;

namespace PanelForge.Domain.Entities.Ai;

/// <summary>
/// Tuyến AI của nền tảng (spec Q50): mọi Studio dùng cùng API chính, lỗi tạm thời thì chuyển sang API dự phòng.
/// Một dòng cho mỗi <see cref="AiCapability"/>.
/// </summary>
public sealed class AiRoute
{
    public AiCapability Capability { get; private set; }
    public Guid PrimaryCredentialId { get; private set; }
    public Guid? FallbackCredentialId { get; private set; }
    /// <summary>Admin tắt loại việc AI này cho mọi Studio mà vẫn giữ API đã chọn. Tắt thì gọi AI loại này trả AI_DISABLED.</summary>
    public bool IsEnabled { get; private set; } = true;
    public Guid? ChangedByUserId { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }
    /// <summary>xmin: hai Admin đổi tuyến cùng lúc thì người sau nhận 409.</summary>
    public uint RowVersion { get; private set; }

    private AiRoute() { }

    public static AiRoute Create(AiCapability capability, Guid primaryCredentialId, Guid? fallbackCredentialId,
        Guid? changedByUserId, DateTime utcNow)
    {
        if (!Enum.IsDefined(capability)) throw new ArgumentOutOfRangeException(nameof(capability));
        var route = new AiRoute { Capability = capability };
        route.Change(primaryCredentialId, fallbackCredentialId, changedByUserId, utcNow);
        return route;
    }

    public void Change(Guid primaryCredentialId, Guid? fallbackCredentialId, Guid? changedByUserId, DateTime utcNow)
    {
        if (primaryCredentialId == Guid.Empty) throw new ArgumentException("Cần API chính.", nameof(primaryCredentialId));
        if (fallbackCredentialId == primaryCredentialId)
            throw new ArgumentException("API dự phòng phải khác API chính.", nameof(fallbackCredentialId));
        (PrimaryCredentialId, FallbackCredentialId, ChangedByUserId, UpdatedAtUtc) =
            (primaryCredentialId, fallbackCredentialId == Guid.Empty ? null : fallbackCredentialId, changedByUserId, utcNow);
    }

    public void SetEnabled(bool enabled, Guid? changedByUserId, DateTime utcNow) =>
        (IsEnabled, ChangedByUserId, UpdatedAtUtc) = (enabled, changedByUserId, utcNow);

    public bool Uses(Guid credentialId) => PrimaryCredentialId == credentialId || FallbackCredentialId == credentialId;
}
