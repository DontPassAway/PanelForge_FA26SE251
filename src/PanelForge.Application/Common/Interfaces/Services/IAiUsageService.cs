using PanelForge.Domain.Entities.Ai;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Common.Interfaces.Services;

/// <summary>
/// Cổng kiểm soát và ghi nhận mọi lần gọi AI theo workspace (UC-02, UC-15, E-29).
/// Mọi tính năng AI phải gọi <see cref="CheckAvailabilityAsync"/> trước và <see cref="RecordAsync"/> sau mỗi lần gọi provider.
/// Khi không khả dụng, tính năng phải rơi về luồng thủ công (UC-02 luồng phụ).
/// </summary>
public interface IAiUsageService
{
    Task<AiAvailability> CheckAvailabilityAsync(Guid workspaceId, CancellationToken cancellationToken = default);

    /// <summary>
    /// OPS-03/OPS-24: mở một lượt gọi AI ngay trước khi gọi provider: giữ chỗ <paramref name="reserveTokens"/> token ước lượng
    /// (0 = không giữ chỗ, vd sinh ảnh) và đếm lượt theo tháng và theo phút của Studio, cùng một lần lưu có khoá xmin
    /// (thử lại khi đụng nhau). Bị từ chối thì trả lý do và không ghi gì. Đã giữ token thì lần <see cref="RecordAsync"/>
    /// sau đó phải truyền cùng số trong <see cref="AiUsageEntry.ReservedTokens"/>.
    /// </summary>
    Task<AiAvailability> TryStartRequestAsync(Guid workspaceId, long reserveTokens, CancellationToken cancellationToken = default);

    /// <summary>OPS-03: trả lại token đã giữ chỗ khi lượt gọi không xảy ra hoặc run kết thúc mà chưa chốt (không tạo AiUsageRecord).</summary>
    Task ReleaseReservedTokensAsync(Guid workspaceId, long tokens, CancellationToken cancellationToken = default, DateTime? reservedAtUtc = null);

    /// <summary>Ghi một AiUsageRecord; lần gọi thành công được cộng vào UsedTokensCurrentMonth của workspace.</summary>
    Task<AiUsageRecord> RecordAsync(AiUsageEntry entry, CancellationToken cancellationToken = default);
}

public sealed record AiAvailability(bool IsAvailable, AiUsageStatus? BlockedReason, string? Message, bool OutOfTokens = false)
{
    public static AiAvailability Available() => new(true, null, null);
    public static AiAvailability Blocked(AiUsageStatus reason, string message, bool outOfTokens = false) =>
        new(false, reason, message, outOfTokens);

    /// <summary>Mã lỗi trả cho client khi bị chặn.</summary>
    public string ErrorCode => BlockedReason != AiUsageStatus.QuotaExceeded ? ResultErrorCodes.AiDisabled
        : OutOfTokens ? ResultErrorCodes.AiTokensExhausted : ResultErrorCodes.AiQuotaExceeded;
}

public sealed record AiUsageEntry(
    Guid WorkspaceId,
    string Feature,
    AiUsageStatus Status,
    string? Model = null,
    long PromptTokens = 0,
    long CompletionTokens = 0,
    decimal? CostUsd = null,
    string? ErrorMessage = null,
    int? DurationMs = null,
    Guid? UserId = null,
    string? Provider = null,
    long ReservedTokens = 0,
    Guid? CredentialId = null,
    AiCapability? Capability = null,
    bool IsFallback = false,
    bool ChargeActualTokens = false,
    DateTime? ReservedAtUtc = null,
    // Cho trước Id để bên gọi gắn bản ghi usage vào dữ liệu của mình trong cùng lần lưu (TASK-524)
    Guid? RecordId = null);
