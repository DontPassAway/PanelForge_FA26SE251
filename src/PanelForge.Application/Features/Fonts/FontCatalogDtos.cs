using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Fonts;

public sealed record FontCatalogItemDto(
    string Family, bool ForDialogue, bool ForSfx, IReadOnlyList<string> Scripts, string License);

/// <summary>Danh mục font kèm bảng quy bậc cỡ SFX ra phần chiều cao trang, để FE quy đúng như BE.</summary>
public sealed record FontCatalogDto(
    IReadOnlyList<FontCatalogItemDto> Fonts,
    IReadOnlyDictionary<SfxSizeLevel, double> SfxSizeFractions,
    int MinFontSize,
    int MaxFontSize);
