using System.Globalization;
using System.Collections.Concurrent;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Domain.Entities.Content;
using SkiaSharp;

namespace PanelForge.Infrastructure.Exports;

/// <summary>
/// Vẽ lớp chữ lên ảnh trang bằng SkiaSharp, cùng quy tắc với FE `shared/lib/lettering/balloonRender.ts` + `textStyle.ts`
/// (sửa một bên thì sửa cả bên kia). Toạ độ element là px trên khổ trang (hoặc % khi width/height ≤ 100, cùng quy tắc FE),
/// được co theo kích thước ảnh trang. Font lấy từ thư mục <c>Exports/Fonts</c> cạnh DLL (vd <c>Mali-Regular.ttf</c>);
/// thiếu file thì dùng font hệ thống cùng tên hoặc font mặc định, nên chữ có thể lệch nhẹ so với trình duyệt.
/// </summary>
public sealed class SkiaPageLetteringCompositor : IPageLetteringCompositor
{
    private const double LetteringPadding = 12; // FE LETTERING_PADDING_PX
    private static readonly string FontDir = Path.Combine(AppContext.BaseDirectory, "Exports", "Fonts");
    private static readonly ConcurrentDictionary<string, SKTypeface> Typefaces = new();

    public ExportPageImage Compose(
        ExportPageImage page, int pageWidthPx, int pageHeightPx, IReadOnlyList<ExportLetteringElement> elements)
    {
        var texts = elements.Where(e => !string.IsNullOrWhiteSpace(e.Text)).OrderBy(e => e.ZIndex).ToList();
        if (texts.Count == 0) return page;

        using var bitmap = (SkiaDecodeGuard.WithinLimit(page.Content) ? SKBitmap.Decode(page.Content) : null)
                           ?? throw new InvalidOperationException($"Ảnh trang {page.PageNumber} hỏng hoặc không đọc được.");
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Scale(bitmap.Width / (float)Math.Max(1, pageWidthPx), bitmap.Height / (float)Math.Max(1, pageHeightPx));
            foreach (var el in texts) DrawElement(canvas, el, pageWidthPx, pageHeightPx);
            foreach (var el in texts.Where(e => e.Gloss is not null)) DrawGloss(canvas, el.Gloss!);
            canvas.Flush();
        }

        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return page with { Content = data.ToArray(), ContentType = "image/png" };
    }

    public ExportPageImage ComposePanels(int pageNumber, int pageWidthPx, int pageHeightPx, IReadOnlyList<PagePanelLayer> panels)
    {
        var info = new SKImageInfo(Math.Max(1, pageWidthPx), Math.Max(1, pageHeightPx));
        using var surface = SKSurface.Create(info);
        var canvas = surface.Canvas;
        canvas.Clear(SKColors.White);
        using var paint = new SKPaint { IsAntialias = true };
        var sampling = new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear);

        foreach (var panel in panels)
        {
            var bounds = SKRect.Create((float)panel.X, (float)panel.Y, (float)panel.Width, (float)panel.Height);
            using var clip = PanelPath(panel, bounds);

            if (panel.Content is { } content)
            {
                using var image = SkiaDecodeGuard.WithinLimit(content) ? SKImage.FromEncodedData(content) : null;
                if (image is not null)
                {
                    // "contain": giữ tỉ lệ, căn giữa trong hộp khung (FE containRect)
                    var scale = Math.Min(bounds.Width / image.Width, bounds.Height / image.Height);
                    var w = image.Width * scale;
                    var h = image.Height * scale;
                    var dest = SKRect.Create(bounds.MidX - w / 2, bounds.MidY - h / 2, w, h);
                    canvas.Save();
                    canvas.ClipPath(clip, antialias: true);
                    canvas.DrawImage(image, dest, sampling, paint);
                    canvas.Restore();
                }
                else
                {
                    DrawPlaceholder(canvas, bounds);
                }
            }

            if (!panel.Borderless)
            {
                using var border = new SKPaint
                {
                    IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 2, Color = SKColor.Parse("#171717")
                };
                canvas.DrawPath(clip, border);
            }
        }

        canvas.Flush();
        using var snapshot = surface.Snapshot();
        using var data = snapshot.Encode(SKEncodedImageFormat.Png, 100);
        return new ExportPageImage(pageNumber, data.ToArray(), "image/png");
    }

    /// <summary>Đường khung: đa giác theo corners (0–1 trong hộp) nếu có ≥ 3 góc, ngược lại hình chữ nhật (FE getPanelClipPoints).</summary>
