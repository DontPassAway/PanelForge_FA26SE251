using FluentAssertions;
using PanelForge.Application.Features.Assets.Common;
using PanelForge.Infrastructure.Exports;
using SkiaSharp;

namespace PanelForge.UnitTests.Application.Assets;

public class ImagePixelLimitTests
{
    private static byte[] Encode(int width, int height, SKEncodedImageFormat format, int quality = 90)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(SKColors.White);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(format, quality);
        return data.ToArray();
    }

    /// <summary>Header PNG khai kích thước tuỳ ý; phần dữ liệu ảnh không cần có vì chỉ đọc header.</summary>
    private static byte[] PngHeader(int width, int height)
    {
        var bytes = new byte[33];
        new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R' }
            .CopyTo(bytes, 0);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(16), width);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(20), height);
        bytes[24] = 8; bytes[25] = 6;
        return bytes;
    }

    [Theory]
    [InlineData(SKEncodedImageFormat.Png)]
    [InlineData(SKEncodedImageFormat.Jpeg)]
    [InlineData(SKEncodedImageFormat.Webp)]
    public void TryReadImageSize_ReadsRealEncodedImages(SKEncodedImageFormat format)
    {
        var bytes = Encode(321, 123, format);

        AssetRules.TryReadImageSize(bytes).Should().Be((321, 123));
        AssetRules.ExceedsPixelLimit(bytes).Should().BeFalse();
    }

    [Fact]
    public void TryReadImageSize_ReadsLosslessWebp()
    {
        var bytes = Encode(77, 55, SKEncodedImageFormat.Webp, quality: 100);

        AssetRules.TryReadImageSize(bytes).Should().Be((77, 55));
    }

    [Fact]
    public void ExceedsPixelLimit_RejectsDecompressionBombHeader()
    {
        AssetRules.ExceedsPixelLimit(PngHeader(40_000, 40_000)).Should().BeTrue();
    }

    [Fact]
    public void ExceedsPixelLimit_RejectsNegativeSize_AndLeavesUnreadableHeaderToDecodeGuard()
    {
        AssetRules.ExceedsPixelLimit(PngHeader(-1, 10)).Should().BeTrue();
        AssetRules.ExceedsPixelLimit([0xFF, 0xD8, 0xFF, 0x00]).Should().BeFalse();
        SkiaDecodeGuard.WithinLimit([0xFF, 0xD8, 0xFF, 0x00]).Should().BeFalse();
    }

    [Fact]
    public void ThumbnailerReturnsNullForBombWithoutDecoding()
    {
        var bomb = Encode(1, 1, SKEncodedImageFormat.Png);
        // Ghi đè IHDR của một PNG thật để khai 40000×40000.
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(bomb.AsSpan(16), 40_000);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(bomb.AsSpan(20), 40_000);

        SkiaDecodeGuard.WithinLimit(bomb).Should().BeFalse();
        new SkiaImageThumbnailer().CreateWebp(new MemoryStream(bomb), 256).Should().BeNull();
        new SkiaImageThumbnailer().CreateWebp(new MemoryStream(Encode(400, 300, SKEncodedImageFormat.Png)), 256)
            .Should().NotBeNull();
    }
}
