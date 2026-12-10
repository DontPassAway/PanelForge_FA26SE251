using PanelForge.Domain.Common;
using PanelForge.Domain.Enums;

namespace PanelForge.Domain.Entities.Content;

/// <summary>Đánh giá 1–5 sao của độc giả cho một chương (RDR-04): mỗi người một đánh giá mỗi chương, sửa được.</summary>
public class ChapterRating : BaseEntity
{
    public Guid ChapterId { get; private set; }
    public Guid SeriesId { get; private set; }
    public Guid UserId { get; private set; }
    public int Stars { get; private set; }

    /// <summary>Ấn bản ngôn ngữ độc giả đang đọc khi đánh giá.</summary>
    public string Language { get; private set; } = ContentLanguages.Original;

    private ChapterRating() { }

    public static ChapterRating Create(Guid chapterId, Guid seriesId, Guid userId, int stars, string language)
    {
        var rating = new ChapterRating { ChapterId = chapterId, SeriesId = seriesId, UserId = userId };
        rating.Update(stars, language);
        return rating;
    }

    public void Update(int stars, string language)
    {
        if (stars is < SeriesRating.MinStars or > SeriesRating.MaxStars)
            throw new ArgumentOutOfRangeException(nameof(stars), "Đánh giá phải từ 1 đến 5 sao.");
        Stars = stars;
        Language = ContentLanguages.Normalize(language) ?? ContentLanguages.Original;
        UpdatedAt = DateTime.UtcNow;
    }
}
