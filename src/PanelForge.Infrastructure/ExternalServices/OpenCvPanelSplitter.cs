using OpenCvSharp;
using PanelForge.Application.Common.Interfaces.Services;
using SkiaSharp;

namespace PanelForge.Infrastructure.ExternalServices;

/// <summary>
/// Tách panel + bong bóng thoại từ ảnh một trang manga bằng OpenCV, chạy trong tiến trình .NET.
/// Port 1:1 từ <c>src/PanelForge.PanelSplitter/app.py</c> (giữ file đó làm nguồn đối chiếu parity): cùng ngưỡng, cùng thứ tự trả về.
/// Stateless, an toàn đa luồng (mỗi lần gọi dùng Mat riêng) → đăng ký Singleton.
/// </summary>
public sealed class OpenCvPanelSplitter : IPanelSplitter
{
    internal const long MaxImagePixels = 100_000_000L;
    internal const int MaxWorkingSidePx = 2400;

    public async Task<PanelSplitResult> SplitAsync(Stream image, string fileName, CancellationToken cancellationToken = default)
    {
        using var buffer = new MemoryStream();
        await image.CopyToAsync(buffer, cancellationToken);
        var bytes = buffer.ToArray();

        // CPU nặng (ảnh tới 20MB): không chạy trên thread của request
        return await Task.Run(() => Split(bytes, cancellationToken), cancellationToken);
    }

    internal static PanelSplitResult Split(byte[] bytes, CancellationToken ct = default)
    {
        if (bytes.Length == 0) throw new InvalidImageException("File không phải ảnh hợp lệ.");

        ValidateDimensionsBeforeDecode(bytes);

        using var img = Cv2.ImDecode(bytes, ImreadModes.Color);
        if (img.Empty() || img.Width <= 0 || img.Height <= 0)
            throw new InvalidImageException("File không phải ảnh hợp lệ.");
        if ((long)img.Width * img.Height > MaxImagePixels)
            throw new InvalidImageException("Kích thước ảnh vượt quá giới hạn 100 megapixel.");

        int W = img.Width, H = img.Height;
        using var gray = new Mat();
        Cv2.CvtColor(img, gray, ColorConversionCodes.BGR2GRAY);

        var maxSide = Math.Max(W, H);
        if (maxSide <= MaxWorkingSidePx)
        {
            var panels = FindPanels(gray, W, H);
            ct.ThrowIfCancellationRequested();
            var bubbles = FindBubbles(gray, W, H, panels);

            return new PanelSplitResult(W, H,
                panels.Select((p, i) => new SplitPanelDto(i + 1, [p.Box.X, p.Box.Y, p.Box.Width, p.Box.Height],
                    p.Polygon.Select(pt => new[] { pt.X, pt.Y }).ToArray())).ToList(),
                bubbles);
        }

        var downscale = (double)MaxWorkingSidePx / maxSide;
        var workW = W >= H ? MaxWorkingSidePx : Math.Max(1, (int)Math.Round(W * downscale));
        var workH = H > W ? MaxWorkingSidePx : Math.Max(1, (int)Math.Round(H * downscale));

        using var resizedGray = new Mat();
        Cv2.Resize(gray, resizedGray, new Size(workW, workH), 0, 0, InterpolationFlags.Area);

        var scaledPanels = FindPanels(resizedGray, workW, workH);
        ct.ThrowIfCancellationRequested();
        var scaledBubbles = FindBubbles(resizedGray, workW, workH, scaledPanels);

        var scaleX = (double)W / workW;
        var scaleY = (double)H / workH;

        var resultPanels = scaledPanels.Select((p, i) => new SplitPanelDto(
            i + 1,
            ScaleBox(p.Box.X, p.Box.Y, p.Box.Width, p.Box.Height, scaleX, scaleY, W, H),
            ScalePolygon(p.Polygon.Select(pt => new[] { pt.X, pt.Y }), scaleX, scaleY, W, H))).ToList();

        var resultBubbles = scaledBubbles.Select(b => new SplitBubbleDto(
            b.PanelOrder,
            ScaleBox(b.Bbox[0], b.Bbox[1], b.Bbox[2], b.Bbox[3], scaleX, scaleY, W, H),
            ScalePolygon(b.Polygon, scaleX, scaleY, W, H))).ToList();

        return new PanelSplitResult(W, H, resultPanels, resultBubbles);
    }

