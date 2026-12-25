using PanelForge.Domain.Common;
using PanelForge.Domain.Entities.Identity;
using PanelForge.Domain.Enums;

namespace PanelForge.Domain.Entities.Content;

/// <summary>
/// BR-34: Ấn bản ngôn ngữ của Chương (Language Edition).
/// Mỗi cặp (Chapter, LanguageCode) là 1 ấn bản được Editor thẩm định, Producer nghiệm thu và phát hành riêng.
/// </summary>
public class ChapterEdition : BaseEntity
{
    public Guid ChapterId { get; private set; }
    public string LanguageCode { get; private set; } = default!;
    public EditionStatus Status { get; private set; } = EditionStatus.Draft;
    /// <summary>BR-33: ấn bản Trả phí (true) hay Free (false). Chỉ có nghĩa khi <see cref="IsMonetizationConfigured"/>.</summary>
    public bool IsPaid { get; private set; } = false;
    /// <summary>Giá mở khóa (VNĐ, số nguyên). Free = 0; Trả phí &gt; 0.</summary>
    public decimal PriceVnd { get; private set; } = 0m;
    /// <summary>N trang đầu người chưa mở khóa được xem (Trả phí: N &lt; tổng số trang). Free = 0.</summary>
    public int FreePreviewPages { get; private set; } = 0;

    /// <summary>
    /// D4: thời điểm Publisher chốt Free/Trả phí lần đầu. Null = chưa cấu hình → không được phát hành / hẹn giờ;
    /// không có mặc định "chưa cấu hình = Free".
    /// </summary>
    public DateTime? MonetizationConfiguredAt { get; private set; }
    public Guid? MonetizationConfiguredById { get; private set; }

    public bool IsMonetizationConfigured => MonetizationConfiguredAt.HasValue;
    public Guid? CurrentSnapshotId { get; private set; }
    public Guid? TranslatorUserId { get; private set; }
    public DateTime? ApprovedAt { get; private set; }
    public Guid? ApprovedById { get; private set; }
    public DateTime? PublishedAt { get; private set; }
    public long Version { get; private set; } = 0;

    /// <summary>
    /// Concurrency token ánh xạ cột hệ thống <c>xmin</c> (BR-11, IMP-2.3): hai thao tác cùng đổi một ấn bản (duyệt / trả
    /// lại / phát hành) → lần lưu sau nhận 409 thay vì ghi đè trạng thái người trước vừa chốt.
    /// </summary>
    public uint RowVersion { get; private set; }

    /// <summary>
    /// BR-34: ấn bản dịch chỉ làm được sau khi Producer mở (rẽ nhánh từ bản gốc đã duyệt). Null = chưa mở — kể cả khi
    /// hàng Draft đã được tạo sẵn theo ReleaseLanguages của Series.
    /// </summary>
    public DateTime? OpenedAt { get; private set; }
    public Guid? OpenedById { get; private set; }
    /// <summary>Người được giao làm bản dịch (Letterer, Writer hoặc Artist của Series). Chỉ người này (và Producer) sửa lớp dịch.</summary>
    public Guid? AssigneeUserId { get; private set; }
    /// <summary>Hạn nộp bản dịch Producer đặt khi giao (UTC). Null = chưa đặt hạn.</summary>
    public DateTime? DueDate { get; private set; }
    /// <summary>Snapshot bản gốc mà ấn bản rẽ nhánh từ đó.</summary>
    public Guid? BaseSnapshotId { get; private set; }
    /// <summary>Chương gốc đã bị mở lại sau khi rẽ nhánh: người làm cần soát lại trước khi nộp.</summary>
    public bool IsSourceOutdated { get; private set; }
    /// <summary>Nhận xét gần nhất của Editor khi yêu cầu sửa bản dịch.</summary>
    public string? LastReviewComment { get; private set; }

    public bool IsOpened => OpenedAt.HasValue;

