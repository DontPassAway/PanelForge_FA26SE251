using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Pages.Models;
using PanelForge.Domain.Entities.Content;

namespace PanelForge.Application.Features.Chapters.Common;

/// <summary>
/// Chú thích nhỏ cạnh SFX giữ gốc (plan 14 §3.1, Q1). Cỡ, vị trí và hộp bao dùng chung cho ảnh xuất và cổng nộp trang,
/// để chỗ Letterer thấy trên bàn dịch, chỗ ảnh vẽ và chỗ kiểm vùng cấm là một.
/// </summary>
public static class SfxGloss
{
    public const int MinFontSize = 14;
    private const double CharWidth = 0.55; // bề rộng trung bình một ký tự theo cỡ chữ, đủ để kiểm đè vùng cấm
    private const double Gap = 4;

    public static int FontSize(int pageHeightPx) => Math.Max(MinFontSize, (int)Math.Round(pageHeightPx * 0.012));

    /// <summary>Điểm neo là tâm cạnh trên của chú thích; null = ngay dưới SFX gốc.</summary>
    public static (double X, double Y) Anchor(ElementState e) =>
        (e.GlossX ?? e.X + e.Width / 2, e.GlossY ?? e.Y + e.Height + Gap);

    public static (double X, double Y, double W, double H) Box(ElementState e, int pageHeightPx)
    {
        var fs = FontSize(pageHeightPx);
        var (ax, ay) = Anchor(e);
        var w = (e.Gloss ?? "").Length * fs * CharWidth;
        return (ax - w / 2, ay, w, fs * 1.3);
    }

    public static bool Overlaps((double X, double Y, double W, double H) box, KeepOutZoneDto z, int pageW, int pageH)
    {
        double zx = z.X * pageW, zy = z.Y * pageH, zw = z.Width * pageW, zh = z.Height * pageH;
        return box.X < zx + zw && zx < box.X + box.W && box.Y < zy + zh && zy < box.Y + box.H;
    }

    public static async Task<IReadOnlyList<KeepOutZoneDto>> ZonesAsync(IPanelForgeDbContext db, Guid pageId, CancellationToken ct)
    {
        var row = await db.PageKeepOutZones.AsNoTracking().FirstOrDefaultAsync(z => z.PageId == pageId, ct);
        return row is null ? [] : JsonSerializer.Deserialize<List<KeepOutZoneDto>>(row.ZonesJson, JsonOptions) ?? [];
    }

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
}
