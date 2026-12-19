using System.Text;
using PanelForge.Application.Features.Assets.Common;
using static System.Buffers.Binary.BinaryPrimitives;

namespace PanelForge.Application.Features.AiImages.Common;

/// <summary>Chỉ lọc bản phát hành. Không giải mã điểm ảnh, không sửa byte gốc dùng để đối chiếu hash.</summary>
internal static class PageImageMetadata
{
    public static byte[] Strip(byte[] image)
    {
        var format = AssetRules.DetectImageContentType(image);
        if (format is null) return image;
        using var output = new MemoryStream(image.Length);
        switch (format)
        {
            case "image/png": Png(image, output); break;
            case "image/jpeg": Jpeg(image, output); break;
            case "image/webp": Webp(image, output); break;
        }
        return output.ToArray();
    }

    // IFD0, SHORT[1]. Không đi theo con trỏ GPS, IFD con hay thumbnail.
    private static byte[]? Orientation(ReadOnlySpan<byte> data)
    {
        if (data.StartsWith("Exif\0\0"u8)) data = data[6..];
        if (data.Length < 8) return null;
        bool little = data.StartsWith("II*\0"u8);
        if (!little && !data.StartsWith("MM\0*"u8)) return null;
        ushort Short(ReadOnlySpan<byte> s) => little ? ReadUInt16LittleEndian(s) : ReadUInt16BigEndian(s);
        uint Long(ReadOnlySpan<byte> s) => little ? ReadUInt32LittleEndian(s) : ReadUInt32BigEndian(s);
        var offset = Long(data[4..]);
        if (offset < 8 || offset > data.Length - 2) return null;
        var entries = data[(int)offset..];
        var count = Short(entries);
        entries = entries[2..];
        for (var i = 0; i < count && entries.Length >= 12; i++, entries = entries[12..])
        {
            if (Short(entries) != 0x112 || Short(entries[2..]) != 3 || Long(entries[4..]) != 1) continue;
            var value = Short(entries[8..]);
            if (value is < 2 or > 8) return null;
            return [73, 73, 42, 0, 8, 0, 0, 0, 1, 0, 0x12, 1, 3, 0, 1, 0, 0, 0, (byte)value, 0, 0, 0, 0, 0, 0, 0];
        }
        return null;
    }

    private static void Png(ReadOnlySpan<byte> src, Stream output)
    {
        output.Write(src[..8]);
        src = src[8..];
        while (src.Length >= 12)
        {
            var size = ReadUInt32BigEndian(src);
            if (size > src.Length - 12) break;
            var total = 12 + (int)size;
            var type = Encoding.ASCII.GetString(src.Slice(4, 4));
            if (src[4] is >= (byte)'A' and <= (byte)'Z' || type is "tRNS" or "acTL" or "fcTL" or "fdAT"
                or "iCCP" or "sRGB" or "gAMA" or "cHRM" or "cICP" or "sBIT" or "bKGD" or "pHYs")
                output.Write(src[..total]);
            else if (type == "eXIf" && Orientation(src.Slice(8, (int)size)) is { } tiff)
                AiContentLabel.WritePngChunk(output, [.. "eXIf"u8, .. tiff]);
            if (type == "IEND") return;
            src = src[total..];
        }
        output.Write(src);
    }

