using PanelForge.Application.Features.AiImages.Common;

namespace PanelForge.Application.Common.Interfaces.Services;

/// <summary>Vùng chứa trang hoặc vùng cắt trong canvas, chuẩn hoá theo chiều rộng và chiều cao canvas.</summary>
public sealed record CanvasTransform(PageCanvas Canvas, double X, double Y, double W, double H)
{
    public bool MatchesAspect(int width, int height)
    {
        if (width <= 0 || height <= 0 || Canvas.Width <= 0 || Canvas.Height <= 0) return false;
        var expected = (double)height * Canvas.Width;
        return Math.Abs((double)width * Canvas.Height - expected) <= expected * 0.04;
    }
}

/// <param name="FrameMismatch">Ảnh AI không vẽ viền ở đúng cạnh ô: khung bị kéo dài, thu ngắn hoặc chia lại. Chỉ đo cho ảnh cả trang.</param>
public sealed record SlotStats(Guid PanelId, double DetailRatio, double ColorRatio, bool HasDividerLine, bool FrameMismatch = false);

public interface IPageFrameRenderer
{
    (byte[] Png, CanvasTransform Transform) RenderGuide(PageGeometry geometry, PageCanvas canvas);
    byte[] AlignInput(byte[] image, CanvasTransform transform, int maxBytes);
    bool MatchesAspect(byte[] image, CanvasTransform transform);
    (byte[] Png, IReadOnlyList<SlotStats> SlotStats) Enforce(byte[] image, PageGeometry geometry, CanvasTransform transform);

    (byte[] Png, CanvasTransform Transform) CropForPatch(byte[] baseImage, PageSlot slot, PageGeometry geometry,
        IReadOnlyList<PageCanvas> canvases);

    /// <summary>Vùng cắt tính lại từ cùng bản nền và ô. Chỉ phần bên trong viền được thay đổi.</summary>
    (byte[] Png, int OutsideDiffPixels) Patch(byte[] baseImage, byte[] patchImage, CanvasTransform transform,
        PageSlot slot, PageGeometry geometry);

    SlotStats MeasureSlot(byte[] image, PageSlot slot, PageGeometry geometry);
}
