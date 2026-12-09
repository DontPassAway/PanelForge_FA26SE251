using PanelForge.Domain.Common;

namespace PanelForge.Domain.Entities.Bible;

/// <summary>
/// BR-34: cách viết đã chốt của một mục Series Bible trong một ngôn ngữ dịch (vd "Làng Lá" → "Leaf Village"),
/// để mọi trang, mọi chương của ấn bản dịch gọi cùng một tên. Một mục có tối đa một thuật ngữ mỗi ngôn ngữ.
/// Lịch sử thay đổi nằm ở audit log (BR-18).
/// </summary>
public class BibleGlossaryTerm : BaseEntity
{
    public const int MaxTermLength = 200;

    public Guid BibleEntryId { get; private set; }
    public string LanguageCode { get; private set; } = default!;
    public string Term { get; private set; } = default!;

    private BibleGlossaryTerm() { }

    public static BibleGlossaryTerm Create(Guid bibleEntryId, string languageCode, string term)
    {
        if (bibleEntryId == Guid.Empty) throw new ArgumentException("Thuật ngữ phải thuộc một mục Bible.", nameof(bibleEntryId));
        ArgumentException.ThrowIfNullOrWhiteSpace(languageCode);
        var glossary = new BibleGlossaryTerm { BibleEntryId = bibleEntryId, LanguageCode = languageCode };
        glossary.Rename(term);
        return glossary;
    }

    public void Rename(string term)
    {
        if (string.IsNullOrWhiteSpace(term)) throw new ArgumentException("Thuật ngữ không được để trống.", nameof(term));
        var trimmed = term.Trim();
        if (trimmed.Length > MaxTermLength)
            throw new ArgumentException($"Thuật ngữ tối đa {MaxTermLength} ký tự.", nameof(term));
        Term = trimmed;
    }
}
