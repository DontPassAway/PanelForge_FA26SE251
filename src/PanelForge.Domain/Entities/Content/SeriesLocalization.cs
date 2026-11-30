using PanelForge.Domain.Common;
using PanelForge.Domain.Enums;

namespace PanelForge.Domain.Entities.Content;

/// <summary>
/// GAP-03 / BR-34: tên và giới thiệu của bộ truyện cho một ấn bản ngôn ngữ (Language Edition). Không nhân bản Series:
/// bản gốc vẫn ở <see cref="Series.Title"/> / <see cref="Series.Synopsis"/>; ngôn ngữ chưa bản địa hóa dùng lại bản gốc.
/// </summary>
public class SeriesLocalization : BaseEntity
{
    public const int MaxTitleLength = 200;
    public const int MaxSynopsisLength = 4000;

    public Guid SeriesId { get; private set; }
    public string LanguageCode { get; private set; } = default!;
    public string Title { get; private set; } = default!;
    public string? Synopsis { get; private set; }
    /// <summary>SHA-256 ảnh bìa riêng của ngôn ngữ (cùng kho asset với bìa gốc); null = dùng bìa gốc.</summary>
    public string? CoverImageSha256 { get; private set; }

    public Series Series { get; private set; } = default!;

    private SeriesLocalization() { }

    public static SeriesLocalization Create(Guid seriesId, string languageCode, string title, string? synopsis)
    {
        var lang = ContentLanguages.Normalize(languageCode)
            ?? throw new ArgumentException($"Ngôn ngữ '{languageCode}' không hợp lệ.", nameof(languageCode));
        var loc = new SeriesLocalization { SeriesId = seriesId, LanguageCode = lang };
        loc.Update(title, synopsis);
        return loc;
    }

    public void SetCover(string? sha256)
    {
        CoverImageSha256 = sha256;
        UpdatedAt = DateTime.UtcNow;
    }

    public void Update(string title, string? synopsis)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        var t = title.Trim();
        var s = string.IsNullOrWhiteSpace(synopsis) ? null : synopsis.Trim();
        if (t.Length > MaxTitleLength)
            throw new ArgumentOutOfRangeException(nameof(title), $"Tên bộ truyện tối đa {MaxTitleLength} ký tự.");
        if (s is not null && s.Length > MaxSynopsisLength)
            throw new ArgumentOutOfRangeException(nameof(synopsis), $"Giới thiệu tối đa {MaxSynopsisLength} ký tự.");
        Title = t;
        Synopsis = s;
        UpdatedAt = DateTime.UtcNow;
    }
}
