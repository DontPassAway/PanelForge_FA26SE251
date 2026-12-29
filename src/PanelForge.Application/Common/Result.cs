namespace PanelForge.Application.Common;

/// <summary>
/// Generic result wrapper — thay thế việc throw exception cho business errors.
/// </summary>
public interface IOperationResult
{
    bool IsSuccess { get; }
}

public sealed class Result<T> : IOperationResult
{
    public bool IsSuccess { get; }
    public T? Value { get; }
    public string? ErrorMessage { get; }

    /// <summary>Mã lỗi máy đọc được (xem <see cref="ResultErrorCodes"/>), null nếu là lỗi nghiệp vụ chung.</summary>
    public string? ErrorCode { get; }

    /// <summary>Optional structured business-error payload for endpoints that need more than a message.</summary>
    public object? ErrorDetails { get; }

    private Result(T value)       { IsSuccess = true;  Value = value; }
    private Result(string error, string? errorCode, object? errorDetails)
    {
        IsSuccess = false;
        ErrorMessage = error;
        ErrorCode = errorCode;
        ErrorDetails = errorDetails;
    }

    public static Result<T> Success(T value)       => new(value);
    public static Result<T> Failure(string error, string? errorCode = null, object? errorDetails = null)  => new(error, errorCode, errorDetails);
}

