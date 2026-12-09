using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;

namespace PanelForge.Domain.Entities.Workspaces;

public enum TranslationUsageStatus { Reserved = 0, Settled = 1, Failed = 2, SourceOnly = 3 }

/// <summary>Một dòng giữ chỗ và kết quả của một lần thử provider. Không chứa nội dung hội thoại.</summary>
public sealed class TranslationUsageEntry
{
    public Guid WorkspaceId { get; private init; }
    public Guid RequestId { get; private init; }
    public int Attempt { get; private init; }
    public Guid SeriesId { get; private init; }
    public Guid ChapterId { get; private init; }
    public TranslationProvider Provider { get; private init; }
    public QuotaResourceType Meter { get; private init; }
    public DateTime PeriodStartUtc { get; private init; }
    public DateTime ReservedAtUtc { get; private init; }
    public DateTime ExpiresAtUtc { get; private init; }
    public long ReservedUnits { get; private init; }
    public long ChargedUnits { get; private set; }
    public long Characters { get; private set; }
    public long Tokens { get; private set; }
    public int LatencyMs { get; private set; }
    public DateTime? CompletedAtUtc { get; private set; }
    public TranslationUsageStatus Status { get; private set; }
    /// <summary>API trong tuyến Dịch đã nhận lần thử này (plan 24).</summary>
    public Guid? CredentialId { get; private init; }
    public bool IsFallback { get; private init; }

    private TranslationUsageEntry() { }

    public static TranslationUsageEntry Reserve(Guid workspaceId, Guid requestId, int attempt, Guid seriesId,
        Guid chapterId, TranslationProvider provider, QuotaResourceType meter, long units, DateTime now, DateTime expiresAt,
        Guid? credentialId = null, bool isFallback = false) => new()
    {
        WorkspaceId = workspaceId, RequestId = requestId, Attempt = attempt, SeriesId = seriesId, ChapterId = chapterId,
        Provider = provider, CredentialId = credentialId, IsFallback = isFallback, Meter = meter, ReservedUnits = units, PeriodStartUtc = TranslationPeriod.Start(now),
        ReservedAtUtc = now, ExpiresAtUtc = expiresAt
    };

    public void Complete(TranslationUsageStatus status, long characters, long tokens, int latencyMs, DateTime now)
    {
        if (status is not (TranslationUsageStatus.Settled or TranslationUsageStatus.Failed or TranslationUsageStatus.SourceOnly))
            throw new ArgumentException("Kết quả lần dịch không hợp lệ.", nameof(status));
        if (Status != TranslationUsageStatus.Reserved || ExpiresAtUtc <= now)
            throw new InvalidOperationException("Lượt giữ chỗ dịch không còn hiệu lực.");
        ArgumentOutOfRangeException.ThrowIfNegative(characters);
        ArgumentOutOfRangeException.ThrowIfNegative(tokens);
        ArgumentOutOfRangeException.ThrowIfNegative(latencyMs);
        var units = Meter == QuotaResourceType.TranslationCharacters ? characters : tokens;
        if (status == TranslationUsageStatus.Settled && (units <= 0 || units > ReservedUnits))
            throw new ArgumentException("Mức tính phí phải nằm trong hạn mức đã giữ.");

        (Characters, Tokens, LatencyMs, Status, CompletedAtUtc) = (characters, tokens, latencyMs, status, now);
        ChargedUnits = status == TranslationUsageStatus.Settled ? units : 0;
    }
}

public static class TranslationPeriod
{
    // VN không đổi giờ theo mùa. Lưu mốc UTC để khoá đúng kỳ kể cả khi chạy trên máy chủ ở múi giờ khác.
    public static DateTime Start(DateTime utc)
    {
        var local = utc.AddHours(7);
        return new DateTime(local.Year, local.Month, 1, 0, 0, 0, DateTimeKind.Utc).AddHours(-7);
    }

    public static DateTime Next(DateTime utc) => Start(utc).AddHours(7).AddMonths(1).AddHours(-7);
}