    private static void ValidateDimensionsBeforeDecode(byte[] bytes)
    {
        using var skStream = new SKMemoryStream(bytes);
        using var codec = SKCodec.Create(skStream);
        if (codec is null) return;

        var info = codec.Info;
        if (info.Width <= 0 || info.Height <= 0 || (long)info.Width * info.Height > MaxImagePixels)
            throw new InvalidImageException("Kích thước ảnh không hợp lệ hoặc vượt quá giới hạn 100 megapixel.");
    }

    private static int[] ScaleBox(int x, int y, int width, int height, double scaleX, double scaleY, int maxW, int maxH)
    {
        var x1 = Math.Clamp((int)Math.Round(x * scaleX), 0, maxW);
        var y1 = Math.Clamp((int)Math.Round(y * scaleY), 0, maxH);
        var x2 = Math.Clamp((int)Math.Round((x + width) * scaleX), x1, maxW);
        var y2 = Math.Clamp((int)Math.Round((y + height) * scaleY), y1, maxH);
        return [x1, y1, x2 - x1, y2 - y1];
    }

    private static int[][] ScalePolygon(IEnumerable<int[]> polygon, double scaleX, double scaleY, int maxW, int maxH) =>
        polygon.Select(pt => new[]
        {
            Math.Clamp((int)Math.Round(pt[0] * scaleX), 0, maxW),
            Math.Clamp((int)Math.Round(pt[1] * scaleY), 0, maxH)
        }).ToArray();

    /// <summary>Khung tìm được: hộp bao (để sắp thứ tự đọc, giữ parity với app.py) + đa giác thật (khung cắt chéo).</summary>
    private sealed record PanelShape(Rect Box, Point[] Polygon);

    // Panels: viền tối → contour ngoài cùng → bbox đủ lớn; chỉ sắp trên → dưới, trái → phải.
    // Thứ tự đọc không tính ở đây (PanelReadingOrder theo hướng của Series).
    private static List<PanelShape> FindPanels(Mat gray, int W, int H)
    {
        // Otsu thay ngưỡng cứng 100: viền xám / scan nhạt vẫn tách được; kẹp [100, 200] để trang gần trắng tinh không bị nhiễu
        using var dark = new Mat();
        var otsu = Cv2.Threshold(gray, dark, 0, 255, ThresholdTypes.BinaryInv | ThresholdTypes.Otsu);
        Cv2.Threshold(gray, dark, Math.Clamp(otsu, 100, 200), 255, ThresholdTypes.BinaryInv);
        // Đóng nét đứt 1-2px trên viền khung (scan / nén JPEG) để contour không hở
        using var kernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(3, 3));
        Cv2.MorphologyEx(dark, dark, MorphTypes.Close, kernel);
        // Tree: contour gốc (Parent = -1) đúng bằng contour của External, nhưng đọc thêm được các "lỗ" bên trong khung
        Cv2.FindContours(dark, out var contours, out var hierarchy, RetrievalModes.Tree, ContourApproximationModes.ApproxSimple);

        // ponytail: ngưỡng diện tích 4% cố định; panel rất nhỏ / không viền cần model (Magi)
        var minArea = 0.04 * W * H;
        var found = new List<PanelShape>();
        for (var i = 0; i < contours.Length; i++)
        {
            if (hierarchy[i].Parent != -1) continue;
            var box = Cv2.BoundingRect(contours[i]);
            if ((long)box.Width * box.Height < minArea) continue;

            var parts = SharedBorderParts(contours, hierarchy, i, minArea);
            if (parts.Count >= 2)
                found.AddRange(parts.Select(c => new PanelShape(Cv2.BoundingRect(c), Simplify(c))));
            else
                found.Add(new PanelShape(box, Simplify(contours[i])));
        }