#pragma warning disable CS0618 // Type or member is obsolete (SKPath mutations migrating to SKPathBuilder in SkiaSharp 4)
    private static SKPath PanelPath(PagePanelLayer panel, SKRect bounds)
    {
        var path = new SKPath();
        if (panel.Corners is { Count: >= 3 } corners)
        {
            path.MoveTo(bounds.Left + (float)corners[0].X * bounds.Width, bounds.Top + (float)corners[0].Y * bounds.Height);
            foreach (var c in corners.Skip(1))
                path.LineTo(bounds.Left + (float)c.X * bounds.Width, bounds.Top + (float)c.Y * bounds.Height);
            path.Close();
        }
        else
        {
            path.AddRect(bounds);
        }
        return path;
    }
#pragma warning restore CS0618

    private static void DrawPlaceholder(SKCanvas canvas, SKRect bounds)
    {
        using var fill = new SKPaint { Color = SKColor.Parse("#F4F4F5") };
        canvas.DrawRect(bounds, fill);
        using var dash = new SKPaint
        {
            IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 2, Color = SKColor.Parse("#A1A1AA"),
            PathEffect = SKPathEffect.CreateDash([10, 8], 0)
        };
        canvas.DrawRect(bounds, dash);
    }

    // ── Giao diện bóng: mặc định theo loại (FE defaultAppearance), ghi đè bằng trường đã lưu trong TextStyle ──

    public sealed record Appearance(string Shape, string FillColor, double FillOpacity, string BorderColor, double BorderWidth);

    public static Appearance ResolveAppearance(string elementType, TextStyle? s)
    {
        var t = elementType.ToUpperInvariant();
        var d = t.Contains("NARRATION") || t.Contains("CAPTION") ? new Appearance("box", "#FFFBEB", 1, "#171717", 2.5)
            : t.Contains("SFX") || t.Contains("SOUND") ? new Appearance("none", "#FEF2F2", 1, "#DC2626", 2.5)
            : t.Contains("THOUGHT") ? new Appearance("cloud", "#FFFFFF", 1, "#171717", 2.5)
            : new Appearance("oval", "#FFFFFF", 1, "#171717", 2.5);
        return s is null ? d : new Appearance(
            s.BalloonShape ?? d.Shape, s.FillColor ?? d.FillColor, s.FillOpacity ?? d.FillOpacity,
            s.BorderColor ?? d.BorderColor, s.BorderWidth ?? d.BorderWidth);
    }

    /// <summary>Kiểu chữ hiệu lực: kiểu đã lưu, không có thì preset mặc định theo loại (FE resolveTextStyle).</summary>
    public static TextStyle ResolveTextStyle(string elementType, TextStyle? s) => s ?? elementType switch
    {
        "NARRATION_BOX" => new TextStyle("Be Vietnam Pro", 22, Italic: true, Align: "left", Color: "#171717", LineHeight: 1.3),
        "THOUGHT_BALLOON" => new TextStyle("Patrick Hand", 24, Italic: true, Color: "#171717", LineHeight: 1.3),
        "SOUND_EFFECT" => new TextStyle("Bangers", 56, Bold: true, Color: "#DC2626", StrokeColor: "#FFFFFF", StrokeWidth: 4, LineHeight: 1.0),
        _ => new TextStyle("Mali", 26, Color: "#171717", LineHeight: 1.3)
    };

    public static (double X, double Y, double W, double H) ResolveRect(ExportLetteringElement el, int pageW, int pageH) =>
        el.Width <= 100 || el.Height <= 100
            ? (el.X / 100 * pageW, el.Y / 100 * pageH, el.Width / 100 * pageW, el.Height / 100 * pageH)
            : (el.X, el.Y, el.Width, el.Height);

    private static void DrawElement(SKCanvas canvas, ExportLetteringElement el, int pageW, int pageH)
    {
        var (x, y, w, h) = ResolveRect(el, pageW, pageH);
        var style = ResolveTextStyle(el.ElementType, el.Style);
        var ap = ResolveAppearance(el.ElementType, el.Style);
        double tailX = el.Style?.TailX ?? Math.Round(w / 2), tailY = el.Style?.TailY ?? Math.Round(h + 35);

        canvas.Save();
        canvas.Translate((float)(x + w / 2), (float)(y + h / 2));
        canvas.RotateDegrees((float)el.Rotation);
        canvas.Translate((float)(-w / 2), (float)(-h / 2));

        using (var shape = BalloonPath(ap.Shape, w, h, tailX, tailY))
        {
            if (shape is not null)
            {
                var dots = ap.Shape == "cloud" ? ThoughtTailDots(w, h, tailX, tailY) : [];
                if (ap.FillOpacity > 0)
                {
                    using var fill = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, Color = Color(ap.FillColor, ap.FillOpacity) };
                    canvas.DrawPath(shape, fill);
                    foreach (var d in dots) canvas.DrawCircle(d.X, d.Y, d.R, fill);
                }
                if (ap.BorderWidth > 0)
                {
                    using var stroke = new SKPaint
                    {
                        IsAntialias = true, Style = SKPaintStyle.Stroke, Color = Color(ap.BorderColor, 1), StrokeWidth = (float)ap.BorderWidth
                    };
                    canvas.DrawPath(shape, stroke);
                    foreach (var d in dots) canvas.DrawCircle(d.X, d.Y, d.R, stroke);
                }
            }
        }

        using var font = NewFont(Typeface(style), style.FontSize);
        var glyphs = style.HasGlyphEffects;
        var maxScale = glyphs ? GlyphMaxScale(style) : 1;
        var layout = LayoutBalloon(el.Text.Trim(), style, ap.Shape, w, h, (s, size) =>
        {
            font.Size = size;
            return glyphs ? (float)(GlyphAdvances(s, font, style).Sum() * maxScale) : font.MeasureText(s);
        });
        font.Size = (float)layout.FontSize;
        var align = style.Align switch { "left" => SKTextAlign.Left, "right" => SKTextAlign.Right, _ => SKTextAlign.Center };
        var tx = align switch
        {
            SKTextAlign.Left => layout.Area.X,
            SKTextAlign.Right => layout.Area.X + layout.Area.W,
            _ => layout.Area.X + layout.Area.W / 2
        };
        var metrics = font.Metrics;
        var middleToBaseline = -(metrics.Ascent + metrics.Descent) / 2; // giống textBaseline = 'middle' của canvas
        var top = layout.Area.Y + layout.Area.H / 2 - layout.TextHeight / 2 + layout.LineHeight / 2;

        var textOpacity = style.TextOpacity ?? 1;
        using var textFill = textOpacity > 0 ? new SKPaint { IsAntialias = true, Color = Color(style.Color, textOpacity) } : null;
        using var textStroke = style is { StrokeColor: not null, StrokeWidth: > 0 }
            ? new SKPaint
            {
                IsAntialias = true, Style = SKPaintStyle.Stroke, Color = Color(style.StrokeColor, 1),
                StrokeWidth = style.StrokeWidth * 2, StrokeJoin = SKStrokeJoin.Round
            }
            : null;
        // Viền kép: viền ngoài vẽ trước, bao ngoài viền trong (độ dày cộng dồn).
        using var outerStroke = style is { OuterStrokeColor: not null, OuterStrokeWidth: > 0 }
            ? new SKPaint
            {
                IsAntialias = true, Style = SKPaintStyle.Stroke, Color = Color(style.OuterStrokeColor, 1),
                StrokeWidth = (float)((style.StrokeWidth + style.OuterStrokeWidth!.Value) * 2), StrokeJoin = SKStrokeJoin.Round
            }
            : null;
        // Vẽ từng lượt cho cả khối chữ: viền của chữ sau không được đè lên ruột chữ trước khi các chữ chạm nhau.
        foreach (var paint in new[] { outerStroke, textStroke, textFill })
        {
            if (paint is null) continue;
            for (var i = 0; i < layout.Lines.Count; i++)
            {
                var by = (float)(top + i * layout.LineHeight + middleToBaseline);
                if (glyphs) DrawGlyphLine(canvas, layout.Lines[i], tx, by, align, font, style, SfxWarp.Room(h, layout.TextHeight), paint);
                else canvas.DrawText(layout.Lines[i], (float)tx, by, align, font, paint);
            }
        }

        canvas.Restore();
    }

    /// <summary>Các grapheme của một dòng (chữ có dấu tổ hợp, emoji ghép vẫn là một khối).</summary>
    public static List<string> Graphemes(string text)
    {
        var list = new List<string>();
        var e = StringInfo.GetTextElementEnumerator(text);
        while (e.MoveNext()) list.Add(e.GetTextElement());
        return list;
    }

    /// <summary>Bước tiến từng grapheme ở cỡ gốc, cộng giãn chữ (em) vào mọi grapheme trừ cái cuối.</summary>
    private static List<double> GlyphAdvances(string line, SKFont font, TextStyle style)
    {
        var gs = Graphemes(line);
        var spacing = (style.LetterSpacing ?? 0) * font.Size;
        return gs.Select((g, i) => font.MeasureText(g) + (i < gs.Count - 1 ? spacing : 0)).ToList();
    }

    /// <summary>Hệ số phóng lớn nhất của một grapheme, để đo tràn theo hộp sau biến dạng.</summary>
    public static double GlyphMaxScale(TextStyle style)
    {
        var taper = 1 + Math.Abs(style.Taper ?? 0) / 2;
        var bulge = style.Warp == "bulge" ? 1 + Math.Max(0, style.WarpAmount ?? 0) / 2 : 1;
        return taper * bulge;
    }

    /// <summary>
    /// Vẽ một dòng theo từng grapheme (plan 14 §3.2): u là tâm grapheme trên bề ngang dòng,
    /// mỗi grapheme translate(x, baseline + Dy) → rotate(Angle) → skew → scale(Scale).
    /// </summary>
    private static void DrawGlyphLine(SKCanvas canvas, string line, double anchorX, float baseline, SKTextAlign align,
        SKFont font, TextStyle style, double room, SKPaint paint)
    {
        var gs = Graphemes(line);
        if (gs.Count == 0) return;
        var adv = GlyphAdvances(line, font, style);
        var lineW = adv.Sum();
        var startX = align switch
        {
            SKTextAlign.Left => anchorX,
            SKTextAlign.Right => anchorX - lineW,
            _ => anchorX - lineW / 2
        };
        var skew = (float)Math.Tan((style.Skew ?? 0) * Math.PI / 180);
        var spacing = (style.LetterSpacing ?? 0) * font.Size;
        var x = 0d;
        for (var i = 0; i < gs.Count; i++)
        {
            var glyphW = adv[i] - (i < gs.Count - 1 ? spacing : 0);
            var cx = x + glyphW / 2;
            var u = lineW > 0 ? cx / lineW : 0.5;
            var t = SfxWarp.At(style.Warp, style.WarpAmount ?? 0, style.Taper ?? 0, u, lineW, room);
            canvas.Save();
            canvas.Translate((float)(startX + cx), (float)(baseline + t.Dy));
            canvas.RotateDegrees((float)t.AngleDeg);
            if (skew != 0) canvas.Skew(-skew, 0);
            canvas.Scale((float)t.Scale);
            canvas.DrawText(gs[i], 0, 0, SKTextAlign.Center, font, paint);
            canvas.Restore();
            x += adv[i];
        }
    }

    /// <summary>Chú thích SFX giữ gốc: một dòng, căn giữa quanh điểm neo, viền trắng mỏng để đọc được trên tranh.</summary>
    private static void DrawGloss(SKCanvas canvas, ExportGloss g)
    {
        using var font = NewFont(Typeface(g.FontFamily, false, false), g.FontSize);
        var baseline = (float)(g.Y - font.Metrics.Ascent);
        using var halo = new SKPaint
        {
            IsAntialias = true, Style = SKPaintStyle.Stroke, Color = SKColors.White,
            StrokeWidth = Math.Max(2f, g.FontSize / 5f), StrokeJoin = SKStrokeJoin.Round
        };
        using var fill = new SKPaint { IsAntialias = true, Color = SKColors.Black };
        canvas.DrawText(g.Text, (float)g.X, baseline, SKTextAlign.Center, font, halo);
        canvas.DrawText(g.Text, (float)g.X, baseline, SKTextAlign.Center, font, fill);
    }

    // ── Bố trí chữ (FE balloonRender.ts: textSafeArea / wrapDiamond / layoutText / fitFontSize / layoutBalloonText) ──

    /// <summary>Đo bề rộng chuỗi ở một cỡ chữ (px trang).</summary>
    public delegate float MeasureAt(string text, float fontSize);

    public sealed record TextLayout(
        IReadOnlyList<string> Lines, (double X, double Y, double W, double H) Area, double LineHeight, double TextHeight, bool Overflow,
        double FontSize);

    private static readonly string[] EllipticShapes = ["oval", "cloud", "spiky"];

    private static double Inset(string shape) =>
        shape is "oval" or "cloud" ? Math.Sqrt(0.5) : shape == "spiky" ? 0.82 * Math.Sqrt(0.5) : 1;

    public static (double X, double Y, double W, double H) SafeArea(string shape, double w, double h)
    {
        var k = Inset(shape);
        var pad = k == 1 ? LetteringPadding : 4;
        double aw = Math.Max(1, w * k - pad * 2), ah = Math.Max(1, h * k - pad * 2);
        return ((w - aw) / 2, (h - ah) / 2, aw, ah);
    }

    /// <summary>Bán trục vùng chữ bên trong viền cong: chừa lề cho nét viền, mây gợn và răng cưa.</summary>
    private static (double Rx, double Ry) InnerEllipse(string shape, double w, double h)
    {
        var k = shape == "spiky" ? 0.74 : 0.9;
        return (Math.Max(1, w / 2 * k - 4), Math.Max(1, h / 2 * k - 4));
    }

    /// <summary>Bề rộng dùng được của từng dòng khi n dòng cao lh xếp giữa elip (rx, ry); 0 = chạm mép trên/dưới.</summary>
    public static double[] EllipseLineWidths(int n, double lh, double rx, double ry) =>
        Enumerable.Range(0, n).Select(i =>
        {
            var edge = Math.Abs((i - (n - 1) / 2.0) * lh) + lh / 2;
            return edge >= ry ? 0 : 2 * rx * Math.Sqrt(1 - Math.Pow(edge / ry, 2));
        }).ToArray();

    private static List<string>? WrapToWidths(string[] words, double[] widths, Func<string, float> measure)
    {
        var lines = new List<string>();
        var line = "";
        foreach (var word in words)
        {
            var candidate = line.Length > 0 ? $"{line} {word}" : word;
            if (measure(candidate) <= widths[lines.Count]) { line = candidate; continue; }
            if (line.Length == 0) return null;
            lines.Add(line);
            if (lines.Count >= widths.Length || measure(word) > widths[lines.Count]) return null;
            line = word;
        }
        lines.Add(line);
        return lines;
    }

    private static List<string>? WrapInEllipse(string[] words, double lh, double rx, double ry, Func<string, float> measure)
    {
        var maxLines = (int)Math.Floor(2 * ry / lh);
        for (var n = 1; n <= maxLines; n++)
        {
            var widths = EllipseLineWidths(n, lh, rx, ry);
            if (widths.Any(x => x <= 0)) break;
            var lines = WrapToWidths(words, widths, measure);
            if (lines is not null) return lines;
        }
        return null;
    }

    /// <summary>Ngắt dòng hình thoi theo elip nhỏ nhất còn chứa câu; null = không vừa.</summary>
    public static List<string>? WrapDiamond(string text, double lh, double rx, double ry, Func<string, float> measure)
    {
        var words = text.Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return [""];
        var best = WrapInEllipse(words, lh, rx, ry, measure);
        if (best is null) return null;
        double lo = 0.2, hi = 1;
        for (var i = 0; i < 10; i++)
        {
            var mid = (lo + hi) / 2;
            var tighter = WrapInEllipse(words, lh, rx * mid, ry * mid, measure);
            if (tighter is not null) { best = tighter; hi = mid; }
            else lo = mid;
        }
        return best;
    }

    /// <summary>Bố trí chữ đúng cỡ <paramref name="fontSize"/> (mặc định cỡ đã chọn), không tự thu nhỏ; tràn thì Overflow.</summary>
    public static TextLayout Layout(string text, TextStyle style, string shape, double w, double h, MeasureAt measureAt, double? fontSize = null)
    {
        var size = fontSize ?? style.FontSize;
        var lineHeight = size * style.LineHeight;
        Func<string, float> measure = s => measureAt(s, (float)size);

        // Bóng cong: xếp theo lòng elip
        if (EllipticShapes.Contains(shape) && !text.Contains('\n'))
        {
            var (rx, ry) = InnerEllipse(shape, w, h);
            var area = (w / 2 - rx, h / 2 - ry, rx * 2, ry * 2);
            var lines = WrapDiamond(text, lineHeight, rx, ry, measure);
            if (lines is not null) return new TextLayout(lines, area, lineHeight, lines.Count * lineHeight, false, size);
            var fallback = WrapLines(text, area.Item3, measure);
            return new TextLayout(fallback, area, lineHeight, fallback.Count * lineHeight, true, size);
        }

        var safe = SafeArea(shape, w, h);
        var wrapped = WrapLines(text, safe.W, measure);
        var textHeight = wrapped.Count * lineHeight;
        return new TextLayout(wrapped, safe, lineHeight, textHeight, textHeight > safe.H + 1, size);
    }

    /// <summary>Cỡ chữ lớn nhất (TextStyle.MinFontSize..MaxFontSize) còn vừa bóng.</summary>
    public static int FitFontSize(string text, TextStyle style, string shape, double w, double h, MeasureAt measureAt)
    {
        int lo = TextStyle.MinFontSize, hi = TextStyle.MaxFontSize;
        if (Layout(text, style, shape, w, h, measureAt, lo).Overflow) return lo;
        while (lo < hi)
        {
            var mid = (lo + hi + 1) / 2;
            if (Layout(text, style, shape, w, h, measureAt, mid).Overflow) hi = mid - 1;
            else lo = mid;
        }
        return lo;
    }

    /// <summary>Như FE layoutBalloonText: tràn thì thu nhỏ tới cỡ lớn nhất còn vừa, không vượt cỡ đã chọn.</summary>
    public static TextLayout LayoutBalloon(string text, TextStyle style, string shape, double w, double h, MeasureAt measureAt)
    {
        var layout = Layout(text, style, shape, w, h, measureAt);
        if (!layout.Overflow) return layout;
        var size = Math.Min(style.FontSize, FitFontSize(text, style, shape, w, h, measureAt));
        return Layout(text, style, shape, w, h, measureAt, size);
    }

    /// <summary>Giữ xuống dòng thủ công, ngắt theo từ, từ quá dài cắt theo ký tự (Unicode scalar, như Array.from).</summary>
    public static List<string> WrapLines(string text, double maxW, Func<string, float> measure)
    {
        var lines = new List<string>();
        foreach (var paragraph in text.Replace("\r\n", "\n").Split('\n'))
        {
            var line = "";
            foreach (var word in paragraph.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries))
            {
                var candidate = line.Length > 0 ? $"{line} {word}" : word;
                if (measure(candidate) <= maxW) { line = candidate; continue; }
                if (line.Length > 0) lines.Add(line);
                line = "";
                if (measure(word) <= maxW) { line = word; continue; }
                foreach (var rune in word.EnumerateRunes())
                {
                    var ch = rune.ToString();
                    if (line.Length > 0 && measure(line + ch) > maxW) { lines.Add(line); line = ch; }
                    else line += ch;
                }
            }
            lines.Add(line);
        }
        return lines;
    }

    // ── Hình bóng (FE createSpeechBalloonPath / createThoughtBalloonPath / createShoutBalloonPath) ──

