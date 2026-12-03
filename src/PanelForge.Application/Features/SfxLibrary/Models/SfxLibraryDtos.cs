using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.SfxLibrary.Models;

public sealed record SfxVariantDto(
    Guid Id, string Language, string Text, string? Reading, string? Meaning,
    bool IsPrimary, string FontFamily, SfxSizeLevel SizeLevel);

public sealed record SfxEntryDto(
    Guid Id, string Key, SfxCategory Category, int Intensity, string? UsageNote,
    bool IsArchived, int Version, IReadOnlyList<SfxVariantDto> Variants);

public sealed record SfxVariantRequest(
    string Language, string Text, string? Reading, string? Meaning,
    bool IsPrimary, string FontFamily, SfxSizeLevel SizeLevel);

public sealed record FontCatalogItemDto(
    string Family, bool ForDialogue, bool ForSfx, IReadOnlyList<string> Scripts, string License);

/// <summary>Danh mục font kèm bảng quy bậc cỡ SFX ra phần chiều cao trang, để FE quy đúng như BE.</summary>
public sealed record FontCatalogDto(
    IReadOnlyList<FontCatalogItemDto> Fonts,
    IReadOnlyDictionary<SfxSizeLevel, double> SfxSizeFractions,
    int MinFontSize,
    int MaxFontSize);

internal static class SfxLibraryMapping
{
    public static SfxEntryDto ToDto(this SfxEntry e) => new(
        e.Id, e.Key, e.Category, e.Intensity, e.UsageNote, e.IsArchived, e.Version,
        e.Variants
            .OrderBy(v => v.Language).ThenByDescending(v => v.IsPrimary).ThenBy(v => v.Text)
            .Select(v => new SfxVariantDto(
                v.Id, v.Language, v.Text, v.Reading, v.Meaning, v.IsPrimary, v.FontFamily, v.SizeLevel))
            .ToList());

    public static SfxVariantInput ToInput(this SfxVariantRequest r) =>
        new(r.Language, r.Text, r.Reading, r.Meaning, r.IsPrimary, r.FontFamily, r.SizeLevel);
}
