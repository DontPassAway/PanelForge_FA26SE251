using System.Security.Cryptography;

namespace PanelForge.Application.Features.Assets.Common;

/// <summary>Luật thuần (không DB) cho upload artwork: hash, loại file, tên file (BR-04).</summary>
internal static class AssetRules
{
    /// <summary>Giới hạn một file artwork. Nội dung đọc hết vào bộ nhớ nên giữ nhỏ (ponytail: chuyển sang stream khi cần file lớn hơn).</summary>
    public const int MaxArtworkBytes = 25 * 1024 * 1024;

    public static string ComputeSha256(byte[] content) =>
        Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant();

    /// <summary>Chuẩn hoá hash client gửi về 64 hex thường; null nếu sai định dạng.</summary>
    public static string? NormalizeSha256(string? value)
    {
        var v = value?.Trim().ToLowerInvariant();
        return v is { Length: 64 } && v.All(Uri.IsHexDigit) ? v : null;
    }

    /// <summary>
    /// Nhận dạng PNG / JPEG / WebP theo byte đầu file; null nếu không phải. Không tin Content-Type của client:
    /// loại file do server quyết định.
    /// </summary>
    public static string? DetectImageContentType(byte[] c)
    {
        if (c.Length >= 8 && c[0] == 0x89 && c[1] == 0x50 && c[2] == 0x4E && c[3] == 0x47
            && c[4] == 0x0D && c[5] == 0x0A && c[6] == 0x1A && c[7] == 0x0A)
            return "image/png";

        if (c.Length >= 3 && c[0] == 0xFF && c[1] == 0xD8 && c[2] == 0xFF)
            return "image/jpeg";

        if (c.Length >= 12 && c[0] == 'R' && c[1] == 'I' && c[2] == 'F' && c[3] == 'F'
            && c[8] == 'W' && c[9] == 'E' && c[10] == 'B' && c[11] == 'P')
            return "image/webp";

        return null;
    }

    /// <summary>Trần số điểm ảnh khi giải nén (100 MP ≈ 400 MB RGBA), cùng mức với bộ tách khung.</summary>
    public const long MaxImagePixels = 100_000_000;

    public const string ImageTooLargeMessage = "Ảnh quá lớn (tối đa 100 megapixel).";

    /// <summary>
    /// Header khai kích thước không hợp lệ hoặc vượt <see cref="MaxImagePixels"/>: file vài MB vẫn có thể khai 40000×40000
    /// điểm ảnh và làm cạn RAM khi decode. Header không đọc được thì không chặn ở đây; mọi chỗ giải nén (SkiaDecodeGuard)
    /// vẫn kiểm lại kích thước trước khi decode.
    /// </summary>
    public static bool ExceedsPixelLimit(byte[] content) =>
        TryReadImageSize(content) is { } size
        && (size.Width <= 0 || size.Height <= 0 || (long)size.Width * size.Height > MaxImagePixels);

    /// <summary>Đọc rộng × cao từ header PNG / JPEG / WebP mà không giải nén; null nếu không đọc được.</summary>
    public static (int Width, int Height)? TryReadImageSize(byte[] c)
    {
        switch (DetectImageContentType(c))
        {
            case "image/png":
                // IHDR luôn là chunk đầu: rộng/cao big-endian ở byte 16..23.
                if (c.Length < 24 || c[12] != 'I' || c[13] != 'H' || c[14] != 'D' || c[15] != 'R') return null;
                return (ReadInt32BigEndian(c, 16), ReadInt32BigEndian(c, 20));
            case "image/jpeg":
                return ReadJpegSize(c);
            case "image/webp":
                return ReadWebpSize(c);
            default:
                return null;
        }
    }

    private static (int, int)? ReadJpegSize(byte[] c)
    {
        var i = 2;
        while (i + 3 < c.Length)
        {
            if (c[i] != 0xFF) return null;
            var marker = c[i + 1];
            if (marker == 0xFF) { i++; continue; }
            if (marker is 0xD8 or 0x01 or (>= 0xD0 and <= 0xD7)) { i += 2; continue; }
            var length = (c[i + 2] << 8) | c[i + 3];
            if (length < 2) return null;
            // SOF0..SOF15 trừ DHT (C4), JPG (C8), DAC (CC): cao ở +5, rộng ở +7.
            if (marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC)
            {
                if (i + 8 >= c.Length) return null;
                return ((c[i + 7] << 8) | c[i + 8], (c[i + 5] << 8) | c[i + 6]);
            }
            i += 2 + length;
        }
        return null;
    }

    private static (int, int)? ReadWebpSize(byte[] c)
    {
        if (c.Length < 30) return null;
        var chunk = System.Text.Encoding.ASCII.GetString(c, 12, 4);
        return chunk switch
        {
            "VP8 " => (((c[27] << 8) | c[26]) & 0x3FFF, ((c[29] << 8) | c[28]) & 0x3FFF),
            "VP8L" => (1 + (((c[22] & 0x3F) << 8) | c[21]),
                       1 + (((c[24] & 0x0F) << 10) | (c[23] << 2) | ((c[22] & 0xC0) >> 6))),
            "VP8X" => (1 + (c[24] | (c[25] << 8) | (c[26] << 16)), 1 + (c[27] | (c[28] << 8) | (c[29] << 16))),
            _ => null,
        };
    }

    private static int ReadInt32BigEndian(byte[] c, int offset) =>
        System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(c.AsSpan(offset, 4));

    /// <summary>Chỉ giữ phần tên file (bỏ đường dẫn, ký tự điều khiển), tối đa 255 ký tự; rỗng thì dùng "artwork".</summary>
    public static string SanitizeFileName(string? name)
    {
        var leaf = Path.GetFileName((name ?? string.Empty).Replace('\\', '/'));
        var clean = new string(leaf.Where(ch => !char.IsControl(ch)).ToArray()).Trim();
        if (clean.Length == 0) return "artwork";
        return clean.Length > 255 ? clean[..255] : clean;
    }
}
