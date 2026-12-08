namespace PanelForge.Domain.Enums;

/// <summary>Loại việc AI có tuyến riêng (plan 24, spec Q50). Mỗi loại một API chính và tối đa một API dự phòng.</summary>
public enum AiCapability
{
    Text = 1,
    Image = 2,
    Translation = 3
}