    private static void Jpeg(ReadOnlySpan<byte> src, Stream output)
    {
        output.Write(src[..2]);
        src = src[2..];
        while (src.Length >= 2 && src[0] == 0xff)
        {
            var marker = src[1];
            if (marker == 0xd9) { output.Write(src[..2]); return; }
            if (marker == 0xff) { src = src[1..]; continue; }
            if (marker is 1 or >= 0xd0 and <= 0xd8)
            {
                output.Write(src[..2]);
                src = src[2..];
                continue;
            }
            if (src.Length < 4) break;
            int length = ReadUInt16BigEndian(src[2..]);
            if (length < 2 || length > src.Length - 2) break;
            var body = src.Slice(4, length - 2);
            if (marker == 0xe0 && body.StartsWith("JFIF\0"u8) && body.Length >= 14)
            {
                // Giữ mật độ JFIF, bỏ cả thumbnail RGB nhúng trong APP0.
                output.Write([0xff, 0xe0, 0, 16]);
                output.Write(body[..12]);
                output.Write([0, 0]);
            }
            else if (marker == 0xe1 && body.StartsWith("Exif\0\0"u8) && Orientation(body) is { } tiff)
                AiContentLabel.WriteJpegApp1(output, [.. "Exif\0\0"u8, .. tiff]);
            else if (marker is not (>= 0xe0 and <= 0xef or 0xfe)
                     || marker == 0xe2 && body.StartsWith("ICC_PROFILE\0"u8)
                     || marker == 0xee && body.StartsWith("Adobe"u8))
                output.Write(src[..(length + 2)]);
            src = src[(length + 2)..];
            if (marker != 0xda) continue;

            // SOS: FF00 và restart nằm trong scan. Tiếp tục lọc giữa các scan progressive.
            int end = 0;
            while (end < src.Length - 1)
            {
                if (src[end] != 0xff) { end++; continue; }
                var next = end + 1;
                while (next < src.Length && src[next] == 0xff) next++; // fill trước marker
                if (next == src.Length) break;
                if (src[next] is not (>= 0xd0 and <= 0xd7) && !(next == end + 1 && src[next] == 0)) break;
                end = next + 1;
            }
            output.Write(src[..end]);
            src = src[end..];
        }
        output.Write(src);
    }

    internal static int WebpChunkSize(ReadOnlySpan<byte> chunk)
    {
        if (chunk.Length < 8) return 0;
        var size = ReadUInt32LittleEndian(chunk[4..]);
        var total = 8L + size + (size & 1);
        return total <= chunk.Length ? (int)total : 0;
    }

    private static void Webp(ReadOnlySpan<byte> src, MemoryStream output)
    {
        var limit = 8L + ReadUInt32LittleEndian(src[4..]);
        if (limit < 12) { output.Write(src); return; }
        output.Write(src[..12]);
        src = src[12..(int)Math.Min(src.Length, limit)];
        int flags = 0;
        byte[]? orientation = null;
        int total;
        while ((total = WebpChunkSize(src)) > 0)
        {
            var type = Encoding.ASCII.GetString(src[..4]);
            if (type == "VP8X" && total >= 18) flags = (int)output.Position + 8;
            if (type == "ANMF")
                WriteFrame(src[..total], output);
            else if (type is "VP8X" or "ICCP" or "ALPH" or "ANIM" or "VP8 " or "VP8L")
                output.Write(src[..total]);
            else if (type == "EXIF")
                orientation ??= Orientation(src.Slice(8, (int)ReadUInt32LittleEndian(src[4..])));
            src = src[total..];
        }
        if (orientation != null)
        {
            output.Write("EXIF\u001a\0\0\0"u8);
            output.Write(orientation);
        }
        output.Write(src);
        var buffer = output.GetBuffer();
        if (flags != 0) buffer[flags] = (byte)((buffer[flags] & ~0x0c) | (orientation == null ? 0 : 8));
        WriteUInt32LittleEndian(buffer.AsSpan(4), (uint)output.Length - 8);
    }

    // ANMF có header 16 byte, theo sau là các chunk riêng của từng khung.
    private static void WriteFrame(ReadOnlySpan<byte> frame, MemoryStream output)
    {
        int size = (int)ReadUInt32LittleEndian(frame[4..]);
        if (size < 16) { output.Write(frame); return; }
        var start = (int)output.Position;
        output.Write(frame[..24]);
        var chunks = frame.Slice(24, size - 16); // Không tính byte đệm ngoài ANMF.
        int total;
        while ((total = WebpChunkSize(chunks)) > 0)
        {
            if (chunks.StartsWith("ALPH"u8) || chunks.StartsWith("VP8 "u8) || chunks.StartsWith("VP8L"u8))
                output.Write(chunks[..total]);
            chunks = chunks[total..];
        }
        output.Write(chunks);
        var written = (int)output.Position - start - 8;
        WriteUInt32LittleEndian(output.GetBuffer().AsSpan(start + 4), (uint)written);
        if ((written & 1) != 0) output.WriteByte(0);
    }
}
