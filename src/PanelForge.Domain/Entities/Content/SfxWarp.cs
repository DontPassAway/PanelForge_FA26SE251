namespace PanelForge.Domain.Entities.Content;

/// <summary>
/// Công thức dáng chữ SFX (plan 14 §3.2) — chuẩn chung cho overlay FE, ảnh xuất FE và ảnh xuất BE.
/// Mỗi grapheme ở vị trí u (0..1 theo bề ngang hộp chữ) được vẽ bằng translate(x, y + Dy) rotate(Angle) scale(Scale).
/// </summary>
public static class SfxWarp
{
    public readonly record struct GlyphTransform(double Dy, double AngleDeg, double Scale);

    /// <summary>Độ cong tối đa theo bề ngang dòng: dáng chữ giống nhau dù chữ dài hay ngắn (góc chỉ phụ thuộc A).</summary>
    public const double MaxBendOfWidth = 0.1;

    /// <summary>Khoảng trống dọc mỗi phía của khối chữ trong hộp; dáng chữ không đẩy tâm grapheme ra ngoài khoảng này.</summary>
    public static double Room(double boxH, double textH) => Math.Max(0, (boxH - textH) / 2);

    /// <summary>
    /// dy = amp·g(u), θ = atan(amp·g'(u)/w), amp = A·min(room, 0.1·w), g ∈ [−1, 1].
    /// Trục y hướng xuống: A &gt; 0 thì <c>arc</c> cong lên (∩), <c>arch</c> võng xuống (∪), <c>rise</c> lên dần sang phải.
    /// </summary>
    /// <param name="w">Bề ngang dòng chữ (px).</param>
    /// <param name="room">Khoảng trống dọc mỗi phía của khối chữ, xem <see cref="Room"/>.</param>
    public static GlyphTransform At(string? warp, double amount, double taper, double u, double w, double room)
    {
        var a = Math.Clamp(amount, -1, 1);
        var taperScale = 1 + Math.Clamp(taper, -1, 1) * (u - 0.5);
        if (warp is null or "none" || a == 0 || w <= 0)
            return new(0, 0, taperScale);

        if (warp == "bulge")
            return new(0, 0, taperScale * (1 + a * 4 * u * (1 - u) * 0.5));

        var (s, c) = (Math.Sin(2 * Math.PI * u), Math.Cos(2 * Math.PI * u));
        var (g, dg) = warp switch
        {
            "arc" => (1 - 8 * u * (1 - u), 16 * u - 8),
            "arch" => (8 * u * (1 - u) - 1, 8 - 16 * u),
            "wave" => (-s, -2 * Math.PI * c),
            "flag" => (-1.25 * u * s, -1.25 * (s + 2 * Math.PI * u * c)),
            "rise" => (1 - 2 * u, -2.0),
            _ => throw new ArgumentException($"Dáng chữ '{warp}' không hợp lệ.", nameof(warp))
        };
        var amp = a * Math.Min(Math.Max(0, room), MaxBendOfWidth * w);
        return new(amp * g, Math.Atan(amp * dg / w) * 180 / Math.PI, taperScale);
    }

    /// <summary>
    /// Hộp bao (toạ độ trong hộp chữ, gốc ở góc trên-trái) của các grapheme sau biến đổi, plan 14 §3.2:
    /// dòng căn giữa hộp, mỗi grapheme là ô <paramref name="glyphWidthPx"/> × cỡ chữ quay quanh tâm.
    /// Bề ngang grapheme là ước lượng (chưa có font thật) nên chỉ dùng cho cảnh báo, không dùng để vẽ.
    /// </summary>
    public static (double Left, double Top, double Right, double Bottom) GlyphBounds(
        IReadOnlyList<string> lines, TextStyle style, double fontPx, double glyphWidthPx, double lineHeightPx,
        double boxW, double boxH)
    {
        double left = double.MaxValue, top = double.MaxValue, right = double.MinValue, bottom = double.MinValue;
        var spacing = (style.LetterSpacing ?? 0) * fontPx;
        var skew = Math.Tan((style.Skew ?? 0) * Math.PI / 180);
        var firstLineY = boxH / 2 - (lines.Count - 1) * lineHeightPx / 2;
        var room = Room(boxH, lines.Count * lineHeightPx);
        for (var i = 0; i < lines.Count; i++)
        {
            var count = new System.Globalization.StringInfo(lines[i]).LengthInTextElements;
            if (count == 0) continue;
            var lineW = count * glyphWidthPx + (count - 1) * spacing;
            var startX = boxW / 2 - lineW / 2;
            for (var g = 0; g < count; g++)
            {
                var cx = g * (glyphWidthPx + spacing) + glyphWidthPx / 2;
                var t = At(style.Warp, style.WarpAmount ?? 0, style.Taper ?? 0, lineW > 0 ? cx / lineW : 0.5, lineW, room);
                var rad = t.AngleDeg * Math.PI / 180;
                var (cos, sin) = (Math.Cos(rad), Math.Sin(rad));
                var (ox, oy) = (startX + cx, firstLineY + i * lineHeightPx + t.Dy);
                foreach (var (px, py) in new[] { (-1d, -1d), (1d, -1d), (1d, 1d), (-1d, 1d) })
                {
                    // scale → skew (theo trục ngang, như canvas.Skew(-skew, 0)) → rotate → translate
                    var y0 = py * fontPx / 2 * t.Scale;
                    var x0 = px * glyphWidthPx / 2 * t.Scale - skew * y0;
                    var x = ox + x0 * cos - y0 * sin;
                    var y = oy + x0 * sin + y0 * cos;
                    left = Math.Min(left, x); right = Math.Max(right, x);
                    top = Math.Min(top, y); bottom = Math.Max(bottom, y);
                }
            }
        }
        return left == double.MaxValue ? (boxW / 2, boxH / 2, boxW / 2, boxH / 2) : (left, top, right, bottom);
    }
}
