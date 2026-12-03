using System.Text.RegularExpressions;
using PanelForge.Domain.Common;
using PanelForge.Domain.Enums;

namespace PanelForge.Domain.Entities.Content;

/// <summary>Một biến thể ngôn ngữ của mục kho SFX, dùng khi đặt SFX vào bản thảo.</summary>
public sealed record SfxVariantInput(
    string Language,
    string Text,
    string? Reading,
    string? Meaning,
    bool IsPrimary,
    string FontFamily,
    SfxSizeLevel SizeLevel);

/// <summary>
/// Mục kho SFX dùng chung cả hệ thống (plan 14 §3.0): một âm thanh, nhiều cách viết theo ngôn ngữ.
/// Chỉ Admin soạn; mục đã dùng chỉ được lưu trữ, không xoá cứng.
/// </summary>
public class SfxEntry : BaseEntity
{
    public const int MaxKeyLength = 60;
    public const int MaxUsageNoteLength = 300;
    private static readonly Regex KeyPattern = new("^[a-z0-9]+(-[a-z0-9]+)*$", RegexOptions.Compiled);

    public string Key { get; private set; } = default!;
    public SfxCategory Category { get; private set; }
    /// <summary>1 nhẹ · 2 vừa · 3 mạnh.</summary>
    public int Intensity { get; private set; }
    public string? UsageNote { get; private set; }
    public bool IsArchived { get; private set; }
    /// <summary>BR-11: chống ghi đè khi hai Admin sửa cùng mục.</summary>
    public int Version { get; private set; }

    private readonly List<SfxVariant> _variants = [];
    public IReadOnlyCollection<SfxVariant> Variants => _variants;

    private SfxEntry() { }

    public static SfxEntry Create(
        string key, SfxCategory category, int intensity, string? usageNote, IReadOnlyList<SfxVariantInput> variants)
    {
        var entry = new SfxEntry { Key = NormalizeKey(key) };
        entry.SetDetails(category, intensity, usageNote);
        entry.ReplaceVariants(variants);
        return entry;
    }

    public void Update(SfxCategory category, int intensity, string? usageNote, IReadOnlyList<SfxVariantInput> variants)
    {
        SetDetails(category, intensity, usageNote);
        ReplaceVariants(variants);
        Touch();
    }

    public void SetArchived(bool archived)
    {
        if (IsArchived == archived) return;
        IsArchived = archived;
        Touch();
    }

    private void Touch()
    {
        Version++;
        UpdatedAt = DateTime.UtcNow;
    }

    private void SetDetails(SfxCategory category, int intensity, string? usageNote)
    {
        if (!Enum.IsDefined(category)) throw new ArgumentException("Nhóm SFX không hợp lệ.");
        if (intensity is < 1 or > 3) throw new ArgumentException("Độ mạnh SFX phải từ 1 đến 3.");
        var note = string.IsNullOrWhiteSpace(usageNote) ? null : usageNote.Trim();
        if (note is { Length: > MaxUsageNoteLength })
            throw new ArgumentException($"Ghi chú dùng tối đa {MaxUsageNoteLength} ký tự.");
        Category = category;
        Intensity = intensity;
        UsageNote = note;
    }

    /// <summary>Thay toàn bộ biến thể; mỗi ngôn ngữ phải có đúng một biến thể chính, không trùng chữ.</summary>
    private void ReplaceVariants(IReadOnlyList<SfxVariantInput> inputs)
    {
        if (inputs.Count == 0) throw new ArgumentException("Mục SFX cần ít nhất một cách viết.");
        var variants = inputs.Select(i => SfxVariant.Create(Id, i)).ToList();
        foreach (var group in variants.GroupBy(v => v.Language))
        {
            if (group.Count(v => v.IsPrimary) != 1)
                throw new ArgumentException($"Ngôn ngữ '{group.Key}' phải có đúng một cách viết chính.");
            if (group.Select(v => v.Text.ToLowerInvariant()).Distinct().Count() != group.Count())
                throw new ArgumentException($"Ngôn ngữ '{group.Key}' có cách viết bị trùng.");
        }
        _variants.Clear();
        _variants.AddRange(variants);
    }

    private static string NormalizeKey(string key)
    {
        var k = (key ?? string.Empty).Trim().ToLowerInvariant();
        if (k.Length is 0 or > MaxKeyLength || !KeyPattern.IsMatch(k))
            throw new ArgumentException($"Khoá SFX chỉ gồm chữ thường, số và gạch nối, tối đa {MaxKeyLength} ký tự.");
        return k;
    }
}

/// <summary>Cách viết SFX trong một ngôn ngữ, kèm font và bậc cỡ gợi ý.</summary>
public class SfxVariant
{
    public const int MaxTextLength = 24;
    public const int MaxReadingLength = 60;
    public const int MaxMeaningLength = 120;

    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid SfxEntryId { get; private set; }
    public string Language { get; private set; } = default!;
    public string Text { get; private set; } = default!;
    /// <summary>Phiên âm Latin, để tìm SFX viết bằng hệ chữ khác.</summary>
    public string? Reading { get; private set; }
    public string? Meaning { get; private set; }
    public bool IsPrimary { get; private set; }
    public string FontFamily { get; private set; } = default!;
    public SfxSizeLevel SizeLevel { get; private set; }

    private SfxVariant() { }

    internal static SfxVariant Create(Guid entryId, SfxVariantInput input)
    {
        var language = ContentLanguages.Normalize(input.Language)
            ?? throw new ArgumentException($"Ngôn ngữ '{input.Language}' chưa được hỗ trợ.");
        var text = (input.Text ?? string.Empty).Trim();
        if (text.Length is 0 or > MaxTextLength)
            throw new ArgumentException($"Chữ SFX dài 1 đến {MaxTextLength} ký tự.");
        var reading = Optional(input.Reading, MaxReadingLength, "Phiên âm");
        var meaning = Optional(input.Meaning, MaxMeaningLength, "Nghĩa");
        var font = (input.FontFamily ?? string.Empty).Trim();
        if (!FontCatalog.IsSfxFont(font))
            throw new ArgumentException($"Font '{font}' không phải font SFX trong danh mục.");
        if (!FontCatalog.Supports(font, language))
            throw new ArgumentException($"Font '{font}' không có đủ chữ cho ngôn ngữ '{language}'.");
        if (!Enum.IsDefined(input.SizeLevel)) throw new ArgumentException("Bậc cỡ SFX không hợp lệ.");

        return new SfxVariant
        {
            SfxEntryId = entryId,
            Language = language,
            Text = text,
            Reading = reading,
            Meaning = meaning,
            IsPrimary = input.IsPrimary,
            FontFamily = font,
            SizeLevel = input.SizeLevel
        };
    }

    private static string? Optional(string? value, int max, string label)
    {
        var v = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        if (v is { Length: > 0 } && v.Length > max) throw new ArgumentException($"{label} tối đa {max} ký tự.");
        return v;
    }
}
