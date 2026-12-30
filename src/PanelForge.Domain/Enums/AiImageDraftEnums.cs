namespace PanelForge.Domain.Enums;

/// <summary>Nháp dùng để nộp (gắn vào bước đang làm) hay chỉ là ảnh tham khảo (xem, không nộp, không tạo version).</summary>
public enum AiImageDraftPurpose
{
    Draft = 1,
    Reference = 2
}

/// <summary>Vòng đời nháp ảnh AI: Queued → Running → Ready | Failed; Ready → Used | Discarded (quyết định của người, BR-02).</summary>
public enum AiImageDraftStatus
{
    Queued = 1,
    Running = 2,
    Ready = 3,
    Failed = 4,
    Used = 5,
    Discarded = 6
}

/// <summary>
/// TASK-453: hệ thống tự so nháp với thiết kế Bible sau khi sinh. Failed = lệch (xem cảnh báo VISION_MISMATCH);
/// Skipped = không có gì để so; Unavailable = gọi AI lỗi hoặc hết quota, không thử lại.
/// </summary>
public enum AiImageSelfCheckStatus
{
    Pending = 1,
    Checking = 2,
    Passed = 3,
    Failed = 4,
    Skipped = 5,
    Unavailable = 6
}
