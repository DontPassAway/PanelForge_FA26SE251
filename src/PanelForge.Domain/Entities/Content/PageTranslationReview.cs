using PanelForge.Domain.Common;
using PanelForge.Domain.Entities.Identity;
using PanelForge.Domain.Enums;

namespace PanelForge.Domain.Entities.Content;

/// <summary>
/// TASK-10.6: Thực thể theo dõi tiến độ nộp và thẩm định bản dịch theo từng trang của một ấn bản (Language Edition).
/// Cho phép Letterer nộp cuốn chiếu từng trang đã xong, Editor duyệt từng trang, và Producer duyệt cả Edition khi 100% trang Approved.
/// </summary>
public class PageTranslationReview : BaseEntity
{
    public Guid EditionId { get; private set; }
    public Guid ChapterId { get; private set; }
    public Guid PageId { get; private set; }
    public string LanguageCode { get; private set; } = default!;
    public PageTranslationStatus Status { get; private set; } = PageTranslationStatus.NotStarted;

    public Guid? SubmittedByUserId { get; private set; }
    public DateTime? SubmittedAt { get; private set; }
    public long? SubmittedPageStreamVersion { get; private set; }
    public string? SubmittedLayerFingerprint { get; private set; }
    public Guid? ReviewedByUserId { get; private set; }
    public DateTime? ReviewedAt { get; private set; }
    public string? ReviewNote { get; private set; }

    /// <summary>
    /// Người dịch riêng của trang. Null = trang thuộc người phụ trách chính của ấn bản (<see cref="ChapterEdition.AssigneeUserId"/>).
    /// </summary>
    public Guid? AssigneeUserId { get; private set; }

    /// <summary>PostgreSQL xmin concurrency token.</summary>
    public uint RowVersion { get; private set; }

    // Navigation properties
    public ChapterEdition Edition { get; private set; } = default!;
    public Page Page { get; private set; } = default!;
    public User? SubmittedByUser { get; private set; }
    public User? ReviewedByUser { get; private set; }
    public User? AssigneeUser { get; private set; }

    private PageTranslationReview() { }

    public static PageTranslationReview Create(
        Guid editionId,
        Guid chapterId,
        Guid pageId,
        string languageCode,
        PageTranslationStatus status = PageTranslationStatus.NotStarted)
    {
        var normLang = ContentLanguages.Normalize(languageCode)
            ?? throw new ArgumentException($"Ngôn ngữ '{languageCode}' không hợp lệ.", nameof(languageCode));

        return new PageTranslationReview
        {
            EditionId = editionId,
            ChapterId = chapterId,
            PageId = pageId,
            LanguageCode = normLang,
            Status = status
        };
    }

    /// <summary>
    /// Producer chia trang cho người dịch (null = trả về người phụ trách chính). Trang đang chờ duyệt hoặc đã duyệt
    /// không đổi người: bản nộp/bản duyệt thuộc người đã làm.
    /// </summary>
    public void AssignTranslator(Guid? assigneeUserId)
    {
        if (Status is PageTranslationStatus.Submitted or PageTranslationStatus.Approved)
            throw new InvalidOperationException("Trang đang chờ duyệt hoặc đã duyệt, không đổi được người dịch.");
        AssigneeUserId = assigneeUserId;
        UpdatedAt = DateTime.UtcNow;
    }

    /// <summary>
    /// UHC-P6: người dịch cũ không còn là thành viên nên trang chờ duyệt cũng đổi người được, để bị trả sửa thì có người nhận.
    /// Bản nộp vẫn ghi người đã nộp (<see cref="SubmittedByUserId"/>).
    /// </summary>
    public void TakeOver(Guid assigneeUserId)
    {
        if (Status == PageTranslationStatus.Approved)
            throw new InvalidOperationException("Trang đã duyệt, không đổi được người dịch.");
        AssigneeUserId = assigneeUserId;
        UpdatedAt = DateTime.UtcNow;
    }

    public void MarkInProgress()
    {
        if (Status == PageTranslationStatus.NotStarted)
        {
            Status = PageTranslationStatus.InProgress;
            UpdatedAt = DateTime.UtcNow;
        }
    }

    public void Submit(Guid userId, string? layerFingerprint = null, long? pageStreamVersion = null)
    {
        if (Status == PageTranslationStatus.Submitted)
            throw new InvalidOperationException("Trang này đã được nộp và đang chờ thẩm định.");
        if (Status == PageTranslationStatus.Approved)
            throw new InvalidOperationException("Trang này đã được duyệt, không cần nộp lại trừ khi bản gốc thay đổi.");

        Status = PageTranslationStatus.Submitted;
        SubmittedByUserId = userId;
        SubmittedAt = DateTime.UtcNow;
        SubmittedPageStreamVersion = pageStreamVersion;
        SubmittedLayerFingerprint = layerFingerprint;
        UpdatedAt = DateTime.UtcNow;
    }

    public void Recall(Guid userId)
    {
        if (Status != PageTranslationStatus.Submitted)
            throw new InvalidOperationException("Chỉ có thể rút lại trang khi đang ở trạng thái chờ duyệt (Submitted).");

        Status = PageTranslationStatus.InProgress;
        UpdatedAt = DateTime.UtcNow;
    }

    public void Review(PageTranslationStatus newStatus, Guid reviewerUserId, string? note = null,
        string? legacyLayerFingerprint = null)
    {
        if (Status != PageTranslationStatus.Submitted)
            throw new InvalidOperationException($"Chỉ thẩm định được khi trang ở trạng thái Submitted (hiện tại: {Status}).");

        if (newStatus != PageTranslationStatus.Approved && newStatus != PageTranslationStatus.ReworkRequired)
            throw new ArgumentException("Kết quả thẩm định phải là Approved hoặc ReworkRequired.", nameof(newStatus));

        if (newStatus == PageTranslationStatus.ReworkRequired && string.IsNullOrWhiteSpace(note))
            throw new ArgumentException("Yêu cầu sửa bản dịch bắt buộc phải có nhận xét.", nameof(note));

        Status = newStatus;
        if (newStatus == PageTranslationStatus.Approved)
            SubmittedLayerFingerprint ??= legacyLayerFingerprint;
        ReviewedByUserId = reviewerUserId;
        ReviewedAt = DateTime.UtcNow;
        ReviewNote = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        UpdatedAt = DateTime.UtcNow;
    }

    /// <summary>
    /// Khi nội dung hoặc bóng của bản gốc bị thay đổi, hoặc chương mở lại:
    /// Trang Approved hoặc Submitted sẽ mất trạng thái và chuyển về ReworkRequired.
    /// </summary>
    public void InvalidateApproved(string? reason = null)
    {
        if (Status is PageTranslationStatus.Approved or PageTranslationStatus.Submitted)
        {
            Status = PageTranslationStatus.ReworkRequired;
            ReviewNote = string.IsNullOrWhiteSpace(reason) ? "Nội dung bản gốc đã thay đổi, cần dịch và kiểm tra lại." : reason.Trim();
            UpdatedAt = DateTime.UtcNow;
        }
    }

    /// <summary>
    /// Khi người dịch sửa lại bóng trên trang đã Approved, trang hạ về InProgress để tiếp tục hoàn thiện.
    /// </summary>
    public void DemoteToInProgress(string? reason = null)
    {
        if (Status == PageTranslationStatus.Approved)
        {
            Status = PageTranslationStatus.InProgress;
            ReviewNote = string.IsNullOrWhiteSpace(reason) ? "Bản dịch đã duyệt được mở lại để chỉnh sửa." : reason.Trim();
            UpdatedAt = DateTime.UtcNow;
        }
    }
}
