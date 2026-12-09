using PanelForge.Domain.Entities.Content;

namespace PanelForge.Domain.Enums;

/// <summary>
/// Bậc cỡ SFX (plan 14 §3.0, Q-T14). Writer và kho lưu bậc vì không biết khổ trang;
/// Letterer quy ra px theo chiều cao trang rồi tinh chỉnh.
/// </summary>
public enum SfxSizeLevel
{
    S = 1,
    M = 2,
    L = 3,
    XL = 4
}

public static class SfxSizeLevels
{
    public static double Fraction(SfxSizeLevel level) => level switch
    {
        SfxSizeLevel.S => 0.025,
        SfxSizeLevel.M => 0.04,
        SfxSizeLevel.L => 0.06,
        SfxSizeLevel.XL => 0.085,
        _ => throw new ArgumentOutOfRangeException(nameof(level))
    };

    /// <summary>Cỡ px trên trang cao <paramref name="pageHeightPx"/>, kẹp trong giới hạn cỡ chữ của <see cref="TextStyle"/>.</summary>
    public static int ToPixels(SfxSizeLevel level, int pageHeightPx) =>
        Math.Clamp((int)Math.Round(pageHeightPx * Fraction(level)), TextStyle.MinFontSize, TextStyle.MaxFontSize);
}
