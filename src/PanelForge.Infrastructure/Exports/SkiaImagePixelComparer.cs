using System.Buffers.Binary;
using System.Security.Cryptography;
using PanelForge.Application.Features.AiImages.Common;
using SkiaSharp;

namespace PanelForge.Infrastructure.Exports;

/// <summary>
/// Kết luận đối chiếu ảnh tải lên với ảnh nháp AI đã tải (TASK-455).
/// Chỉ kết luận tương đương hay khác; không dùng tỉ lệ phần trăm điểm ảnh để suy ra tác giả.
/// </summary>
public enum ArtworkAiComparisonVerdict
{
    /// <summary>Tương đương ảnh AI: trùng SHA-256 byte (kể cả sau khi gỡ nhãn XMP của PanelForge) hoặc trùng toàn bộ điểm ảnh sau khi giải mã.</summary>
    AiEquivalent,
    /// <summary>Khác: khác kích thước sau chuẩn hoá hướng hoặc khác mã băm điểm ảnh.</summary>
    Different,
    /// <summary>Không đối chiếu được: ảnh hỏng, không hỗ trợ hoặc vượt giới hạn kích thước an toàn (không chặn upload).</summary>
    Unverifiable
}

public static class ArtworkAiComparisonReason
{
    public const string ByteSha256Match = "ByteSha256Match";
    public const string PixelHashMatch = "PixelHashMatch";
    public const string DifferentDimensions = "DifferentDimensions";
    public const string PixelHashMismatch = "PixelHashMismatch";
    public const string UnreadableOrOversized = "UnreadableOrOversized";
}

public sealed record ArtworkAiComparisonResult(
    ArtworkAiComparisonVerdict Verdict,
    string Reason,
    string? UploadedPixelSha256 = null,
    string? DraftPixelSha256 = null);

/// <summary>
/// Bộ so sánh thuần cho mục (3) TASK-455: so SHA-256 byte gốc (và bản gỡ nhãn XMP của PanelForge) trước; nếu khác,
/// chỉ giải mã so mã băm điểm ảnh chuẩn hoá (hướng EXIF, sRGB, RGBA8888 Premul) khi kích thước trùng nhau.
/// Kiểm trần điểm ảnh từ header trước khi giải mã để chặn bom giải nén / OOM, và nuốt an toàn ảnh hỏng để không làm lỗi upload.
/// </summary>
public static class SkiaImagePixelComparer
{
    /// <summary>Trần mặc định 25 MP (~100 MB RGBA cho một ảnh giải mã tuần tự), không vượt <see cref="SkiaDecodeGuard.MaxPixels"/>.</summary>
    public const long DefaultMaxPixels = 25_000_000;

    public static ArtworkAiComparisonResult Compare(byte[]? uploadedBytes, byte[]? draftBytes, long maxPixels = DefaultMaxPixels)
    {
        if (uploadedBytes is null || uploadedBytes.Length == 0 || draftBytes is null || draftBytes.Length == 0)
            return new(ArtworkAiComparisonVerdict.Unverifiable, ArtworkAiComparisonReason.UnreadableOrOversized);

        // 1. So SHA-256 byte trước (gồm cả bản gỡ nhãn XMP riêng của PanelForge), không giải mã ảnh nếu đã khớp
        var uploadedHash = ComputeSha256(uploadedBytes);
        var draftHash = ComputeSha256(draftBytes);
        if (uploadedHash == draftHash)
            return new(ArtworkAiComparisonVerdict.AiEquivalent, ArtworkAiComparisonReason.ByteSha256Match);

        var uploadedUnlabeled = AiContentLabel.Strip(uploadedBytes);
        var uploadedUnlabeledHash = uploadedUnlabeled.Length == uploadedBytes.Length
            ? uploadedHash
            : ComputeSha256(uploadedUnlabeled);
        var draftUnlabeled = AiContentLabel.Strip(draftBytes);
        var draftUnlabeledHash = draftUnlabeled.Length == draftBytes.Length
            ? draftHash
            : ComputeSha256(draftUnlabeled);
        if (uploadedUnlabeledHash == draftUnlabeledHash
            || uploadedUnlabeledHash == draftHash
            || uploadedHash == draftUnlabeledHash)
            return new(ArtworkAiComparisonVerdict.AiEquivalent, ArtworkAiComparisonReason.ByteSha256Match);

        // 2. Đọc header kiểm giới hạn kích thước (chặn bom giải nén) và so kích thước trước khi giải mã điểm ảnh
        var limit = Math.Clamp(maxPixels, 1, SkiaDecodeGuard.MaxPixels);
        if (TryReadSafeSize(uploadedBytes, limit) is not { } uploadedSize
            || TryReadSafeSize(draftBytes, limit) is not { } draftSize)
            return new(ArtworkAiComparisonVerdict.Unverifiable, ArtworkAiComparisonReason.UnreadableOrOversized);

        if (uploadedSize != draftSize)
            return new(ArtworkAiComparisonVerdict.Different, ArtworkAiComparisonReason.DifferentDimensions);

        // 3. Giải mã tuần tự từng ảnh một để giữ đỉnh RAM thấp; ảnh hỏng trả Unverifiable thay vì ném ngoại lệ
        var uploadedPixelHash = TryComputePixelSha256(uploadedBytes, limit);
        if (uploadedPixelHash is null)
            return new(ArtworkAiComparisonVerdict.Unverifiable, ArtworkAiComparisonReason.UnreadableOrOversized);

        var draftPixelHash = TryComputePixelSha256(draftBytes, limit);
        if (draftPixelHash is null)
            return new(ArtworkAiComparisonVerdict.Unverifiable, ArtworkAiComparisonReason.UnreadableOrOversized);

        return uploadedPixelHash == draftPixelHash
            ? new(ArtworkAiComparisonVerdict.AiEquivalent, ArtworkAiComparisonReason.PixelHashMatch, uploadedPixelHash, draftPixelHash)
            : new(ArtworkAiComparisonVerdict.Different, ArtworkAiComparisonReason.PixelHashMismatch, uploadedPixelHash, draftPixelHash);
    }

