namespace PanelForge.Application.Features.StudioPlans.Common;

/// <summary>Tên hành động audit của gói Studio, dùng chung giữa lệnh mua và màn Admin đếm lượt.</summary>
public static class StudioPlanAudit
{
    public const string Purchased = "STUDIO_PLAN_PURCHASED";

    /// <summary>
    /// Lượt nhận gói mở Studio Miễn phí trước 2026-12-22 (OPS-43, ngừng cấp theo Q67). Không còn chỗ nào ghi mới,
    /// giữ để màn Admin đọc lịch sử. EntityId là id gói vì không có giao dịch Ví.
    /// </summary>
    public const string FreePlanClaimed = "STUDIO_PLAN_FREE_CLAIMED";
}
