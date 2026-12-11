using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace PanelForge.Application.Features.AiImages.Common;

/// <summary>
/// Từ cấm phía mình cho prompt sinh ảnh (TASK-425.32, KE_HOACH mục 11 "không cho dạng theo phong cách hoạ sĩ X", mục 14).
/// So không phân biệt hoa thường và dấu tiếng Việt ("hoạ" = "họa" = "hoa"), khớp nguyên từ (tên "Ito" không chặn "itomaki").
/// Mẫu cài sẵn luôn áp dụng; danh sách của Studio thêm tên hoạ sĩ... Ngoài bộ lọc của nhà cung cấp, không thay thế nó.
/// </summary>
public static class AiPromptBlocklist
{
    public const int MaxTerms = 200, MinTermLength = 2, MaxTermLength = 80;

    /// <summary>Dạng "theo phong cách hoạ sĩ X": cấm sẵn cho mọi Studio.</summary>
    public static readonly IReadOnlyList<string> BuiltInPatterns =
    [
        "in the style of", "art style of", "drawn by", "theo phong cách của", "theo phong cách hoạ sĩ", "phong cách của hoạ sĩ",
        "theo nét vẽ của", "nét vẽ của hoạ sĩ"
    ];

    /// <summary>Lỗi của danh sách Producer gửi lên; null = hợp lệ.</summary>
    public static string? Validate(IReadOnlyList<string>? terms)
    {
        if (terms is null) return "Cần danh sách từ cấm (có thể rỗng).";
        var cleaned = terms.Select(t => t?.Trim() ?? "").Where(t => t.Length > 0).ToList();
        if (cleaned.Count > MaxTerms) return $"Tối đa {MaxTerms} từ cấm.";
        var bad = cleaned.FirstOrDefault(t => t.Length is < MinTermLength or > MaxTermLength);
        return bad is null ? null : $"Từ cấm '{bad}' cần {MinTermLength}–{MaxTermLength} ký tự.";
    }

    /// <summary>Từ / mẫu cấm đầu tiên có trong <paramref name="texts"/>; null = không vướng.</summary>
    public static string? FindBlocked(IEnumerable<string?> texts, IEnumerable<string> studioTerms)
    {
        var haystack = Normalize(string.Join("\n", texts.Where(t => !string.IsNullOrWhiteSpace(t))));
        if (haystack.Length == 0) return null;
        foreach (var term in BuiltInPatterns.Concat(studioTerms))
        {
            var needle = Normalize(term);
            if (needle.Length == 0) continue;
            if (Regex.IsMatch(haystack, $@"(?<![\p{{L}}\p{{N}}]){Regex.Escape(needle)}(?![\p{{L}}\p{{N}}])", RegexOptions.CultureInvariant))
                return term.Trim();
        }
        return null;
    }

    /// <summary>Chữ thường, bỏ dấu (đ → d), gộp khoảng trắng.</summary>
    public static string Normalize(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var ch in text.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark) continue;
            sb.Append(ch switch { 'đ' or 'Đ' => 'd', _ => char.ToLowerInvariant(ch) });
        }
        return Regex.Replace(sb.ToString(), @"\s+", " ").Trim();
    }
}
