namespace PanelForge.Domain.Enums;

/// <summary>Loại thông báo trong ứng dụng (UC-14). Nhắc trước hạn sẽ thêm khi có job chạy nền.</summary>
public enum NotificationType
{
    /// <summary>Người nhận được giao việc (hoặc được giao lại). Điều kiện để việc có hiệu lực (BR-14).</summary>
    AssignmentAssigned = 1,
    /// <summary>Việc bị rút khỏi người nhận cũ khi giao lại.</summary>
    AssignmentUnassigned = 2,
    /// <summary>Brief, hạn, ưu tiên hoặc dependency của việc đang giữ bị đổi.</summary>
    AssignmentUpdated = 3,
    /// <summary>Gửi Editor (hoặc Producer nếu Workspace chưa có Editor) khi người nhận nộp việc (CF3 bước 1).</summary>
    AssignmentSubmitted = 4,
    /// <summary>Gửi người nhận khi việc được duyệt cổng.</summary>
    AssignmentApproved = 5,
    /// <summary>Gửi người nhận khi việc bị trả về kèm comment.</summary>
    AssignmentChangesRequested = 6,
    /// <summary>Gửi người tạo yêu cầu sửa khi người chịu trách nhiệm báo đã sửa.</summary>
    ChangeRequestResolved = 7,
    /// <summary>Gửi người chịu trách nhiệm khi Editor mở lại yêu cầu sửa vì chưa đạt.</summary>
    ChangeRequestReopened = 8,
    /// <summary>Gửi Publisher của Workspace khi Producer duyệt chương, chờ duyệt xuất bản.</summary>
    ChapterReadyForPublication = 9,
    /// <summary>Gửi Producer khi chương bị mở lại (Publisher từ chối kèm lý do).</summary>
    ChapterReopened = 10,
    /// <summary>Gửi Producer khi Publisher duyệt và lên lịch phát hành.</summary>
    ChapterPublished = 11,
    /// <summary>Gửi người nhận khi việc chưa xong và hạn còn trong khoảng nhắc (mặc định 24 giờ). BR-14, UC-14.</summary>
    AssignmentDueSoon = 12,
    /// <summary>Gửi người nhận một lần khi việc chưa xong đã quá hạn.</summary>
    AssignmentOverdue = 13,
    /// <summary>Gửi người chịu trách nhiệm khi yêu cầu sửa chưa xong và hạn còn trong khoảng nhắc. UC-14, CF3.</summary>
    ChangeRequestDueSoon = 14,
    /// <summary>Gửi người chịu trách nhiệm một lần khi yêu cầu sửa chưa xong đã quá hạn. UC-14, CF3.</summary>
    ChangeRequestOverdue = 15,
    /// <summary>Gửi người yêu cầu khi bản xuất chương hoàn tất. UC-14, CF5 bước 9.</summary>
    ExportCompleted = 16,
    /// <summary>Gửi người yêu cầu khi bản xuất chương lỗi. UC-14, CF5 bước 9.</summary>
    ExportFailed = 17,
    /// <summary>Gửi người nhận khi mọi việc tiền đề của việc họ giữ đã được duyệt: đến lượt bắt đầu.</summary>
    AssignmentReady = 18,
    /// <summary>Gửi Publisher khi Producer bàn giao chương để phát hành.</summary>
    ChapterHandedOff = 19,
    /// <summary>Gửi Writer của Series (và Writer đã gửi duyệt) khi có góp ý mới trên kịch bản. D12.</summary>
    ScriptCommentAdded = 20,
    /// <summary>Gửi Editor, Writer của Series và Producer của Studio khi có góp ý mới ghim trên trang. Q31.</summary>
    PageCommentAdded = 21,
    /// <summary>Gửi người viết góp ý trang khi góp ý được đánh dấu đã xử lý. Q31.</summary>
    PageCommentResolved = 22,
    /// <summary>Gửi người viết góp ý trang khi góp ý được mở lại. Q31.</summary>
    PageCommentReopened = 23,
    /// <summary>Gửi Artist đã nộp concept khi có góp ý mới trên concept Bible. Q20.</summary>
    ConceptCommentAdded = 24,
    /// <summary>Gửi Artist và những người đã tham gia luồng góp ý concept khi có trả lời. Q20.</summary>
    ConceptCommentReplied = 25,
    /// <summary>Gửi người yêu cầu workflow AI khi run hoàn tất. BR-02, UC-14.</summary>
    AiRunCompleted = 26,
    /// <summary>Gửi người yêu cầu workflow AI khi run lỗi. BR-02, UC-14.</summary>
    AiRunFailed = 27,
    /// <summary>Gửi người yêu cầu workflow AI khi run dừng chờ con người quyết định. BR-02, UC-14.</summary>
    AiRunWaitingForHuman = 28,
    /// <summary>Gửi Artist khi concept bị yêu cầu vẽ lại kèm lý do.</summary>
    BibleConceptReworkRequested = 29,
    /// <summary>Gửi các Editor của Series khi Artist nộp hoặc nộp lại concept.</summary>
    BibleConceptSubmitted = 30,
    /// <summary>Gửi Artist đã nộp concept và các Writer của Series khi Editor khoá Canon.</summary>
    BibleCanonLocked = 31,
    /// <summary>Gửi người tạo yêu cầu sửa khi người chịu trách nhiệm phản đối.</summary>
    ChangeRequestObjected = 32,
    /// <summary>Cảnh báo mềm gửi Producer khi ô việc hoặc concept Bible bước vào vòng trả sửa thứ 3 trở lên (BR-40).</summary>
    ReworkLoopWarning = 33,
    /// <summary>Gửi mọi Admin khi Producer xin tăng hạn mức Studio (OPS-21).</summary>
    QuotaIncreaseRequested = 34,
    /// <summary>Gửi Producer đã xin khi Admin duyệt tăng hạn mức (OPS-21).</summary>
    QuotaIncreaseApproved = 35,
    /// <summary>Gửi Producer đã xin khi Admin từ chối tăng hạn mức, kèm lý do (OPS-21).</summary>
    QuotaIncreaseRejected = 36,
    /// <summary>Gửi Producer và Editor của Series khi Letterer sửa bản dịch trên trang đã duyệt khiến trang bị hạ duyệt.</summary>
    PageTranslationDemoted = 37,
    /// <summary>Gửi Producer của Series khi Publisher trả lại một ấn bản đã bàn giao, kèm lý do (IMP-6.2).</summary>
    EditionSentBack = 38,
    /// <summary>Gửi Writer + Editor của series khi một mục Bible đổi làm chương đang làm có lỗi kịch bản mới hoặc lỗi ảnh cần kiểm lại.</summary>
    BibleChangeAffectsChapters = 39,
    /// <summary>Gửi Artist của Series khi Writer tạo biến thể tạo hình mới.</summary>
    BibleVariantCreated = 40,
    /// <summary>Gửi Producer của Studio khi quota ảnh AI (tháng hoặc ngày) vừa dùng tới 80% (KE_HOACH_AI_SINH_ANH mục 13).</summary>
    AiImageQuotaWarning = 41,
    /// <summary>Gửi Artist khi Editor giao vẽ thiết kế một mục Bible (cả mục hoặc một thời kỳ).</summary>
    BibleDesignAssigned = 42,
    /// <summary>Gửi Producer của Studio khi Editor nộp chương ảnh AI để duyệt (Plan 19 §6).</summary>
    AiChapterSubmitted = 43,
    /// <summary>Gửi Editor đã nộp khi Producer trả sửa một trang ảnh AI, kèm lý do.</summary>
    AiPageReturned = 44,
    /// <summary>Gửi Editor đã nộp khi Producer duyệt cả chương ảnh AI.</summary>
    AiChapterApproved = 45,
    /// <summary>Giữ mã để đọc thông báo cũ. Không còn phát thông báo này.</summary>
    BibleCanonSelfLocked = 46,
    /// <summary>Gửi Producer khi Editor rút chương ảnh AI đã nộp về để chỉnh sửa.</summary>
    AiChapterReopened = 47,
    /// <summary>Gửi mọi Admin khi API chính của một tuyến AI bị nhà cung cấp từ chối key (401/403), tối đa một lần mỗi giờ mỗi API (plan 24).</summary>
    AiPrimaryKeyRejected = 48,
    /// <summary>GY-3: Writer đóng góp ý kịch bản (Fixed / Kept); gửi người góp ý và người đã trả lời, kèm câu phản hồi.</summary>
    ScriptCommentClosed = 49,
    /// <summary>GY-4: người góp ý mở lại góp ý kịch bản kèm lý do; gửi Writer của chương.</summary>
    ScriptCommentReopened = 50,
    /// <summary>COL-03: Writer đề nghị hợp tác một Series viết riêng; gửi Producer của Studio nhận.</summary>
    CollaborationProposed = 51,
    /// <summary>COL-03: Producer từ chối đề nghị hợp tác kèm lý do; gửi Writer đề nghị.</summary>
    CollaborationDeclined = 52,
    /// <summary>COL-04: Producer chấp nhận đề nghị hợp tác, Series đã nhập vào Studio; gửi Writer đề nghị.</summary>
    CollaborationAccepted = 53,
    StoryEdited = 54,
    StoryCommentAdded = 55,
    ThreadOverdue = 56,
    WalletTopupCredited = 57,
    WalletRefundCredited = 58,
    PaymentExceptionRecorded = 59,
    /// <summary>Gửi Editor đang giữ khoá duyệt quá lâu, rồi Producer (UHC-S1).</summary>
    ReviewLockHeld = 60,
    /// <summary>Gửi người duyệt khi bài nộp chờ quá lâu, rồi Producer (UHC-S2, S7, S8).</summary>
    ReviewQueueStale = 61,
    /// <summary>Gửi Producer và Publisher khi chương có nguy cơ trễ ngày phát hành (UHC-S6).</summary>
    ReleaseAtRisk = 62,
    /// <summary>Gửi người dịch khi ấn bản sắp đến hạn (UHC-S7).</summary>
    EditionDue = 63,
    /// <summary>Gửi người dịch, người giao và Producer khi ấn bản quá hạn (UHC-S7).</summary>
    EditionOverdue = 64,
    /// <summary>Gửi Artist khi thiết kế Bible sắp đến hạn, thêm Editor khi quá hạn (UHC-S8).</summary>
    BibleDesignDue = 65,
    /// <summary>Gửi Producer khi chương chưa bắt đầu sản xuất nằm yên quá lâu (UHC-S9).</summary>
    PreProductionIdle = 66,

