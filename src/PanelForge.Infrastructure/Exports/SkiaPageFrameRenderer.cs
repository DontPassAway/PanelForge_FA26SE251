using System.Runtime.InteropServices;
using OpenCvSharp;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiImages.Common;
using SkiaSharp;

namespace PanelForge.Infrastructure.Exports;

public sealed class SkiaPageFrameRenderer : IPageFrameRenderer
{
    private static readonly SKSamplingOptions Sampling = new(SKFilterMode.Linear);

    public (byte[] Png, CanvasTransform Transform) RenderGuide(PageGeometry geometry, PageCanvas canvas)
    {
        var fit = Fit(geometry.PageWidthPx, geometry.PageHeightPx, canvas);
        using var guide = White(canvas.Width, canvas.Height);
        var border = Math.Max(1, (int)Math.Round(PageGeometry.BorderPx * fit.W * canvas.Width / geometry.PageWidthPx));
        foreach (var slot in geometry.Slots)
        {
            var mapped = slot with { X = fit.X + slot.X * fit.W, Y = fit.Y + slot.Y * fit.H, W = slot.W * fit.W, H = slot.H * fit.H };
            var outer = Bounds(mapped, guide.Width, guide.Height);
            guide.Erase(SKColors.Black, outer);
            guide.Erase(SKColors.White, Interior(outer, border, border));
        }
        return (Png(guide), fit);
    }

    public byte[] AlignInput(byte[] image, CanvasTransform transform, int maxBytes)
    {
        using var source = Decode(image);
        using var picture = SKImage.FromBitmap(source);
        var (width, height) = transform.Canvas;
        while (width > 0 && height > 0)
        {
            using var target = White(width, height);
            using (var canvas = new SKCanvas(target))
                canvas.DrawImage(picture, ContentRect(target, transform), Sampling);
            var png = Png(target);
            if (png.Length <= maxBytes) return png;
            width /= 2;
            height /= 2;
        }
        throw new InvalidImageException("Không thể thu nhỏ ảnh đầu vào tới giới hạn cho phép.");
    }

    public bool MatchesAspect(byte[] image, CanvasTransform transform)
    {
        Validate(image);
        using var stream = new SKMemoryStream(image);
        using var codec = SKCodec.Create(stream);
        return transform.MatchesAspect(codec.Info.Width, codec.Info.Height);
    }

    public (byte[] Png, IReadOnlyList<SlotStats> SlotStats) Enforce(byte[] image, PageGeometry geometry, CanvasTransform transform)
    {
        using var received = Decode(image);
        var src = ContentRect(received, transform);
        using var page = White(geometry.PageWidthPx, geometry.PageHeightPx);
        using var canvas = new SKCanvas(page);
        using var picture = SKImage.FromBitmap(received);
        using var black = new SKPaint { Color = SKColors.Black, IsAntialias = false };
        var stats = new List<SlotStats>();
        foreach (var slot in geometry.Slots)
        {
            var outer = Bounds(slot, page.Width, page.Height);
            var inner = Interior(outer, PageGeometry.BorderPx, PageGeometry.BorderPx);
            // Vẽ nền đen cả ô rồi phủ ảnh lên phần ruột. Không có nét stroke nào đè lên rãnh.
            canvas.DrawRect(outer, black);
            canvas.Save();
            canvas.ClipRect(inner, antialias: false);
            canvas.Clear(SKColors.White);
            canvas.DrawImage(picture, src, SKRect.Create(page.Width, page.Height), Sampling);
            canvas.Restore();
            stats.Add(Measure(page, slot.PanelId, inner) with { FrameMismatch = MissesFrame(received, src, slot) });
        }
        return (Png(page), stats);
    }