#pragma warning disable CS0618 // Type or member is obsolete (SKPath mutations migrating to SKPathBuilder in SkiaSharp 4)
    public static SKPath? BalloonPath(string shape, double w, double h, double tailX, double tailY)
    {
        double cx = w / 2, cy = h / 2, rx = w / 2, ry = h / 2;
        switch (shape)
        {
            case "oval":
            {
                var p = new SKPath();
                double dx = tailX - cx, dy = tailY - cy;
                if (Math.Sqrt(dx * dx + dy * dy) <= Math.Min(rx, ry) * 0.95)
                {
                    p.AddOval(SKRect.Create(0, 0, (float)w, (float)h));
                    return p;
                }
                var angle = Math.Atan2(dy, dx);
                var baseAngle = Math.Min(0.35, Math.Max(0.14, 20 / Math.Max(rx, ry)));
                double a1 = angle + baseAngle, a2 = angle - baseAngle;
                p.MoveTo((float)(cx + rx * Math.Cos(a1)), (float)(cy + ry * Math.Sin(a1)));
                p.ArcTo((float)rx, (float)ry, 0, SKPathArcSize.Large, SKPathDirection.Clockwise,
                    (float)(cx + rx * Math.Cos(a2)), (float)(cy + ry * Math.Sin(a2)));
                p.LineTo((float)tailX, (float)tailY);
                p.Close();
                return p;
            }
            case "cloud":
            {
                const int lobes = 12;
                var pts = Enumerable.Range(0, lobes).Select(i =>
                {
                    var th = i * 2 * Math.PI / lobes;
                    return new SKPoint(
                        (float)(cx + rx * (1 + 0.05 * Math.Sin(th * lobes)) * Math.Cos(th)),
                        (float)(cy + ry * (1 + 0.05 * Math.Cos(th * lobes)) * Math.Sin(th)));
                }).ToList();
                var p = new SKPath();
                p.MoveTo(pts[0]);
                for (var i = 0; i < lobes; i++)
                {
                    var mid = (i + 0.5) * 2 * Math.PI / lobes;
                    p.QuadTo(new SKPoint((float)(cx + rx * 1.12 * Math.Cos(mid)), (float)(cy + ry * 1.12 * Math.Sin(mid))), pts[(i + 1) % lobes]);
                }
                p.Close();
                return p;
            }
            case "spiky":
            {
                const int spikes = 18;
                var p = new SKPath();
                for (var i = 0; i < spikes * 2; i++)
                {
                    var a = i * Math.PI / spikes;
                    var f = i % 2 == 0 ? 1.05 : 0.82;
                    var pt = new SKPoint((float)(cx + rx * f * Math.Cos(a)), (float)(cy + ry * f * Math.Sin(a)));
                    if (i == 0) p.MoveTo(pt); else p.LineTo(pt);
                }
                p.Close();
                return p;
            }
            case "box":
            {
                var p = new SKPath();
                p.AddRect(SKRect.Create(0, 0, (float)w, (float)h));
                return p;
            }
            default:
                return null;
        }
    }
