using PanelForge.Domain.Common;

namespace PanelForge.Domain.Entities.Workflow;

/// <summary>
/// Tùy chọn thông báo của độc giả (M18, TASK-43), một bản ghi mỗi người dùng; chưa có bản ghi = mặc định bật hết.
/// Giờ yên lặng tính theo <see cref="TimeZone"/>: trong khoảng đó không gửi push (thông báo trong app vẫn có).
/// </summary>
public class ReaderNotificationPreference : BaseEntity
{
    public const string DefaultTimeZone = "Asia/Ho_Chi_Minh";
    public const int MaxMutedSeries = 500;

    public Guid UserId { get; private set; }
    public bool NewEpisodes { get; private set; } = true;
    public bool WalletTransactions { get; private set; } = true;
    public bool System { get; private set; } = true;

    /// <summary>Phút trong ngày (0–1439) bắt đầu / kết thúc giờ yên lặng; cả hai null = tắt. Bắt đầu sau kết thúc = qua đêm.</summary>
    public int? QuietStartMinute { get; private set; }
    public int? QuietEndMinute { get; private set; }

    public string TimeZone { get; private set; } = DefaultTimeZone;

    /// <summary>Bộ truyện độc giả tắt thông báo Tập mới (vẫn theo dõi).</summary>
    public List<Guid> MutedSeriesIds { get; private set; } = [];

    private ReaderNotificationPreference() { }

    public static ReaderNotificationPreference Create(Guid userId)
    {
        if (userId == Guid.Empty) throw new ArgumentException("Thiếu người dùng.", nameof(userId));
        return new ReaderNotificationPreference { UserId = userId };
    }

    public void Update(
        bool newEpisodes,
        bool walletTransactions,
        bool system,
        int? quietStartMinute,
        int? quietEndMinute,
        string? timeZone,
        IEnumerable<Guid>? mutedSeriesIds)
    {
        if (quietStartMinute.HasValue != quietEndMinute.HasValue)
            throw new ArgumentException("Giờ yên lặng cần cả giờ bắt đầu và giờ kết thúc.");
        if (quietStartMinute is < 0 or >= 1440 || quietEndMinute is < 0 or >= 1440)
            throw new ArgumentOutOfRangeException(nameof(quietStartMinute), "Giờ yên lặng phải trong khoảng 00:00–23:59.");

        var muted = (mutedSeriesIds ?? []).Where(id => id != Guid.Empty).Distinct().ToList();
        if (muted.Count > MaxMutedSeries)
            throw new ArgumentOutOfRangeException(nameof(mutedSeriesIds), $"Tắt thông báo tối đa {MaxMutedSeries} bộ truyện.");

        NewEpisodes = newEpisodes;
        WalletTransactions = walletTransactions;
        System = system;
        QuietStartMinute = quietStartMinute == quietEndMinute ? null : quietStartMinute;
        QuietEndMinute = quietStartMinute == quietEndMinute ? null : quietEndMinute;
        TimeZone = string.IsNullOrWhiteSpace(timeZone) ? DefaultTimeZone : timeZone.Trim();
        MutedSeriesIds = muted;
        UpdatedAt = DateTime.UtcNow;
    }

    /// <summary>Phút trong ngày <paramref name="localMinute"/> (giờ địa phương của người dùng) có rơi vào giờ yên lặng không.</summary>
    public bool IsQuietAt(int localMinute)
    {
        if (QuietStartMinute is not { } start || QuietEndMinute is not { } end) return false;
        return start < end
            ? localMinute >= start && localMinute < end
            : localMinute >= start || localMinute < end; // qua đêm, vd 22:00–07:00
    }
}