    public (byte[] Png, CanvasTransform Transform) CropForPatch(byte[] baseImage, PageSlot slot, PageGeometry geometry,
        IReadOnlyList<PageCanvas> canvases)
    {
        using var original = Decode(baseImage);
        var (crop, _) = PatchBounds(original, slot, geometry);
        var target = canvases.Where(c => c.Width > 0 && c.Height > 0)
            .MinBy(c => Math.Abs(Math.Log((double)c.Width * crop.Height / ((double)c.Height * crop.Width))))
            ?? throw new InvalidImageException("Không có khổ ảnh phù hợp để vá khung.");
        var fit = Fit(crop.Width, crop.Height, target);
        using var output = White(target.Width, target.Height);
        using var picture = SKImage.FromBitmap(original);
        using var canvas = new SKCanvas(output);
        canvas.DrawImage(picture, crop, ContentRect(output, fit), Sampling);
        return (Png(output), fit);
    }

    public (byte[] Png, int OutsideDiffPixels) Patch(byte[] baseImage, byte[] patchImage, CanvasTransform transform,
        PageSlot slot, PageGeometry geometry)
    {
        // Giữ nguyên RGBA chưa nhân alpha, kể cả RGB của điểm trong suốt. Không vẽ lại nền hoặc viền.
        using var original = Decode(baseImage, SKAlphaType.Unpremul);
        var (crop, inner) = PatchBounds(original, slot, geometry);
        byte[] png;
        using (var output = new SKBitmap(original.Info))
        using (var patch = Decode(patchImage))
        using (var picture = SKImage.FromBitmap(patch))
        using (var restored = White(crop.Width, crop.Height))
        {
            using (var canvas = new SKCanvas(restored))
                canvas.DrawImage(picture, ContentRect(patch, transform), SKRect.Create(crop.Width, crop.Height), Sampling);

            var pixels = output.GetPixelSpan();
            original.GetPixelSpan().CopyTo(pixels);
            var source = restored.GetPixelSpan();
            for (var y = inner.Top; y < inner.Bottom; y++)
                source.Slice((y - crop.Top) * restored.RowBytes + (inner.Left - crop.Left) * 4, inner.Width * 4)
                    .CopyTo(pixels[(y * output.RowBytes + inner.Left * 4)..]);
            output.NotifyPixelsChanged();
            png = Png(output);
        }

        using var check = Decode(png, SKAlphaType.Unpremul);
        var before = MemoryMarshal.Cast<byte, uint>(original.GetPixelSpan());
        var after = MemoryMarshal.Cast<byte, uint>(check.GetPixelSpan());
        var changed = 0;
        for (var y = 0; y < original.Height; y++)
        for (var x = 0; x < original.Width; x++)
        {
            if (inner.Contains(x, y)) continue;
            var index = y * original.Width + x;
            if (before[index] != after[index]) changed++;
        }
        return (png, changed);
    }

    public SlotStats MeasureSlot(byte[] image, PageSlot slot, PageGeometry geometry)
    {
        using var page = Decode(image);
        var (_, inner) = PatchBounds(page, slot, geometry);
        return Measure(page, slot.PanelId, inner);
    }

    private static (SKRectI Crop, SKRectI Inner) PatchBounds(SKBitmap original, PageSlot slot, PageGeometry geometry)
    {
        var outer = Bounds(slot, original.Width, original.Height);
        int Border(int pixels, int pagePixels) => (int)Math.Ceiling((double)PageGeometry.BorderPx * pixels / pagePixels);
        var inner = Interior(outer, Border(original.Width, geometry.PageWidthPx), Border(original.Height, geometry.PageHeightPx));
        var margin = (int)Math.Round(Math.Max(outer.Width, outer.Height) * 0.08);
        return (new SKRectI(Math.Max(0, outer.Left - margin), Math.Max(0, outer.Top - margin),
            Math.Min(original.Width, outer.Right + margin), Math.Min(original.Height, outer.Bottom + margin)), inner);
    }

