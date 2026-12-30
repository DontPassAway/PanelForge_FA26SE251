using System.Buffers.Binary;
using System.Text;
using FluentAssertions;
using PanelForge.Application.Features.AiImages.Common;
using PanelForge.Infrastructure.Exports;
using SkiaSharp;
using Xunit;

namespace PanelForge.UnitTests.Infrastructure;

/// <summary>
/// Kiểm thử bộ so sánh thuần byte SHA-256 + mã băm điểm ảnh sau giải mã cho mục (3) TASK-455:
/// khớp byte, khớp byte sau gỡ nhãn XMP PanelForge, khác byte nhưng trùng điểm ảnh (nén lại/đổi metadata),
/// khác điểm ảnh cùng kích thước, khác kích thước (không giải mã), bom giải nén vượt trần, và ảnh hỏng an toàn.
/// </summary>
public sealed class SkiaImagePixelComparerTests
{
    private static byte[] EncodePng(int width, int height, SKColor fill, (int X, int Y, SKColor Color)? dot = null, int zLibLevel = 6, SKPngEncoderFilterFlags filters = SKPngEncoderFilterFlags.AllFilters)
    {
        using var bmp = CreateBitmap(width, height, fill, dot);
        using var pixmap = bmp.PeekPixels();
        using var data = pixmap.Encode(new SKPngEncoderOptions(filters, zLibLevel));
        return data.ToArray();
    }

    private static byte[] EncodeLosslessWebp(int width, int height, SKColor fill, (int X, int Y, SKColor Color)? dot = null)
    {
        using var bmp = CreateBitmap(width, height, fill, dot);
        using var pixmap = bmp.PeekPixels();
        using var data = pixmap.Encode(new SKWebpEncoderOptions(SKWebpEncoderCompression.Lossless, 100));
        return data.ToArray();
    }

    private static SKBitmap CreateBitmap(int width, int height, SKColor fill, (int X, int Y, SKColor Color)? dot = null)
    {
        var bmp = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
        bmp.Erase(fill);
        if (dot is { } d) bmp.SetPixel(d.X, d.Y, d.Color);
        return bmp;
    }

    private static byte[] InsertTextChunkAfterIhdr(byte[] png, string keyword, string value)
    {
        // Chèn chunk tEXt hợp lệ ngay sau IHDR (byte 33 = 8 chữ ký + 25 IHDR) để đổi byte PNG nhưng giữ nguyên điểm ảnh
        const int afterIhdr = 33;
        var payload = Encoding.ASCII.GetBytes($"{keyword}\0{value}");
        var typeAndData = Encoding.ASCII.GetBytes("tEXt").Concat(payload).ToArray();
        using var ms = new MemoryStream(png.Length + typeAndData.Length + 12);
        ms.Write(png, 0, afterIhdr);
        AiContentLabel.WritePngChunk(ms, typeAndData);
        ms.Write(png, afterIhdr, png.Length - afterIhdr);
        return ms.ToArray();
    }

    private static byte[] SyntheticOversizedPngHeader(int width, int height)
    {
        // PNG tối thiểu ~67 byte nhưng IHDR khai kích thước khổng lồ (bom giải nén) — Skia phải chặn ngay từ header
        var ihdrData = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdrData.AsSpan(0, 4), width);
        BinaryPrimitives.WriteInt32BigEndian(ihdrData.AsSpan(4, 4), height);
        ihdrData[8] = 8; // bit depth
        ihdrData[9] = 6; // RGBA
        var ihdr = Encoding.ASCII.GetBytes("IHDR").Concat(ihdrData).ToArray();
        var iend = Encoding.ASCII.GetBytes("IEND");

