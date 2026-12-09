using PanelForge.AI.Contracts;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.CanvasElements.Common;

/// <param name="Acknowledged">Chỉ dùng cho TEXT_OVERFLOW: Letterer đã xác nhận kèm lý do (BR-20), không còn chặn cổng Lettering.</param>
public sealed record ElementWarningDto(
    Guid ElementId, string Code, string Message, Guid? RelatedElementId = null,
    bool Acknowledged = false, string? AcknowledgedReason = null);

/// <summary>
/// BR-20 / FR-Letterer-03: cảnh báo do CODE (không phải mô hình), chỉ cảnh báo, không chặn nộp.
/// Tọa độ element là px trên canvas Page. Key Artwork Region là element loại <see cref="KeyRegionType"/> do Artist đặt.
/// </summary>
public static class LetteringWarningRules
{
    public const string TextOverflow = "TEXT_OVERFLOW";
    public const string ReadingOrderMismatch = "READING_ORDER_MISMATCH";
    public const string ReadingOrderWrong = "READING_ORDER_WRONG";
    public const string OverlapsKeyRegion = "OVERLAPS_KEY_ARTWORK_REGION";
    public const string KeyRegionType = "KEY_ARTWORK_REGION";
    public const string SfxNearPanelEdge = "SFX_NEAR_PANEL_EDGE";

    /// <summary>Plan 14 §3.4: SFX nằm trong khung mà cách mép dưới ngưỡng này trông như chạm nhầm (cố ý thì cho đè hẳn ra ngoài).</summary>
    public const double SfxEdgeGapPx = 6;

    /// <param name="active">Element chưa bị xóa của Page.</param>
    /// <param name="lineOrder">ScriptLineId → (số Scene, thứ tự dòng); thiếu = dòng đã xóa, bỏ qua kiểm thứ tự.</param>
    /// <param name="lang">Ngôn ngữ kiểm tra tràn chữ (BR-34, null = ngôn ngữ gốc).</param>
    public static List<ElementWarningDto> Evaluate(
        IReadOnlyCollection<ElementState> active,
        ReadingDirection direction,
        IReadOnlyDictionary<Guid, (int Scene, int Line)> lineOrder,
        string? lang = null,
        IReadOnlyDictionary<Guid, (double X, double Y, double W, double H)>? panelRects = null)
    {
        var warnings = new List<ElementWarningDto>();
        var texts = active.Where(e => Page.TextElementTypes.Contains(e.ElementType)).ToList();
        var regions = active.Where(e => e.ElementType == KeyRegionType).ToList();

        foreach (var e in texts)
        {
            string? text;
            if (!string.IsNullOrEmpty(lang))
            {
                text = (e.Texts != null && e.Texts.TryGetValue(lang, out var t) ? t : null)?.Trim();
            }
            else
            {
                text = (e.RenderedText ?? e.Content)?.Trim();
            }

            // Chữ tự thu nhỏ tới cỡ tối thiểu, nên chỉ tính tràn ở cỡ đó
            var shape = e.Style?.BalloonShape ?? LetteringLimits.DefaultShape(e.ElementType);
            var limit = LetteringLimits.ForElement(
                e.Width, e.Height, shape, LetteringLimits.MinFontPx, e.Style?.LineHeight ?? LetteringLimits.LineHeightEm);
            if (!string.IsNullOrEmpty(text) && e.Style is { HasGlyphEffects: true } glyphStyle)
            {
                if (WarpedOverflow(text, glyphStyle, e.Width, e.Height) is { } over)
                    warnings.Add(new(e.ElementId, TextOverflow,
                        $"Chữ {(string.IsNullOrEmpty(lang) ? "" : $"[{lang}] ")}sau khi uốn/nghiêng tràn khỏi hộp {over:0}px, kể cả thu nhỏ tới {LetteringLimits.MinFontPx}px. Hãy giảm độ cong, nghiêng hoặc phóng to hộp.",
                        Acknowledged: e.OverflowAckReason is not null, AcknowledgedReason: e.OverflowAckReason));
            }
            else if (!string.IsNullOrEmpty(text) && text.Length > limit)
                warnings.Add(new(e.ElementId, TextOverflow,
                    $"Chữ {(string.IsNullOrEmpty(lang) ? "" : $"[{lang}] ")}dài {text.Length} ký tự, kể cả thu nhỏ tới {LetteringLimits.MinFontPx}px bóng chỉ chứa khoảng {limit}. Hãy phóng to bóng hoặc rút gọn thoại.",
                    Acknowledged: e.OverflowAckReason is not null, AcknowledgedReason: e.OverflowAckReason));

            foreach (var r in regions.Where(r => Intersects(e, r)))
                warnings.Add(new(e.ElementId, OverlapsKeyRegion, "Đè lên Key Artwork Region do Artist đánh dấu.", r.ElementId));

            if (e.ElementType == "SOUND_EFFECT" && e.PanelId is { } pid && panelRects?.TryGetValue(pid, out var p) == true
                && NearEdgeGap(e, p) is { } gap)
                warnings.Add(new(e.ElementId, SfxNearPanelEdge,
                    $"SFX cách mép khung {gap:0.#}px: trông như chạm nhầm. Dời vào trong ít nhất {SfxEdgeGapPx:0}px hoặc cho đè hẳn ra ngoài khung."));
        }

        var bound = texts
            .Where(e => e.ScriptLineId is { } id && lineOrder.ContainsKey(id))
            .OrderBy(e => lineOrder[e.ScriptLineId!.Value])
            .ToList();
        for (var i = 1; i < bound.Count; i++)
            if (Precedes(bound[i], bound[i - 1], direction))
                warnings.Add(new(bound[i].ElementId, ReadingOrderMismatch,
                    "Thoại này đứng sau trong script nhưng nằm trước thoại kia theo thứ tự đọc của Series.", bound[i - 1].ElementId));

        return warnings;
    }

