using PanelForge.Domain.Common;
using PanelForge.Domain.Enums;

namespace PanelForge.Domain.Entities.Ai;

/// <summary>
/// Quyết định của Producer trên ảnh AI của một trang (Q45 / Plan 19 §2.6, BR-06 bốn mắt). Chỉ thêm: mỗi lần duyệt / trả sửa là một
/// dòng mới, dòng mới nhất của trang là quyết định hiện hành. Editor chốt ảnh mới sau quyết định thì quyết định đó hết hiệu lực
/// (so <see cref="BaseEntity.CreatedAt"/> với lúc chốt ảnh), nên không cần sửa dòng cũ.
/// </summary>
public class AiPageReview : BaseEntity
{
    public const int MaxNoteLength = 2000;

    public Guid WorkspaceId { get; private set; }
    public Guid SeriesId { get; private set; }
    public Guid ChapterId { get; private set; }
    public Guid PageId { get; private set; }
    public AiPageReviewDecision Decision { get; private set; }
    public string? Note { get; private set; }
    public Guid ReviewedByUserId { get; private set; }

    private AiPageReview() { }

    public static AiPageReview Create(Guid workspaceId, Guid seriesId, Guid chapterId, Guid pageId, AiPageReviewDecision decision,
        string? note, Guid reviewedByUserId)
    {
        var trimmed = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        if (decision == AiPageReviewDecision.ChangesRequested && trimmed is null)
            throw new ArgumentException("Trả sửa cần ghi lý do để Editor biết sửa gì.", nameof(note));
        if (trimmed is { Length: > MaxNoteLength })
            throw new ArgumentException($"Ghi chú tối đa {MaxNoteLength} ký tự.", nameof(note));
        return new AiPageReview
        {
            WorkspaceId = workspaceId,
            SeriesId = seriesId,
            ChapterId = chapterId,
            PageId = pageId,
            Decision = decision,
            Note = trimmed,
            ReviewedByUserId = reviewedByUserId,
            CreatedAt = DateTime.UtcNow,
            CreatedBy = reviewedByUserId.ToString()
        };
    }
}
