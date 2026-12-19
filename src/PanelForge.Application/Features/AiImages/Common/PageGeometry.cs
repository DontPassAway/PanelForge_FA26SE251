using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PanelForge.Application.Common;
using PanelForge.Domain.Entities.Content;

namespace PanelForge.Application.Features.AiImages.Common;

public sealed record PageCanvas(int Width, int Height);
public sealed record PageSlot(Guid PanelId, int ReadingOrder, double X, double Y, double W, double H);

public sealed record PageGeometry(int PageWidthPx, int PageHeightPx, PageCanvas Canvas, IReadOnlyList<PageSlot> Slots)
{
    private const double MinAspectFit = 0.75;
    private const double MaxEdgeMismatchPx = 1.5;
    public const int BorderPx = 2;
    private const int MinGutterPx = BorderPx + 2;
    private const int MinSlotPx = 160;

    // Thứ tự ưu tiên khi nhiều ô có lỗi khác nhau.
    private enum Issue { Invalid, Ambiguous, ZeroArea, Corners, Borderless, Edge, Overlap, Gutter }

    private static Result<PageGeometry> Failure(Issue issue, IEnumerable<Guid> ids)
    {
        var (code, message) = issue switch
        {
            Issue.Invalid => ("PANEL_BOX_INVALID", "Hãy sửa khung trang để có đủ tọa độ và kích thước hợp lệ."),
            Issue.Ambiguous => ("PANEL_UNIT_AMBIGUOUS", "Hãy sửa khung trang để tọa độ và đơn vị đo nhất quán."),
            Issue.ZeroArea => ("PANEL_ZERO_AREA", "Hãy tăng chiều rộng và chiều cao khung lên trên 0."),
            Issue.Corners => ("PANEL_NOT_RECTANGULAR", "Khung xiên chưa được hỗ trợ. Hãy vẽ tay trang này."),
            Issue.Borderless => ("PANEL_BORDERLESS", "Hãy thêm viền khung hoặc vẽ tay trang này."),
            Issue.Edge => ("PANEL_TOUCHES_PAGE_EDGE", "Hãy dời khung vào trong mép trang."),
            Issue.Overlap => ("PANEL_OVERLAP", "Hãy tách các khung chồng nhau hoặc vẽ tay trang này."),
            Issue.Gutter => ("PANEL_GUTTER_TOO_NARROW", $"Hãy chừa ít nhất {MinGutterPx} px giữa các khung."),
            _ => throw new ArgumentOutOfRangeException(nameof(issue))
        };
        return Result<PageGeometry>.Failure(message, code, ids.Distinct().ToArray());
    }