    /// <summary>
    /// Plan 14 §3.2 (TASK-14.2 #4): chữ có dáng/nghiêng/giãn/to dần kiểm tràn bằng hộp bao các grapheme sau biến đổi,
    /// ở cỡ nhỏ nhất (chữ tự thu nhỏ tới đó). Trả số px tràn lớn nhất, null nếu nằm trong hộp (dung sai 1px).
    /// </summary>
    private static double? WarpedOverflow(string text, TextStyle style, double boxW, double boxH)
    {
        const double fontPx = LetteringLimits.MinFontPx;
        var glyphW = fontPx * LetteringLimits.CharWidthEm;
        var spacing = (style.LetterSpacing ?? 0) * fontPx;
        var maxLineW = Math.Max(glyphW, boxW - 2 * LetteringLimits.PaddingPx);
        var lines = new List<string>();
        foreach (var word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = lines.Count == 0 ? word : $"{lines[^1]} {word}";
            var n = new System.Globalization.StringInfo(candidate).LengthInTextElements;
            if (lines.Count > 0 && n * glyphW + (n - 1) * spacing <= maxLineW) lines[^1] = candidate;
            else lines.Add(word);
        }

        var (l, t, r, b) = SfxWarp.GlyphBounds(
            lines, style, fontPx, glyphW, fontPx * style.LineHeight, boxW, boxH);
        var over = new[] { -l, -t, r - boxW, b - boxH }.Max();
        return over > 1 ? over : null;
    }

    /// <summary>Khoảng hở nhỏ nhất (0 &lt; d &lt; ngưỡng) giữa hộp SFX và mép khung ở phía SFX nằm trong khung; null nếu không có.</summary>
    private static double? NearEdgeGap(ElementState e, (double X, double Y, double W, double H) p)
    {
        double[] gaps = [e.X - p.X, p.X + p.W - (e.X + e.Width), e.Y - p.Y, p.Y + p.H - (e.Y + e.Height)];
        var near = gaps.Where(g => g > 0 && g < SfxEdgeGapPx).ToList();
        return near.Count == 0 ? null : near.Min();
    }

    private static bool Intersects(ElementState a, ElementState b) =>
        a.X < b.X + b.Width && b.X < a.X + a.Width && a.Y < b.Y + b.Height && b.Y < a.Y + a.Height;

    /// <summary>a nằm trước b theo thứ tự đọc: sắp theo hàng từ trên xuống, trong hàng theo hướng đọc.</summary>
    private static bool Precedes(ElementState a, ElementState b, ReadingDirection direction)
    {
        // Letterer đã ghi đè thứ tự cho cả hai thì dùng số thứ tự đó thay vì suy từ vị trí
        if (a.ReadingOrder is { } ao && b.ReadingOrder is { } bo && ao != bo) return ao < bo;

        var rowTolerance = Math.Min(a.Height, b.Height) / 2;
        if (Math.Abs(a.Y - b.Y) > rowTolerance) return a.Y < b.Y;
        var ax = a.X + a.Width / 2;
        var bx = b.X + b.Width / 2;
        return direction == ReadingDirection.RightToLeft ? ax > bx : ax < bx;
    }
}