public static class ResultErrorCodes
{
    public const string NotFound = "NOT_FOUND";
    /// <summary>D9b: ấn bản ngôn ngữ chưa phát hành → HTTP 404, không fallback về ngôn ngữ gốc.</summary>
    public const string EditionNotPublished = "EDITION_NOT_PUBLISHED";
    public const string Conflict = "CONFLICT";
    /// <summary>Plan 41: giao việc trái luật xung đột Vẽ/Chữ/Dịch ↔ Duyệt → HTTP 409, <c>errorDetails.blockedReason</c>.</summary>
    public const string WorkConflict = "WORK_CONFLICT";
    /// <summary>Người khác vừa đổi dữ liệu, tải lại là làm tiếp được → HTTP 409.</summary>
    public const string StaleData = "STALE_DATA";
    /// <summary>Thiết kế Bible đã khoá Canon, muốn đổi phải tạo thời kỳ mới → HTTP 409.</summary>
    public const string CanonLocked = "CANON_LOCKED";
    /// <summary>BC-03: trang/ô đã duyệt, phải mở lại trước khi sửa → HTTP 409 (khác CONFLICT để giao diện chỉ lối mở lại).</summary>
    public const string PageAwaitingReview = "PAGE_AWAITING_REVIEW";
    public const string SubmissionCanvasChanged = "SUBMISSION_CANVAS_CHANGED";
    public const string PageApproved = "PAGE_APPROVED";
    public const string ScriptFrozen = "SCRIPT_FROZEN";
    /// <summary>AUD-BE-10: giá ấn bản thay đổi so với giá kỳ vọng client gửi lên → HTTP 409.</summary>
    public const string PriceChanged = "PRICE_CHANGED";
    /// <summary>D11: tài khoản đã có quyền tạo Studio, không mua lại gói mở Studio → HTTP 409.</summary>
    public const string AlreadyOwned = "ALREADY_OWNED";
    public const string HashMismatch = "HASH_MISMATCH";
    /// <summary>Q26: Producer bấm bắt đầu sản xuất trên bản kịch bản cũ, Writer đã nộp bản mới → HTTP 409.</summary>
    public const string ScriptVersionOutdated = "SCRIPT_VERSION_OUTDATED";
    /// <summary>D2: Gate 1 khi chuỗi kế thừa Series Bible đổi sau lúc Writer gửi duyệt → HTTP 409, Writer gửi duyệt lại.</summary>
    public const string ScriptManifestOutdated = "SCRIPT_MANIFEST_OUTDATED";
    /// <summary>D9c: gửi duyệt khi còn bản nháp tự lưu chưa Lưu thành phiên bản → HTTP 409.</summary>
    public const string UnsavedScriptDraft = "UNSAVED_SCRIPT_DRAFT";
    public const string BibleGateBlocked = "BIBLE_GATE_BLOCKED";
    public const string ActiveArtworkOnRemovedPage = "ACTIVE_ARTWORK_ON_REMOVED_PAGE";
    public const string CannotDeleteActiveProductionPage = "CANNOT_DELETE_ACTIVE_PRODUCTION_PAGE";
    /// <summary>BR-12: chương Approved/Published, nội dung chỉ đọc → HTTP 409. Mã riêng để FE không nhầm với xung đột phiên bản.</summary>
    public const string ChapterReadOnly = "CHAPTER_READ_ONLY";
    /// <summary>PG-2 (spec V3 §14): thêm trang thứ 101 → HTTP 409.</summary>
    public const string ChapterPageLimit = "CHAPTER_PAGE_LIMIT";
    /// <summary>Sai thông tin đăng nhập / OTP / token → HTTP 401.</summary>
    public const string Unauthorized = "UNAUTHORIZED";
    /// <summary>Đã xác thực nhưng không đủ quyền → HTTP 403.</summary>
    public const string Forbidden = "FORBIDDEN";
    /// <summary>Dữ liệu/đề xuất không qua kiểm tra nội dung → HTTP 400.</summary>
    public const string Validation = "VALIDATION_FAILED";
    /// <summary>AI service tắt/không phản hồi → HTTP 503. Chức năng Backend khác vẫn chạy.</summary>
    public const string AiUnavailable = "AI_UNAVAILABLE";
    /// <summary>Không xác thực được với cổng thanh toán (Google Play chưa cấu hình / không phản hồi) → HTTP 503, client thử lại sau.</summary>
    public const string PaymentProviderUnavailable = "PAYMENT_PROVIDER_UNAVAILABLE";
    /// <summary>Admin chưa đặt tuyến cho loại việc AI này (plan 24) → HTTP 503.</summary>
    public const string AiNotConfigured = "AI_NOT_CONFIGURED";
    /// <summary>API chính và API dự phòng của tuyến đều lỗi (plan 24) → HTTP 503.</summary>
    public const string AiProvidersUnavailable = "AI_PROVIDERS_UNAVAILABLE";
    public const string AiInvalidOutput = "AI_INVALID_OUTPUT";
    public const string AiDisabled = "AI_DISABLED";
    /// <summary>Chương ảnh AI đã nộp, ảnh bị khoá tới khi Editor bấm "Chỉnh sửa" → HTTP 409.</summary>
    public const string AiChapterSubmitted = "AI_CHAPTER_SUBMITTED";
    /// <summary>Chương ảnh AI chưa nộp (hoặc đã rút về) nên Producer chưa duyệt được → HTTP 409.</summary>
    public const string AiChapterNotSubmitted = "AI_CHAPTER_NOT_SUBMITTED";
    /// <summary>
    /// Chương chưa qua Gate 1 (kịch bản chưa chốt, Producer chưa bắt đầu sản xuất) nên chưa sinh ảnh panel được → HTTP 409;
    /// ErrorDetails có <c>chapterStatus</c>, <c>scriptStatus</c> (Plan 19 §6.8).
    /// </summary>
    public const string AiChapterNotStarted = "AI_CHAPTER_NOT_STARTED";
    public const string AiTriesExhausted = "AI_TRIES_EXHAUSTED";
    public const string AiBlockedTerms = "AI_BLOCKED_TERMS";
    public const string AiSheetMissing = "AI_SHEET_MISSING";
    public const string AiSheetLimit = "AI_SHEET_LIMIT";
    /// <summary>Studio hết token AI, cần mua thêm → HTTP 429.</summary>
    public const string AiTokensExhausted = "AI_TOKENS_EXHAUSTED";
    /// <summary>Gọi AI quá nhanh, hết lượt tháng hoặc hàng đợi đầy; mua token không giúp được → HTTP 429.</summary>
    public const string AiQuotaExceeded = "AI_QUOTA_EXCEEDED";
    /// <summary>
    /// Panel đã đủ nháp AI chờ duyệt ở bước này (TASK-425.30) → HTTP 409; ErrorDetails có <c>discardDraftIds</c> = (các) bản cũ nhất sẽ bị bỏ
    /// nếu gửi lại với <c>discardOldest: true</c>.
    /// </summary>
    public const string AiDraftLimit = "AI_DRAFT_LIMIT";
    /// <summary>Nháp AI "dựa trên nội dung cũ" (dữ liệu panel đổi sau khi sinh, TASK-425.31) → HTTP 409; gửi lại acceptOutdatedContent: true để vẫn dùng.</summary>
    public const string AiDraftOutdated = "AI_DRAFT_OUTDATED";
    /// <summary>Yêu cầu / prompt sửa tay có từ cấm phía mình (TASK-425.32) → HTTP 400; không xếp hàng, không trừ quota.</summary>
    public const string AiPromptBlocked = "AI_PROMPT_BLOCKED";
    /// <summary>Vá panel cần bản ảnh cả trang mới nhất (không có hoặc có ảnh từng khung mới hơn) → HTTP 409.</summary>
    public const string PatchBaseRequired = "PATCH_BASE_REQUIRED";
    /// <summary>Yêu cầu sửa nguồn của nháp vá không còn mở (Open) → HTTP 409.</summary>
    public const string PatchChangeRequestClosed = "PATCH_CHANGE_REQUEST_CLOSED";
    /// <summary>File rỗng hoặc vượt giới hạn kích thước Admin đặt (<c>upload_limit_policies</c>) → HTTP 413.</summary>
    public const string FileTooLarge = "FILE_TOO_LARGE";
    /// <summary>D12: kho tài nguyên của Producer không đủ để chia cho Studio (tạo mới / tăng hạn mức) → HTTP 409.</summary>
    public const string InsufficientStudioResources = "INSUFFICIENT_STUDIO_RESOURCES";
    /// <summary>OPS-43: đã tạo đủ số Studio của gói mở Studio cao nhất đã có → HTTP 409.</summary>
    public const string StudioLimitReached = "STUDIO_LIMIT_REACHED";
    /// <summary>COL-01: người dùng đã có không gian viết riêng → HTTP 409.</summary>
    public const string PersonalWorkspaceExists = "PERSONAL_WORKSPACE_EXISTS";

    /// <summary>Không gửi được email chứa mã OTP (SMTP chưa cấu hình / lỗi) → HTTP 503, người dùng thử lại sau.</summary>
    public const string EmailDeliveryFailed = "EMAIL_DELIVERY_FAILED";
}