    private static SKRectI Bounds(PageSlot slot, int width, int height)
    {
        var (left, top, right, bottom) = PageGeometry.PixelEdges(slot, width, height);
        if (left < 0 || top < 0 || right > width || bottom > height)
            throw new InvalidImageException("Khung nằm ngoài ảnh.");
        return new(left, top, right, bottom);
    }

    private static SKRectI Interior(SKRectI outer, int dx, int dy)
    {
        if (outer.Width <= 2 * dx || outer.Height <= 2 * dy)
            throw new InvalidImageException("Khung quá nhỏ để vẽ viền.");
        return new(outer.Left + dx, outer.Top + dy, outer.Right - dx, outer.Bottom - dy);
    }

    private static CanvasTransform Fit(int width, int height, PageCanvas canvas)
    {
        var scale = Math.Min((double)canvas.Width / width, (double)canvas.Height / height);
        double w = width * scale / canvas.Width, h = height * scale / canvas.Height;
        return new(canvas, (1 - w) / 2, (1 - h) / 2, w, h);
    }

    private static SKRect ContentRect(SKBitmap image, CanvasTransform fit)
    {
        if (!fit.MatchesAspect(image.Width, image.Height))
            throw new InvalidImageException("Ảnh AI trả về sai tỉ lệ.");
        return SKRect.Create((float)(fit.X * image.Width), (float)(fit.Y * image.Height),
            (float)(fit.W * image.Width), (float)(fit.H * image.Height));
    }

