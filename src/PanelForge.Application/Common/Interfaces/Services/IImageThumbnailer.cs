namespace PanelForge.Application.Common.Interfaces.Services;

/// <summary>
/// Thu nhỏ ảnh artwork để hiển thị dạng lưới/danh sách. Là port vì giải mã ảnh cần thư viện native (SkiaSharp) ở hạ tầng.
/// </summary>
public interface IImageThumbnailer
{
    /// <summary>Trả ảnh WebP có cạnh rộng tối đa <paramref name="maxWidth"/>; null nếu nội dung không giải mã được thành ảnh.</summary>
    byte[]? CreateWebp(Stream source, int maxWidth);

    /// <summary>
    /// Tỉ lệ điểm ảnh "có màu" (0..1; chênh lệch kênh màu lớn, bỏ qua giấy ngả vàng / nét ngả nâu) để biết ảnh phác chì / nét mực
    /// có bị AI tô màu không. Null nếu không giải mã được.
    /// </summary>
    double? ColorFraction(Stream source);
}
