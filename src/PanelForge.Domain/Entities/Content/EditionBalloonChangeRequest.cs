using PanelForge.Domain.Common;

namespace PanelForge.Domain.Entities.Content;

/// <summary>
/// IMP-8.5: Editor yêu cầu sửa một bóng chữ cụ thể của ấn bản dịch. Bóng được chỉ ra bằng đúng một trong hai id:
/// <see cref="ElementId"/> (bóng trên lớp bản dịch) hoặc <see cref="SourceElementId"/> (bóng gốc chưa có bản dịch).
/// Append-only: hàng không bị sửa nội dung hay xoá; khi người dịch nộp lại trang, yêu cầu chỉ được đánh dấu đã xử lý.
/// </summary>
public class EditionBalloonChangeRequest : BaseEntity
{
    public Guid EditionId { get; private set; }
    public Guid ChapterId { get; private set; }
    public Guid PageId { get; private set; }
    public string LanguageCode { get; private set; } = default!;
    public Guid? ElementId { get; private set; }
    public Guid? SourceElementId { get; private set; }
    public string Comment { get; private set; } = default!;
    public Guid RequestedByUserId { get; private set; }
    public DateTime? ResolvedAt { get; private set; }
    public Guid? ResolvedByUserId { get; private set; }

    public bool IsOpen => ResolvedAt is null;

    private EditionBalloonChangeRequest() { }

    public static EditionBalloonChangeRequest Create(
        Guid editionId, Guid chapterId, Guid pageId, string languageCode,
        Guid? elementId, Guid? sourceElementId, string comment, Guid requestedByUserId)
    {
        if (elementId.HasValue == sourceElementId.HasValue)
            throw new ArgumentException("Bóng cần sửa phải có đúng một trong ElementId hoặc SourceElementId.");
        if (string.IsNullOrWhiteSpace(comment))
            throw new ArgumentException("Bóng cần sửa phải có nhận xét.", nameof(comment));

        return new EditionBalloonChangeRequest
        {
            EditionId = editionId,
            ChapterId = chapterId,
            PageId = pageId,
            LanguageCode = languageCode,
            ElementId = elementId,
            SourceElementId = sourceElementId,
            Comment = comment.Trim(),
            RequestedByUserId = requestedByUserId
        };
    }

    public void Resolve(Guid userId)
    {
        if (!IsOpen) return;
        ResolvedAt = DateTime.UtcNow;
        ResolvedByUserId = userId;
        UpdatedAt = ResolvedAt;
    }
}