        return MergeOverlapping(found).OrderBy(p => p.Box.Y).ThenBy(p => p.Box.X).ToList();
    }

    /// <summary>
    /// Khung tranh xám không viền kín (nền sáng, người tối) vỡ thành nhiều mảng tối rời nhau, mỗi mảng thành một "khung".
    /// Khung thật không đè lên nhau, kể cả khung cắt chéo; nên gộp các mảng có bao lồi chồng nhau thành một khung.
    /// Bước này không có trong app.py: các trang mẫu parity không có bao lồi chồng nhau nên kết quả vẫn giống.
    /// </summary>
    private static List<PanelShape> MergeOverlapping(List<PanelShape> shapes)
    {
        var groups = shapes.Select(s => Cv2.ConvexHull(s.Polygon)).ToList();
        var merged = true;
        while (merged)
        {
            merged = false;
            for (var i = 0; i < groups.Count && !merged; i++)
            for (var j = i + 1; j < groups.Count && !merged; j++)
            {
                var overlap = Cv2.IntersectConvexConvex(ToFloat(groups[i]), ToFloat(groups[j]), out _);
                var smaller = Math.Min(Cv2.ContourArea(groups[i]), Cv2.ContourArea(groups[j]));
                if (smaller <= 0 || overlap < 0.1 * smaller) continue;
                groups[i] = Cv2.ConvexHull(groups[i].Concat(groups[j]));
                groups.RemoveAt(j);
                merged = true;
            }
        }

        if (groups.Count == shapes.Count) return shapes;
        return groups.Select(g => shapes.FirstOrDefault(s => Cv2.ConvexHull(s.Polygon).SequenceEqual(g))
            ?? new PanelShape(Cv2.BoundingRect(g), Simplify(g))).ToList();

        static Point2f[] ToFloat(Point[] pts) => pts.Select(p => new Point2f(p.X, p.Y)).ToArray();
    }

    /// <summary>
    /// Nhiều khung dùng chung một đường viền (vd khung chữ nhật bị một nét chéo chia đôi) tạo thành MỘT contour ngoài.
    /// Khi đó ruột các khung là các "lỗ" của contour: nhận là khung riêng nếu có ≥ 2 lỗ lớn, mỗi lỗ là hình lồi sạch
    /// và cộng lại phủ phần lớn khối. Lỗ bị nét vẽ chia vụn (khung có tranh) thì không đạt → giữ nguyên một khung.
    /// </summary>
    // ponytail: heuristic hình học; một nét vẽ thẳng chạy suốt khung (đường chân trời) có thể bị hiểu là rãnh chia khung —
    // Artist xoá/gộp ở bước rà soát; trường hợp khó cần model (Magi)
    private static List<Point[]> SharedBorderParts(Point[][] contours, HierarchyIndex[] hierarchy, int outer, double minArea)
    {
        var holes = new List<Point[]>();
        for (var h = hierarchy[outer].Child; h != -1; h = hierarchy[h].Next)
            if (Cv2.ContourArea(contours[h]) >= minArea) holes.Add(contours[h]);

        if (holes.Count < 2) return [];
        var clean = holes.All(c => Cv2.ContourArea(c) / Cv2.ContourArea(Cv2.ConvexHull(c)) >= 0.9);
        var coverage = holes.Sum(c => Cv2.ContourArea(c)) / Cv2.ContourArea(contours[outer]);
        return clean && coverage >= 0.6 ? holes : [];
    }

    // Đa giác ít đỉnh của khung: khung chữ nhật → 4 đỉnh, khung cắt chéo → hình thang / tam giác...
    private static Point[] Simplify(Point[] contour) =>
        Cv2.ApproxPolyDP(contour, 0.01 * Cv2.ArcLength(contour, true), true);

    // Bong bóng: vùng sáng kín, gần elip, nằm trong một panel
    private static List<SplitBubbleDto> FindBubbles(Mat gray, int W, int H, List<PanelShape> panels)
    {
        using var light = new Mat();
        Cv2.Threshold(gray, light, 200, 255, ThresholdTypes.Binary);
        Cv2.FindContours(light, out var contours, out _, RetrievalModes.CComp, ContourApproximationModes.ApproxSimple);

        var bubbles = new List<SplitBubbleDto>();
        foreach (var c in contours)
        {
            var area = Cv2.ContourArea(c);
            if (area < 0.003 * W * H || c.Length < 5) continue;

            var r = Cv2.BoundingRect(c);
            var ellipse = Cv2.FitEllipse(c);
            var ratio = area / (Math.PI * ellipse.Size.Width * ellipse.Size.Height / 4);
            // Bong bóng có đuôi (cắt đuôi rồi xét elip) / caption chữ nhật (khối đặc) → nhận nếu có chữ bên trong
            // ponytail: heuristic mật độ điểm tối; bong bóng dạng mây/răng cưa hay chữ viết tay rời rạc cần model (Magi)
            var ellipseLike = ratio > 0.85 && ratio < 1.15;
            if (!ellipseLike
                && !((area / Cv2.ContourArea(Cv2.ConvexHull(c)) >= 0.85 || BodyIsEllipse(c, r)) && HasText(gray, c, r)))
                continue;

            double cx = r.X + r.Width / 2.0, cy = r.Y + r.Height / 2.0;
            // Hộp bao của 2 khung cắt chéo chồng lên nhau → xét tâm bong bóng theo đa giác thật trước
            var idx = panels.FindIndex(p => Cv2.PointPolygonTest(p.Polygon, new Point2f((float)cx, (float)cy), false) >= 0);
            if (idx < 0)
                idx = panels.FindIndex(p => p.Box.X <= cx && cx <= p.Box.X + p.Box.Width && p.Box.Y <= cy && cy <= p.Box.Y + p.Box.Height);
            if (idx < 0 || (long)r.Width * r.Height > 0.5 * panels[idx].Box.Width * panels[idx].Box.Height) continue;

            var poly = Cv2.ApproxPolyDP(c, 2, true).Select(pt => new[] { pt.X, pt.Y }).ToArray();
            bubbles.Add(new SplitBubbleDto(idx + 1, [r.X, r.Y, r.Width, r.Height], poly));
        }

        // Viền bong bóng cho 2 contour (trong/ngoài) → giữ cái nằm trong
        static bool Inside(int[] a, int[] b) =>
            a[0] >= b[0] && a[1] >= b[1] && a[0] + a[2] <= b[0] + b[2] && a[1] + a[3] <= b[1] + b[3];

        return bubbles
            .Where(b => !bubbles.Any(o => !ReferenceEquals(o, b) && Inside(o.Bbox, b.Bbox)))
            .OrderBy(b => b.PanelOrder).ThenBy(b => b.Bbox[1])
            .ToList();
    }

    // Mở hình thái với kernel ~1/4 cạnh ngắn: đuôi mảnh bị cắt, thân bong bóng giữ lại → xét elip trên khối lớn nhất
    private static bool BodyIsEllipse(Point[] contour, Rect r)
    {
        using var mask = new Mat(r.Height, r.Width, MatType.CV_8UC1, Scalar.Black);
        Cv2.DrawContours(mask, [contour.Select(p => new Point(p.X - r.X, p.Y - r.Y)).ToArray()], 0, Scalar.White, -1);
        var k = Math.Max(3, Math.Min(r.Width, r.Height) / 4) | 1;
        using var kernel = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(k, k));
        Cv2.MorphologyEx(mask, mask, MorphTypes.Open, kernel);
        Cv2.FindContours(mask, out var parts, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);
        var body = parts.Where(p => p.Length >= 5).MaxBy(p => Cv2.ContourArea(p));
        if (body is null) return false;
        var e = Cv2.FitEllipse(body);
        var ratio = Cv2.ContourArea(body) / (Math.PI * e.Size.Width * e.Size.Height / 4);
        return ratio is > 0.85 and < 1.15;
    }

    // Tỉ lệ điểm tối bên trong contour (lỗ chữ tính vào vì vẽ mask đặc): chữ ≈ 2–40%; trống trơn hay hình vẽ dày thì không
    private static bool HasText(Mat gray, Point[] contour, Rect r)
    {
        using var mask = new Mat(r.Height, r.Width, MatType.CV_8UC1, Scalar.Black);
        Cv2.DrawContours(mask, [contour.Select(p => new Point(p.X - r.X, p.Y - r.Y)).ToArray()], 0, Scalar.White, -1);
        using var roi = new Mat(gray, r);
        using var ink = new Mat();
        Cv2.Threshold(roi, ink, 128, 255, ThresholdTypes.BinaryInv);
        Cv2.Erode(mask, mask, null, iterations: 3); // bỏ viền bong bóng khỏi phép đếm
        Cv2.BitwiseAnd(ink, mask, ink);
        double inside = Cv2.CountNonZero(mask);
        if (inside == 0) return false;
        var density = Cv2.CountNonZero(ink) / inside;
        return density is > 0.02 and < 0.4;
    }
}