    /// <summary>
    /// Bàn giao theo từng ấn bản (chốt 2026-12-02): Producer giao ấn bản đã nghiệm thu cho Publisher. Null = chưa bàn giao
    /// hoặc đã bị trả lại / mở lại. Với ấn bản gốc, giá trị đi cùng <c>Chapter.IsHandedOff</c>.
    /// </summary>
    public DateTime? HandedOverAt { get; private set; }
    public Guid? HandedOverById { get; private set; }
    /// <summary>Lần Publisher trả lại gần nhất; xoá khi Producer bàn giao lại.</summary>
    public DateTime? SentBackAt { get; private set; }
    public Guid? SentBackById { get; private set; }
    public string? SendBackReason { get; private set; }

    public bool IsHandedOver => HandedOverAt.HasValue;

    public const int MaxLocalizedTitleLength = 200;

    /// <summary>GAP-03: tên chương ở ngôn ngữ của ấn bản; null = dùng <c>Chapter.Title</c>.</summary>
    public string? LocalizedTitle { get; private set; }

    /// <summary>GAP-03: Publisher đặt tên chương bản địa hóa; rỗng = bỏ, quay về tên gốc. Không đổi trạng thái ấn bản.</summary>
    public void SetLocalizedTitle(string? title)
    {
        var t = string.IsNullOrWhiteSpace(title) ? null : title.Trim();
        if (t is not null && t.Length > MaxLocalizedTitleLength)
            throw new ArgumentOutOfRangeException(nameof(title), $"Tên chương tối đa {MaxLocalizedTitleLength} ký tự.");
        LocalizedTitle = t;
        Version++;
        UpdatedAt = DateTime.UtcNow;
    }

    public Chapter Chapter { get; private set; } = default!;
    public ChapterSnapshot? CurrentSnapshot { get; private set; }
    public User? TranslatorUser { get; private set; }
    public User? AssigneeUser { get; private set; }
    public ICollection<PageTranslationReview> PageReviews { get; private set; } = [];

    private ChapterEdition() { }

    /// <summary>BR-34: Producer mở ấn bản dịch rẽ nhánh từ snapshot bản gốc và giao cho một người.</summary>
    public void Open(Guid assigneeUserId, Guid? baseSnapshotId, Guid openedById, DateTime? dueDate = null)
    {
        if (IsOpened)
            throw new InvalidOperationException($"Ấn bản '{LanguageCode}' đã được mở.");
        if (Status != EditionStatus.Draft)
            throw new InvalidOperationException($"Ấn bản '{LanguageCode}' đang ở trạng thái {Status}, không mở được.");
        OpenedAt = DateTime.UtcNow;
        OpenedById = openedById;
        AssigneeUserId = assigneeUserId;
        BaseSnapshotId = baseSnapshotId;
        DueDate = dueDate;
        Version++;
        UpdatedAt = DateTime.UtcNow;
    }

    /// <summary>Đổi người làm khi ấn bản đã mở và còn ở Draft. <paramref name="dueDate"/> null = giữ hạn cũ.</summary>
    public void Reassign(Guid assigneeUserId, DateTime? dueDate = null)
    {
        if (!IsOpened || Status != EditionStatus.Draft)
            throw new InvalidOperationException($"Chỉ đổi người làm khi ấn bản '{LanguageCode}' đã mở và đang ở Draft.");
        AssigneeUserId = assigneeUserId;
        if (dueDate.HasValue) DueDate = dueDate;
        Version++;
        UpdatedAt = DateTime.UtcNow;
    }

    /// <summary>UHC-P6: người dịch cũ không còn là thành viên; ấn bản đang dịch hoặc chờ duyệt chuyển sang người mới, giữ trạng thái và hạn.</summary>
    public void TakeOver(Guid assigneeUserId)
    {
        if (!IsOpened || Status is not (EditionStatus.Draft or EditionStatus.InReview))
            throw new InvalidOperationException($"Ấn bản '{LanguageCode}' đang ở trạng thái {Status}, không giao lại được.");
        AssigneeUserId = assigneeUserId;
        Version++;
        UpdatedAt = DateTime.UtcNow;
    }