    private static SKBitmap White(int width, int height)
    {
        if (width <= 0 || height <= 0 || (long)width * height > SkiaDecodeGuard.MaxPixels)
            throw new InvalidImageException("Kích thước ảnh không hợp lệ hoặc vượt giới hạn.");
        var bitmap = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Premul);
        bitmap.Erase(SKColors.White);
        return bitmap;
    }

    private static void Validate(byte[] image)
    {
        if (image.Length == 0 || !SkiaDecodeGuard.WithinLimit(image))
            throw new InvalidImageException("Ảnh không hợp lệ hoặc vượt giới hạn 100 megapixel.");
    }

    private static SKBitmap Decode(byte[] image, SKAlphaType alpha = SKAlphaType.Premul)
    {
        Validate(image);
        using var stream = new SKMemoryStream(image);
        using var codec = SKCodec.Create(stream);
        var bitmap = new SKBitmap(codec.Info.Width, codec.Info.Height, SKColorType.Rgba8888, alpha);
        if (codec.GetPixels(bitmap.Info, bitmap.GetPixels()) == SKCodecResult.Success) return bitmap;
        bitmap.Dispose();
        throw new InvalidImageException("Không giải mã được ảnh.");
    }

    private static byte[] Png(SKBitmap bitmap)
    {
        using var pixels = bitmap.PeekPixels();
        using var data = pixels.Encode(SKEncodedImageFormat.Png, 100);
        return data?.ToArray() ?? throw new InvalidImageException("Không mã hoá được ảnh PNG.");
    }

    private static SlotStats Measure(SKBitmap page, Guid panelId, SKRectI inner)
    {
        var gray = new byte[inner.Width * inner.Height];
        var histogram = new int[256];
        var pixels = page.GetPixelSpan();
        int colored = 0, index = 0;
        for (var y = inner.Top; y < inner.Bottom; y++)
        for (var x = inner.Left; x < inner.Right; x++)
        {
            var offset = y * page.RowBytes + x * 4;
            var c = new SKColor(pixels[offset], pixels[offset + 1], pixels[offset + 2]);
            if (SkiaImageThumbnailer.IsColored(c)) colored++;
            var luma = (byte)((299 * c.Red + 587 * c.Green + 114 * c.Blue + 500) / 1000);
            histogram[luma]++;
            gray[index++] = luma;
        }

        int AtRank(int rank)
        {
            var value = 0;
            while (rank >= histogram[value]) rank -= histogram[value++];
            return value;
        }
        var median = (AtRank((gray.Length - 1) / 2) + AtRank(gray.Length / 2)) / 2.0;
        var detail = 0;
        for (var i = 0; i < histogram.Length; i++)
            if (Math.Abs(i - median) > 16) detail += histogram[i];
        return new(panelId, (double)detail / gray.Length, (double)colored / gray.Length,
            HasDivider(gray, inner.Width, inner.Height));
    }

    // 20 trang thật (TASK-531): cạnh đúng đạt 0,97-1, cạnh sai 0,15-0,73.
    private const double MinEdgeCoverage = 0.85, EdgeTolerance = 0.01;
    private const int MaxLineLuma = 160;

    /// <summary>
    /// Đo trên ảnh gốc của AI, trước khi ép khung. Mỗi cạnh ô phải có một đường thẳng tối gần như liền mạch.
    /// ponytail: tranh tối phủ kín cạnh cũng được tính là có viền, và hai ô sát nhau hơn dung sai có thể mượn viền của nhau.
    /// </summary>
    private static bool MissesFrame(SKBitmap image, SKRect page, PageSlot slot)
    {
        int X(double value) => Math.Clamp((int)Math.Round(page.Left + value * page.Width), 0, image.Width - 1);
        int Y(double value) => Math.Clamp((int)Math.Round(page.Top + value * page.Height), 0, image.Height - 1);
        int left = X(slot.X), right = X(slot.X + slot.W), top = Y(slot.Y), bottom = Y(slot.Y + slot.H);
        return Coverage(image, true, left, top, bottom) < MinEdgeCoverage
            || Coverage(image, true, right, top, bottom) < MinEdgeCoverage
            || Coverage(image, false, top, left, right) < MinEdgeCoverage
            || Coverage(image, false, bottom, left, right) < MinEdgeCoverage;
    }

    /// <summary>Tỉ lệ dài nhất của cạnh có điểm tối trên cùng một đường (rộng 3 điểm ảnh) quanh vị trí mong đợi.</summary>
    private static double Coverage(SKBitmap image, bool vertical, int position, int from, int to)
    {
        if (to <= from) return 0;
        var pixels = image.GetPixelSpan();
        var stride = image.RowBytes;
        var size = vertical ? image.Width : image.Height;
        var reach = Math.Max(2, (int)Math.Round(Math.Min(image.Width, image.Height) * EdgeTolerance));
        var hits = new int[2 * reach + 1];
        for (var along = from; along < to; along++)
        for (var i = 0; i < hits.Length; i++)
        for (var line = position - reach + i - 1; line <= position - reach + i + 1; line++)
        {
            if (line < 0 || line >= size) continue;
            var offset = vertical ? along * stride + line * 4 : line * stride + along * 4;
            if (299 * pixels[offset] + 587 * pixels[offset + 1] + 114 * pixels[offset + 2] >= MaxLineLuma * 1000) continue;
            hits[i]++;
            break;
        }
        return (double)hits.Max() / (to - from);
    }

    private static bool HasDivider(byte[] gray, int width, int height)
    {
        using var input = Mat.FromPixelData(height, width, MatType.CV_8UC1, gray);
        using var edges = new Mat();
        Cv2.Canny(input, edges, 50, 150);
        var shorter = Math.Min(width, height);
        var lines = Cv2.HoughLinesP(edges, 1, Math.PI / 180, Math.Max(1, shorter / 4), shorter * 0.9, 3);
        static bool Inside(int a, int b, int size) => Math.Min(a, b) > size * 0.03 && Math.Max(a, b) < size * 0.97;
        return lines.Any(l =>
            Math.Abs(l.P1.X - l.P2.X) >= width * 0.9 && Inside(l.P1.Y, l.P2.Y, height) ||
            Math.Abs(l.P1.Y - l.P2.Y) >= height * 0.9 && Inside(l.P1.X, l.P2.X, width));
    }
}
