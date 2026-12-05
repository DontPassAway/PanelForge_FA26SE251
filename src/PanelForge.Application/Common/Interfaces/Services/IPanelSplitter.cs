using PanelForge.Domain.Enums;

namespace PanelForge.Application.Common.Interfaces.Services;

/// <summary>
/// Panel tìm được trên ảnh trang. Bbox = [x, y, width, height] theo pixel ảnh gốc; Order = thứ tự đọc (1-based).
/// Polygon = các đỉnh [x, y] (pixel ảnh gốc) của khung; 4 đỉnh vuông góc với khung chữ nhật, khác đi với khung cắt chéo.
/// </summary>
public sealed record SplitPanelDto(int Order, int[] Bbox, int[][]? Polygon = null);

/// <summary>Bong bóng thoại tìm được. PanelOrder trỏ tới <see cref="SplitPanelDto.Order"/>; Polygon = các điểm [x, y].</summary>
public sealed record SplitBubbleDto(int PanelOrder, int[] Bbox, int[][] Polygon);

public sealed record PanelSplitResult(int Width, int Height, IReadOnlyList<SplitPanelDto> Panels, IReadOnlyList<SplitBubbleDto> Bubbles);

/// <summary>Ảnh tải lên không giải mã được (rỗng, hỏng, không phải ảnh) — lỗi đầu vào, map 400.</summary>
public sealed class InvalidImageException(string message) : Exception(message);

/// <summary>
/// Gợi ý tách panel + bong bóng từ ảnh cả trang (OpenCV chạy trong tiến trình .NET).
/// Chỉ trả gợi ý, không lưu gì: người dùng xác nhận trước khi áp vào layout.
/// </summary>
public interface IPanelSplitter
{
    /// <exception cref="InvalidImageException">Ảnh không giải mã được.</exception>
    Task<PanelSplitResult> SplitAsync(
        Stream image,
        string fileName,
        ReadingDirection readingDirection,
        CancellationToken cancellationToken = default);

    /// <summary>Overload tương thích ngược cho caller chỉ truyền cờ rightToLeft.</summary>
    /// <exception cref="InvalidImageException">Ảnh không giải mã được.</exception>
    Task<PanelSplitResult> SplitAsync(
        Stream image,
        string fileName,
        bool rightToLeft,
        CancellationToken cancellationToken = default) =>
        SplitAsync(
            image,
            fileName,
            rightToLeft ? ReadingDirection.RightToLeft : ReadingDirection.LeftToRight,
            cancellationToken);
}