    public void MarkSourceOutdated()
    {
        if (!IsOpened) return;
        IsSourceOutdated = true;
        UpdatedAt = DateTime.UtcNow;
    }

    public static ChapterEdition Create(
        Guid chapterId, string languageCode, EditionStatus status = EditionStatus.Draft)
    {
        var norm = ContentLanguages.Normalize(languageCode)
            ?? throw new ArgumentException($"Ngôn ngữ '{languageCode}' không hợp lệ.", nameof(languageCode));

        return new ChapterEdition
        {
            ChapterId = chapterId,
            LanguageCode = norm,
            Status = status,
            Version = 0
        };
    }

    public void SubmitTranslation(Guid translatorUserId)
    {
        if (Status != EditionStatus.Draft)
            throw new InvalidOperationException($"Ấn bản '{LanguageCode}' đang ở trạng thái {Status}, chỉ nộp được khi ở Draft.");
        Status = EditionStatus.InReview;
        TranslatorUserId = translatorUserId;
        IsSourceOutdated = false; // người làm đã soát lại khi nộp
        Version++;
        UpdatedAt = DateTime.UtcNow;
    }

    public void RecordTranslator(Guid translatorUserId)
    {
        TranslatorUserId = translatorUserId;
        UpdatedAt = DateTime.UtcNow;
    }

    public void ReviewApprove()
    {
        Status = EditionStatus.EditorApproved;
        Version++;
        UpdatedAt = DateTime.UtcNow;
    }

    /// <summary>Hạ ấn bản từ EditorApproved về InReview khi nguồn/bản dịch trên trang Approved bị thay đổi.</summary>
    public void InvalidateEditorApproval()
    {
        if (Status != EditionStatus.EditorApproved)
            return;
        Status = EditionStatus.InReview;
        Version++;
        UpdatedAt = DateTime.UtcNow;
    }

    /// <summary>Hạ ấn bản từ InReview về Draft khi không còn trang nào ở trạng thái Submitted.</summary>
    public void RecallToDraft()
    {
        if (Status != EditionStatus.InReview)
            return;
        Status = EditionStatus.Draft;
        Version++;
        UpdatedAt = DateTime.UtcNow;
    }

    public void ReviewReject(string? comment = null)
    {
        Status = EditionStatus.Draft;
        LastReviewComment = string.IsNullOrWhiteSpace(comment) ? LastReviewComment : comment.Trim();
        Version++;
        UpdatedAt = DateTime.UtcNow;
    }

    public void Approve(Guid snapshotId, Guid approvedBy)
    {
        Status = EditionStatus.Approved;
        IsSourceOutdated = false;
        CurrentSnapshotId = snapshotId;
        ApprovedAt = DateTime.UtcNow;
        ApprovedById = approvedBy;
        Version++;
        UpdatedAt = DateTime.UtcNow;
    }

    /// <summary>
    /// Phát hành ấn bản. <paramref name="publishAt"/> trong tương lai = hẹn giờ (GAP-01): ấn bản ở Published nhưng
    /// Reader chỉ thấy từ <see cref="PublishedAt"/> — cùng quy ước với <c>Chapter.PublishedAt</c>.
    /// </summary>
    public void Publish(DateTime? publishAt = null)
    {
        var now = DateTime.UtcNow;
        Status = EditionStatus.Published;
        PublishedAt = publishAt?.ToUniversalTime() ?? now;
        Version++;
        UpdatedAt = now;
    }

    /// <summary>Ấn bản đã hẹn giờ nhưng chưa tới giờ lên Catalog.</summary>
    public bool IsScheduledAt(DateTime utcNow) =>
        Status == EditionStatus.Published && PublishedAt.HasValue && PublishedAt.Value > utcNow;