    public static Result<PageGeometry> Read(int pageWidthPx, int pageHeightPx, IEnumerable<Panel> panels,
        IReadOnlyList<PageCanvas> canvases)
    {
        if (pageWidthPx <= 0 || pageHeightPx <= 0)
            return Result<PageGeometry>.Failure("Hãy đặt kích thước trang.", "PAGE_SIZE_MISSING");

        var slots = new List<PageSlot>();
        var edges = new List<Edges>();
        var errors = new List<(Issue Issue, Guid Id)>();
        foreach (var panel in panels.OrderBy(p => p.ReadingOrder).ThenBy(p => p.Id))
        {
            var issue = Parse(panel.BoundingBox, pageWidthPx, pageHeightPx, out var box);
            if (issue.HasValue)
            {
                errors.Add((issue.Value, panel.Id));
                continue;
            }

            var slot = new PageSlot(panel.Id, panel.ReadingOrder, box.X, box.Y, box.W, box.H);
            var edge = PixelEdges(slot, pageWidthPx, pageHeightPx);
            if (edge.Left <= 0 || edge.Top <= 0 || edge.Right >= pageWidthPx || edge.Bottom >= pageHeightPx)
                errors.Add((Issue.Edge, panel.Id));
            edges.Add(new(edge.Left, edge.Top, edge.Right, edge.Bottom));
            slots.Add(slot);
        }
        if (errors.Count > 0)
        {
            var first = errors.Min(e => e.Issue);
            return Failure(first, errors.Where(e => e.Issue == first).Select(e => e.Id));
        }
        if (slots.Count == 0)
            return Result<PageGeometry>.Failure("Hãy thêm khung vào trang.", "PAGE_NO_PANELS");

        var overlaps = new HashSet<Guid>();
        var narrow = new HashSet<Guid>();
        for (var i = 0; i < edges.Count; i++)
        for (var j = i + 1; j < edges.Count; j++)
        {
            var gap = edges[i].Gap(edges[j]);
            if (gap >= MinGutterPx) continue;
            var affected = gap < 0 ? overlaps : narrow;
            affected.Add(slots[i].PanelId);
            affected.Add(slots[j].PanelId);
        }
        if (overlaps.Count > 0) return Failure(Issue.Overlap, overlaps);
        if (narrow.Count > 0) return Failure(Issue.Gutter, narrow);

        double Ratio(PageCanvas c) => (double)c.Width * pageHeightPx / ((double)c.Height * pageWidthPx);
        var canvas = canvases.Where(c => c.Width > 0 && c.Height > 0)
            .MinBy(c => Math.Abs(Math.Log(Ratio(c))));
        if (canvas is null || Math.Min(Ratio(canvas), 1 / Ratio(canvas)) < MinAspectFit)
            return Result<PageGeometry>.Failure("Hãy đổi tỉ lệ trang cho phù hợp với khổ ảnh AI.", "PAGE_ASPECT_UNSUPPORTED");

        var scale = Math.Min((double)canvas.Width / pageWidthPx, (double)canvas.Height / pageHeightPx);
        var small = slots.Where(s => Math.Min(s.W * pageWidthPx, s.H * pageHeightPx) * scale < MinSlotPx)
            .Select(s => s.PanelId).ToArray();
        if (small.Length > 0)
            return Result<PageGeometry>.Failure($"Hãy mở rộng khung để mỗi cạnh đạt ít nhất {MinSlotPx} px trên ảnh AI.",
                "PANEL_TOO_SMALL", small);

        return Result<PageGeometry>.Success(new(pageWidthPx, pageHeightPx, canvas, slots.AsReadOnly()));
    }

    public static string Hash(PageGeometry geometry)
    {
        var text = new StringBuilder();
        text.Append(FormattableString.Invariant($"{geometry.PageWidthPx}x{geometry.PageHeightPx}"));
        foreach (var s in geometry.Slots.OrderBy(s => s.ReadingOrder).ThenBy(s => s.PanelId))
            text.Append(FormattableString.Invariant($"|{s.PanelId:D}:{s.ReadingOrder}:{s.X:F4},{s.Y:F4},{s.W:F4},{s.H:F4}"));
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }

    /// <summary>Làm tròn từng cạnh, cạnh phải và dưới không thuộc ô.</summary>
    public static (int Left, int Top, int Right, int Bottom) PixelEdges(PageSlot slot, int width, int height) =>
        (int.CreateSaturating(Math.Round(slot.X * width)), int.CreateSaturating(Math.Round(slot.Y * height)),
            int.CreateSaturating(Math.Round((slot.X + slot.W) * width)), int.CreateSaturating(Math.Round((slot.Y + slot.H) * height)));

    private readonly record struct Edges(double Left, double Top, double Right, double Bottom)
    {
        public double Gap(Edges other) => Math.Max(Math.Max(other.Left - Right, Left - other.Right),
            Math.Max(other.Top - Bottom, Top - other.Bottom));

        public bool Matches(Edges other) =>
            Math.Abs(Left - other.Left) <= MaxEdgeMismatchPx && Math.Abs(Top - other.Top) <= MaxEdgeMismatchPx &&
            Math.Abs(Right - other.Right) <= MaxEdgeMismatchPx && Math.Abs(Bottom - other.Bottom) <= MaxEdgeMismatchPx;
    }

