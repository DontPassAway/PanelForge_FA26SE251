using System.Buffers.Binary;
using System.Text;
using PanelForge.Application.Features.Assets.Common;

namespace PanelForge.Application.Features.AiImages.Common;

/// <summary>
/// Nhãn "ảnh có AI" máy đọc được trong file (KE_HOACH_AI_SINH_ANH mục 14, TASK-425.19; EU AI Act Điều 50): gói XMP mang
/// IPTC Digital Source Type, ghi vào PNG (chunk iTXt ngay sau IHDR) và JPEG (APP1 sau APP0/Exif). Không ký số, chưa phải C2PA.
/// Hợp đồng: <see cref="Embed"/> gỡ khối của PanelForge cũ rồi chèn đúng một khối mới; <see cref="Strip"/> chỉ gỡ khối của
/// PanelForge (nhận theo <see cref="Marker"/>), XMP khác trong file giữ nguyên — nên Strip(Embed(x)) == Strip(x), và file gốc
/// trong kho (không có nhãn) khôi phục được đúng hash để nhận ra "tải lên lại nguyên ảnh AI" (TASK-425.27).
/// File hỏng hoặc định dạng khác (WebP...) trả nguyên.
/// WebP chỉ gắn nhãn trên bản phát hành đã lọc metadata để không đổi hợp đồng Strip của file nội bộ.
/// </summary>
public static class AiContentLabel
{
    /// <summary>Ảnh do AI sinh, chưa qua chỉnh sửa của người.</summary>
    public const string TrainedAlgorithmicMedia = "http://cv.iptc.org/newscodes/digitalsourcetype/trainedAlgorithmicMedia";
    /// <summary>Ảnh ghép / chỉnh từ thành phần do AI sinh.</summary>
    public const string CompositeWithTrainedAlgorithmicMedia = "http://cv.iptc.org/newscodes/digitalsourcetype/compositeWithTrainedAlgorithmicMedia";

    /// <summary>Thuộc tính riêng đánh dấu khối XMP do PanelForge ghi (Strip chỉ gỡ khối có dấu này).</summary>
    public const string Marker = "pf:Label=\"ai-content\"";

    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private const string PngXmpKeyword = "XML:com.adobe.xmp";
    private static readonly byte[] PngXmpPrefix = Encoding.ASCII.GetBytes(PngXmpKeyword + "\0");
    private static readonly byte[] JpegXmpHeader = Encoding.ASCII.GetBytes("http://ns.adobe.com/xap/1.0/\0");
    private static readonly byte[] MarkerBytes = Encoding.ASCII.GetBytes(Marker);

    public static string Packet(string digitalSourceType) =>
        "<?xpacket begin=\"﻿\" id=\"W5M0MpCehiHzreSzNTczkc9d\"?>"
        + "<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"><rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\">"
        + "<rdf:Description rdf:about=\"\" xmlns:Iptc4xmpExt=\"http://iptc.org/std/Iptc4xmpExt/2008-02-29/\""
        + " xmlns:pf=\"https://panelforge.app/ns/1.0/\" " + Marker
        + $" Iptc4xmpExt:DigitalSourceType=\"{digitalSourceType}\"/>"
        + "</rdf:RDF></x:xmpmeta><?xpacket end=\"r\"?>";

    public static byte[] Embed(byte[] image, string digitalSourceType)
    {
        var packet = Encoding.UTF8.GetBytes(Packet(digitalSourceType));
        return IsPng(image) ? RewritePng(image, packet) ?? image
            : IsJpeg(image) ? RewriteJpeg(image, packet) ?? image
            : image;
    }

