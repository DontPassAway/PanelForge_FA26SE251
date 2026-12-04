namespace PanelForge.Domain.Enums;

/// <summary>
/// Công cụ AI sinh ảnh Producer gắn cho một bước của pipeline (KE_HOACH_AI_SINH_ANH mục 4). Gắn theo cài đặt quy trình,
/// không đoán theo tên bước. Bước <see cref="None"/> chỉ có ảnh tham khảo.
/// </summary>
public enum AiImageTool
{
    None = 0,
    /// <summary>Tạo ảnh từ chữ: nháp bố cục ở bước đầu chuỗi vẽ (luật 3).</summary>
    TextToImage = 1,
    /// <summary>Lên nét: từ bản đã duyệt của bước trước (Pencil) ra nét sạch.</summary>
    LineArt = 2,
    /// <summary>Tô phẳng: từ bản đã duyệt của bước trước (Ink) ra lớp màu phẳng.</summary>
    FlatColor = 3
}
