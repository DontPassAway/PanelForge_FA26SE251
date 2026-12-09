namespace PanelForge.Domain.Entities.Content;

/// <summary>
/// Một phiên đọc chương (BR-32, RDR-02): gộp các beacon read-heartbeat của cùng một lần mở chương trên một thiết bị.
/// Là nguồn tính tỷ lệ đọc hết, thời gian đọc trung bình và phân bố Web/Mobile; <see cref="ViewerKey"/> giống
/// <see cref="ChapterView"/> ("u:{userId}" hoặc "a:{sha256(ip)}") nên không lưu IP thô.
/// </summary>
public class ChapterReadSession
{
    public const int MaxSessionKeyLength = 64;

    /// <summary>Trần thời gian đọc một phiên, chặn client gửi số ảo làm lệch trung bình.</summary>
    public const int MaxDwellSeconds = 4 * 60 * 60;

    public Guid Id { get; private set; }
    public Guid ChapterId { get; private set; }
    public Guid SeriesId { get; private set; }
    public string SessionKey { get; private set; } = default!;
    public string ViewerKey { get; private set; } = default!;
    public string Language { get; private set; } = Enums.ContentLanguages.Original;
    public string Platform { get; private set; } = ReaderPlatforms.Web;
    public int MaxPageIndex { get; private set; }
    public int DwellSeconds { get; private set; }
    public bool Completed { get; private set; }
    public DateTime StartedAt { get; private set; }
    public DateTime LastSeenAt { get; private set; }

    private ChapterReadSession() { }

    public static ChapterReadSession Start(
        Guid chapterId, Guid seriesId, string sessionKey, string viewerKey, string language, string platform, DateTime at)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(viewerKey);
        if (sessionKey.Length > MaxSessionKeyLength) throw new ArgumentException("SessionKey quá dài.", nameof(sessionKey));
        if (viewerKey.Length > ChapterView.MaxViewerKeyLength) throw new ArgumentException("ViewerKey quá dài.", nameof(viewerKey));

        return new ChapterReadSession
        {
            Id = Guid.NewGuid(),
            ChapterId = chapterId,
            SeriesId = seriesId,
            SessionKey = sessionKey,
            ViewerKey = viewerKey,
            Language = language,
            Platform = ReaderPlatforms.Normalize(platform),
            StartedAt = at,
            LastSeenAt = at
        };
    }

    /// <summary>
    /// Gộp một beacon. Client gửi thời gian đọc lũy kế của phiên nên lấy giá trị lớn nhất: beacon đến trễ,
    /// trùng hoặc mất không làm cộng dồn sai. Đã đọc hết thì giữ nguyên là đã đọc hết.
    /// </summary>
    public void Apply(int pageIndex, int dwellSeconds, bool completed, DateTime at)
    {
        MaxPageIndex = Math.Max(MaxPageIndex, Math.Max(0, pageIndex));
        DwellSeconds = Math.Max(DwellSeconds, Math.Clamp(dwellSeconds, 0, MaxDwellSeconds));
        Completed |= completed;
        if (at > LastSeenAt) LastSeenAt = at;
        if (at < StartedAt) StartedAt = at;
    }
}

/// <summary>Nền tảng đọc của beacon: Web Viewer hoặc app Mobile.</summary>
public static class ReaderPlatforms
{
    public const string Web = "web";
    public const string Mobile = "mobile";

    /// <summary>Giá trị lạ coi là web (beacon không có trường platform đến từ trình duyệt).</summary>
    public static string Normalize(string? platform) =>
        string.Equals(platform?.Trim(), Mobile, StringComparison.OrdinalIgnoreCase) ? Mobile : Web;
}