    /// <summary>GAP-01: hủy hẹn giờ của ấn bản chưa lên Catalog → quay về Approved, chờ Publisher phát hành lại.</summary>
    public void Unschedule(DateTime utcNow)
    {
        if (!IsScheduledAt(utcNow))
            throw new InvalidOperationException($"Ấn bản '{LanguageCode}' không có lịch phát hành nào chưa tới giờ để hủy.");
        Status = EditionStatus.Approved;
        PublishedAt = null;
        Version++;
        UpdatedAt = utcNow;
    }

    public void Reopen()
    {
        if (Status == EditionStatus.Published)
            throw new InvalidOperationException("Không thể mở lại ấn bản đã phát hành (D1).");
        Status = EditionStatus.Draft;
        HandedOverAt = null;
        HandedOverById = null;
        Version++;
        UpdatedAt = DateTime.UtcNow;
    }

    /// <summary>Producer bàn giao ấn bản đã nghiệm thu. Gọi lại khi đã bàn giao thì giữ nguyên lần bàn giao đầu.</summary>
    public void HandOver(Guid producerUserId)
    {
        if (Status != EditionStatus.Approved)
            throw new InvalidOperationException($"Ấn bản '{LanguageCode}' đang ở trạng thái {Status}, chỉ bàn giao được khi đã nghiệm thu (Approved).");
        if (IsHandedOver) return;
        HandedOverAt = DateTime.UtcNow;
        HandedOverById = producerUserId;
        SentBackAt = null;
        SentBackById = null;
        SendBackReason = null;
        Version++;
        UpdatedAt = DateTime.UtcNow;
    }

    /// <summary>Publisher trả lại ấn bản đã bàn giao, chưa phát hành, kèm lý do; ấn bản vẫn ở Approved.</summary>
    public void SendBack(Guid publisherUserId, string reason)
    {
        if (string.IsNullOrWhiteSpace(reason))
            throw new ArgumentException("Trả lại ấn bản bắt buộc có lý do.", nameof(reason));
        if (!IsHandedOver || Status != EditionStatus.Approved)
            throw new InvalidOperationException($"Ấn bản '{LanguageCode}' chưa được bàn giao hoặc đã phát hành, không trả lại được.");
        HandedOverAt = null;
        HandedOverById = null;
        SentBackAt = DateTime.UtcNow;
        SentBackById = publisherUserId;
        SendBackReason = reason.Trim();
        Version++;
        UpdatedAt = DateTime.UtcNow;
    }

    /// <summary>
    /// BR-33 / D4: Publisher đặt loại Free/Trả phí, giá và N trang xem trước của ấn bản.
    /// Trả phí: <paramref name="priceVnd"/> &gt; 0. Free: giá và N về 0. Điều kiện N &lt; tổng số trang do handler kiểm
    /// (entity không biết số trang của chương).
    /// </summary>
    public void SetMonetization(bool isPaid, decimal priceVnd, int freePreviewPages, Guid configuredById)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(priceVnd);
        ArgumentOutOfRangeException.ThrowIfNegative(freePreviewPages);
        if (isPaid && priceVnd <= 0)
            throw new ArgumentOutOfRangeException(nameof(priceVnd), "Ấn bản trả phí phải có giá lớn hơn 0.");
        if (priceVnd != decimal.Truncate(priceVnd))
            throw new ArgumentOutOfRangeException(nameof(priceVnd), "Giá VNĐ phải là số nguyên đồng.");

        IsPaid = isPaid;
        PriceVnd = isPaid ? priceVnd : 0m;
        FreePreviewPages = isPaid ? freePreviewPages : 0;
        MonetizationConfiguredAt ??= DateTime.UtcNow;
        MonetizationConfiguredById ??= configuredById;
        Version++;
        UpdatedAt = DateTime.UtcNow;
    }
}
