namespace PanelForge.Domain.Entities.Content;

/// <summary>
/// Công thức dáng chữ SFX (plan 14 §3.2) — chuẩn chung cho overlay FE, ảnh xuất FE và ảnh xuất BE.
/// Mỗi grapheme ở vị trí u (0..1 theo bề ngang hộp chữ) được vẽ bằng translate(x, y + Dy) rotate(Angle) scale(Scale).
/// </summary>
public static class SfxWarp
{
    public readonly record struct GlyphTransform(double Dy, double AngleDeg, double Scale);

    /// <param name="w">Bề ngang hộp chữ (px).</param>
    /// <param name="h">Chiều cao hộp chữ (px).</param>
    public static GlyphTransform At(string? warp, double amount, double taper, double u, double w, double h)
    {
        var a = Math.Clamp(amount, -1, 1);
        var taperScale = 1 + Math.Clamp(taper, -1, 1) * (u - 0.5);
        if (warp is null or "none" || a == 0 || w <= 0)
            return new(0, 0, taperScale);

        if (warp == "bulge")
            return new(0, 0, taperScale * (1 + a * 4 * u * (1 - u) * 0.5));

        var (f, df) = warp switch
        {
            "arc" => (4 * u * (1 - u), 4 - 8 * u),
            "arch" => (-4 * u * (1 - u), -(4 - 8 * u)),
            "wave" => (Math.Sin(2 * Math.PI * u) / 2, Math.PI * Math.Cos(2 * Math.PI * u)),
            "flag" => (Math.Sin(2 * Math.PI * u) * u, Math.Sin(2 * Math.PI * u) + 2 * Math.PI * u * Math.Cos(2 * Math.PI * u)),
            "rise" => (u - 0.5, 1.0),
            _ => throw new ArgumentException($"Dáng chữ '{warp}' không hợp lệ.", nameof(warp))
        };
        // Đúng nguyên văn §3.2 (trục y của canvas hướng xuống): dy = A·h·f(u), θ = atan(A·h·f'(u)/w)
        var dy = a * h * f;
        var angle = Math.Atan(a * h * df / w) * 180 / Math.PI;
        return new(dy, angle, taperScale);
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
        for (var i = 0; i < lines.Count; i++)
        {
            var count = new System.Globalization.StringInfo(lines[i]).LengthInTextElements;
            if (count == 0) continue;
            var lineW = count * glyphWidthPx + (count - 1) * spacing;
            var startX = boxW / 2 - lineW / 2;
            for (var g = 0; g < count; g++)
            {
                var cx = g * (glyphWidthPx + spacing) + glyphWidthPx / 2;
                var t = At(style.Warp, style.WarpAmount ?? 0, style.Taper ?? 0, lineW > 0 ? cx / lineW : 0.5, lineW, boxH);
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
