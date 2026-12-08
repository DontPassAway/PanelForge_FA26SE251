namespace PanelForge.Application.Features.StudioPlans.Common;

/// <summary>Tên hành động audit của gói Studio, dùng chung giữa lệnh mua và màn Admin đếm lượt.</summary>
public static class StudioPlanAudit
{
    public const string Purchased = "STUDIO_PLAN_PURCHASED";

    /// <summary>Nhận gói mở Studio Miễn phí (OPS-43). EntityId là id gói vì không có giao dịch Ví.</summary>
    public const string FreePlanClaimed = "STUDIO_PLAN_FREE_CLAIMED";
}