#pragma warning restore CS0618

    private static List<(float X, float Y, float R)> ThoughtTailDots(double w, double h, double tailX, double tailY)
    {
        double cx = w / 2, cy = h / 2;
        var angle = Math.Atan2(tailY - cy, tailX - cx);
        double sx = cx + w / 2 * 0.95 * Math.Cos(angle), sy = cy + h / 2 * 0.95 * Math.Sin(angle);
        return new[] { (T: 0.3, R: 8f), (T: 0.65, R: 5f), (T: 0.95, R: 3.5f) }
            .Select(d => ((float)(sx + (tailX - sx) * d.T), (float)(sy + (tailY - sy) * d.T), d.R)).ToList();
    }

    // ── Màu, font ──

    private static SKColor Color(string hex, double opacity)
    {
        var c = SKColor.TryParse(hex, out var parsed) ? parsed : SKColors.Black;
        return c.WithAlpha((byte)Math.Round(Math.Clamp(opacity, 0, 1) * 255));
    }

    /// <summary>Tắt hinting: FreeType (Linux) chỉnh nét theo lưới điểm ảnh làm chữ rộng ra, lệch với Windows và bản xem trước.</summary>
    private static SKFont NewFont(SKTypeface typeface, float size) =>
        new(typeface, size) { Subpixel = true, Hinting = SKFontHinting.None };

    private static SKTypeface Typeface(TextStyle s) => Typeface(s.FontFamily, s.Bold, s.Italic);

    private static SKTypeface Typeface(string family, bool bold, bool italic)
    {
        var s = (FontFamily: family, Bold: bold, Italic: italic);
        var variant = (s.Bold, s.Italic) switch
        {
            (true, true) => "BoldItalic", (true, false) => "Bold", (false, true) => "Italic", _ => "Regular"
        };
        return Typefaces.GetOrAdd($"{s.FontFamily}|{variant}", _ =>
        {
            var name = s.FontFamily.Replace(" ", "");
            var file = Path.Combine(FontDir, $"{name}-{variant}.ttf");
            var regular = Path.Combine(FontDir, $"{name}-Regular.ttf");
            var style = new SKFontStyle(
                s.Bold ? SKFontStyleWeight.Bold : SKFontStyleWeight.Normal, SKFontStyleWidth.Normal,
                s.Italic ? SKFontStyleSlant.Italic : SKFontStyleSlant.Upright);
            return (File.Exists(file) ? SKTypeface.FromFile(file) : null)
                   ?? (File.Exists(regular) ? SKTypeface.FromFile(regular) : null)
                   ?? SKFontManager.Default.MatchFamily(s.FontFamily, style)
                   ?? SKTypeface.Default;
        });
    }
}