    internal static byte[] Embed(byte[] image, string digitalSourceType, bool publicPage)
    {
        if (!publicPage || AssetRules.DetectImageContentType(image) != "image/webp")
            return Embed(image, digitalSourceType);
        if (AssetRules.TryReadImageSize(image) is not { Width: > 0, Height: > 0 } size
            || PageImageMetadata.WebpChunkSize(image.AsSpan(12)) < 14) return image;

        var chunks = image.AsSpan(12);
        while (!chunks.IsEmpty)
        {
            int total = PageImageMetadata.WebpChunkSize(chunks);
            if (total == 0 || chunks.StartsWith("XMP "u8)) return image;
            chunks = chunks[total..];
        }

        var extended = image.AsSpan(12, 4).SequenceEqual("VP8X"u8);
        var packet = Encoding.UTF8.GetBytes(Packet(digitalSourceType));
        var result = new byte[image.Length + (extended ? 0 : 18) + 8 + packet.Length + (packet.Length & 1)];
        if (extended) image.CopyTo(result, 0);
        else
        {
            image.AsSpan(0, 12).CopyTo(result);
            "VP8X"u8.CopyTo(result.AsSpan(12));
            result[16] = 10;
            if (image[15] == 'L') result[20] = (byte)(image[24] & 0x10); // alpha VP8L
            BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(24), (ushort)(size.Width - 1));
            BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(27), (ushort)(size.Height - 1));
            image.AsSpan(12).CopyTo(result.AsSpan(30));
        }
        result[20] |= 4;
        var chunk = result.AsSpan(image.Length + (extended ? 0 : 18));
        "XMP "u8.CopyTo(chunk);
        BinaryPrimitives.WriteInt32LittleEndian(chunk[4..], packet.Length);
        packet.CopyTo(chunk[8..]);
        BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(4), result.Length - 8);
        return result;
    }

    /// <summary>Gỡ nhãn PanelForge; file không có nhãn (hoặc không đọc được) trả nguyên.</summary>
    public static byte[] Strip(byte[] image) =>
        IsPng(image) ? RewritePng(image, null) ?? image
        : IsJpeg(image) ? RewriteJpeg(image, null) ?? image
        : image;

    /// <summary>Digital Source Type trong nhãn PanelForge của file; null nếu không có nhãn.</summary>
    public static string? Read(byte[] image)
    {
        if (AssetRules.DetectImageContentType(image) == "image/webp")
        {
            var chunks = image.AsSpan(12);
            while (chunks.Length > 0)
            {
                int total = PageImageMetadata.WebpChunkSize(chunks);
                if (total == 0) return null;
                if (chunks.StartsWith("XMP "u8)) return ReadPacket(chunks[8..total]);
                chunks = chunks[total..];
            }
            return null;
        }
        return Strip(image).Length == image.Length ? null : ReadPacket(image);
    }

    private static string? ReadPacket(ReadOnlySpan<byte> image)
    {
        var text = Encoding.UTF8.GetString(image);
        var i = text.IndexOf(Marker, StringComparison.Ordinal);
        const string attr = "Iptc4xmpExt:DigitalSourceType=\"";
        var start = i < 0 ? -1 : text.IndexOf(attr, i, StringComparison.Ordinal);
        if (start < 0) return null;
        start += attr.Length;
        var end = text.IndexOf('"', start);
        return end < 0 ? null : text[start..end];
    }

    private static bool IsPng(byte[] b) => b.Length > 8 && b.AsSpan(0, 8).SequenceEqual(PngSignature);
    private static bool IsJpeg(byte[] b) => b.Length > 4 && b[0] == 0xFF && b[1] == 0xD8;

    /// <summary>Dựng lại PNG: bỏ chunk iTXt XMP của PanelForge, chèn <paramref name="packet"/> (nếu có) ngay sau IHDR. Null = PNG hỏng.</summary>
    private static byte[]? RewritePng(byte[] png, byte[]? packet)
    {
        using var output = new MemoryStream(png.Length + (packet?.Length ?? 0) + 64);
        output.Write(PngSignature);
        var pos = 8;
        var first = true;
        while (pos < png.Length)
        {
            if (pos + 12 > png.Length) return null;
            var length = BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(pos));
            if (length > int.MaxValue || pos + 12 + (long)length > png.Length) return null;
            var type = Encoding.ASCII.GetString(png, pos + 4, 4);
            var data = png.AsSpan(pos + 8, (int)length);
            var total = 12 + (int)length;
            if (first && type != "IHDR") return null;
            var ours = type == "iTXt" && data.StartsWith(PngXmpPrefix) && data.IndexOf(MarkerBytes) >= 0;
            if (!ours) output.Write(png, pos, total);
            if (first && packet is not null) WritePngXmp(output, packet);
            first = false;
            pos += total;
            if (type == "IEND") break;
        }
        if (pos < png.Length) output.Write(png, pos, png.Length - pos); // dữ liệu thừa sau IEND giữ nguyên
        return output.ToArray();
    }

    private static void WritePngXmp(Stream output, byte[] packet)
    {
        // iTXt: keyword \0, cờ nén 0, phương pháp 0, ngôn ngữ "" \0, từ khoá dịch "" \0, văn bản UTF-8
        var header = PngXmpPrefix.Concat(new byte[] { 0, 0, 0, 0 }).ToArray();
        var typeAndData = Encoding.ASCII.GetBytes("iTXt").Concat(header).Concat(packet).ToArray();
        WritePngChunk(output, typeAndData);
    }

    internal static void WritePngChunk(Stream output, ReadOnlySpan<byte> typeAndData)
    {
        Span<byte> buf = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(buf, (uint)(typeAndData.Length - 4));
        output.Write(buf);
        output.Write(typeAndData);
        BinaryPrimitives.WriteUInt32BigEndian(buf, Crc32(typeAndData));
        output.Write(buf);
    }

    /// <summary>Dựng lại JPEG: bỏ APP1 XMP của PanelForge, chèn APP1 mới sau APP0/APP1 đầu file. Dừng phân tích ở SOS. Null = JPEG hỏng.</summary>
    private static byte[]? RewriteJpeg(byte[] jpg, byte[]? packet)
    {
        var payload = packet is null ? null : JpegXmpHeader.Concat(packet).ToArray();
        if (payload is not null && payload.Length + 2 > ushort.MaxValue) return null;
        using var output = new MemoryStream(jpg.Length + (payload?.Length ?? 0) + 4);
        output.Write(jpg, 0, 2);
        var pos = 2;
        var inserted = payload is null;
        while (pos < jpg.Length)
        {
            if (pos + 4 > jpg.Length || jpg[pos] != 0xFF) return null;
            var marker = jpg[pos + 1];
            // Chèn sau APP0 (JFIF) / APP1 (Exif) đầu file, trước mọi segment khác
            if (!inserted && marker is not (0xE0 or 0xE1))
            {
                WriteJpegApp1(output, payload!);
                inserted = true;
            }
            if (marker == 0xDA) break; // SOS: phần còn lại là dữ liệu ảnh, chép nguyên
            var length = BinaryPrimitives.ReadUInt16BigEndian(jpg.AsSpan(pos + 2));
            if (length < 2 || pos + 2 + length > jpg.Length) return null;
            var body = jpg.AsSpan(pos + 4, length - 2);
            var ours = marker == 0xE1 && body.StartsWith(JpegXmpHeader) && body.IndexOf(MarkerBytes) >= 0;
            if (!ours) output.Write(jpg, pos, 2 + length);
            pos += 2 + length;
        }
        if (!inserted) return null;
        output.Write(jpg, pos, jpg.Length - pos);
        return output.ToArray();
    }

    internal static void WriteJpegApp1(Stream output, byte[] payload)
    {
        Span<byte> head = stackalloc byte[4];
        head[0] = 0xFF;
        head[1] = 0xE1;
        BinaryPrimitives.WriteUInt16BigEndian(head[2..], (ushort)(payload.Length + 2));
        output.Write(head);
        output.Write(payload);
    }

    private static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(n =>
    {
        var c = (uint)n;
        for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
        return c;
    }).ToArray();

    private static uint Crc32(ReadOnlySpan<byte> bytes)
    {
        var c = 0xFFFFFFFFu;
        foreach (var b in bytes) c = CrcTable[(c ^ b) & 0xFF] ^ (c >> 8);
        return c ^ 0xFFFFFFFFu;
    }
}
