namespace PanelForge.Domain.Enums;

/// <summary>Loại gói Studio trong danh mục Admin (OPS-43, 2026-12-08).</summary>
public enum StudioPlanKind
{
    /// <summary>Gói mở Studio: lần mua đầu cấp quyền tạo Studio. Luôn có giá (Q67, 2026-12-22).</summary>
    OpenStudio = 1,

    /// <summary>Gói mua thêm token AI và dung lượng cho người đã có quyền tạo Studio. Không cấp quyền tạo Studio.</summary>
    TopUp = 2
}
