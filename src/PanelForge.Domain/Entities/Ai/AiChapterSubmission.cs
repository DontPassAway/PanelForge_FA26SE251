using PanelForge.Domain.Common;
using PanelForge.Domain.Enums;

namespace PanelForge.Domain.Entities.Ai;

/// <summary>
/// Editor nộp hoặc rút (Chỉnh sửa) chương ảnh AI (Plan 19 §6, quyết định 2026-12-06). Chỉ thêm: dòng mới nhất của chương là trạng thái
/// nộp hiện hành; Producer trả sửa một trang sau lần nộp thì chương về tay Editor mà không cần dòng mới.
/// </summary>
public class AiChapterSubmission : BaseEntity
{
    public Guid WorkspaceId { get; private set; }
    public Guid SeriesId { get; private set; }
    public Guid ChapterId { get; private set; }
    public AiChapterSubmissionAction Action { get; private set; }
    public Guid UserId { get; private set; }
    /// <summary>
    /// Lần nộp: phiên bản stream sự kiện của từng trang lúc nộp (<c>{"pageId": version}</c>). Lớp chữ khoá khi đã nộp, nên trang có
    /// phiên bản khác với lần nộp trước một quyết định duyệt là trang Editor đã sửa chữ sau quyết định đó.
    /// </summary>
    public string? PageVersionsJson { get; private set; }

    private AiChapterSubmission() { }

    public static AiChapterSubmission Create(Guid workspaceId, Guid seriesId, Guid chapterId, AiChapterSubmissionAction action, Guid userId,
        string? pageVersionsJson = null) =>
        new()
        {
            WorkspaceId = workspaceId,
            SeriesId = seriesId,
            ChapterId = chapterId,
            Action = action,
            UserId = userId,
            PageVersionsJson = pageVersionsJson,
            CreatedAt = DateTime.UtcNow,
            CreatedBy = userId.ToString()
        };
}