        using var ms = new MemoryStream();
        ms.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        AiContentLabel.WritePngChunk(ms, ihdr);
        AiContentLabel.WritePngChunk(ms, iend);
        return ms.ToArray();
    }

    [Fact]
    public void Compare_ByteIdentical_ReturnsAiEquivalent_ByByteSha256()
    {
        var draft = EncodePng(16, 16, SKColors.White, dot: (4, 4, SKColors.Black));
        var uploaded = draft.ToArray();

        var result = SkiaImagePixelComparer.Compare(uploaded, draft);

        result.Verdict.Should().Be(ArtworkAiComparisonVerdict.AiEquivalent);
        result.Reason.Should().Be(ArtworkAiComparisonReason.ByteSha256Match);
        result.UploadedPixelSha256.Should().BeNull("khớp byte SHA-256 nên không cần giải mã điểm ảnh");
        result.DraftPixelSha256.Should().BeNull();
    }

    [Fact]
    public void Compare_PanelForgeXmpLabeledBytes_ReturnsAiEquivalent_ByByteSha256()
    {
        var rawDraft = EncodePng(16, 16, SKColors.White, dot: (2, 3, SKColors.DarkSlateGray));
        var labeledUpload = AiContentLabel.Embed(rawDraft, AiContentLabel.TrainedAlgorithmicMedia);
        labeledUpload.Should().NotEqual(rawDraft);

        var result = SkiaImagePixelComparer.Compare(labeledUpload, rawDraft);

        result.Verdict.Should().Be(ArtworkAiComparisonVerdict.AiEquivalent);
        result.Reason.Should().Be(ArtworkAiComparisonReason.ByteSha256Match);
        AiContentLabel.Read(labeledUpload).Should().Be(AiContentLabel.TrainedAlgorithmicMedia);
    }

    [Fact]
    public void Compare_DifferentBytesWithIdenticalDecodedPixels_ReturnsAiEquivalent_ByPixelHash()
    {
        var draftPng = EncodePng(24, 24, SKColors.White, dot: (10, 12, SKColors.Crimson), zLibLevel: 9);
        // 1. Thêm chunk tEXt bên ngoài (không phải nhãn PanelForge) -> SHA-256 byte khác nhưng điểm ảnh sau giải mã y hệt
        var withExtraMetadata = InsertTextChunkAfterIhdr(draftPng, "Software", "ExternalEditor");
        withExtraMetadata.Should().NotEqual(draftPng);

        var metaResult = SkiaImagePixelComparer.Compare(withExtraMetadata, draftPng);

        metaResult.Verdict.Should().Be(ArtworkAiComparisonVerdict.AiEquivalent);
        metaResult.Reason.Should().Be(ArtworkAiComparisonReason.PixelHashMatch);
        metaResult.UploadedPixelSha256.Should().NotBeNullOrEmpty();
        metaResult.UploadedPixelSha256.Should().Be(metaResult.DraftPixelSha256);

        // 2. Nén lại PNG với mức nén/bộ lọc khác -> byte khác nhưng điểm ảnh giống hệt
        var reencodedPng = EncodePng(24, 24, SKColors.White, dot: (10, 12, SKColors.Crimson), zLibLevel: 1, filters: SKPngEncoderFilterFlags.None);
        reencodedPng.Should().NotEqual(draftPng);

        var reencodedResult = SkiaImagePixelComparer.Compare(reencodedPng, draftPng);

        reencodedResult.Verdict.Should().Be(ArtworkAiComparisonVerdict.AiEquivalent);
        reencodedResult.Reason.Should().Be(ArtworkAiComparisonReason.PixelHashMatch);
        reencodedResult.UploadedPixelSha256.Should().Be(reencodedResult.DraftPixelSha256);

        // 3. Lưu lại sang WebP lossless (đổi định dạng hoàn toàn) -> byte khác nhưng điểm ảnh vẫn giống hệt
        var losslessWebp = EncodeLosslessWebp(24, 24, SKColors.White, dot: (10, 12, SKColors.Crimson));
        losslessWebp.Should().NotEqual(draftPng);

        var webpResult = SkiaImagePixelComparer.Compare(losslessWebp, draftPng);

        webpResult.Verdict.Should().Be(ArtworkAiComparisonVerdict.AiEquivalent);
        webpResult.Reason.Should().Be(ArtworkAiComparisonReason.PixelHashMatch);
        webpResult.UploadedPixelSha256.Should().Be(webpResult.DraftPixelSha256);
    }

    [Fact]
    public void Compare_SameDimensionsDifferentPixels_ReturnsDifferent()
    {
        var draft = EncodePng(16, 16, SKColors.White, dot: (5, 5, SKColors.Black));
        var edited = EncodePng(16, 16, SKColors.White, dot: (5, 6, SKColors.Black));

        var result = SkiaImagePixelComparer.Compare(edited, draft);

        result.Verdict.Should().Be(ArtworkAiComparisonVerdict.Different);
        result.Reason.Should().Be(ArtworkAiComparisonReason.PixelHashMismatch);
        result.UploadedPixelSha256.Should().NotBeNullOrEmpty();
        result.DraftPixelSha256.Should().NotBeNullOrEmpty();
        result.UploadedPixelSha256.Should().NotBe(result.DraftPixelSha256);
    }

    [Fact]
    public void Compare_DifferentDimensions_ReturnsDifferent_WithoutDecodingPixels()
    {
        var draft = EncodePng(16, 16, SKColors.White);
        var cropped = EncodePng(16, 15, SKColors.White);

        var result = SkiaImagePixelComparer.Compare(cropped, draft);

        result.Verdict.Should().Be(ArtworkAiComparisonVerdict.Different);
        result.Reason.Should().Be(ArtworkAiComparisonReason.DifferentDimensions);
        result.UploadedPixelSha256.Should().BeNull("khác kích thước thì dừng ngay, không giải mã điểm ảnh");
        result.DraftPixelSha256.Should().BeNull();
    }

    [Fact]
    public void Compare_OversizedDecompressionBombOrExceedingLimit_ReturnsUnverifiable_WithoutThrowing()
    {
        var validDraft = EncodePng(16, 16, SKColors.White);
        var bombHeader = SyntheticOversizedPngHeader(20_000, 20_000); // 400 MP > DefaultMaxPixels (25 MP) và SkiaDecodeGuard (100 MP)

        var bombResult = SkiaImagePixelComparer.Compare(bombHeader, validDraft);

        bombResult.Verdict.Should().Be(ArtworkAiComparisonVerdict.Unverifiable);
        bombResult.Reason.Should().Be(ArtworkAiComparisonReason.UnreadableOrOversized);

        // Giới hạn tùy chỉnh nhỏ hơn ảnh thật cũng phải trả Unverifiable an toàn
        var smallImageA = EncodePng(10, 10, SKColors.White);
        var smallImageB = EncodePng(10, 10, SKColors.Black);
        var limitedResult = SkiaImagePixelComparer.Compare(smallImageA, smallImageB, maxPixels: 50);

        limitedResult.Verdict.Should().Be(ArtworkAiComparisonVerdict.Unverifiable);
        limitedResult.Reason.Should().Be(ArtworkAiComparisonReason.UnreadableOrOversized);
    }

    [Fact]
    public void Compare_CorruptTruncatedOrInvalidBytes_ReturnsUnverifiable_WithoutThrowing()
    {
        var validDraft = EncodePng(20, 20, SKColors.White, dot: (1, 1, SKColors.Blue));
        var truncatedPng = validDraft[..(validDraft.Length / 2)];
        var signatureOnlyPng = new byte[64];
        new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }.CopyTo(signatureOnlyPng, 0);
        var garbage = "not-an-image"u8.ToArray();

        foreach (var bad in new[] { truncatedPng, signatureOnlyPng, garbage, Array.Empty<byte>() })
        {
            var res = SkiaImagePixelComparer.Compare(bad, validDraft);
            res.Verdict.Should().Be(ArtworkAiComparisonVerdict.Unverifiable);
            res.Reason.Should().Be(ArtworkAiComparisonReason.UnreadableOrOversized);
        }

        SkiaImagePixelComparer.Compare(null, validDraft).Verdict.Should().Be(ArtworkAiComparisonVerdict.Unverifiable);
        SkiaImagePixelComparer.Compare(validDraft, truncatedPng).Verdict.Should().Be(ArtworkAiComparisonVerdict.Unverifiable);
    }
}