    private readonly record struct Box(double X, double Y, double W, double H)
    {
        public Edges ToEdges(int width, int height) => new(X * width, Y * height, (X + W) * width, (Y + H) * height);
        public Box Divide(double width, double height) => new(X / width, Y / height, W / width, H / height);
        public bool InRange(double max) => X >= 0 && Y >= 0 && W >= 0 && H >= 0 &&
            X <= max && Y <= max && W <= max && H <= max;
    }

    private static Issue? Parse(string json, int width, int height, out Box box)
    {
        box = default;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return Issue.Invalid;
            var hasNested = root.TryGetProperty("normalized", out var nested);
            var hasRoot = !hasNested || root.EnumerateObject().Any(p =>
                p.Name is "x" or "y" or "w" or "h" or "width" or "height" or "unit" or "coordinateSpace");
            if (hasRoot && !TryBox(root, out box)) return Issue.Invalid;
            var normalized = default(Box);
            if (hasNested && !TryBox(nested, out normalized)) return Issue.Invalid;
            if (root.TryGetProperty("corners", out var corners) &&
                corners.ValueKind is not (JsonValueKind.Array or JsonValueKind.Null)) return Issue.Invalid;
            if (root.TryGetProperty("borderless", out var borderless) &&
                borderless.ValueKind is not (JsonValueKind.True or JsonValueKind.False or JsonValueKind.Null))
                return Issue.Invalid;

            if (hasRoot)
            {
                var unit = root.TryGetProperty("unit", out var u) ? u.ToString() : null;
                var space = root.TryGetProperty("coordinateSpace", out var cs) ? cs.ToString() : null;
                switch (unit, space)
                {
                    case ("px", null):
                        var pw = Number(root, "pageWidthPx", width);
                        var ph = Number(root, "pageHeightPx", height);
                        if (!(pw > 0 && ph > 0)) return Issue.Invalid;
                        box = box.Divide(pw, ph);
                        if (box.W < 0 || box.H < 0) return Issue.Invalid;
                        break;
                    case ("%" or "percent", null):
                        if (!box.InRange(100)) return Issue.Invalid;
                        box = box.Divide(100, 100);
                        break;
                    case (null, "page-normalized"):
                        if (!box.InRange(1)) return Issue.Invalid;
                        break;
                    default:
                        return Issue.Ambiguous;
                }
            }

            if (hasNested)
            {
                if (!normalized.InRange(1)) return Issue.Invalid;
                if (!nested.TryGetProperty("coordinateSpace", out var label) ||
                    label.ToString() is not ("page" or "page-normalized") || nested.TryGetProperty("unit", out _))
                    return Issue.Ambiguous;
                if (hasRoot && !box.ToEdges(width, height).Matches(normalized.ToEdges(width, height)))
                    return Issue.Ambiguous;
                if (hasRoot && (box.W == 0 || box.H == 0)) return Issue.ZeroArea;
                box = normalized;
            }
            if (box.W == 0 || box.H == 0) return Issue.ZeroArea;
            if (corners.ValueKind == JsonValueKind.Array && corners.GetArrayLength() > 0) return Issue.Corners;
            if (borderless.ValueKind == JsonValueKind.True) return Issue.Borderless;
            return null;
        }
        catch (JsonException)
        {
            return Issue.Invalid;
        }
    }

    private static bool TryBox(JsonElement element, out Box box)
    {
        box = default;
        if (element.ValueKind != JsonValueKind.Object) return false;
        box = new(Number(element, "x"), Number(element, "y"),
            Number(element, "width", Number(element, "w")), Number(element, "height", Number(element, "h")));
        return double.IsFinite(box.X) && double.IsFinite(box.Y) && double.IsFinite(box.W) && double.IsFinite(box.H);
    }

    private static double Number(JsonElement element, string name, double fallback = double.NaN)
    {
        if (!element.TryGetProperty(name, out var value)) return fallback;
        return value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var n) && double.IsFinite(n)
            ? n : double.NaN;
    }
}
