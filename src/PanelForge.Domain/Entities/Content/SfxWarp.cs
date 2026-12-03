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
}
