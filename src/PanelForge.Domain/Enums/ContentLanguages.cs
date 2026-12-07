namespace PanelForge.Domain.Enums;

/// <summary>
/// Ngôn ngữ nội dung (BR-34, Q49). Bản Studio sản xuất luôn là <see cref="Original"/> (tiếng Việt);
/// các ngôn ngữ còn lại là ngôn ngữ dịch, mỗi cặp (Chương, Ngôn ngữ) là một ấn bản riêng.
/// </summary>
public static class ContentLanguages
{
    public const string Vietnamese = "vi";
    public const string English = "en";
    public const string Japanese = "ja";

    /// <summary>Ngôn ngữ gốc của mọi Series (Q49c).</summary>
    public const string Original = Vietnamese;

    public static readonly IReadOnlyList<string> All = [Vietnamese, English, Japanese];

    public static readonly IReadOnlyList<string> Translations = [English, Japanese];

    public static bool IsSupported(string? language) =>
        language is not null && All.Contains(language.Trim().ToLowerInvariant());

    public static bool IsTranslation(string? language) =>
        language is not null && Translations.Contains(language.Trim().ToLowerInvariant());

    /// <summary>Chuẩn hóa mã ngôn ngữ; null/rỗng → ngôn ngữ gốc. Mã không hỗ trợ trả null.</summary>
    public static string? Normalize(string? language)
    {
        if (string.IsNullOrWhiteSpace(language)) return Original;
        var code = language.Trim().ToLowerInvariant();
        return All.Contains(code) ? code : null;
    }
}
