using System.IO.Compression;
using System.Text;
using PanelForge.Application.Features.AiImages.Common;
using SkiaSharp;
using Xunit;
using static System.Buffers.Binary.BinaryPrimitives;

namespace PanelForge.UnitTests.Ai;

public sealed class PageImageMetadataTests
{
    private static readonly byte[] Private = "Artist=Minh;GPS=13.7,100.5"u8.ToArray();
    private static readonly byte[] Jfif = [.. "JFIF\0"u8, 1, 2, 1, 1, 44, 1, 44, 0, 0];
    private static readonly byte[] Dpi = [0, 0, 46, 35, 0, 0, 46, 35, 1];

    private static byte[] Png(string type, byte[] body)
    {
        using var output = new MemoryStream();
        AiContentLabel.WritePngChunk(output, [.. Encoding.ASCII.GetBytes(type), .. body]);
        return output.ToArray();
    }

    private static byte[] Segment(byte marker, byte[] body) =>
        [255, marker, (byte)((body.Length + 2) >> 8), (byte)(body.Length + 2), .. body];

    private static byte[] Chunk(string type, byte[] body)
    {
        var chunk = new byte[8 + body.Length + (body.Length & 1)];
        Encoding.ASCII.GetBytes(type).CopyTo(chunk, 0);
        WriteInt32LittleEndian(chunk.AsSpan(4), body.Length);
        body.CopyTo(chunk, 8);
        return chunk;
    }

    private static byte[] Riff(byte[] chunks)
    {
        byte[] result = [.. "RIFF"u8, 0, 0, 0, 0, .. "WEBP"u8, .. chunks];
        WriteInt32LittleEndian(result.AsSpan(4), result.Length - 8);
        return result;
    }

    private static byte[] Exif(bool little, byte orientation) => little
        ? [73, 73, 42, 0, 8, 0, 0, 0, 1, 0, 18, 1, 3, 0, 1, 0, 0, 0, orientation, 0, 0, 0, 0, 0, 0, 0]
        : [77, 77, 0, 42, 0, 0, 0, 8, 0, 1, 1, 18, 0, 3, 0, 0, 0, 1, 0, orientation, 0, 0, 0, 0, 0, 0];

    private static byte[] Encode(SKEncodedImageFormat format, SKColorSpace? colorSpace = null)
    {
        using var bitmap = new SKBitmap(new SKImageInfo(8, 8, SKColorType.Rgba8888, SKAlphaType.Opaque, colorSpace));
        bitmap.Erase(SKColors.CornflowerBlue);
        bitmap.SetPixel(1, 2, SKColors.Red);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(format, 90);
        return data.ToArray();
    }

    private static byte[] Compress(byte[] data)
    {
        using var ms = new MemoryStream();
        using (var z = new ZLibStream(ms, CompressionMode.Compress)) z.Write(data);
        return ms.ToArray();
    }

    // Lấy profile do Skia ghi cho ảnh RGB tuyến tính, dùng chung cho ba định dạng.
    private static byte[] CreateProfile()
    {
        using var space = SKColorSpace.CreateSrgbLinear();
        var jpeg = Encode(SKEncodedImageFormat.Jpeg, space);
        var offset = jpeg.AsSpan().IndexOf("ICC_PROFILE\0"u8);
        if (offset < 4) return "ICC sample"u8.ToArray();
        var size = ReadUInt16BigEndian(jpeg.AsSpan(offset - 2)) - 16;
        return jpeg.AsSpan(offset + 14, size).ToArray();
    }

    private static readonly byte[] Profile = CreateProfile();

    internal static byte[] Sample(SKEncodedImageFormat format, bool little, byte orientation, bool clean)
    {
        var bytes = Encode(format);
        byte[] exif = clean ? Exif(true, orientation) : [.. Exif(little, orientation), .. Private];
        var keepExif = !clean || orientation != 1;
        byte[] tail = clean ? [] : Private;
        switch (format)
        {
            case SKEncodedImageFormat.Png:
                return [.. bytes[..33], .. Png("iCCP", [.. "RGB\0\0"u8, .. Compress(Profile)]), .. Png("pHYs", Dpi),
                    .. keepExif ? Png("eXIf", exif) : Array.Empty<byte>(),
                    .. clean ? [] : Png("tEXt", Private), .. clean ? [] : Png("zTXt", Compress(Private)),
                    .. clean ? [] : Png("iTXt", Private), .. clean ? [] : Png("aaAa", Private),
                    .. bytes[33..], .. tail];
            case SKEncodedImageFormat.Jpeg:
                var start = bytes.AsSpan(6).StartsWith("JFIF"u8) ? 4 + ReadUInt16BigEndian(bytes.AsSpan(4)) : 2;
                return [255, 216, .. Segment(0xe0, Jfif),
                    .. keepExif ? Segment(0xe1, [.. "Exif\0\0"u8, .. exif]) : Array.Empty<byte>(),
                    .. Segment(0xe2, [.. "ICC_PROFILE\0"u8, 1, 1, .. Profile]),
                    .. clean ? [] : Segment(0xe0, [.. "JFXX\0"u8, .. Private]),
                    .. clean ? [] : Segment(0xe2, [.. "MPF\0"u8, .. Private]),
                    .. clean ? [] : Segment(0xed, Private), .. bytes[start..], .. tail];
            default:
                var startVp8 = bytes.AsSpan(12).StartsWith("VP8X"u8) ? 30 : 12;
                return [.. Riff([.. Chunk("VP8X", [(byte)(0x20 | (keepExif ? 8 : 0) | (clean ? 0 : 4)), 0, 0, 0, 7, 0, 0, 7, 0, 0]),
                    .. Chunk("ICCP", Profile), .. bytes[startVp8..],
                    .. keepExif ? Chunk("EXIF", exif) : Array.Empty<byte>(),
                    .. clean ? [] : Chunk("XMP ", Private), .. clean ? [] : Chunk("JUNK", [1, .. Private])]), .. tail];
        }
    }

