namespace PanelForge.Domain.Entities.Content;

/// <summary>Font dùng cho chữ thoại, cho SFX, hay cả hai.</summary>
[Flags]
public enum FontRole
{
    Dialogue = 1,
    Sfx = 2,
    Both = Dialogue | Sfx
}

/// <param name="Family">Tên family, trùng tên trên Google Fonts và tên file TTF ở BE.</param>
/// <param name="Scripts">Hệ chữ font có đủ glyph: latin, vietnamese, japanese…</param>
public sealed record FontCatalogEntry(string Family, FontRole Role, IReadOnlyList<string> Scripts, string License);

/// <summary>
/// Danh mục font cố định trong mã (plan 14 §3.7). Chỉ font OFL có file TTF ở BE để Skia vẽ được;
/// không cho studio tải font lên. Thêm font = thêm một dòng kèm file TTF và OFL-*.txt.
/// </summary>
public static class FontCatalog
{
    public static readonly IReadOnlyList<FontCatalogEntry> All =
    [
        new("Be Vietnam Pro", FontRole.Dialogue, ["latin", "vietnamese"], "OFL-1.1"),
        new("Mali", FontRole.Dialogue, ["latin", "vietnamese"], "OFL-1.1"),
        new("Patrick Hand", FontRole.Both, ["latin", "vietnamese"], "OFL-1.1"),
        new("Bangers", FontRole.Both, ["latin", "vietnamese"], "OFL-1.1"),
        new("Dela Gothic One", FontRole.Sfx, ["latin", "vietnamese", "japanese"], "OFL-1.1"),
        new("M PLUS Rounded 1c", FontRole.Dialogue, ["latin", "vietnamese", "japanese"], "OFL-1.1"),
    ];

    public static readonly IReadOnlySet<string> Families = All.Select(f => f.Family).ToHashSet();

    public static bool IsSfxFont(string? family) =>
        family is not null && All.Any(f => f.Family == family && f.Role.HasFlag(FontRole.Sfx));

    /// <summary>Hệ chữ cần có để viết một ngôn ngữ nội dung.</summary>
    public static string ScriptOf(string language) => language switch
    {
        "vi" => "vietnamese",
        "ja" => "japanese",
        _ => "latin"
    };

    /// <summary>Font thoại đầu tiên viết được ngôn ngữ (chú thích SFX giữ gốc dùng font này).</summary>
    public static string DialogueFontFor(string language) =>
        All.FirstOrDefault(f => f.Role.HasFlag(FontRole.Dialogue) && f.Scripts.Contains(ScriptOf(language)))?.Family
        ?? All[0].Family;

    public static bool Supports(string family, string language) =>
        All.Any(f => f.Family == family && f.Scripts.Contains(ScriptOf(language)));

    /// <summary>
    /// Font viết được <paramref name="language"/> thay cho <paramref name="family"/>: giữ nguyên nếu font đã có hệ chữ, không thì
    /// lấy font thoại của ngôn ngữ, hoặc font SFX nếu font cũ chỉ dùng cho SFX.
    /// </summary>
    public static string FontFor(string family, string language)
    {
        if (Supports(family, language)) return family;
        var role = All.FirstOrDefault(f => f.Family == family)?.Role ?? FontRole.Dialogue;
        var wanted = role.HasFlag(FontRole.Dialogue) ? FontRole.Dialogue : FontRole.Sfx;
        var script = ScriptOf(language);
        return All.FirstOrDefault(f => f.Role.HasFlag(wanted) && f.Scripts.Contains(script))?.Family
            ?? DialogueFontFor(language);
    }
}
