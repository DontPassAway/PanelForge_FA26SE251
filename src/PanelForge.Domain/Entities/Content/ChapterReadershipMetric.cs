namespace PanelForge.Domain.Entities.Content;

/// <summary>
/// Số liệu lũy kế của một ấn bản chương (spec §6.1.4 <c>chapter_readership_metrics</c>, BR-32). Bảng tổng hợp,
/// được tính lại từ <see cref="ChapterView"/>, <see cref="ChapterReadSession"/> và <see cref="ChapterRating"/>
/// mỗi lần bộ đệm heartbeat được ghi xuống hoặc có đánh giá mới; không nhập tay.
/// </summary>
public class ChapterReadershipMetric
{
    public Guid Id { get; private set; }
    public Guid ChapterId { get; private set; }
    public Guid SeriesId { get; private set; }
    public string LanguageCode { get; private set; } = Enums.ContentLanguages.Original;

    /// <summary>Lượt mở chương (chapter_views, đã gộp lượt đọc lại trong 30 phút).</summary>
    public long TotalViews { get; private set; }
    public long UniqueReaders { get; private set; }

    /// <summary>Số phiên có gửi heartbeat — mẫu số của tỷ lệ đọc hết, thời gian đọc và phân bố nền tảng.</summary>
    public long TrackedSessions { get; private set; }
    public long CompletedReads { get; private set; }
    public decimal CompletionRate { get; private set; }
    public int AvgReadingTimeSeconds { get; private set; }
    public long WebViews { get; private set; }
    public long MobileViews { get; private set; }

    /// <summary>Điểm trung bình 1..5; 0 khi chưa có đánh giá (<see cref="TotalRatings"/> = 0).</summary>
    public decimal RatingScore { get; private set; }
    public int TotalRatings { get; private set; }
    public DateTime LastSyncedAt { get; private set; }

    private ChapterReadershipMetric() { }

    public static ChapterReadershipMetric Create(Guid chapterId, Guid seriesId, string languageCode) => new()
    {
        Id = Guid.NewGuid(),
        ChapterId = chapterId,
        SeriesId = seriesId,
        LanguageCode = languageCode,
        LastSyncedAt = DateTime.UtcNow
    };

    public void Refresh(
        long totalViews, long uniqueReaders, long trackedSessions, long completedReads, long totalDwellSeconds,
        long webSessions, long mobileSessions, int totalRatings, int ratingStarsSum, DateTime now)
    {
        TotalViews = totalViews;
        UniqueReaders = uniqueReaders;
        TrackedSessions = trackedSessions;
        CompletedReads = completedReads;
        CompletionRate = trackedSessions == 0 ? 0 : Math.Round(completedReads * 100m / trackedSessions, 2);
        AvgReadingTimeSeconds = trackedSessions == 0 ? 0 : (int)Math.Round((double)totalDwellSeconds / trackedSessions);
        WebViews = webSessions;
        MobileViews = mobileSessions;
        TotalRatings = totalRatings;
        RatingScore = totalRatings == 0 ? 0 : Math.Round((decimal)ratingStarsSum / totalRatings, 2);
        LastSyncedAt = now;
    }
}
