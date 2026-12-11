using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.CanvasElements.Common;
using PanelForge.Domain.Common;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Chapters.Common;

/// <summary>
/// BR-34 / TASK-401: kiểm bản dịch dùng đúng tên trong Series Bible (do code, không phải mô hình; chỉ cảnh báo, không chặn nộp).
/// Bóng gốc nhắc tên một mục thì bóng dịch phải chứa cách viết đã chốt cho ngôn ngữ đó (BibleGlossaryTerm).
/// Chưa chốt: Nhân vật giữ nguyên tên riêng; Địa điểm / Đạo cụ / Thuật ngữ thường được dịch nên chỉ kiểm khi đã có glossary.
/// </summary>
public static class TranslationGlossaryRules
{
    public const string GlossaryMismatch = "GLOSSARY_MISMATCH";

    public sealed record GlossaryEntry(string Name, BibleEntryCategory Category, string? Term);

    private static readonly BibleEntryCategory[] NamedCategories =
        [BibleEntryCategory.Character, BibleEntryCategory.Location, BibleEntryCategory.Prop, BibleEntryCategory.Terminology];

    public static async Task<IReadOnlyList<GlossaryEntry>> LoadAsync(
        IPanelForgeDbContext db, Guid seriesId, string languageCode, CancellationToken ct)
    {
        var bibleIds = await db.SeriesBibles.AsNoTracking().Where(b => b.SeriesId == seriesId).Select(b => b.Id).ToListAsync(ct);
        var entries = await db.BibleEntries.AsNoTracking()
            .Where(e => bibleIds.Contains(e.SeriesBibleId) && !e.IsCrowd && NamedCategories.Contains(e.Category))
            .Select(e => new { e.Id, e.Name, e.Category })
            .ToListAsync(ct);
        var ids = entries.Select(e => e.Id).ToList();
        var terms = await db.BibleGlossaryTerms.AsNoTracking()
            .Where(g => ids.Contains(g.BibleEntryId) && g.LanguageCode == languageCode)
            .ToDictionaryAsync(g => g.BibleEntryId, g => g.Term, ct);

        return entries.Select(e => new GlossaryEntry(e.Name, e.Category, terms.GetValueOrDefault(e.Id))).ToList();
    }

    public static List<ElementWarningDto> Evaluate(IEnumerable<ElementState> translationLayer, IReadOnlyList<GlossaryEntry> glossary)
    {
        var warnings = new List<ElementWarningDto>();
        foreach (var e in translationLayer)
        {
            if (string.IsNullOrWhiteSpace(e.SourceText) || string.IsNullOrWhiteSpace(e.Content)) continue;

            foreach (var g in glossary)
            {
                var expected = g.Term ?? (g.Category == BibleEntryCategory.Character ? g.Name : null);
                if (expected is null || !Mentions(e.SourceText, g.Name) || Mentions(e.Content, expected)) continue;

                warnings.Add(new ElementWarningDto(e.ElementId, GlossaryMismatch,
                    $"Bản gốc nhắc '{g.Name}' nhưng bản dịch chưa dùng '{expected}' theo Series Bible."));
            }
        }
        return warnings;
    }

    /// <summary>
    /// Plan 16 LTD-21: thuật ngữ gửi kèm lô dịch, chỉ các mục được nhắc trong chữ gốc. Nhân vật chưa chốt cách viết
    /// thì giữ nguyên tên; mục khác chưa chốt thì không gửi (mô hình tự dịch).
    /// </summary>
    public static IReadOnlyList<(string Source, string Target)> TermsMentioned(
        IReadOnlyList<GlossaryEntry> glossary, IEnumerable<string> sourceTexts)
    {
        var texts = sourceTexts.Where(t => !string.IsNullOrWhiteSpace(t)).ToList();
        return glossary
            .Select(g => (g.Name, Target: g.Term ?? (g.Category == BibleEntryCategory.Character ? g.Name : null)))
            .Where(g => g.Target is not null && texts.Any(t => Mentions(t, g.Name)))
            .Select(g => (g.Name, g.Target!))
            .DistinctBy(g => g.Name)
            .Take(MaxTerms)
            .ToList();
    }

    private const int MaxTerms = 40;

    /// <summary>Có tên như một từ riêng (không khớp "An" trong "Anh"), không phân biệt hoa thường.</summary>
    private static bool Mentions(string text, string name)
    {
        var n = BibleNameNormalizer.Normalize(name);
        if (n.Length < 2) return false;
        return Regex.IsMatch(BibleNameNormalizer.Normalize(text), $@"(?<![\p{{L}}\p{{N}}]){Regex.Escape(n)}(?![\p{{L}}\p{{N}}])");
    }
}
