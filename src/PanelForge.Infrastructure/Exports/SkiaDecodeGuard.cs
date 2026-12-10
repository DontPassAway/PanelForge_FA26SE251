using SkiaSharp;

namespace PanelForge.Infrastructure.Exports;

/// <summary>
/// Đọc kích thước từ header trước khi giải nén. Ảnh nén vài MB vẫn có thể khai hàng tỉ điểm ảnh; decode thẳng sẽ cạn RAM.
/// Áp cả cho ảnh đã lưu trước khi upload có kiểm kích thước.
/// </summary>
internal static class SkiaDecodeGuard
{
    public const long MaxPixels = 100_000_000;

    public static bool WithinLimit(byte[] bytes)
    {
        using var stream = new SKMemoryStream(bytes);
        using var codec = SKCodec.Create(stream);
        if (codec is null) return false;
        var info = codec.Info;
        return info.Width > 0 && info.Height > 0 && (long)info.Width * info.Height <= MaxPixels;
    }
}
