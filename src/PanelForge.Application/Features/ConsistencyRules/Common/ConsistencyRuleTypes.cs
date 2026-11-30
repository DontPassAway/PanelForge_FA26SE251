using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Consistency.Common;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.ConsistencyRules.Common;

/// <summary>
/// Bốn loại luật riêng của series mà <see cref="ConsistencyChecker"/> thực sự kiểm. Lưu luật thiếu cấu hình sẽ là luật
/// không bao giờ phát hiện gì, nên tạo/sửa luật bị từ chối thay vì lưu im lặng.
/// </summary>
public static class ConsistencyRuleTypes
{
    /// <summary>Chữ cấm: <c>pattern</c> là regex (không phân biệt hoa thường) trên thoại + chỉ dẫn → RULE_PATTERN.</summary>
    public const string BannedPattern = "BannedPattern";

    /// <summary>Độ dài thoại: <c>{"maxChars": N}</c> → DIALOGUE_TOO_LONG.</summary>
    public const string DialogueOverflow = "DialogueOverflow";

    /// <summary>Nhân vật chết: <c>{"characterId", "diesAtChapter", "revivesAtChapter"?}</c> → CHARACTER_AFTER_DEATH.</summary>
    public const string CharacterDeath = "CharacterDeath";

    /// <summary>Đạo cụ theo chương: <c>{"entryId", "notBeforeChapter"}</c> → PROP_NOT_BEFORE.</summary>
    public const string PropAvailability = "PropAvailability";

    public static readonly IReadOnlyList<string> All = [BannedPattern, DialogueOverflow, CharacterDeath, PropAvailability];

    private static readonly string[] Severities = ["Info", "Warning", "Error"];

    /// <summary>Tên loại chuẩn (đúng hoa thường) hoặc null nếu không phải một trong <see cref="All"/>.</summary>
    public static string? Normalize(string? ruleType) =>
        All.FirstOrDefault(t => string.Equals(t, ruleType?.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <returns>null nếu hợp lệ, ngược lại là lý do (tiếng Việt) để trả 400.</returns>
    public static async Task<string?> ValidateAsync(
        IPanelForgeDbContext db, Guid seriesId, string? ruleType, string? pattern, string? severity,
        string? configurationJson, CancellationToken ct)
    {
        var type = Normalize(ruleType);
        if (type is null)
            return $"Loại luật không hợp lệ. Chọn một trong: {string.Join(", ", All)}.";
        if (!Severities.Contains(severity?.Trim(), StringComparer.OrdinalIgnoreCase))
            return "Mức độ phải là Info, Warning hoặc Error.";

        var hasPattern = !string.IsNullOrWhiteSpace(pattern);
        if (type != BannedPattern && hasPattern)
            return "Chỉ luật chữ cấm (BannedPattern) dùng Mẫu (regex).";

        var json = string.IsNullOrWhiteSpace(configurationJson) ? "{}" : configurationJson;
        switch (type)
        {
            case BannedPattern:
                if (!hasPattern) return "Luật chữ cấm cần Mẫu (regex).";
                try { _ = new Regex(pattern!, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, ConsistencyChecker.RegexTimeout); }
                catch (ArgumentException) { return "Mẫu (regex) không hợp lệ."; }
                return null;

            case DialogueOverflow:
                return ConsistencyChecker.MaxChars(json) is null
                    ? "Luật độ dài thoại cần configurationJson {\"maxChars\": số ký tự lớn hơn 0}."
                    : null;

            case CharacterDeath:
                if (ConsistencyChecker.ParseDeathRule(json) is not { } death)
                    return "Luật nhân vật chết cần configurationJson {\"characterId\", \"diesAtChapter\", \"revivesAtChapter\" (tuỳ chọn)}.";
                if (death.DiesAtChapter < 1) return "Chương chết phải từ 1 trở lên.";
                if (death.RevivesAtChapter is { } revives && revives <= death.DiesAtChapter)
                    return "Chương hồi sinh phải sau chương chết.";
                return await EntryInSeriesAsync(db, seriesId, death.CharacterId, BibleEntryCategory.Character, ct)
                    ? null
                    : "characterId phải là một nhân vật trong Series Bible của series này.";

            default: // PropAvailability
                if (ConsistencyChecker.ParsePropRule(json) is not { } prop)
                    return "Luật đạo cụ theo chương cần configurationJson {\"entryId\", \"notBeforeChapter\"}.";
                if (prop.NotBeforeChapter < 1) return "Chương xuất hiện phải từ 1 trở lên.";
                return await EntryInSeriesAsync(db, seriesId, prop.EntryId, null, ct)
                    ? null
                    : "entryId phải là một mục trong Series Bible của series này.";
        }
    }

    private static Task<bool> EntryInSeriesAsync(
        IPanelForgeDbContext db, Guid seriesId, Guid entryId, BibleEntryCategory? category, CancellationToken ct) =>
        db.BibleEntries.AsNoTracking().AnyAsync(e =>
            e.Id == entryId
            && (category == null || e.Category == category)
            && db.SeriesBibles.Any(b => b.Id == e.SeriesBibleId && b.SeriesId == seriesId), ct);
}
