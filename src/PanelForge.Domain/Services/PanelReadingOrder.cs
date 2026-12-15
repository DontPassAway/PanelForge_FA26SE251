using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;

namespace PanelForge.Domain.Services;

/// <summary>
/// Thứ tự đọc khung (Master Spec §1.3, ART-01): khung xếp theo đỉnh trên; hai khung cùng hàng khi
/// |cyA − cyB| &lt; min(hA, hB) / 2; hàng đọc từ trên xuống; trong hàng manga (RightToLeft) đọc cx giảm dần, comic
/// (LeftToRight) đọc cx tăng dần. Cuộn dọc chỉ là cách hiển thị nên không có nhánh riêng ở đây.
/// </summary>
public static class PanelReadingOrder
{
    public readonly record struct Box(double X, double Y, double W, double H);

    /// <summary>Trả thứ tự đọc (1-based) cho từng hộp, cùng vị trí với <paramref name="boxes"/>.</summary>
    public static int[] Compute(IReadOnlyList<Box> boxes, ReadingDirection direction)
    {
        var rows = new List<List<int>>();
        foreach (var i in Enumerable.Range(0, boxes.Count).OrderBy(i => boxes[i].Y).ThenBy(i => boxes[i].X))
        {
            var row = rows.LastOrDefault();
            if (row is not null && row.Any(j => SameRow(boxes[i], boxes[j]))) row.Add(i);
            else rows.Add([i]);
        }

        var orders = new int[boxes.Count];
        var next = 0;
        foreach (var row in rows)
        {
            var sorted = direction == ReadingDirection.RightToLeft
                ? row.OrderByDescending(i => CenterX(boxes[i]))
                : row.OrderBy(i => CenterX(boxes[i]));
            foreach (var i in sorted) orders[i] = ++next;
        }
        return orders;
    }

    /// <summary>Tính lại ReadingOrder cho toàn bộ khung của một trang. Khung không đọc được toạ độ xếp cuối theo PanelNumber.</summary>
    public static void Apply(IReadOnlyList<Panel> panels, ReadingDirection direction)
    {
        var parsed = panels.Select(p => (Panel: p, Box: PanelOverlap.ParsePanelBox(p.BoundingBox))).ToList();
        var placed = parsed.Where(p => p.Box is not null).ToList();
        var orders = Compute(placed.Select(p => new Box(p.Box!.Value.X, p.Box.Value.Y, p.Box.Value.Width, p.Box.Value.Height)).ToList(), direction);
        for (var i = 0; i < placed.Count; i++) placed[i].Panel.UpdateReadingOrder(orders[i]);

        var order = placed.Count;
        foreach (var (panel, _) in parsed.Where(p => p.Box is null).OrderBy(p => p.Panel.PanelNumber))
            panel.UpdateReadingOrder(++order);
    }

    private static bool SameRow(Box a, Box b) =>
        Math.Abs(a.Y + a.H / 2 - (b.Y + b.H / 2)) < Math.Min(a.H, b.H) / 2;

    private static double CenterX(Box b) => b.X + b.W / 2;
}