    // ─── Độc giả (app Mobile, TASK-43) ───────────────────────────────────────

    /// <summary>Gửi người theo dõi bộ truyện khi ấn bản họ đọc của một tập mới lên Catalog (SeriesId, ChapterId, Language).</summary>
    NewEpisode = 67,
    /// <summary>Đơn nạp Ví đã được xác nhận, tiền đã vào Ví (OrderCode, AmountVnd).</summary>
    WalletTopupApproved = 68,
    /// <summary>Đơn nạp Ví bị từ chối (OrderCode, AmountVnd).</summary>
    WalletTopupRejected = 69,
    /// <summary>Đơn nạp Ví VietQR quá hạn thanh toán mà chưa nhận được tiền (OrderCode, AmountVnd).</summary>
    WalletTopupExpired = 70,
    /// <summary>Quản trị viên hoàn tiền vào Ví (OrderCode, AmountVnd).</summary>
    WalletRefunded = 71,
    /// <summary>Thông báo hệ thống do Admin gửi mọi người dùng (bảo trì, đổi điều khoản...).</summary>
    SystemAnnouncement = 72,

    // ─── Người rời Studio/Series (UHC-02) ─────────────────────────────────────

    /// <summary>UHC-P3/P4/P5: người rời Studio hoặc Series để lại việc chưa giao; gửi Producer và Owner.</summary>
    MemberWorkUnassigned = 73,
    /// <summary>UHC-P1: Editor bị gỡ hoặc đổi vai, ô đang giữ để duyệt về lại hàng đợi; gửi Producer và Owner.</summary>
    ReviewLockReleased = 74,
    /// <summary>UHC-08: ô bị yêu cầu sửa nhưng người nộp đã rời, chờ Producer giao người; gửi Producer và Owner.</summary>
    ReworkNeedsAssignee = 75,
    /// <summary>SWS-D19: bản tin đầu ngày gom các nhắc việc không gấp (Warning/Info).</summary>
    AttentionDigest = 76
}