    private static void SamePixels(byte[] original, byte[] clean)
    {
        using var a = SKBitmap.Decode(original);
        using var b = SKBitmap.Decode(clean);
        Assert.NotNull(a);
        Assert.NotNull(b);
        Assert.Equal(a.Pixels, b.Pixels);
    }

    [Theory]
    [InlineData(SKEncodedImageFormat.Png)]
    [InlineData(SKEncodedImageFormat.Jpeg)]
    [InlineData(SKEncodedImageFormat.Webp)]
    public void KeepsPixelsColorDensityAndOnlyNonDefaultOrientation(SKEncodedImageFormat format)
    {
        foreach (var little in new[] { false, true })
        foreach (byte orientation in new byte[] { 1, 6 })
        {
            var input = Sample(format, little, orientation, false);
            var clean = PageImageMetadata.Strip(input);
            Assert.Equal(Sample(format, little, orientation, true), clean);
            Assert.Equal(-1, clean.AsSpan().IndexOf("Artist="u8));
            Assert.Equal(-1, clean.AsSpan().IndexOf("GPS="u8));
            SamePixels(input, clean);
        }
    }

    [Fact]
    public void KeepsAnimationAndCriticalChunks()
    {
        byte[] header = Encode(SKEncodedImageFormat.Png)[..33];
        byte[] chunks = [.. Png("acTL", [1]), .. Png("fcTL", [2]), .. Png("fdAT", [3]), .. Png("ABCD", [4])];
        Assert.Equal(header.Concat(chunks).ToArray(), PageImageMetadata.Strip([.. header, .. Png("tIME", Private), .. chunks]));

        var vp8x = Chunk("VP8X", [2, .. new byte[9]]);
        var anim = Chunk("ANIM", new byte[6]);
        byte[] frame = [.. new byte[16], .. Chunk("ALPH", [1]), .. Chunk("VP8 ", [2])];
        var input = Riff([.. vp8x, .. anim, .. Chunk("ANMF", [.. frame, .. Chunk("JUNK", Private)])]);
        Assert.Equal(Riff([.. vp8x, .. anim, .. Chunk("ANMF", frame)]), PageImageMetadata.Strip(input));
    }

    [Fact]
    public void ProgressiveJpeg_FiltersBetweenDcAndAcScans()
    {
        // Một block xám, bảng Huffman một mã 0 cho DC=0 và AC=EOB.
        byte[] counts = [1, .. new byte[15], 0];
        byte[] first = [255, 216, .. Segment(0xee, [.. "Adobe"u8, 0, 100, 0, 0, 0, 0, 0]),
            .. Segment(0xdb, [0, .. Enumerable.Repeat((byte)1, 64)]),
            .. Segment(0xc2, [8, 0, 8, 0, 8, 1, 1, 17, 0]),
            .. Segment(0xc4, [0, .. counts, 16, .. counts]),
            .. Segment(0xda, [1, 1, 0, 0, 0, 0]), 127];
        byte[] last = [.. Segment(0xda, [1, 1, 0, 1, 63, 0]), 127, 255, 217];
        byte[] input = [.. first, .. Segment(0xfe, Private), .. Segment(0xe1, Private), .. last, .. Private];
        var clean = PageImageMetadata.Strip(input);
        Assert.Equal(first.Concat(last).ToArray(), clean);
        SamePixels(input, clean);
    }

    [Fact]
    public void TruncationAndHugeLengths_PreserveUnparsedBytesWithoutThrowing()
    {
        foreach (var format in new[] { SKEncodedImageFormat.Png, SKEncodedImageFormat.Jpeg, SKEncodedImageFormat.Webp })
        {
            var input = Sample(format, false, 6, false);
            for (int i = 0; i < input.Length; i++) PageImageMetadata.Strip(input[..i]);
        }
        byte[] png = [.. Encode(SKEncodedImageFormat.Png)[..33], 255, 255, 255, 255, .. "IDAT1234"u8];
        byte[] webp = Riff([.. "VP8 "u8, 255, 255, 255, 255]);
        byte[] jpeg = [255, 216, 255, 225, 255, 255, 3];
        foreach (var file in new[] { png, webp, jpeg, Private })
            Assert.Equal(file, PageImageMetadata.Strip(file));
    }

    [Fact]
    public void SimpleWebp_CanReceivePublicLabelWithoutReencoding()
    {
        var original = Encode(SKEncodedImageFormat.Webp);
        var labeled = AiContentLabel.Embed(original, AiContentLabel.TrainedAlgorithmicMedia, publicPage: true);
        Assert.Equal(AiContentLabel.TrainedAlgorithmicMedia, AiContentLabel.Read(labeled));
        SamePixels(original, labeled);
    }
}