    /// <summary>Tính SHA-256 điểm ảnh chuẩn hoá của một ảnh; null nếu ảnh hỏng hoặc vượt trần kích thước.</summary>
    public static string? TryComputePixelSha256(byte[]? bytes, long maxPixels = DefaultMaxPixels)
    {
        if (bytes is null || bytes.Length == 0) return null;
        var limit = Math.Clamp(maxPixels, 1, SkiaDecodeGuard.MaxPixels);
        try
        {
            using var stream = new SKMemoryStream(bytes);
            using var codec = SKCodec.Create(stream);
            if (codec is null) return null;

            var rawInfo = codec.Info;
            if (rawInfo.Width <= 0 || rawInfo.Height <= 0 || (long)rawInfo.Width * rawInfo.Height > limit)
                return null;

            using var srgb = SKColorSpace.CreateSrgb();
            var decodeInfo = new SKImageInfo(rawInfo.Width, rawInfo.Height, SKColorType.Rgba8888, SKAlphaType.Premul, srgb);
            using var decoded = new SKBitmap(decodeInfo);
            if (codec.GetPixels(decoded.Info, decoded.GetPixels()) != SKCodecResult.Success)
                return null;

            if (codec.EncodedOrigin == SKEncodedOrigin.TopLeft)
                return HashBitmapPixels(decoded);

            using var oriented = ApplyOrigin(decoded, codec.EncodedOrigin, srgb);
            return HashBitmapPixels(oriented);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or OverflowException)
        {
            return null;
        }
    }

    private static (int Width, int Height)? TryReadSafeSize(byte[] bytes, long limit)
    {
        try
        {
            using var stream = new SKMemoryStream(bytes);
            using var codec = SKCodec.Create(stream);
            if (codec is null) return null;

            var info = codec.Info;
            if (info.Width <= 0 || info.Height <= 0 || (long)info.Width * info.Height > limit)
                return null;

            return SwapsDimensions(codec.EncodedOrigin)
                ? (info.Height, info.Width)
                : (info.Width, info.Height);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or OverflowException)
        {
            return null;
        }
    }

    private static bool SwapsDimensions(SKEncodedOrigin origin) => origin is
        SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;

    private static SKBitmap ApplyOrigin(SKBitmap raw, SKEncodedOrigin origin, SKColorSpace srgb)
    {
        var swaps = SwapsDimensions(origin);
        var width = swaps ? raw.Height : raw.Width;
        var height = swaps ? raw.Width : raw.Height;
        var oriented = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul, srgb));
        using var canvas = new SKCanvas(oriented);
        switch (origin)
        {
            case SKEncodedOrigin.TopRight:
                canvas.Translate(raw.Width, 0);
                canvas.Scale(-1, 1);
                break;
            case SKEncodedOrigin.BottomRight:
                canvas.Translate(raw.Width, raw.Height);
                canvas.RotateDegrees(180);
                break;
            case SKEncodedOrigin.BottomLeft:
                canvas.Translate(0, raw.Height);
                canvas.Scale(1, -1);
                break;
            case SKEncodedOrigin.LeftTop:
                canvas.RotateDegrees(90);
                canvas.Scale(1, -1);
                break;
            case SKEncodedOrigin.RightTop:
                canvas.Translate(raw.Height, 0);
                canvas.RotateDegrees(90);
                break;
            case SKEncodedOrigin.RightBottom:
                canvas.Translate(raw.Height, raw.Width);
                canvas.RotateDegrees(-90);
                canvas.Scale(1, -1);
                break;
            case SKEncodedOrigin.LeftBottom:
                canvas.Translate(0, raw.Width);
                canvas.RotateDegrees(-90);
                break;
        }
        canvas.DrawBitmap(raw, 0, 0);
        return oriented;
    }

    private static string HashBitmapPixels(SKBitmap bitmap)
    {
        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> dims = stackalloc byte[8];
        BinaryPrimitives.WriteInt32LittleEndian(dims[..4], bitmap.Width);
        BinaryPrimitives.WriteInt32LittleEndian(dims[4..], bitmap.Height);
        hasher.AppendData(dims);

        var span = bitmap.GetPixelSpan();
        var rowBytes = bitmap.RowBytes;
        var rowWidthBytes = bitmap.Width * 4;
        for (var y = 0; y < bitmap.Height; y++)
            hasher.AppendData(span.Slice(y * rowBytes, rowWidthBytes));

        return Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant();
    }

    private static string ComputeSha256(byte[] bytes) =>
        Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
}
