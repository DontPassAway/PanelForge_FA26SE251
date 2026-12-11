using PanelForge.Application.Common.Models;

namespace PanelForge.Application.Features.Payments.Models;

// ─── DTOs cho Mobile Wallet ──────────────────────────────────────────────────

public sealed record WalletTransactionDto(
    string Id,
    string Title,
    int AmountVnd,
    DateTime CreatedAt,
    int BalanceAfter,
    string OrderCode = ""
);

public sealed record UserWalletDto(
    int BalanceVnd,
    int BalanceCoins,
    bool IsVip,
    DateTime? VipExpiresAt,
    IReadOnlyList<string> UnlockedChapterIds,
    IReadOnlyList<WalletTransactionDto> Transactions,
    IReadOnlyList<string>? UnlockedEditionKeys = null,
    TopupResponse? PendingTopup = null
);

/// <param name="Purpose">
/// "Topup" (mặc định, nạp ví) | "ChapterUnlock" (trả VietQR trực tiếp để mở chương — cần ChapterId, số tiền do server quyết định).
/// Gói VIP đã bỏ (Q4): "VipSubscription" bị từ chối; <c>VipPlan</c> giữ lại cho client cũ và bị bỏ qua.
/// </param>
public sealed record TopupRequest(
    int? CoinsAmount = null,
    int? AmountVnd = null,
    string? PaymentMethod = "vietqr",
    Guid? WorkspaceId = null,
    Guid? SeriesId = null,
    Guid? ChapterId = null,
    string? Purpose = null,
    string? Language = null,
    string? VipPlan = null
);

public sealed record TopupResponse(
    string OrderId,
    int Coins,
    int AmountVnd,
    string? QrCodeUrl,
    string? BankName,
    string? AccountNumber,
    string? AccountName,
    string? TransferContent,
    bool IsCompleted,
    string Purpose = "Topup",
    string Status = "Pending"
);

public sealed record UnlockChapterRequest(
    Guid ChapterId,
    int? PriceVnd = null,
    Guid? SeriesId = null,
    bool IsPermanent = true,
    int? RentalViews = null,
    string? Language = null,
    int? ExpectedPriceVnd = null
);

public sealed record UnlockChapterResponse(
    string ChapterId,
    bool Success,
    int RemainingCoins,
    int RemainingBalanceVnd,
    string? CbzDownloadUrl = null,
    string? Message = null,
    bool IsPermanent = true,
    int? RemainingViews = null
);

public sealed record TransactionStatusDto(
    string OrderCode,
    string Status,
    bool IsCompleted,
    decimal AmountVnd,
    DateTime? ConfirmedAt,
    string? RejectionReason
);

// ─── DTOs cho Producer Workspace Payments ────────────────────────────────────

public sealed record WorkspacePaymentsSummaryDto(
    decimal TotalRevenueVnd,
    int PendingCount,
    int TotalUnlockedChapters,
    int PaidTransactionsCount,
    decimal TotalTopupsVnd = 0m,
    decimal TotalUnlockRevenueVnd = 0m,
    // Q52: phần tiền mở khoá chuyển thẳng vào tài khoản Studio (Producer đối soát); phần còn lại vào tài khoản nền tảng (Admin).
    decimal StudioAccountRevenueVnd = 0m,
    int PendingStudioCount = 0,
    IReadOnlyList<PaymentLanguageRevenueDto>? ByLanguage = null,
    IReadOnlyList<PackageSalesBucket>? PackageSales = null
);

/// <summary>Doanh thu mở khoá đã duyệt theo ngôn ngữ ấn bản (BR-33/34); đơn cũ không ghi ngôn ngữ tính là bản gốc.</summary>
public sealed record PaymentLanguageRevenueDto(string Language, decimal RevenueVnd, int UnlockCount);

public sealed record PackageSalesBucket(DateOnly Day, string Type, string Status, string? Plan, int Orders, decimal RevenueVnd);

public sealed record WorkspacePaymentItemDto(
    Guid Id,
    string OrderCode,
    string ReaderName,
    string ReaderEmail,
    string? ReaderAvatarUrl,
    string Type,
    Guid? SeriesId,
    string? SeriesTitle,
    Guid? ChapterId,
    decimal? ChapterNumber,
    string? ChapterTitle,
    decimal AmountVnd,
    string Status,
    string QrImageUrl,
    DateTime CreatedAt,
    DateTime? ConfirmedAt,
    string? ConfirmedByName,
    string? RejectionReason,
    bool PaidToStudio = false
);

public sealed record WorkspacePaymentsResponseDto(
    WorkspacePaymentsSummaryDto Summary,
    PagedResult<WorkspacePaymentItemDto> Transactions
);

public sealed record RejectPaymentRequest(
    string? Reason = null
);

/// <summary>Tài khoản ngân hàng nền tảng đang nhận tiền VietQR (Q13). <c>IsConfigured = false</c>: đang dùng <c>SePay:DefaultBank</c>.</summary>
public sealed record PlatformBankAccountDto(
    string BankBin,
    string BankName,
    string AccountNo,
    string AccountName,
    bool IsConfigured,
    DateTime? ChangedAt,
    string? ChangedByName
);

public sealed record PlatformBankAccountResponseDto(
    PlatformBankAccountDto Current,
    IReadOnlyList<PlatformBankAccountDto> History
);

/// <summary>
/// Q52: tài khoản Studio nhận tiền mở khoá. <c>Current = null</c>: Studio chưa khai, độc giả chuyển vào tài khoản nền tảng.
/// <c>CanEdit</c>: người xem là Producer/Owner (Publisher chỉ xem).
/// </summary>
public sealed record StudioBankAccountResponseDto(
    PlatformBankAccountDto? Current,
    IReadOnlyList<PlatformBankAccountDto> History,
    bool CanEdit
);

/// <summary>Đổi tài khoản nhận tiền bắt buộc mã 2FA (TOTP hoặc mã khôi phục) của Admin.</summary>
public sealed record UpdatePlatformBankAccountRequest(
    string BankBin,
    string BankName,
    string AccountNo,
    string AccountName,
    string TwoFactorCode
);

